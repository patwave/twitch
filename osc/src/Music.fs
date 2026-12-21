/// Serveur de musique : joue la banque par Pd avec le moteur de bank play (bank/lib/Player.fs), piloté par
/// l'API HTTP (et le dock d'OBS, wwwroot/music.html). Une seule lecture à la fois, dans son propre fil ; les
/// commandes (pause, suivant, arrêt, volume) passent par une file que le lecteur lit toutes les 100 ms.
/// La partition est servie par la vue de bank play (View.fs) sur SCORE_PORT, sans ouvrir de navigateur.
module TwitchOsc.Music

open System
open System.Collections.Concurrent
open System.IO
open System.Threading
open Banque
open TwitchOsc.Config

/// Un mouvement de la banque, numéroté comme par bank list.
type Movement =
    { Number: int
      Work: string
      Title: string
      Duration: float
      Status: string   // validated, to-validate
      Played: bool }   // une version interprétée existe

/// Ce que montre le dock.
type State =
    { Playing: bool
      Movement: string   // fichier joué, "" à l'arrêt
      Title: string
      Composer: string   // compositeur du mouvement joué (descriptif), "" s'il manque
      Rank: int
      Total: int
      Bar: int
      Paused: bool
      Volume: int
      Error: string
      Background: bool
      /// Fondu en cours : le suivant se charge, ou le précédent résonne encore. Play et Next sont ignorés.
      Mixing: bool }   // joue la musique de fond (tout ce qui est gravé, en boucle), pas une sélection

/// Ordre de la musique de fond : les œuvres au hasard, chacune avec ses mouvements à la suite et dans l'ordre.
/// Les œuvres jouées le plus récemment (au plus la moitié) passent à la fin, pour ne pas revenir aussitôt quand la
/// musique de fond reprend après une demande. `oeuvre` : à quelle œuvre appartient un mouvement ; `dernier` : rang
/// de sa dernière lecture, 0 s'il n'a pas été joué.
let melanger (hasard: Random) (oeuvre: 'a -> string) (dernier: 'a -> int64) (mouvements: 'a list) : 'a list =
    let oeuvres = mouvements |> List.groupBy oeuvre |> List.map snd
    let lecture ms = ms |> List.map dernier |> List.max
    let recentes, autres =
        oeuvres
        |> List.sortByDescending lecture
        |> List.indexed
        |> List.partition (fun (i, ms) -> lecture ms > 0L && i < oeuvres.Length / 2)
    let battre l = l |> List.map snd |> Array.ofList |> (fun a -> hasard.Shuffle a; List.ofArray a)
    battre autres @ battre recentes |> List.concat

type Service(config: Config, racine: string) =
    let hub = Session.Hub(config, racine)
    let commandes = ConcurrentQueue<Player.Commande>()
    let verrou = obj ()
    let mutable lecture: Thread option = None
    let mutable titres: Map<string, string * string> = Map.empty   // fichier joué → (titre, compositeur)
    // rang de la dernière lecture de chaque fichier joué, pour l'ordre de la musique de fond
    let lectures = ConcurrentDictionary<string, int64>()
    let mutable nbLectures = 0L
    let mutable volume = 85
    let mutable arretDemande = false   // arrêt voulu : une boucle ne repart pas
    let mutable enBoucle = false
    let mutable suite: string list = []   // partitions de la passe en cours, pour l'état partagé
    let mutable etat =
        { Playing = false; Movement = ""; Title = ""; Composer = ""; Rank = 0; Total = 0; Bar = -1; Paused = false; Volume = volume; Error = ""; Background = false; Mixing = false }
    let mutable version = 0L
    let changer f =
        lock verrou (fun () ->
            etat <- f etat
            version <- version + 1L)

    // Double GO : deux platines seulement, donc un lancement pendant un fondu couperait la résonance du morceau qui
    // s'éteint. Du GO (ou de la fin d'un morceau) au départ du suivant, plus le temps qu'il lui faut pour s'éteindre.
    let resonance = 3000
    let mutable fondu = 0   // numéro du fondu : une fin différée ne clôt que le sien
    let commencerFondu () =
        lock verrou (fun () ->
            fondu <- fondu + 1
            if not etat.Mixing then changer (fun e -> { e with Mixing = true }))
    let finirFondu (delai: int) =
        let n = fondu
        Tasks.Task.Delay(delai).ContinueWith(fun (_: Tasks.Task) ->
            lock verrou (fun () -> if fondu = n && etat.Mixing then changer (fun e -> { e with Mixing = false }))) |> ignore
    /// Un GO : vrai s'il est accepté (le fondu commence), faux pendant un fondu.
    let go (quoi: string) =
        lock verrou (fun () ->
            if etat.Mixing then
                printfn "music: %s ignored, still mixing" quoi
                false
            else
                commencerFondu ()
                true)

    let touche (c: char) (k: ConsoleKey) = Player.Touche(ConsoleKeyInfo(c, k, false, false, false))

    let options () =
        Map [ "--host", config.OscHost
              "--port", string config.OscPort
              "--reply", string config.Music.PdReplyPort
              "--view-port", string config.Music.ScorePort
              "--volume", string volume
              "--no-open", "" ]

    /// Arrête la lecture en cours et attend la fin de son fil.
    let arreter () =
        match lecture with
        | Some t when t.IsAlive ->
            arretDemande <- true
            commandes.Enqueue Player.Remplacer   // il joue jusqu'au départ du suivant
            t.Join() |> ignore
        | _ -> ()

    // le lecteur annonce le fichier joué : la version interprétée si elle existe
    let joue (m: Doctor.Mouvement) = if File.Exists(Lieux.joue m.Mid) then Lieux.joue m.Mid else m.Mid

    /// La musique de fond, quand rien d'autre n'est demandé : les mouvements dont la partition est gravée (la
    /// vue a de quoi montrer), sinon les validés, mélangés (melanger).
    let parDefaut () =
        let tous = Doctor.mouvementsDe racine
        match tous |> List.filter (fun m -> Player.estGrave m.Mid) with
        | [] -> tous |> List.filter (fun m -> m.Statut = "validated")
        | graves -> graves
        |> melanger Random.Shared (fun m -> m.Oeuvre.Dossier) (fun m ->
            match lectures.TryGetValue(Path.GetFileName(joue m)) with
            | true, n -> n
            | _ -> 0L)

    /// Joue ces mouvements, une fois ou en boucle ; remplace la lecture en cours. La musique ne s'arrête jamais
    /// d'elle-même : une erreur devient un silence de SILENCE_SECONDS puis la suite repart au mouvement suivant,
    /// et une sélection jouée une fois enchaîne sur la musique de fond (en boucle). Seul Stop fait taire.
    let lancer (choisis: Doctor.Mouvement list) (boucle: bool) (fond: bool) =
        arreter ()
        arretDemande <- false
        enBoucle <- boucle
        commandes.Clear()
        let nommer (liste: Doctor.Mouvement list) =
            titres <- liste |> List.map (fun m -> Path.GetFileName(joue m), (m.Titre, m.Compositeur)) |> Map.ofList
        nommer choisis
        changer (fun e -> { e with Playing = true; Error = ""; Total = choisis.Length; Rank = 0; Background = fond })
        let mutable rang = 0   // rang du mouvement en cours dans la passe en cours (1 = premier)
        let publier (p: Player.Etat) =
            volume <- p.Volume
            hub.Etat(p, suite, etat.Background)
            // départ d'un morceau : l'ancien vient d'être relâché
            if p.Enchaine then commencerFondu ()
            elif p.Mouvement <> "" && p.Mesure = -1 then finirFondu resonance
            rang <- p.Rang
            if p.Mouvement <> "" && p.Mouvement <> etat.Movement then
                nbLectures <- nbLectures + 1L
                lectures[p.Mouvement] <- nbLectures
            changer (fun e ->
                { e with
                    Movement = p.Mouvement
                    Title = titres.TryFind p.Mouvement |> Option.map fst |> Option.defaultValue ""
                    Composer = titres.TryFind p.Mouvement |> Option.map snd |> Option.defaultValue ""
                    Rank = p.Rang
                    Total = p.Total
                    Bar = p.Mesure
                    Paused = p.Pause
                    Volume = p.Volume
                    Error = if p.Mouvement <> "" then "" else e.Error })
        let lire () = match commandes.TryDequeue() with | true, c -> Some c | _ -> None
        let seance: Player.Seance =
            { Annoncer = hub.Annoncer
              Pret = fun _ -> hub.Pret(fun () -> arretDemande)
              Place = fun _ _ -> hub.Place(fun () -> arretDemande) }
        /// Un silence (après une erreur), interrompu par Stop ou par une nouvelle lecture.
        let silence () =
            let fin = DateTime.UtcNow.AddSeconds(float config.Music.SilenceSeconds)
            while not arretDemande && DateTime.UtcNow < fin do Thread.Sleep 200
        let t =
            Thread((fun () ->
                let mutable liste = choisis
                let mutable restants = liste |> List.map (fun m -> m.Mid)
                while not arretDemande do
                    rang <- 0
                    suite <- restants
                    let opts = options ()   // volume courant
                    let erreur =
                        try
                            Player.runAvec seance racine restants opts false lire publier
                            ""
                        with
                        | Player.ErreurLecture(message, _) -> message
                        | e -> e.Message
                    if not arretDemande then
                        // après une erreur : un silence, puis le mouvement suivant (celui qui a échoué est sauté)
                        if erreur <> "" then
                            eprintfn "music: %s (silence, then the next movement)" erreur
                            hub.Fin()
                            finirFondu 0
                            changer (fun e -> { e with Movement = ""; Title = ""; Composer = ""; Bar = -1; Paused = false; Error = erreur })
                            silence ()
                        let suite = if erreur = "" then [] else restants |> List.skip (min restants.Length (max 1 rang))
                        restants <-
                            if not suite.IsEmpty then suite
                            elif enBoucle then
                                // la musique de fond change d'ordre à chaque tour ; une sélection en boucle garde le sien
                                if etat.Background then
                                    liste <- parDefaut ()
                                    nommer liste
                                    changer (fun e -> { e with Total = liste.Length })
                                liste |> List.map (fun m -> m.Mid)
                            else
                                // sélection finie : la musique de fond prend le relais, en boucle
                                liste <- parDefaut ()
                                enBoucle <- true
                                nommer liste
                                changer (fun e -> { e with Background = true; Total = liste.Length })
                                liste |> List.map (fun m -> m.Mid)
                        if restants.IsEmpty then
                            changer (fun e -> { e with Error = "nothing to play in the bank" })
                            silence ()
                hub.Fin()
                finirFondu resonance
                changer (fun e -> { e with Playing = false; Movement = ""; Title = ""; Bar = -1; Paused = false; Background = false })),
                   IsBackground = true, Name = "music")
        lecture <- Some t
        t.Start()

    member _.Root = racine

    /// Les suiveurs (le Mac) : départ commun, même mesure.
    member _.Hub = hub

    /// Les mouvements de la banque, dans l'ordre de bank list.
    member _.Bank() =
        Doctor.mouvementsDe racine
        |> List.map (fun m ->
            let titre = match m.Titre.LastIndexOf " — " with i when i > 0 -> m.Titre.Substring(i + 3) | _ -> m.Titre
            { Number = m.Numero
              Work = m.Oeuvre.Nom
              Title = titre
              Duration = m.Duree
              Status = m.Statut
              Played = File.Exists(Lieux.joue m.Mid) })

    /// Joue `what` (même syntaxe que bank play : 28-39 1 12, Winter, mots-clés) ; remplace la lecture en cours.
    member _.Play(what: string, loop: bool) =
        let quoi = what.Split([| ' '; ',' |], StringSplitOptions.RemoveEmptyEntries) |> List.ofArray
        if quoi.IsEmpty then failwith "what to play? (numbers, works or keywords, as for bank play)"
        let choisis = Selection.designer racine quoi   // designer lève une erreur lisible si rien ne correspond

        if go "play" then lancer choisis loop false

    /// Joue en boucle la musique de fond : les mouvements dont la partition est gravée (sinon les validés).
    /// Déjà en cours : rien n'est relancé (un second clic recommençait la boucle depuis le début).
    member _.PlayEngraved() =
        if not (etat.Playing && etat.Background) then
            let liste = parDefaut ()
            if liste.IsEmpty then failwith "nothing to play in the bank"
            if go "play" then lancer liste true true

    member _.Pause() = if etat.Playing then commandes.Enqueue(touche ' ' ConsoleKey.Spacebar)
    member _.Loop = enBoucle
    member _.Next() = if etat.Playing && go "next" then commandes.Enqueue(touche 'n' ConsoleKey.N)
    // sans attendre : le lecteur s'arrête à sa prochaine lecture de commandes (après la gravure de la partition,
    // la première fois qu'un mouvement est joué)
    member _.Stop() =
        match lecture with
        | Some t when t.IsAlive ->
            arretDemande <- true
            commandes.Enqueue(touche 'q' ConsoleKey.Q)
        | _ -> ()

    member _.SetVolume(v: int) =
        volume <- max 0 (min 100 v)
        if etat.Playing then commandes.Enqueue(Player.Volume volume)
        else changer (fun e -> { e with Volume = volume })

    /// État courant et son numéro de version (change à chaque modification).
    member _.Snapshot() = lock verrou (fun () -> etat, version)

/// Le service, si la banque est trouvée ; sinon None (le pont marche sans musique).
let start (config: Config) =
    try
        let racine = Lieux.racine (if config.Music.Bank = "" then None else Some config.Music.Bank)
        let service = Service(config, racine)
        // la vue de la partition, servie dès le départ pour la source Navigateur d'OBS
        View.demarrer false config.Music.ScorePort |> ignore
        // ENGRAVE=false : rien ne se grave (pendant un stream, LilyPond prenait le processeur à Pd)
        View.gravure <- config.Music.Engrave
        // partitions gravées d'avance, les validées d'abord : une lecture part tout de suite et trouve la sienne
        let mouvements = Doctor.mouvementsDe racine |> List.sortBy (fun m -> if m.Statut = "validated" then 0 else 1)
        Player.graverDavance (mouvements |> List.map (fun m -> m.Mid))
        printfn "music: bank %s, Pd %s:%d (replies on %d), score on http://127.0.0.1:%d/%s"
            racine config.OscHost config.OscPort config.Music.PdReplyPort config.Music.ScorePort
            (if config.Music.Engrave then "" else " (engraving off)")
        // la musique ne s'arrête pas : elle part dès le démarrage (MUSIC_AUTOSTART=false pour attendre le dock)
        if config.Music.Autostart then
            try service.PlayEngraved() with e -> eprintfn "music: %s" e.Message
        Some service
    with e ->
        eprintfn "music off: %s" e.Message
        None
