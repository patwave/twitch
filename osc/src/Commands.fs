/// Commandes du chat sur la musique : !list, !more, !next, !play <numéro>. Sans réseau ni Pd : `Traiter` reçoit
/// un auteur et une commande, et rend les réponses à écrire dans le chat.
/// - !list, !more : tout le monde ; la banque peut être très grande, donc on y navigue, un message à la fois :
///   !list donne les compositeurs, !list <mots> cherche des morceaux, !more donne la suite de la dernière liste.
///   Morceaux validés seulement, avec les numéros de bank list (ceux du dock)
/// - !next, !play : followers, modérateurs et la chaîne ; un délai commun entre deux changements, pour qu'un
///   morceau ait le temps d'exister. Les modérateurs et la chaîne passent outre ce délai.
/// Musique arrêtée au dock : seule la chaîne peut la relancer.
module TwitchOsc.Commands

open System
open System.Text

type Author =
    { Name: string
      Follower: bool
      Moderator: bool
      Broadcaster: bool }

/// Ce que les commandes voient du serveur de musique (Music.Service).
type Music =
    { Bank: unit -> Music.Movement list
      State: unit -> Music.State
      Play: int -> unit
      Next: unit -> unit }

/// Longueur maximale d'un message (500 pour Twitch), en gardant la place de l'invitation à continuer.
let private longueurMax = 440

/// Assemble des morceaux de texte en messages assez courts, sans en couper un seul.
let decouper (max: int) (morceaux: string list) =
    let ajouter (messages: string list) (m: string) =
        match messages with
        | courant :: reste when courant.Length + 3 + m.Length <= max -> (courant + " · " + m) :: reste
        | _ -> (if m.Length > max then m.Substring(0, max) else m) :: messages
    morceaux |> List.fold ajouter [] |> List.rev

/// Minuscules sans accents : « Été » se trouve en tapant « ete ».
let private simple (s: string) =
    s.Normalize(NormalizationForm.FormD)
    |> String.filter (fun c -> Globalization.CharUnicodeInfo.GetUnicodeCategory c <> Globalization.UnicodeCategory.NonSpacingMark)
    |> _.ToLowerInvariant()

/// Compositeur : premier dossier après le statut (validated/Vivaldi/…).
let private compositeur (m: Music.Movement) =
    match m.Work.Split '/' with
    | p when p.Length > 1 -> p[1]
    | _ -> m.Work

type Service(music: Music, delaiChangement: TimeSpan, delaiListe: TimeSpan, maintenant: unit -> DateTime) =
    let verrou = obj ()
    let mutable dernierChangement = DateTime.MinValue
    let mutable derniereListe = DateTime.MinValue
    let mutable suite: string list = []   // ce que !more montrera

    let valides () = music.Bank() |> List.filter (fun m -> m.Status = "validated")

    /// Prochain message de la liste en cours, avec l'invitation à continuer s'il en reste.
    let page () =
        match suite with
        | [] -> [ "Nothing more, see !list." ]
        | m :: reste ->
            suite <- reste
            [ if reste.IsEmpty then m else $"{m} … !more ({reste.Length} left)" ]

    let montrer (messages: string list) =
        suite <- messages
        page ()

    let liste (args: string) =
        // lettres et chiffres seulement : certains clients ajoutent un caractère invisible en fin de message
        let mots =
            (simple args |> String.map (fun c -> if Char.IsLetterOrDigit c then c else ' '))
                .Split([| ' ' |], StringSplitOptions.RemoveEmptyEntries)
        match valides () with
        | [] -> [ "No piece is ready yet." ]
        | tous when mots.Length = 0 ->
            tous
            |> List.countBy compositeur
            |> List.sortBy fst
            |> List.map (fun (c, n) -> $"{c} ({n})")
            |> decouper longueurMax
            |> function
                | premier :: reste -> montrer (("Try !list name: " + premier) :: reste)
                | [] -> []
        | tous ->
            let correspond (m: Music.Movement) =
                let ou = simple (m.Work + " " + m.Title)
                mots |> Array.forall ou.Contains
            match tous |> List.filter correspond with
            | [] -> [ "Nothing found, see !list." ]
            | l -> l |> List.map (fun m -> $"{m.Number} {m.Title}") |> decouper longueurMax |> montrer

    /// Écart minimal entre deux listes, toutes personnes confondues.
    let espacer (action: unit -> string list) =
        if maintenant () - derniereListe < delaiListe then []
        else
            derniereListe <- maintenant ()
            action ()

    /// Les conditions communes à !next et !play, puis l'action ; elle rend sa réponse.
    let changer (a: Author) (action: unit -> string) =
        let prioritaire = a.Moderator || a.Broadcaster
        let attente = dernierChangement + delaiChangement - maintenant ()
        let etat = music.State()
        if not (a.Follower || prioritaire) then $"@{a.Name} follow the channel to choose the music."
        elif not etat.Playing && not a.Broadcaster then $"@{a.Name} the music is stopped for now."
        elif etat.Mixing then $"@{a.Name} a piece is already on its way, try again in a few seconds."
        elif attente > TimeSpan.Zero && not prioritaire then
            $"@{a.Name} the music just changed, try again in {int (ceil attente.TotalSeconds)} s."
        else action ()

    let suivant (a: Author) =
        changer a (fun () ->
            if not (music.State()).Playing then $"@{a.Name} the music is stopped, use !play number."
            else
                music.Next()
                dernierChangement <- maintenant ()
                $"@{a.Name} next piece coming.")

    let jouer (a: Author) (args: string) =
        // le premier mot seulement : certains clients ajoutent un caractère invisible en fin de message
        let mot = (args.Trim().Split ' ')[0]
        match Int32.TryParse(mot.Trim('"', '\'', '#', '«', '»')) with
        | false, _ -> $"@{a.Name} use !play number, see !list."
        | true, n ->
            match valides () |> List.tryFind (fun m -> m.Number = n) with
            | None -> $"@{a.Name} no piece {n}, see !list."
            | Some m ->
                changer a (fun () ->
                    music.Play n
                    dernierChangement <- maintenant ()
                    $"@{a.Name} coming up: {m.Title}.")

    /// Réponses à écrire dans le chat ; [] : rien à dire (commande inconnue, ou liste déjà donnée à l'instant).
    member _.Traiter(auteur: Author, commande: string, args: string) : string list =
        lock verrou (fun () ->
            try
                match commande.ToLowerInvariant() with
                | "list" -> espacer (fun () -> liste args)
                | "more" -> espacer page
                | "next" -> [ suivant auteur ]
                | "play" -> [ jouer auteur args ]
                | _ -> []
            with e ->
                eprintfn "Commande !%s : %s" commande e.Message
                [ $"@{auteur.Name} that did not work." ])

/// Branché sur le serveur de musique.
let creer (service: Music.Service) =
    Service(
        { Bank = service.Bank
          State = (fun () -> fst (service.Snapshot()))
          Play = (fun n -> service.Play(string n, false))
          Next = service.Next },
        TimeSpan.FromSeconds 30.0,
        TimeSpan.FromSeconds 2.0,
        fun () -> DateTime.UtcNow
    )
