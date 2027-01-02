/// Séance entre le cerveau (le serveur de musique sur Oracle) et ses suiveurs (le serveur de musique du Mac).
/// Chaque site joue avec son propre moteur (Banque.Player), sur sa banque, ses sons et son Pd : le cerveau
/// n'envoie pas d'OSC, il diffuse l'état de lecture (EtatLecture : quel morceau, où il en est à quelle heure, pause,
/// volume), et le suiveur s'y règle. Un seul cas à traiter, « je ne suis pas dans l'état », qu'il arrive en
/// cours de route, qu'il ait pris du retard ou que la liaison ait été coupée. Le suiveur appelle le cerveau
/// (WebSocket sur /api/music/session) : le Mac est derrière le partage de connexion du téléphone, c'est lui qui
/// ouvre la liaison, et il la rouvre après une coupure.
///
/// Messages (JSON, champ "type") :
/// - cerveau → suiveur : state {state}, à chaque changement et toutes les secondes (un état perdu est rattrapé) ;
/// - suiveur → cerveau : ready {play, ok} (sons chargés, ou lecture impossible), pour que le cerveau ne parte pas
///   sans lui s'il peut l'attendre un peu ;
/// - cerveau → suiveur : cue {sound, file ou people, volume, at}, une phrase de la radio ou des applaudissements à jouer à cette heure
///   (celle du cerveau), et hush {sound}, pour les couper ; chaque site joue ses propres fichiers ;
/// - heure commune, dans les deux sens : clock {t0, offset, rtt, drift} du suiveur toutes les 2 s (son heure, sa
///   dernière estimation de l'écart et sa dérive, pour le dock), le cerveau répond clock {t0, t1} avec la sienne.
///
/// Départ d'un morceau : le cerveau l'annonce (coming) dès qu'il le prépare, les suiveurs le chargent en même
/// temps que lui, puis il fixe l'heure de départ (startsAt) et chacun part à cette heure. Il attend les suiveurs
/// MUSIC_SYNC_WAIT au plus ; un retardataire rejoint à une mesure à venir, à l'heure où le cerveau y sera.
/// Ensuite le suiveur résorbe sa dérive en jouant jusqu'à 2 % plus vite ou plus lentement, sans coupure.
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

/// Un changement d'instruments prévu dans le morceau en cours : les sons (voix → son), et le début (numéro, position en s) de la mesure où ils changent.
type Echange = { sounds: Map<string, string>; bar: int; at: float }

/// L'état de lecture partagé : ce que joue le maître et où il en est, à l'heure du maître (anchorAt, en ms).
/// Noms en JSON tels quels. La position avance de (heure − anchorAt) × speed / 100, sauf en pause.
type EtatLecture =
    { swap: Echange option      // changement d'instruments qui approche ; absent d'un cerveau plus ancien
      version: int64            // croît à chaque changement (mouvement, pause, vitesse, volume, suite)
      term: int64               // mandat du maître (étape 5) ; 1 tant que les rôles sont fixes
      master: string
      play: int64               // numéro de cette lecture : le même morceau rejoué en a un autre ; 0 : rien ne joue
      movement: string          // chemin de la partition, relatif à la banque ; "" : rien ne joue
      rank: int
      total: int
      background: bool
      next: string list         // ce qui suit dans la sélection ou la boucle
      coming: string            // morceau en préparation, qui remplacera movement à son départ ; "" : aucun
      comingPlay: int64
      sounds: Map<string, string>         // sons choisis pour cette lecture (voix → son), à la place du descriptif
      comingSounds: Map<string, string>   // ceux du morceau en préparation
      mix: Map<string, Instrumentation.Dosage>            // mixage des voix, en écarts ; il change en cours de lecture
      comingMix: Map<string, Instrumentation.Dosage>
      curves: Curves.Automation option         // courbes au fil des mesures ; absentes d'un cerveau plus ancien
      comingCurves: Curves.Automation option
      bars: string              // mesures à jouer (« 76-81 »), "" : tout le morceau
      comingBars: string
      comingPos: float          // position (s) d'où part le morceau en préparation
      startsAt: float           // heure de son départ (ms, heure du maître) ; 0 : pas encore fixée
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
      /// dernière lecture annoncée prête, ou impossible, par ce suiveur
      mutable Pret: int64
      /// écart de son horloge avec celle du cerveau (ms, à ajouter à son heure), aller-retour, dispersion ;
      /// estimés par le suiveur (nan : pas encore)
      mutable Ecart: float
      mutable AllerRetour: float
      mutable Dispersion: float
      /// position du suiveur moins celle du cerveau, à la même heure (ms) ; nan : pas le même mouvement
      mutable Derive: float }

/// Les suiveurs du cerveau. Appelé par le fil du lecteur (Annoncer, Pret, Place, Etat, Fin) et par les liaisons.
type Hub(config: Config, racine: string) =
    let verrou = obj ()
    let suiveurs = ResizeArray<Suiveur>()
    let mutable dernierPlay = 0L
    let envoyer (s: Suiveur) (o: obj) = envoyerSur s.Ws s.Envoi (json o)
    let tous () = lock verrou (fun () -> List.ofSeq suiveurs)
    let diffuser (o: obj) = for s in tous () do envoyer s o

    let relatif (partition: string) = Path.GetRelativePath(racine, partition).Replace('\\', '/')

    let mutable relais: (Map<string, string> * string) option = None
    // état partagé : diffusé à chaque changement, et rappelé toutes les secondes (un état perdu est rattrapé)
    let mutable etat: EtatLecture option = None
    let diffuserEtat () = etat |> Option.iter (fun e -> diffuser {| ``type`` = "state"; state = e |})
    let rappel =
        Thread((fun () ->
            while true do
                Thread.Sleep 1000
                try diffuserEtat () with e -> eprintfn "session: state: %s" e.Message), IsBackground = true, Name = "state")
    do rappel.Start()

    let vide =
        { swap = None; version = 0L; term = 1L; master = "brain"; play = 0L; movement = ""; rank = 0; total = 0; background = false; next = []
          coming = ""; comingPlay = 0L; sounds = Map.empty; comingSounds = Map.empty; mix = Map.empty; comingMix = Map.empty; curves = None; comingCurves = None; bars = ""; comingBars = ""; comingPos = 0.0; startsAt = 0.0; anchorAt = 0.0; anchorPos = 0.0; speed = 100; paused = false; volume = 85 }
    /// Change l'état et le diffuse tout de suite.
    let changer (f: EtatLecture -> EtatLecture) =
        let a = etat |> Option.defaultValue vide
        etat <- Some { f a with version = a.version + 1L }
        diffuserEtat ()

    /// Liaison d'un suiveur, jusqu'à sa fermeture.
    member _.Accueillir(ws: WebSocket, nom: string, ct: CancellationToken) : Task =
        task {
            let s = { Ws = ws; Envoi = new SemaphoreSlim(1); Nom = nom; Pret = 0L
                      Ecart = nan; AllerRetour = nan; Dispersion = nan; Derive = nan }
            lock verrou (fun () -> suiveurs.Add s)
            printfn "session: follower %s connected" nom
            etat |> Option.iter (fun e -> envoyer s {| ``type`` = "state"; state = e |})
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
                            | "ready" ->
                                s.Pret <- entier m "play"
                                if not (booleen m "ok") then printfn "session: %s cannot play" nom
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

    /// Voix et applaudissements : les suiveurs les jouent à la même heure. Hors du fil appelant : une liaison morte fait attendre.
    member _.Cue(sound: string, file: string, people: int, volume: int, at: DateTime) =
        let message = {| ``type`` = "cue"; sound = sound; file = file; people = people; volume = volume; at = float at.Ticks / 10000.0 |}
        Task.Run(fun () -> diffuser message) |> ignore
    member _.Hush(sound: string) = Task.Run(fun () -> diffuser {| ``type`` = "hush"; sound = sound |}) |> ignore

    member _.Followers = lock verrou (fun () -> suiveurs.Count)

    /// Écart d'horloge de chaque suiveur, pour le dock (null : pas encore estimé).
    member _.Horloges() =
        let ms (x: float) = if Double.IsNaN x then Nullable() else Nullable(Math.Round(x, 2))
        tous () |> List.map (fun s -> {| name = s.Nom; offsetMs = ms s.Ecart; rttMs = ms s.AllerRetour; spreadMs = ms s.Dispersion; driftMs = ms s.Derive |})

    /// Le lecteur du cerveau prépare ce morceau, avec ces sons : les suiveurs le chargent en même temps que lui.
    /// `bornes` : les mesures à jouer ("" : tout), `depart` : la position (s) où elles commencent.
    member _.Annoncer(partition: string, sons: Map<string, string>, dosages: Map<string, Instrumentation.Dosage>, courbes: Curves.Automation option, bornes: string, depart: float) =
        // un numéro qui ne revient pas, même après un redémarrage du cerveau
        dernierPlay <- max (dernierPlay + 1L) (int64 (maintenant ()))
        changer (fun e -> { e with coming = relatif partition; comingPlay = dernierPlay; comingSounds = sons; comingMix = dosages; comingCurves = courbes; comingBars = bornes; comingPos = depart; startsAt = 0.0 })

    /// Ses sons sont chargés : attend les suiveurs (MUSIC_SYNC_WAIT au plus, ou jusqu'à `annule` ; le morceau
    /// précédent joue encore), puis fixe l'heure du départ, assez loin pour que l'annonce leur arrive.
    member _.Pret(annule: unit -> bool) =
        let presents = tous ()
        let limite = DateTime.UtcNow.AddSeconds(float config.Music.SyncWait)
        let attendus () = presents |> List.filter (fun s -> s.Ws.State = WebSocketState.Open && s.Pret <> dernierPlay)
        while not (annule ()) && DateTime.UtcNow < limite && not (attendus ()).IsEmpty do
            Thread.Sleep 10
        if not (annule ()) then
            let trajet = presents |> List.map (fun s -> if Double.IsNaN s.AllerRetour then 0.0 else s.AllerRetour) |> List.fold max 0.0
            let avance = if presents.IsEmpty then 0.0 else 200.0 + min 500.0 trajet
            changer (fun e -> { e with startsAt = maintenant () + avance })
            if not presents.IsEmpty then
                printfn "session: starts with %d/%d follower(s) ready" (presents.Length - (attendus ()).Length) presents.Length

    /// Où doit en être le lecteur du cerveau : il attend l'heure qu'il a fixée, puis part.
    member _.Place(annule: unit -> bool) =
        if annule () then Player.Abandon
        else
            match etat with
            | Some e when maintenant () >= e.startsAt -> Player.Libre
            | _ -> Player.Inconnue

    /// Le lecteur a changé de sons, ou sauté ailleurs, en plein morceau : pour un suiveur c'est une autre lecture, qu'il rejoint
    /// en route. Diffusé avec la nouvelle position, au prochain état publié.
    member _.Relais(sons: Map<string, string>, bornes: string) = relais <- Some(sons, bornes)

    /// Un changement d'instruments approche : les suiveurs s'y préparent et le font à la même mesure. None : il ne se fera pas.
    member _.Prevoir(echange: Echange option) =
        if (etat |> Option.bind (fun e -> e.swap)) <> echange then changer (fun e -> { e with swap = echange })

    /// Le mixage des voix a changé : la même lecture continue, les suiveurs les prennent aussitôt.
    member _.Doser(dosages: Map<string, Instrumentation.Dosage>) = changer (fun e -> { e with mix = dosages })
    /// Une autre version a pris la suite en plein morceau, avec ses courbes.
    member _.Courber(courbes: Curves.Automation option) = if (etat |> Option.bind (fun e -> e.curves)) <> courbes then changer (fun e -> { e with curves = courbes })

    /// État publié par le lecteur du cerveau : `suite`, les partitions de la passe en cours (le rang y désigne la
    /// courante). Diffusé tout de suite si quelque chose a changé ; sinon seule l'ancre avance, pour le rappel.
    member _.Etat(p: Player.Etat, suite: string list, fond: bool) =
        // mouvement vide : la passe est finie, la suivante se prépare ; seul Fin fait taire les suiveurs
        if p.Mouvement <> "" then
            let a = etat |> Option.defaultValue vide
            // premier état depuis le départ fixé : le morceau annoncé est celui qui joue
            let play, mvt, parti = if a.comingPlay <> 0L && a.startsAt > 0.0 then a.comingPlay, a.coming, true else a.play, a.movement, false
            let relaye = if parti then None else relais
            relais <- None
            let play = if relaye.IsSome then (dernierPlay <- max (dernierPlay + 1L) (int64 (maintenant ())); dernierPlay) else play
            let n =
                { a with
                    swap = (if parti || relaye.IsSome then None else a.swap)
                    play = play; movement = mvt; rank = p.Rang; total = p.Total; background = fond
                    next = suite |> List.skip (min suite.Length p.Rang) |> List.map relatif
                    coming = (if parti then "" else a.coming)
                    comingPlay = (if parti then 0L else a.comingPlay)
                    sounds = (if parti then a.comingSounds else relaye |> Option.map fst |> Option.defaultValue a.sounds)
                    mix = (if parti then a.comingMix else a.mix)
                    comingMix = (if parti then Map.empty else a.comingMix)
                    curves = (if parti then a.comingCurves else a.curves)
                    comingCurves = (if parti then None else a.comingCurves)
                    bars = (if parti then a.comingBars else relaye |> Option.map snd |> Option.defaultValue a.bars)
                    comingBars = (if parti then "" else a.comingBars)
                    comingSounds = (if parti then Map.empty else a.comingSounds)
                    startsAt = (if parti then 0.0 else a.startsAt)
                    anchorAt = float p.Instant.Ticks / 10000.0; anchorPos = p.Position
                    speed = p.Vitesse; paused = p.Pause; volume = p.Volume }
            if { n with anchorAt = 0.0; anchorPos = 0.0 } = { a with anchorAt = 0.0; anchorPos = 0.0 } then etat <- Some n
            else changer (fun _ -> n)

    /// Le dernier état, pour le dock et les outils.
    member _.Partage = etat

    /// Plus rien ne joue (arrêt, erreur) : les suiveurs se taisent.
    member _.Fin() =
        changer (fun e -> { vide with volume = e.volume })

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

/// Une lecture du suiveur.
type private Lecture =
    { mutable Play: int64
      Mouvement: string   // chemin relatif à la banque
      mutable Sons: Map<string, string>   // sons choisis pour cette lecture ; un changement fait en route les remplace
      /// changement annoncé par le cerveau, déjà transmis au lecteur, et l'heure où on le lui a demandé
      mutable Annonce: Echange option
      mutable Demande: (Echange * DateTime) option
      Bornes: string              // mesures à jouer, "" : tout
      mutable Dosages: Map<string, Instrumentation.Dosage>   // mixage demandé au lecteur
      mutable Courbes: Curves.Automation option
      /// dernier état publié par le lecteur (None : pas encore parti) et heure du départ
      mutable Etat: Player.Etat option
      mutable Depart: DateTime
      mutable Annule: bool
      mutable Fini: bool
      /// échec : à retenter à cette heure
      mutable Reessayer: DateTime option
      /// pause et rattrapage déjà demandés au lecteur
      mutable Pause: bool
      mutable Rattrapage: float
      /// dérive avec le cerveau (ms, positive : en avance) ; nan : pas comparable
      mutable Derive: float }

/// Position (s) de ce lecteur à l'heure t (UTC), prolongée depuis son dernier état.
let private positionDe (p: Player.Etat) (t: DateTime) =
    if p.Pause then p.Position else p.Position + (t - p.Instant).TotalSeconds * float p.Vitesse / 100.0 * p.Rattrapage

/// Au-delà, le suiveur reprend le morceau à une mesure à venir ; en deçà, il rattrape par la vitesse.
let private deriveMax = 400.0
/// Un changement d'instruments annoncé se demande au lecteur tant de secondes avant sa mesure.
let avanceEchange = 3.0
/// Écart de vitesse maximal du rattrapage (2 % : la hauteur ne change pas, le MIDI ne fait que presser ou retenir).
let private rattrapageMax = 0.02

/// Démarre le suiveur : joue ce que le cerveau joue, sur le Pd de ce poste. Ne rend jamais la main au cerveau
/// pour le son : une coupure de la liaison laisse le mouvement en cours continuer jusqu'à sa fin.
let suivre (config: Config) (applause: Applause.Service) (radio: Radio.Service) =
    let niveaux = Levels.Book config.StateDir
    let racine = Lieux.racine (if config.Music.Bank = "" then None else Some config.Music.Bank)
    View.demarrer false config.Music.ScorePort |> ignore
    Player.lirePartitions racine
    View.gravure <- config.Music.Engrave
    Player.graverDavance (Doctor.mouvementsDe racine |> List.map (fun m -> m.Mid))
    if config.Music.Tunnel <> "" then
        if config.RelaySsh = "" then eprintfn "session: MUSIC_TUNNEL without RELAY_SSH, no tunnel"
        else tunnel config

    let commandes = ConcurrentQueue<Player.Commande>()
    let horloge = Horloge()
    // jamais lu ni changé hors du fil converge, sauf la dérive publiée dans clock
    let mutable etatMaitre: EtatLecture option = None
    let mutable fil: Thread option = None
    let mutable lecture: Lecture option = None
    let mutable volume = 85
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
            lecture |> Option.iter (fun l -> l.Annule <- true)
            commandes.Enqueue(if remplacer then Player.Remplacer else touche 'q' ConsoleKey.Q)
            t.Join()
        | _ -> ()
        commandes.Clear()

    let options () =
        [ "--host", config.OscHost
          "--port", string config.OscPort
          "--reply", string config.Music.PdReplyPort
          "--view-port", string config.Music.ScorePort
          "--volume", string volume
          "--no-open", "" ]
        |> Map.ofList

    /// Où en est le cerveau dans la lecture `l`, à l'heure t de ce poste.
    let place (l: Lecture) (t: DateTime) =
        let ecart = horloge.Estimation.Ecart
        if l.Annule then Player.Abandon
        else
            match etatMaitre with
            | Some e when not (Double.IsNaN ecart) ->
                let la = float t.Ticks / 10000.0 + ecart
                if e.comingPlay = l.Play then (if e.startsAt > 0.0 then Player.En(e.comingPos + (la - e.startsAt) / 1000.0 * float e.speed / 100.0) else Player.Inconnue)
                elif e.play = l.Play && not e.paused then Player.En(positionA e la)
                else Player.Inconnue
            | _ -> Player.Inconnue

    // un cerveau plus ancien n'envoie pas ce champ ; un son absent du catalogue de ce poste : celui du descriptif
    let connus (sons: Map<string, string>) =
        if isNull (box sons) || sons.IsEmpty then Map.empty
        else
            let catalogue = Instrumentation.lireCatalogue racine
            sons |> Map.filter (fun voix son ->
                catalogue.ContainsKey son || (eprintfn "session: %s: sound %s missing here, playing the description's" voix son; false))

    let preparer (play: int64) (mvt: string) (sons: Map<string, string>) (bornes: string) (dosages: Map<string, Instrumentation.Dosage>) (courbes: Curves.Automation option) =
        let dosages = if isNull (box dosages) then Map.empty else dosages
        let bornes = if isNull bornes then "" else bornes   // cerveau plus ancien
        finir true
        let sons = connus sons
        let l =
            { Play = play; Mouvement = mvt; Sons = sons; Bornes = bornes; Dosages = dosages; Courbes = courbes; Etat = None; Depart = DateTime.MaxValue; Annule = false; Fini = false; Reessayer = None
              Pause = false; Rattrapage = 1.0; Derive = nan; Annonce = None; Demande = None }
        lecture <- Some l
        let seance: Player.Seance =
            { Relais = (fun sons ->
                l.Sons <- sons
                l.Depart <- DateTime.UtcNow)
              Inserer = fun () -> None   // le cerveau dit tout ce qui se joue
              Ensuite = fun () -> None
              Ecarter = fun _ -> false
              Sons = fun _ -> sons
              Dosages = fun _ -> l.Dosages
              Curves = fun _ -> l.Courbes
              Vitesse = fun _ -> None   // suivi() reprend celle de la lecture
              Seule = fun _ -> ""   // une écoute seule reste sur le poste où on la demande
              Bornes = fun _ -> bornes
              Annoncer = ignore
              Pret = fun _ ->
                envoyer {| ``type`` = "ready"; play = play; ok = true |}
                printfn "session: ready for %s" mvt
                true
              Place = (fun _ t -> place l t)
              Gain = fun partition signature -> niveaux.Gain((Path.GetFileName partition).Replace(".played.mid", ".mid"), signature)   // les mesures de ce poste
              Record = fun _ _ -> "" }   // c'est le cerveau qui enregistre
        let publier (p: Player.Etat) =
            if p.Mouvement <> "" then
                if l.Etat.IsNone then l.Depart <- DateTime.UtcNow
                l.Etat <- Some p
        let lire () = match commandes.TryDequeue() with | true, c -> Some c | _ -> None
        let t =
            Thread((fun () ->
                try
                    try
                        Player.runAvec seance racine [ Path.Combine(racine, mvt) ] (options ()) false lire publier
                    with
                    | e ->
                        let message = match e with Player.ErreurLecture(m, _) -> m | e -> e.Message
                        eprintfn "session: %s" message
                        // Pd fermé, port encore pris… : le cerveau ne nous attend pas, on retente dans 3 s
                        envoyer {| ``type`` = "ready"; play = play; ok = false |}
                        l.Reessayer <- Some(DateTime.UtcNow.AddSeconds 3.0)
                finally
                    l.Fini <- true), IsBackground = true, Name = "music-follower")
        fil <- Some t
        t.Start()

    /// Un changement d'instruments annoncé par le cerveau : le faire ici aussi, à la même mesure, sans attendre d'apprendre qu'il l'a fait.
    let echanger (l: Lecture) (e: EtatLecture) (p: Player.Etat) =
        match l.Demande with
        | Some(s, _) when e.sounds = s.sounds && l.Sons = connus s.sounds -> l.Demande <- None   // fait, ici et là-bas
        | _ -> ()
        let ici = positionDe p DateTime.UtcNow
        if l.Demande.IsNone then
            let annonce = e.swap |> Option.filter (fun s -> s.at > ici)
            if annonce <> l.Annonce then
                l.Annonce <- annonce
                commandes.Enqueue(Player.Prevoir(annonce |> Option.map (fun s -> connus s.sounds)))
            match annonce with
            | Some s when not e.paused && not p.Pause && (s.at - ici) * 100.0 / float (max 1 p.Vitesse) < avanceEchange ->
                l.Demande <- Some(s, DateTime.UtcNow)
                l.Annonce <- None
                commandes.Enqueue(Player.Changer(connus s.sounds, l.Dosages, s.bar))
            | _ -> ()

    /// La lecture en cours est la bonne : pause, vitesse, et position.
    let suivi (l: Lecture) (e: EtatLecture) =
        match l.Etat with
        | Some p when not l.Fini && e.play = l.Play ->
            echanger l e p
            if e.paused <> l.Pause then
                l.Pause <- e.paused
                commandes.Enqueue(touche ' ' ConsoleKey.Spacebar)
            if e.speed <> p.Vitesse then commandes.Enqueue(Player.Vitesse e.speed)
            if not (isNull (box e.mix)) && e.mix <> l.Dosages then
                l.Dosages <- e.mix
                commandes.Enqueue(Player.Doser(p.Mouvement, e.mix))
            if e.curves <> l.Courbes then
                l.Courbes <- e.curves
                commandes.Enqueue(Player.Courber(p.Mouvement, e.curves))
            let ecart = horloge.Estimation.Ecart
            if e.paused || p.Pause || e.speed <> p.Vitesse || Double.IsNaN ecart then l.Derive <- nan
            else
                let t = DateTime.UtcNow
                l.Derive <- (positionDe p t - positionA e (float t.Ticks / 10000.0 + ecart)) * 1000.0 * 100.0 / float (max 1 e.speed)
                // les premières secondes, Pd ignore un changement de vitesse (mesuré : avant le deuxième événement)
                let age = (t - l.Depart).TotalSeconds
                if abs l.Derive > deriveMax && age > 15.0 then
                    printfn "session: %.0f ms off, joining again" l.Derive
                    preparer l.Play l.Mouvement l.Sons l.Bornes e.mix e.curves
                elif age > 3.0 then
                    // hystérésis : l'écart d'horloge estimé bouge de quelques ms, on ne court pas après
                    let actif = l.Rattrapage <> 1.0
                    let voulu =
                        if abs l.Derive < (if actif then 3.0 else 10.0) then 1.0
                        else 1.0 - max -rattrapageMax (min rattrapageMax (l.Derive / 1000.0 / 4.0))
                    if voulu <> l.Rattrapage && (voulu = 1.0 || abs (voulu - l.Rattrapage) > 0.0005) then
                        l.Rattrapage <- voulu
                        commandes.Enqueue(Player.Rattrapage voulu)
        | _ -> l.Derive <- nan

    /// Compare ce qui joue ici à l'état du cerveau, et s'y règle.
    let converger () =
        match etatMaitre with
        | None -> ()
        | Some e ->
            if e.volume <> volume then
                volume <- e.volume
                commandes.Enqueue(Player.Volume volume)
            let play, mvt, sons, bornes, dosages, courbes =
                if e.comingPlay <> 0L then e.comingPlay, e.coming, e.comingSounds, e.comingBars, e.comingMix, e.comingCurves else e.play, e.movement, e.sounds, e.bars, e.mix, e.curves
            match lecture with
            | None when mvt = "" -> ()
            | Some _ when mvt = "" ->
                finir false
                Player.endormir config.OscHost config.OscPort
                lecture <- None
            // le cerveau vient de faire le changement demandé ici aussi : c'est la même lecture, sous son nouveau numéro
            | Some l when l.Play <> play && e.comingPlay = 0L && mvt = l.Mouvement && not l.Fini
                          && (match l.Demande with Some(s, _) -> s.sounds = sons | None -> false) ->
                l.Play <- play
            // fait par l'un et pas par l'autre : on rejoint le cerveau, avec ses sons
            | Some l when l.Play = play && e.comingPlay = 0L && (match l.Demande with Some(_, t) -> DateTime.UtcNow - t > TimeSpan.FromSeconds 15.0 | None -> false) ->
                l.Demande <- None
                if not l.Fini && l.Sons <> connus sons then
                    printfn "session: the sounds differ from the brain's, joining again"
                    preparer play mvt sons bornes dosages courbes
            | Some l when l.Play = play ->
                match l.Reessayer with
                | Some quand when l.Fini -> if DateTime.UtcNow >= quand then preparer play mvt sons bornes dosages courbes
                | _ -> suivi l e
            | _ -> preparer play mvt sons bornes dosages courbes
    // sur son propre fil : un changement de morceau attend le lecteur, et la liaison doit continuer de répondre
    let reveil = new AutoResetEvent(false)
    let boucle =
        Thread((fun () ->
            while true do
                reveil.WaitOne(match lecture with Some l when l.Annonce.IsSome -> 100 | _ -> 1000) |> ignore
                try converger () with e -> eprintfn "session: %s" e.Message), IsBackground = true, Name = "converge")
    boucle.Start()

    let traiter (texte: string) =
        use doc = JsonDocument.Parse texte
        let m = doc.RootElement
        match chaine m "type" with
        | "clock" -> horloge.Reponse(nombre m "t0", nombre m "t1", maintenant ())
        | "state" ->
            let e = m.GetProperty("state").Deserialize<EtatLecture>()
            etatMaitre <- Some { e with curves = e.curves |> Option.map Curves.complete; comingCurves = e.comingCurves |> Option.map Curves.complete }
            reveil.Set() |> ignore
        | "cue" ->
            let ecart = horloge.Estimation.Ecart
            let ici = nombre m "at" - (if Double.IsNaN ecart then 0.0 else ecart)
            let heure = DateTime(int64 (ici * 10000.0), DateTimeKind.Utc)
            let volume = int (entier m "volume")
            // trop tard (liaison revenue après coup) : mieux vaut se taire que parler sur la musique
            if DateTime.UtcNow - heure < TimeSpan.FromSeconds 1.5 then
                match chaine m "sound" with
                | "voice" -> radio.Play(chaine m "file", volume, heure)
                | "applause" -> applause.Play(int (entier m "people"), volume, heure)
                | autre -> eprintfn "session: unknown sound %s" autre
        | "hush" -> (match chaine m "sound" with "voice" -> radio.Stop() | "applause" -> applause.Stop() | _ -> ())
        | autre -> eprintfn "session: unknown message %s" autre

    // heure commune : un aller-retour toutes les 2 s tant que la liaison est ouverte ; les premiers sont serrés, le
    // suiveur ne peut pas se caler sans elle
    let mutable rafale = 0
    let tic =
        Thread((fun () ->
            while true do
                Thread.Sleep(if rafale > 0 then 100 else 2000)
                if liaison.IsSome && rafale > 0 then rafale <- rafale - 1
                try
                    let e = horloge.Estimation
                    // JSON n'a pas de NaN : null tant qu'il n'y a pas d'estimation
                    let ms (x: float) = if Double.IsNaN x then Nullable() else Nullable x
                    envoyer {| ``type`` = "clock"; t0 = maintenant (); offset = ms e.Ecart; rtt = ms e.AllerRetour; spread = ms e.Dispersion; drift = ms (match lecture with Some l when not l.Fini -> l.Derive | _ -> nan) |}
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
                    rafale <- 10
                    printfn "session: connected to the brain %s" config.Music.Brain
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
