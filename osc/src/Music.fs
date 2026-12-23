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
      File: string   // fichier de partition, sans dossier : le nom du mouvement pour Voices et ChooseSound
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
      Mixing: bool
      /// Arrangement entendu (0 : le morceau de la banque) et sa signature courte (Arrangements.fs)
      Arrangement: int
      Signature: string
      /// Passage du descriptif où l'on est (son rang, à partir de 1) ; 0 : aucun
      Passage: int
      /// Croît à chaque changement des arrangements ou de la playlist : le dock les relit
      Arrangements: int64 }

/// Un arrangement, pour le dock.
type ArrangementView =
    { Id: int
      Movement: string
      Title: string
      Signature: string
      Credits: string list
      Authors: string list
      From: int
      Changes: Arrangements.Change list
      Created: DateTime
      Plays: int
      Queued: bool }

/// Une voix d'un mouvement, pour choisir son son dans le dock. Lowest / Highest : ses notes extrêmes.
type Voice =
    { Voice: string    // sa piste, ou <piste>/solo
      Name: string
      Family: string
      Sound: string    // celui du descriptif
      Playing: string  // celui qu'on entend ; "" si le mouvement ne joue pas
      Chosen: string   // celui de la version montrée ; "" : celui du descriptif
      Lowest: int
      Highest: int }

/// Un passage du descriptif : ses mesures (celles de la partition gravée), ce qu'il raconte.
type PassageView = { Rank: int; Mark: string; First: int; Last: int; Tags: string list; Intent: string; Verse: string; Translation: string }

/// Un son du catalogue. Lowest / Highest : son étendue (-1 : inconnue) ; hors de là, une note est muette.
type Sound = { Sound: string; Family: string; Lowest: int; Highest: int }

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
        { Playing = false; Movement = ""; Title = ""; Composer = ""; Rank = 0; Total = 0; Bar = -1; Paused = false; Volume = volume; Error = ""; Background = false; Mixing = false; Arrangement = 0; Signature = ""; Passage = 0; Arrangements = 0L }
    let mutable version = 0L
    let changer f =
        lock verrou (fun () ->
            etat <- f etat
            version <- version + 1L)

    // arrangements signés (Arrangements.fs) et leur playlist : ils passent entre deux mouvements de la suite
    let arrangements = Arrangements.Registre(Path.Combine("state", "arrangements.json"))
    let mutable prepare: Arrangements.Arrangement option = None   // ce que le lecteur prépare (None : le morceau de la banque)
    let mutable entendu: Arrangements.Arrangement option = None   // ce qu'on entend
    let cle (partition: string) = Path.GetFileName partition
    // le lecteur annonce le fichier joué : la version interprétée si elle existe
    let joue (m: Doctor.Mouvement) = if File.Exists(Lieux.joue m.Mid) then Lieux.joue m.Mid else m.Mid
    let mutable relaisVers: Arrangements.Arrangement option option = None   // changement demandé en route
    let mutable passagesJoues = "", ([]: (int * int * float) list)   // fichier joué, puis rang, tick et position (s) de ses passages
    /// Passages d'un fichier joué, par ordre d'entrée : rang, tick, position dans le fichier. Les mesures d'un passage sont celles de
    /// la partition gravée, pas toujours celles que compte le MIDI (cadences) : on passe par Excerpt.barStarts.
    let situer (m: Doctor.Mouvement) =
        let fichier = joue m
        if fst passagesJoues = fichier then snd passagesJoues
        else
            let l =
                try
                    let f = Midi.lire fichier
                    let debuts, carte = Excerpt.barStarts fichier f, Midi.carteTempo f
                    Doctor.passagesDe m
                    |> List.choose (fun p -> p.Debut |> Option.bind debuts.TryFind |> Option.map (fun t -> p.Rang, t, Midi.secondes f.Division carte t))
                    |> List.sortBy (fun (_, t, _) -> t)
                with e -> eprintfn "music: passages of %s: %s" (cle fichier) e.Message; []
            passagesJoues <- fichier, l
            l
    let mutable mouvementJoue: Doctor.Mouvement option = None
    let passageA (position: float) =
        match mouvementJoue with
        | None -> 0
        | Some m -> situer m |> List.filter (fun (_, _, s) -> s <= position + 0.05) |> List.tryLast |> Option.map (fun (r, _, _) -> r) |> Option.defaultValue 0
    let mutable suiteDAbord = false   // un morceau demandé exprès passe avant la playlist
    let sonsPrepares () = prepare |> Option.map (fun a -> a.Sounds) |> Option.defaultValue Map.empty
    let arrangementsChanges () = changer (fun e -> { e with Arrangements = e.Arrangements + 1L })
    let etendues = ConcurrentDictionary<string, int * int>()   // fichier SFZ → étendue, lue une fois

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

    /// Un relais refusé par le lecteur (fin du morceau trop proche) ne finit jamais son fondu : au bout de 20 s, on rend la main.
    let rendreLaMain () = finirFondu 20000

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
    /// `playlist` : un arrangement en attente passe avant le premier de ces mouvements.
    let lancer (choisis: Doctor.Mouvement list) (boucle: bool) (fond: bool) (playlist: bool) =
        arreter ()
        suiteDAbord <- not playlist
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
            elif p.Mouvement <> "" && p.Mesure = -1 then
                finirFondu resonance
                entendu <- prepare
                changer (fun e ->
                    { e with
                        Arrangement = entendu |> Option.map (fun a -> a.Id) |> Option.defaultValue 0
                        Signature = entendu |> Option.map arrangements.Signature |> Option.defaultValue ""
                        Arrangements = e.Arrangements + 1L })
            rang <- p.Rang
            if p.Mouvement <> "" && p.Mouvement <> etat.Movement then
                mouvementJoue <- Doctor.mouvementsDe racine |> List.tryFind (fun m -> cle (joue m) = p.Mouvement)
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
                    Passage = (if p.Mouvement = "" then 0 else passageA p.Position)
                    Paused = p.Pause
                    Volume = p.Volume
                    Error = if p.Mouvement <> "" then "" else e.Error })
        let lire () = match commandes.TryDequeue() with | true, c -> Some c | _ -> None
        let seance: Player.Seance =
            { Relais = (fun sons ->
                relaisVers |> Option.iter (fun a ->
                    entendu <- a
                    // entendu, donc terminé : hors de la playlist, et le modifier en fera un autre
                    a |> Option.iter (fun a -> arrangements.Started a.Id)
                    relaisVers <- None
                    changer (fun e ->
                        { e with
                            Arrangement = a |> Option.map (fun a -> a.Id) |> Option.defaultValue 0
                            Signature = a |> Option.map arrangements.Signature |> Option.defaultValue ""
                            Arrangements = e.Arrangements + 1L }))
                hub.Relais sons
                finirFondu resonance)
              Inserer = (fun () ->
                // un arrangement dont le morceau n'est plus dans la banque est passé
                let rec prendre () =
                    if arretDemande then None
                    elif suiteDAbord then
                        suiteDAbord <- false
                        None
                    else
                        match arrangements.Take() with
                        | None -> None
                        | Some a ->
                            match Doctor.mouvementsDe racine |> List.tryFind (fun m -> cle m.Mid = a.Movement) with
                            | Some m ->
                                titres <- titres.Add(Path.GetFileName(joue m), (m.Titre, m.Compositeur))
                                Some(a, m.Mid)
                            | None ->
                                eprintfn "music: A%d skipped, %s is not in the bank" a.Id a.Movement
                                prendre ()
                let pris = prendre ()
                prepare <- pris |> Option.map fst
                pris |> Option.map snd)
              Sons = fun _ -> sonsPrepares ()
              Annoncer = fun partition -> hub.Annoncer(partition, sonsPrepares ())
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
                        let suite = if erreur = "" then [] else restants |> List.skip (min restants.Length (if prepare.IsSome then rang else max 1 rang))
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
                changer (fun e -> { e with Playing = false; Movement = ""; Title = ""; Bar = -1; Paused = false; Background = false; Arrangement = 0; Signature = ""; Passage = 0 })),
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
              File = cle m.Mid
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

        if go "play" then lancer choisis loop false false

    /// Joue en boucle la musique de fond : les mouvements dont la partition est gravée (sinon les validés).
    /// Déjà en cours : rien n'est relancé (un second clic recommençait la boucle depuis le début).
    member _.PlayEngraved() =
        if not (etat.Playing && etat.Background) then
            let liste = parDefaut ()
            if liste.IsEmpty then failwith "nothing to play in the bank"
            if go "play" then lancer liste true true true

    /// Les arrangements qu'on peut jouer, le plus récent d'abord, et la playlist (numéros, le prochain d'abord).
    member _.Arrangements() =
        let noms = Doctor.mouvementsDe racine |> List.map (fun m -> cle m.Mid, m.Titre) |> Map.ofList
        let file = arrangements.Queue
        let vues =
            arrangements.All() |> List.choose (fun a ->
                noms.TryFind a.Movement |> Option.map (fun titre ->
                    { Id = a.Id; Movement = a.Movement; Title = titre; Signature = arrangements.Signature a; Credits = arrangements.Credits a; Authors = a.Authors
                      From = a.From; Changes = a.Changes; Created = a.Created; Plays = a.Plays; Queued = List.contains a.Id file }))
        {| items = vues; queue = file |}

    /// Les voix d'un mouvement (fichier de partition ou joué ; "" : celui qui joue) et les sons du catalogue, dans une version :
    /// 0 le morceau de la banque, sinon un arrangement ; -1 : celle qu'on entend, ou celle qu'on est en train de fabriquer.
    member _.Voices(movement: string, arrangement: int) =
        let voulu = if movement = "" then etat.Movement else movement
        match Doctor.mouvementsDe racine |> List.tryFind (fun m -> cle m.Mid = voulu || cle (joue m) = voulu) with
        | None -> failwith (if voulu = "" then "nothing is playing" else sprintf "no movement %s in the bank" voulu)
        | Some m ->
            let mvt = cle m.Mid
            let fichier = joue m
            let ici = etat.Movement = cle fichier
            let version =
                if arrangement >= 0 then
                    match arrangements.Find arrangement with
                    | Some a when a.Movement = mvt -> Some a
                    | None when arrangement = 0 -> None
                    | _ -> failwithf "no arrangement A%d of %s" arrangement mvt
                elif ici then entendu |> Option.bind (fun a -> arrangements.Find a.Id)
                else arrangements.All() |> List.tryFind (fun a -> a.Movement = mvt && a.Plays = 0)
            let choisis = version |> Option.map (fun a -> a.Sounds) |> Option.defaultValue Map.empty
            let entendus = if ici then Some(entendu |> Option.map (fun a -> a.Sounds) |> Option.defaultValue Map.empty) else None
            let notes = (Midi.lire fichier).Pistes |> List.map (fun p -> p.Nom, fst (Midi.notes p)) |> List.filter (fun (_, ns) -> not ns.IsEmpty) |> Map.ofList
            let voix =
                Instrumentation.voixPour racine fichier |> List.map (fun v ->
                    let nom = Instrumentation.nomVoix v
                    let hauteurs = notes.TryFind v.Piste |> Option.defaultValue [] |> List.map (fun n -> n.Hauteur)
                    { Voice = nom; Name = v.Nom; Family = v.Rendu.Famille; Sound = v.Son
                      Playing = (match entendus with Some s -> s.TryFind nom |> Option.defaultValue v.Son | None -> "")
                      Chosen = choisis.TryFind nom |> Option.defaultValue ""
                      Lowest = (if hauteurs.IsEmpty then -1 else List.min hauteurs)
                      Highest = (if hauteurs.IsEmpty then -1 else List.max hauteurs) })
            let sons =
                Instrumentation.lireCatalogue racine |> Map.toList |> List.map (fun (nom, r) ->
                    let bas, haut =
                        if r.Sfz = "" then -1, -1
                        else etendues.GetOrAdd(r.Sfz, fun _ -> Instrumentation.etendue racine r |> Option.defaultValue (-1, -1))
                    { Sound = nom; Family = r.Famille; Lowest = bas; Highest = haut })
            {| movement = mvt; title = m.Titre; arrangement = (match version with Some a -> a.Id | None -> 0); voices = voix; sounds = sons; families = Instrumentation.familles |}

    /// Change le son d'une voix ("" : celui du descriptif) en partant de cette version : l'arrangement qui en résulte, signé
    /// `author`, entre dans la playlist (Arrangements.fs dit quand c'est le même et quand c'en est un autre).
    member this.ChooseSound(movement: string, arrangement: int, voice: string, sound: string, author: string) =
        let vues = this.Voices(movement, arrangement)
        match vues.voices |> List.tryFind (fun v -> v.Voice = voice) with
        | None -> failwithf "no voice %s in %s" voice vues.movement
        | Some v ->
            if sound <> "" && not (vues.sounds |> List.exists (fun s -> s.Sound = sound)) then failwithf "no sound %s in the catalog" sound
            let resultat = arrangements.Modify(vues.movement, vues.arrangement, voice, (if sound = v.Sound then "" else sound), author)
            arrangementsChanges ()
            this.Voices(vues.movement, (match resultat with Some a -> a.Id | None -> 0))

    /// Joue un arrangement tout de suite ; ensuite la suite en cours reprend (la musique de fond si rien ne jouait).
    member _.PlayArrangement(id: int) =
        arrangements.Enqueue(id, true)
        arrangementsChanges ()
        if not etat.Playing then (if go "play" then lancer (parDefaut ()) true true true)
        elif etat.Movement <> "" && go "play" then commandes.Enqueue(touche 'n' ConsoleKey.N)

    /// Les passages du mouvement (fichier de partition ou joué ; "" : celui qui joue).
    member _.Passages(movement: string) =
        let voulu = if movement = "" then etat.Movement else movement
        match Doctor.mouvementsDe racine |> List.tryFind (fun m -> cle m.Mid = voulu || cle (joue m) = voulu) with
        | None -> failwith "no such movement in the bank"
        | Some m ->
            {| movement = cle m.Mid
               passages =
                Doctor.passagesDe m |> List.map (fun p ->
                    { Rank = p.Rang; Mark = p.Marque; First = defaultArg p.Debut 0; Last = defaultArg p.Fin 0; Tags = p.Tags; Intent = p.Intention
                      Verse = p.Sonnet; Translation = p.Traduction }) |}

    /// Va au début d'un passage du morceau qui joue (son rang), à la prochaine mesure.
    member _.GoToPassage(rank: int) =
        if not etat.Playing || etat.Movement = "" then failwith "nothing is playing"
        if etat.Paused then failwith "paused: resume first"
        match mouvementJoue |> Option.map situer |> Option.defaultValue [] |> List.tryFind (fun (r, _, _) -> r = rank) with
        | None -> failwithf "no passage %d here" rank
        | Some(_, tick, _) -> if go "passage" then (relaisVers <- None; commandes.Enqueue(Player.Aller tick); rendreLaMain ())

    /// Continue le morceau qui joue dans une autre version (0 : le morceau de la banque), à une mesure à venir.
    member _.SwitchArrangement(id: int) =
        if not etat.Playing || etat.Movement = "" then failwith "nothing is playing"
        if etat.Paused then failwith "paused: resume first"
        let a = if id = 0 then None else Some(match arrangements.Find id with Some a -> a | None -> failwithf "no arrangement A%d" id)
        match a, mouvementJoue with
        | Some a, Some m when a.Movement <> cle m.Mid -> failwithf "A%d is an arrangement of another movement" id
        | _ ->
            if go "switch" then
                relaisVers <- Some a
                commandes.Enqueue(Player.Changer(a |> Option.map (fun a -> a.Sounds) |> Option.defaultValue Map.empty))
                rendreLaMain ()

    member _.QueueArrangement(id: int) = arrangements.Enqueue(id, false); arrangementsChanges ()
    member _.UnqueueArrangement(id: int) = arrangements.Dequeue id; arrangementsChanges ()
    member _.RemoveArrangement(id: int) = arrangements.Remove id; arrangementsChanges ()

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
