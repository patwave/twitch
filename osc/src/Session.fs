/// Séance entre le cerveau (le serveur de musique sur Oracle) et ses suiveurs (le serveur de musique du Mac).
/// Chaque site joue avec son propre moteur (Banque.Player), sur sa banque, ses sons et son Pd : le cerveau
/// n'envoie pas d'OSC, il envoie l'intention (quel mouvement, à partir de quelle mesure, quand partir, pause,
/// volume). Le suiveur appelle le cerveau (WebSocket sur /api/music/session) : le Mac est derrière le partage
/// de connexion du téléphone, c'est lui qui ouvre la liaison, et il la rouvre après une coupure.
///
/// Messages (JSON, champ "type") :
/// - cerveau → suiveur : prepare {id, movement, bar} (charger ce mouvement, chemin relatif à la banque, à
///   partir de la mesure bar ; 0 = du début), start {id}, adopt {id} (le suiveur joue déjà le bon mouvement,
///   au bon endroit : il continue), stop, pause {on}, volume {value} ;
/// - suiveur → cerveau : hello {movement, bar} (à chaque connexion : ce qu'il joue), ready {id, bar} ;
/// - heure commune, dans les deux sens : clock {t0, offset, rtt, drift} du suiveur toutes les 2 s (son heure, sa
///   dernière estimation de l'écart et sa dérive, pour le dock), le cerveau répond clock {t0, t1} avec la sienne ;
/// - cerveau → suiveur : state {state} (EtatLecture), à chaque changement et toutes les secondes. Étape 2 de la
///   synchro maître / esclave (PLAN.md) : le suiveur ne s'y règle pas encore, il mesure sa dérive.
///
/// Départ commun d'un mouvement : le cerveau, ses sons chargés, envoie prepare à tous et attend leur ready
/// (MUSIC_SYNC_WAIT au plus), puis start à tous et part lui-même. Un suiveur en retard ou reconnecté rejoint
/// en cours de route : prepare à quelques mesures devant la mesure courante (MUSIC_JOIN_BARS), start quand le
/// cerveau atteint cette mesure ; s'il est prêt trop tard, l'avance double et on recommence. Les mesures sont
/// numérotées comme les publie le lecteur (Player.debutMesure), les mêmes des deux côtés.
module TwitchOsc.Session

open System
open System.Collections.Concurrent
open System.IO
open System.Net.WebSockets
open System.Text
open System.Text.Json
open System.Threading
open System.Threading.Tasks
open Banque
open TwitchOsc.Config

/// Un message, sérialisé en JSON.
let private json (o: obj) = JsonSerializer.Serialize o

/// Lit un message texte complet ; None à la fermeture.
let private recevoir (ws: WebSocket) (ct: CancellationToken) =
    task {
        let tampon = Array.zeroCreate<byte> 8192
        use ms = new MemoryStream()
        let mutable fin = false
        let mutable ferme = false
        while not fin do
            let! r = ws.ReceiveAsync(ArraySegment tampon, ct)
            if r.MessageType = WebSocketMessageType.Close then
                fin <- true
                ferme <- true
            else
                ms.Write(tampon, 0, r.Count)
                fin <- r.EndOfMessage
        return if ferme then None else Some(Encoding.UTF8.GetString(ms.ToArray()))
    }

/// Envoie un message ; une liaison morte est fermée (sa boucle de lecture s'arrête alors).
let private envoyerSur (ws: WebSocket) (verrou: SemaphoreSlim) (texte: string) =
    if ws.State = WebSocketState.Open then
        if verrou.Wait 2000 then
            try
                try
                    let octets = Encoding.UTF8.GetBytes texte
                    if not (ws.SendAsync(ArraySegment octets, WebSocketMessageType.Text, true, CancellationToken.None).Wait 3000) then
                        ws.Abort()
                with _ -> ws.Abort()
            finally
                verrou.Release() |> ignore

let private chaine (e: JsonElement) (nom: string) =
    match e.TryGetProperty nom with
    | true, v when v.ValueKind = JsonValueKind.String -> v.GetString()
    | _ -> ""

let private entier (e: JsonElement) (nom: string) =
    match e.TryGetProperty nom with
    | true, v when v.ValueKind = JsonValueKind.Number -> v.GetInt64()
    | _ -> -1L

let private nombre (e: JsonElement) (nom: string) =
    match e.TryGetProperty nom with
    | true, v when v.ValueKind = JsonValueKind.Number -> v.GetDouble()
    | _ -> nan

/// Heure murale en ms (UTC, précision de la microseconde) : celle que les deux sites comparent.
let private maintenant () = float DateTime.UtcNow.Ticks / 10000.0

/// L'état de lecture partagé : ce que joue le maître et où il en est, à l'heure du maître (anchorAt, en ms).
/// Noms en JSON tels quels. La position avance de (heure − anchorAt) × speed / 100, sauf en pause.
type EtatLecture =
    { version: int64            // croît à chaque changement (mouvement, pause, vitesse, volume, suite)
      term: int64               // mandat du maître (étape 5) ; 1 tant que les rôles sont fixes
      master: string
      movement: string          // chemin de la partition, relatif à la banque ; "" : rien ne joue
      rank: int
      total: int
      background: bool
      next: string list         // ce qui suit dans la sélection ou la boucle
      anchorAt: float
      anchorPos: float          // position dans le fichier entier (s) à anchorAt
      speed: int
      paused: bool
      volume: int }

/// Position dans le fichier (s) à l'heure t du maître (ms).
let positionA (e: EtatLecture) (t: float) =
    if e.paused then e.anchorPos else e.anchorPos + (t - e.anchorAt) / 1000.0 * float e.speed / 100.0

let private booleen (e: JsonElement) (nom: string) =
    match e.TryGetProperty nom with
    | true, v -> v.ValueKind = JsonValueKind.True
    | _ -> false

// ─── Côté cerveau ────────────────────────────────────────────────────────────────────────────────────────

/// Un suiveur connecté.
type private Suiveur =
    { Ws: WebSocket
      Envoi: SemaphoreSlim
      Nom: string
      /// dernier ready reçu : (id, mesure)
      mutable Pret: int64 * int
      /// rejoindre : mesure de départ attendue (-1 : rien en attente), et l'avance utilisée
      mutable Rejoint: int
      mutable Avance: int
      /// écart de son horloge avec celle du cerveau (ms, à ajouter à son heure), aller-retour, dispersion ;
      /// estimés par le suiveur (nan : pas encore)
      mutable Ecart: float
      mutable AllerRetour: float
      mutable Dispersion: float
      /// position du suiveur moins celle du cerveau, à la même heure (ms) ; nan : pas le même mouvement
      mutable Derive: float }

/// Les suiveurs du cerveau. Appelé par le fil du lecteur (Depart, Mesure, Fin) et par les liaisons.
type Hub(config: Config, racine: string) =
    let verrou = obj ()
    let suiveurs = ResizeArray<Suiveur>()
    let mutable compteur = 0L
    /// mouvement en cours : id, chemin relatif à la banque ; parti : la lecture du cerveau a démarré
    let mutable courant: (int64 * string) option = None
    let mutable parti = false
    let mutable mesure = -1
    let mutable pause = false
    let mutable volume = 85

    let envoyer (s: Suiveur) (o: obj) = envoyerSur s.Ws s.Envoi (json o)
    let tous () = lock verrou (fun () -> List.ofSeq suiveurs)
    let diffuser (o: obj) = for s in tous () do envoyer s o

    let relatif (partition: string) = Path.GetRelativePath(racine, partition).Replace('\\', '/')

    // état partagé : diffusé à chaque changement, et rappelé toutes les secondes (un état perdu est rattrapé)
    let mutable etat: EtatLecture option = None
    let diffuserEtat () = etat |> Option.iter (fun e -> diffuser {| ``type`` = "state"; state = e |})
    let rappel =
        Thread((fun () ->
            while true do
                Thread.Sleep 1000
                try diffuserEtat () with e -> eprintfn "session: state: %s" e.Message), IsBackground = true, Name = "state")
    do rappel.Start()

    /// Fait rejoindre ce suiveur au mouvement en cours, `avance` mesures devant la mesure courante.
    let rejoindre (s: Suiveur) (avance: int) =
        match courant with
        | Some(id, mvt) ->
            let a = max 1 (min 64 avance)
            let depuis = max 1 mesure + a
            lock verrou (fun () ->
                s.Rejoint <- depuis
                s.Avance <- a)
            printfn "session: %s joins %s at bar %d" s.Nom mvt depuis
            envoyer s {| ``type`` = "prepare"; id = id; movement = mvt; bar = depuis |}
        | None -> ()

    /// Un ready arrive : départ commun (avant que le cerveau parte), ou rejoindre (après).
    let pretRecu (s: Suiveur) (id: int64) (bar: int) =
        lock verrou (fun () -> s.Pret <- (id, bar))
        match courant with
        | Some(idc, _) when idc = id && parti ->
            if bar <= 0 then rejoindre s config.Music.JoinBars   // prêt du début, mais le cerveau est parti sans lui
            elif bar = s.Rejoint && mesure < bar then ()         // attendu : start quand le cerveau y arrive (Mesure)
            else rejoindre s (s.Avance * 2)                      // trop tard : plus d'avance
        | _ -> ()   // avant le départ : Depart le voit dans s.Pret

    /// Liaison d'un suiveur, jusqu'à sa fermeture.
    member _.Accueillir(ws: WebSocket, nom: string, ct: CancellationToken) : Task =
        task {
            let s = { Ws = ws; Envoi = new SemaphoreSlim(1); Nom = nom; Pret = (-1L, -1); Rejoint = -1; Avance = config.Music.JoinBars
                      Ecart = nan; AllerRetour = nan; Dispersion = nan; Derive = nan }
            lock verrou (fun () -> suiveurs.Add s)
            printfn "session: follower %s connected" nom
            try
                try
                    let mutable fini = false
                    while not fini do
                        match! recevoir ws ct with
                        | None -> fini <- true
                        | Some texte ->
                            use doc = JsonDocument.Parse texte
                            let m = doc.RootElement
                            match chaine m "type" with
                            | "hello" ->
                                envoyer s {| ``type`` = "volume"; value = volume |}
                                if pause then envoyer s {| ``type`` = "pause"; on = true |}
                                match courant with
                                | Some(id, mvt) when parti ->
                                    let sien, saMesure = chaine m "movement", int (entier m "bar")
                                    // il joue déjà ce mouvement, à une mesure près : il continue sans couper
                                    if sien = mvt && abs (saMesure - mesure) <= 1 then
                                        printfn "session: %s still playing %s at bar %d, kept" nom mvt saMesure
                                        envoyer s {| ``type`` = "adopt"; id = id |}
                                    else rejoindre s config.Music.JoinBars
                                | Some(id, mvt) -> envoyer s {| ``type`` = "prepare"; id = id; movement = mvt; bar = 0 |}
                                | None -> if chaine m "movement" <> "" then envoyer s {| ``type`` = "stop" |}
                            | "ready" -> pretRecu s (entier m "id") (int (entier m "bar"))
                            | "clock" ->
                                // répondre d'abord, au plus près de la réception : le temps passé ici compte dans l'écart
                                envoyer s {| ``type`` = "clock"; t0 = nombre m "t0"; t1 = maintenant () |}
                                s.Ecart <- nombre m "offset"
                                s.AllerRetour <- nombre m "rtt"
                                s.Dispersion <- nombre m "spread"
                                s.Derive <- nombre m "drift"
                            | autre -> eprintfn "session: unknown message %s from %s" autre nom
                with e -> eprintfn "session: %s: %s" nom e.Message
            finally
                lock verrou (fun () -> suiveurs.Remove s |> ignore)
                printfn "session: follower %s gone" nom
        }

    member _.Followers = lock verrou (fun () -> suiveurs.Count)

    /// Écart d'horloge de chaque suiveur, pour le dock (null : pas encore estimé).
    member _.Horloges() =
        let ms (x: float) = if Double.IsNaN x then Nullable() else Nullable(Math.Round(x, 2))
        tous () |> List.map (fun s -> {| name = s.Nom; offsetMs = ms s.Ecart; rttMs = ms s.AllerRetour; spreadMs = ms s.Dispersion; driftMs = ms s.Derive |})

    /// Départ commun : appelé par le lecteur du cerveau, ses sons chargés. Attend le ready des suiveurs
    /// (MUSIC_SYNC_WAIT au plus, ou jusqu'à `annule`), puis leur envoie start. Rend false si annulé.
    member _.Depart(partition: string, annule: unit -> bool) =
        let id = Interlocked.Increment &compteur
        let mvt = relatif partition
        lock verrou (fun () ->
            courant <- Some(id, mvt)
            parti <- false
            mesure <- -1
            for s in suiveurs do s.Rejoint <- -1; s.Avance <- config.Music.JoinBars)
        let presents = tous ()
        for s in presents do envoyer s {| ``type`` = "prepare"; id = id; movement = mvt; bar = 0 |}
        let limite = DateTime.UtcNow.AddSeconds(float config.Music.SyncWait)
        let prets () = presents |> List.filter (fun s -> fst s.Pret = id && s.Ws.State = WebSocketState.Open)
        let attendus () = presents |> List.filter (fun s -> s.Ws.State = WebSocketState.Open)
        while not (annule ()) && DateTime.UtcNow < limite && (prets ()).Length < (attendus ()).Length do
            Thread.Sleep 20
        if annule () then false
        else
            let ok = prets ()
            for s in ok do envoyer s {| ``type`` = "start"; id = id |}
            if not presents.IsEmpty then
                printfn "session: %s starts with %d/%d follower(s)" mvt ok.Length presents.Length
            lock verrou (fun () -> parti <- true)
            // les retardataires rejoindront en cours de route, à leur ready
            true

    /// Mesure publiée par le lecteur du cerveau : les suiveurs qui attendent cette mesure partent.
    member _.Mesure(m: int) =
        lock verrou (fun () -> mesure <- m)
        match courant with
        | Some(id, _) when parti && m > 0 ->
            for s in tous () do
                if s.Rejoint > 0 && s.Rejoint = m && fst s.Pret = id && snd s.Pret = m then
                    lock verrou (fun () -> s.Rejoint <- -1)
                    envoyer s {| ``type`` = "start"; id = id |}
        | _ -> ()

    /// État publié par le lecteur du cerveau : `suite`, les partitions de la passe en cours (le rang y désigne la
    /// courante). Diffusé tout de suite si quelque chose a changé ; sinon seule l'ancre avance, pour le rappel.
    member _.Etat(p: Player.Etat, suite: string list, fond: bool) =
        let mvt = if p.Mouvement = "" then "" else (match courant with Some(_, m) -> m | None -> "")
        let ancien = etat
        let n =
            { version = 0L; term = 1L; master = "brain"
              movement = mvt; rank = p.Rang; total = p.Total; background = fond
              next = (if mvt = "" then [] else suite |> List.skip (min suite.Length p.Rang) |> List.map relatif)
              anchorAt = float p.Instant.Ticks / 10000.0; anchorPos = p.Position
              speed = p.Vitesse; paused = p.Pause; volume = p.Volume }
        let memes (a: EtatLecture) (b: EtatLecture) = { a with version = 0L; anchorAt = 0.0; anchorPos = 0.0 } = { b with version = 0L; anchorAt = 0.0; anchorPos = 0.0 }
        match ancien with
        | Some a when memes a n -> etat <- Some { n with version = a.version }
        | _ ->
            etat <- Some { n with version = (match ancien with Some a -> a.version + 1L | None -> 1L) }
            diffuserEtat ()

    /// Le dernier état, pour le dock et les outils.
    member _.Partage = etat

    member _.Pause(on: bool) =
        if on <> pause then
            pause <- on
            diffuser {| ``type`` = "pause"; on = on |}

    member _.Volume(v: int) =
        if v <> volume then
            volume <- v
            diffuser {| ``type`` = "volume"; value = v |}

    /// Plus rien ne joue (arrêt, erreur) : les suiveurs se taisent.
    member _.Fin() =
        lock verrou (fun () ->
            courant <- None
            parti <- false
            mesure <- -1)
        diffuser {| ``type`` = "stop" |}

// ─── Côté suiveur ────────────────────────────────────────────────────────────────────────────────────────

/// Ouvre le tunnel SSH vers le cerveau (MUSIC_TUNNEL vers RELAY_SSH) et le rouvre s'il tombe.
let private tunnel (config: Config) =
    let t =
        Thread((fun () ->
            while true do
                try
                    let psi = Diagnostics.ProcessStartInfo("ssh", UseShellExecute = false, RedirectStandardError = true)
                    // -x : sans renvoi X11 (xauth de XQuartz bloquait ssh) ; ServerAlive : une coupure du téléphone
                    // est vue en ~10 s, ssh se termine et la boucle le relance
                    for a in [ "-x"; "-N"; "-o"; "BatchMode=yes"; "-o"; "ExitOnForwardFailure=yes"; "-o"; "ConnectTimeout=10"
                               "-o"; "ServerAliveInterval=5"; "-o"; "ServerAliveCountMax=2"; "-L"; config.Music.Tunnel; config.RelaySsh ] do
                        psi.ArgumentList.Add a
                    use p = Diagnostics.Process.Start psi
                    // arrêté avec le serveur : sinon il garde le port du tunnel et le suivant ne peut pas l'ouvrir
                    use _arret = AppDomain.CurrentDomain.ProcessExit.Subscribe(fun _ -> try p.Kill() with _ -> ())
                    let erreurs = p.StandardError.ReadToEndAsync()
                    p.WaitForExit()
                    let e = erreurs.Result.Trim()
                    eprintfn "session: tunnel closed (%d)%s, reopening in 3 s" p.ExitCode (if e = "" then "" else ": " + e)
                with e -> eprintfn "session: tunnel: %s" e.Message
                Thread.Sleep 3000), IsBackground = true, Name = "tunnel")
    t.Start()

/// Écart entre l'horloge de ce poste et celle du cerveau, mesuré comme NTP : pour un aller-retour parti à t0
/// (ici), daté t1 là-bas, revenu à t2 (ici), l'écart vaut t1 − (t0 + t2) / 2, à la dissymétrie du trajet près.
/// Les trajets les plus courts sont les moins dissymétriques : on retient l'échantillon de plus court
/// aller-retour sur la dernière minute (30 échantillons), et la dispersion des écarts des 5 plus courts.
type private Estimation = { Ecart: float; AllerRetour: float; Dispersion: float }

type private Horloge() =
    let echantillons = Collections.Generic.Queue<float * float>()   // (aller-retour, écart)
    let mutable estimation = { Ecart = nan; AllerRetour = nan; Dispersion = nan }
    let mutable dernierJournal = DateTime.MinValue
    member _.Estimation = estimation
    member _.Reponse(t0: float, t1: float, t2: float) =
        if not (Double.IsNaN t0 || Double.IsNaN t1) then
            let e =
                lock echantillons (fun () ->
                    echantillons.Enqueue((t2 - t0, t1 - (t0 + t2) / 2.0))
                    while echantillons.Count > 30 do echantillons.Dequeue() |> ignore
                    let tries = echantillons |> Seq.sortBy fst |> Array.ofSeq
                    let meilleurs = tries |> Array.truncate 5 |> Array.map snd
                    { AllerRetour = fst tries[0]; Ecart = snd tries[0]
                      Dispersion = if meilleurs.Length > 1 then Array.max meilleurs - Array.min meilleurs else nan })
            estimation <- e
            if DateTime.UtcNow - dernierJournal > TimeSpan.FromMinutes 1.0 then
                dernierJournal <- DateTime.UtcNow
                printfn "session: clock offset %+.2f ms from the brain (round trip %.1f ms, spread %.2f ms)" e.Ecart e.AllerRetour e.Dispersion

/// État du suiveur (affiché dans le journal ; le dock montre celui du cerveau).
type private Lecture =
    { mutable Id: int64
      Mouvement: string   // chemin relatif à la banque
      mutable Mesure: int
      mutable Fini: bool
      /// dérive avec le cerveau (ms), à chaque mesure publiée ; nan : pas comparable
      mutable Derive: float }

/// Démarre le suiveur : joue ce que le cerveau joue, sur le Pd de ce poste. Ne rend jamais la main au cerveau
/// pour le son : une coupure de la liaison laisse le mouvement en cours continuer jusqu'à sa fin.
let suivre (config: Config) =
    let racine = Lieux.racine (if config.Music.Bank = "" then None else Some config.Music.Bank)
    View.demarrer false config.Music.ScorePort |> ignore
    View.gravure <- config.Music.Engrave
    Player.graverDavance (Doctor.mouvementsDe racine |> List.map (fun m -> m.Mid))
    if config.Music.Tunnel <> "" then
        if config.RelaySsh = "" then eprintfn "session: MUSIC_TUNNEL without RELAY_SSH, no tunnel"
        else tunnel config

    let commandes = ConcurrentQueue<Player.Commande>()
    let horloge = Horloge()
    let mutable etatMaitre: EtatLecture option = None
    let verrou = obj ()
    let mutable fil: Thread option = None
    let mutable lecture: Lecture option = None
    let mutable annule = false
    let mutable departId = 0L   // dernier start reçu
    let mutable volume = 85
    let mutable enPause = false
    let mutable liaison: (ClientWebSocket * SemaphoreSlim) option = None
    let envoyer (o: obj) =
        match liaison with
        | Some(ws, v) -> envoyerSur ws v (json o)
        | None -> ()
    let touche (c: char) (k: ConsoleKey) = Player.Touche(ConsoleKeyInfo(c, k, false, false, false))

    /// Arrête la lecture ; remplacer : elle joue encore, le morceau suivant la relâchera à son départ.
    let finir (remplacer: bool) =
        match fil with
        | Some t when t.IsAlive ->
            annule <- true
            commandes.Enqueue(if remplacer then Player.Remplacer else touche 'q' ConsoleKey.Q)
            t.Join()
        | _ -> ()
        commandes.Clear()

    let options bar =
        [ "--host", config.OscHost
          "--port", string config.OscPort
          "--reply", string config.Music.PdReplyPort
          "--view-port", string config.Music.ScorePort
          "--volume", string volume
          "--no-open", ""
          if bar > 0 then "--join-bar", string bar ]
        |> Map.ofList

    let preparer (id: int64) (mvt: string) (bar: int) =
        finir true
        annule <- false
        let l = { Id = id; Mouvement = mvt; Mesure = -1; Fini = false; Derive = nan }
        lock verrou (fun () -> lecture <- Some l)
        let depart _ =
            envoyer {| ``type`` = "ready"; id = id; bar = bar |}
            printfn "session: ready for %s%s" mvt (if bar > 0 then sprintf " at bar %d" bar else "")
            while not annule && departId <> id do Thread.Sleep 2
            not annule
        let publier (p: Player.Etat) =
            l.Mesure <- p.Mesure
            // même instant, ramené à l'heure du cerveau : où en est-il ?
            let ecart = horloge.Estimation.Ecart
            l.Derive <-
                match etatMaitre with
                | Some e when p.Mouvement <> "" && not p.Pause && not e.paused && e.movement = mvt && not (Double.IsNaN ecart) ->
                    let ici = float p.Instant.Ticks / 10000.0 + ecart
                    (p.Position - positionA e ici) * 1000.0 * 100.0 / float (max 1 e.speed)
                | _ -> nan
        let lire () = match commandes.TryDequeue() with | true, c -> Some c | _ -> None
        let t =
            Thread((fun () ->
                try
                    try
                        Player.runAvec depart racine [ Path.Combine(racine, mvt) ] (options bar) false lire publier
                    with
                    | e ->
                        let message = match e with Player.ErreurLecture(m, _) -> m | e -> e.Message
                        eprintfn "session: %s" message
                        // échec (port encore pris, mesure absente…) : on redemande au cerveau où il en est, dans 3 s,
                        // sauf si une autre lecture a pris la place entre-temps
                        l.Fini <- true
                        Thread.Sleep 3000
                        if not annule then envoyer {| ``type`` = "hello"; movement = ""; bar = -1 |}
                finally
                    l.Fini <- true), IsBackground = true, Name = "music-follower")
        fil <- Some t
        t.Start()

    let traiter (texte: string) =
        use doc = JsonDocument.Parse texte
        let m = doc.RootElement
        match chaine m "type" with
        | "prepare" ->
            departId <- 0L
            preparer (entier m "id") (chaine m "movement") (int (entier m "bar"))
            if enPause then commandes.Enqueue(touche ' ' ConsoleKey.Spacebar)
        | "start" -> departId <- entier m "id"
        | "adopt" ->
            // on garde la lecture en cours ; elle répond désormais à cet id
            lock verrou (fun () -> lecture |> Option.iter (fun l -> l.Id <- entier m "id"))
        | "stop" -> finir false
        | "pause" ->
            let on = booleen m "on"
            if on <> enPause then
                enPause <- on
                match fil with
                | Some t when t.IsAlive -> commandes.Enqueue(touche ' ' ConsoleKey.Spacebar)
                | _ -> ()
        | "volume" ->
            volume <- int (entier m "value")
            commandes.Enqueue(Player.Volume volume)
        | "clock" -> horloge.Reponse(nombre m "t0", nombre m "t1", maintenant ())
        | "state" -> etatMaitre <- Some(m.GetProperty("state").Deserialize<EtatLecture>())
        | autre -> eprintfn "session: unknown message %s" autre

    // heure commune : un aller-retour toutes les 2 s, tant que la liaison est ouverte
    let tic =
        Thread((fun () ->
            while true do
                Thread.Sleep 2000
                try
                    let e = horloge.Estimation
                    // JSON n'a pas de NaN : null tant qu'il n'y a pas d'estimation
                    let ms (x: float) = if Double.IsNaN x then Nullable() else Nullable x
                    envoyer {| ``type`` = "clock"; t0 = maintenant (); offset = ms e.Ecart; rtt = ms e.AllerRetour; spread = ms e.Dispersion; drift = ms (match lock verrou (fun () -> lecture) with Some l when not l.Fini -> l.Derive | _ -> nan) |}
                with e -> eprintfn "session: clock: %s" e.Message), IsBackground = true, Name = "clock")
    tic.Start()

    let t =
        Thread((fun () ->
            let adresse = Uri config.Music.Brain
            while true do
                try
                    use ws = new ClientWebSocket()
                    ws.Options.KeepAliveInterval <- TimeSpan.FromSeconds 5.0
                    ws.Options.KeepAliveTimeout <- TimeSpan.FromSeconds 10.0
                    ws.ConnectAsync(adresse, CancellationToken.None).Wait()
                    liaison <- Some(ws, new SemaphoreSlim(1))
                    printfn "session: connected to the brain %s" config.Music.Brain
                    let mvt, bar =
                        match lock verrou (fun () -> lecture) with
                        | Some l when not l.Fini -> l.Mouvement, l.Mesure
                        | _ -> "", -1
                    envoyer {| ``type`` = "hello"; movement = mvt; bar = bar |}
                    let mutable fini = false
                    while not fini do
                        match (recevoir ws CancellationToken.None).Result with
                        | None -> fini <- true
                        | Some texte -> try traiter texte with e -> eprintfn "session: %s" e.Message
                with e -> eprintfn "session: brain unreachable (%s), retrying in 3 s" (e.GetBaseException().Message)
                liaison <- None
                Thread.Sleep 3000), IsBackground = true, Name = "session")
    t.Start()
    printfn "music: follower of %s, bank %s, Pd %s:%d, score on http://127.0.0.1:%d/" config.Music.Brain racine config.OscHost config.OscPort config.Music.ScorePort
