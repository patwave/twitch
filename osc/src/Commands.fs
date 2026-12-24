/// Commandes du chat sur la musique : !help, !list, !more, !next, !play <numéro>. Sans réseau ni Pd : `Traiter` reçoit
/// un auteur et une commande, et rend les réponses à écrire dans le chat, en français : elles s'adressent aux spectateurs.
/// - !help (ou !commands) : tout le monde, la liste des commandes et l'adresse de l'atelier des arrangements
/// - !list, !more : tout le monde ; la banque peut être très grande, donc on y navigue, un message à la fois :
///   !list donne les compositeurs, !list <mots> cherche des morceaux, !more donne la suite de la dernière liste.
///   Morceaux validés seulement, avec les numéros de bank list (ceux du dock)
/// - !play <mots> : un passage qui raconte cela, ou un morceau par son nom, après ce qui joue ; les mots se cumulent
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
      /// Par des mots, pour cet auteur : ce qui viendra (titre, ce que le passage raconte), ou None
      Ask: string -> string -> (string * string * string) option
      Refuse: string -> string -> (string * int) option   // « pas de vivaldi » : ce qui est refusé, pour combien de minutes
      Miss: string -> unit   // une demande qui n'a rien trouvé
      Next: unit -> unit
      /// L'adresse publique de l'atelier (Page.fs), "" : fermé
      Page: string }

/// Un seul message (500 caractères au plus). `page` : l'adresse de l'atelier des arrangements, "" tant qu'il n'est pas ouvert au public ; elle finit
/// le message, sans point derrière, pour rester cliquable.
let aide (page: string) =
    "Commandes : !play orage, !play vivaldi chasse (des mots, un titre, un compositeur, l'auteur d'un arrangement) · "
    + $"!play pas de piano (l'éviter {int Conversation.dureeRefus.TotalMinutes} min) · !play 28 (par numéro) · !next (morceau suivant) · "
    + "!list (compositeurs) · !list vivaldi (chercher) · !more (la suite). Pour !play et !next, il faut suivre la chaîne."
    + (if page = "" then "" else $" Faites votre version d'un morceau, avec vos instruments : {page}")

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
        | [] -> [ "C'est tout, voir !list." ]
        | m :: reste ->
            suite <- reste
            [ if reste.IsEmpty then m else $"{m} … !more pour la suite ({reste.Length})" ]

    let montrer (messages: string list) =
        suite <- messages
        page ()

    let liste (args: string) =
        // lettres et chiffres seulement : certains clients ajoutent un caractère invisible en fin de message
        let mots =
            (simple args |> String.map (fun c -> if Char.IsLetterOrDigit c then c else ' '))
                .Split([| ' ' |], StringSplitOptions.RemoveEmptyEntries)
        match valides () with
        | [] -> [ "Aucun morceau n'est prêt pour l'instant." ]
        | tous when mots.Length = 0 ->
            tous
            |> List.countBy compositeur
            |> List.sortBy fst
            |> List.map (fun (c, n) -> $"{c} ({n})")
            |> decouper longueurMax
            |> function
                | premier :: reste -> montrer (("Tapez !list et un nom : " + premier) :: reste)
                | [] -> []
        | tous ->
            let correspond (m: Music.Movement) =
                let ou = simple (m.Work + " " + m.Title)
                mots |> Array.forall ou.Contains
            match tous |> List.filter correspond with
            | [] -> [ "Rien trouvé, voir !list." ]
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
        if not (a.Follower || prioritaire) then $"@{a.Name} il faut suivre la chaîne pour choisir la musique."
        elif not etat.Playing && not a.Broadcaster then $"@{a.Name} la musique est arrêtée pour l'instant."
        elif etat.Mixing then $"@{a.Name} un morceau arrive déjà, réessayez dans quelques secondes."
        elif attente > TimeSpan.Zero && not prioritaire then
            $"@{a.Name} la musique vient de changer, réessayez dans {int (ceil attente.TotalSeconds)} s."
        else action ()

    let suivant (a: Author) =
        changer a (fun () ->
            if not (music.State()).Playing then $"@{a.Name} la musique est arrêtée, utilisez !play et un numéro."
            else
                music.Next()
                dernierChangement <- maintenant ()
                $"@{a.Name} morceau suivant !")

    let jouer (a: Author) (args: string) =
        // le premier mot seulement : certains clients ajoutent un caractère invisible en fin de message
        let mot = (args.Trim().Split ' ')[0]
        match Int32.TryParse(mot.Trim('"', '\'', '#', '«', '»')) with
        | false, _ when not (args |> Seq.exists Char.IsLetter) -> $"@{a.Name} tapez !play et un numéro ou des mots, voir !list."
        | false, _ ->
            let refuse = if a.Follower || a.Moderator || a.Broadcaster then music.Refuse args a.Name else None
            match refuse with
            | Some(mots, minutes) -> $"@{a.Name} c'est noté, à éviter pendant {minutes} minutes : {mots}."
            | None ->
            changer a (fun () ->
                match music.Ask args a.Name with
                | None ->
                    music.Miss args
                    $"@{a.Name} je n'ai rien trouvé, la musique continue. Essayez : orage, tendresse, danse, vivaldi…"
                | Some(titre, sens, compris) ->
                    let compris = if compris = "" then "" else $" (j'ai compris « {compris} »)"
                    dernierChangement <- maintenant ()
                    if sens = "" then $"@{a.Name} à suivre{compris} : {titre}." else $"@{a.Name} à suivre{compris} : {titre} ({sens}).")
        | true, n ->
            match valides () |> List.tryFind (fun m -> m.Number = n) with
            | None -> $"@{a.Name} pas de morceau {n}, voir !list."
            | Some m ->
                changer a (fun () ->
                    music.Play n
                    dernierChangement <- maintenant ()
                    $"@{a.Name} à suivre : {m.Title}.")

    /// Réponses à écrire dans le chat ; [] : rien à dire (commande inconnue, ou liste déjà donnée à l'instant).
    member _.Traiter(auteur: Author, commande: string, args: string) : string list =
        lock verrou (fun () ->
            try
                match commande.ToLowerInvariant() with
                | "help"
                | "commands" -> espacer (fun () -> [ aide music.Page ])
                | "list" -> espacer (fun () -> liste args)
                | "more" -> espacer page
                | "next" -> [ suivant auteur ]
                | "play" -> [ jouer auteur args ]
                | _ -> []
            with e ->
                eprintfn "Commande !%s : %s" commande e.Message
                [ $"@{auteur.Name} ça n'a pas marché." ])

/// Branché sur le serveur de musique.
let creer (service: Music.Service) (page: string) =
    Service(
        { Bank = service.Bank
          State = (fun () -> fst (service.Snapshot()))
          Play = (fun n -> service.Play(string n, false))
          Ask = (fun mots auteur -> service.Ask(mots, auteur))
          Refuse = (fun mots auteur -> service.Refuse(mots, auteur))
          Miss = service.Miss
          Next = service.Next
          Page = page },
        TimeSpan.FromSeconds 30.0,
        TimeSpan.FromSeconds 2.0,
        fun () -> DateTime.UtcNow
    )
