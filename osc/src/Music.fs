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
      Rank: int
      Total: int
      Bar: int
      Paused: bool
      Volume: int
      Error: string }

type Service(config: Config, racine: string) =
    let commandes = ConcurrentQueue<Player.Commande>()
    let verrou = obj ()
    let mutable lecture: Thread option = None
    let mutable titres: Map<string, string> = Map.empty   // fichier joué → titre du mouvement
    let mutable volume = 85
    let mutable etat =
        { Playing = false; Movement = ""; Title = ""; Rank = 0; Total = 0; Bar = -1; Paused = false; Volume = volume; Error = "" }
    let mutable version = 0L
    let changer f =
        lock verrou (fun () ->
            etat <- f etat
            version <- version + 1L)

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
            commandes.Enqueue(touche 'q' ConsoleKey.Q)
            t.Join() |> ignore
        | _ -> ()

    member _.Root = racine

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
    member _.Play(what: string) =
        let quoi = what.Split([| ' '; ',' |], StringSplitOptions.RemoveEmptyEntries) |> List.ofArray
        if quoi.IsEmpty then failwith "what to play? (numbers, works or keywords, as for bank play)"
        let choisis = Selection.designer racine quoi   // lève une erreur lisible si rien ne correspond
        arreter ()
        commandes.Clear()
        // le lecteur annonce le fichier joué : la version interprétée si elle existe
        let joue (m: Doctor.Mouvement) = if File.Exists(Lieux.joue m.Mid) then Lieux.joue m.Mid else m.Mid
        titres <- choisis |> List.map (fun m -> Path.GetFileName(joue m), m.Titre) |> Map.ofList
        changer (fun e -> { e with Playing = true; Error = ""; Total = choisis.Length; Rank = 0 })
        let publier (p: Player.Etat) =
            volume <- p.Volume
            changer (fun e ->
                { e with
                    Movement = p.Mouvement
                    Title = titres.TryFind p.Mouvement |> Option.defaultValue ""
                    Rank = p.Rang
                    Total = p.Total
                    Bar = p.Mesure
                    Paused = p.Pause
                    Volume = p.Volume })
        let lire () = match commandes.TryDequeue() with | true, c -> Some c | _ -> None
        let mids = choisis |> List.map (fun m -> m.Mid)
        let opts = options ()
        let t =
            Thread((fun () ->
                let erreur =
                    try
                        Player.run racine mids opts false lire publier
                        ""
                    with
                    | Player.ErreurLecture(message, _) -> message
                    | e -> e.Message
                if erreur <> "" then eprintfn "music: %s" erreur
                changer (fun e -> { e with Playing = false; Movement = ""; Title = ""; Bar = -1; Paused = false; Error = erreur })),
                   IsBackground = true, Name = "music")
        lecture <- Some t
        t.Start()

    member _.Pause() = if etat.Playing then commandes.Enqueue(touche ' ' ConsoleKey.Spacebar)
    member _.Next() = if etat.Playing then commandes.Enqueue(touche 'n' ConsoleKey.N)
    // sans attendre : le lecteur s'arrête à sa prochaine lecture de commandes (après la gravure de la partition,
    // la première fois qu'un mouvement est joué)
    member _.Stop() = match lecture with Some t when t.IsAlive -> commandes.Enqueue(touche 'q' ConsoleKey.Q) | _ -> ()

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
        // partitions gravées d'avance, les validées d'abord : une lecture part tout de suite et trouve la sienne
        let mouvements = Doctor.mouvementsDe racine |> List.sortBy (fun m -> if m.Statut = "validated" then 0 else 1)
        Player.graverDavance (mouvements |> List.map (fun m -> m.Mid))
        printfn "music: bank %s, Pd %s:%d (replies on %d), score on http://127.0.0.1:%d/"
            racine config.OscHost config.OscPort config.Music.PdReplyPort config.Music.ScorePort
        Some service
    with e ->
        eprintfn "music off: %s" e.Message
        None
