/// Commandes du chat sur la musique : !help, !rules, !wishes, !list, !more, !next, !play <numéro>. Sans réseau ni Pd : `Traiter` reçoit
/// un auteur et une commande, et rend les réponses à écrire dans le chat, en français : elles s'adressent aux spectateurs.
/// - !help (ou !commands) : tout le monde, la liste des commandes et l'adresse de l'atelier des arrangements
/// - !rules : tout le monde, les règles du chat en un message (le texte entier : osc/chat-rules.md)
/// - !wishes : tout le monde, la liste de vœux et la page de dons (Wishes.fs) ; muette tant qu'il n'y a pas de page
/// - !list, !more : tout le monde ; la banque peut être très grande, donc on y navigue, un message à la fois :
///   !list donne les compositeurs, !list <mots> cherche des morceaux, !list <pseudo> (ou @pseudo) les versions de quelqu'un, !list versions
///   toutes, !more donne la suite de la dernière liste. Une version se demande par son numéro : !play v12.
///   Morceaux validés seulement, avec les numéros de bank list (ceux du dock)
/// - !play <mots> : un passage qui raconte cela, ou un morceau par son nom, à la fin du passage qu'on entend ; les mots se cumulent
/// - !theme clair, !theme sombre : modérateurs et la chaîne ; les couleurs de la présentation
/// - !change <instrument> : tout le monde, par quoi on peut le remplacer ; !change <instrument> <numéro ou nom> : followers, modérateurs et la
///   chaîne, le remplace dans les morceaux à venir (Swaps.fs), avec un délai commun entre deux choix ; !change normal : tout comme avant
/// - !tempo, !echo, !open : retirées ; elles donnent l'adresse de la page de l'heure qui vient, où l'on règle un morceau
/// - !annule (ou !cancel) : tout le monde, la dernière chose que le bot a comprise de soi (Undo.fs) ; !annule @quelqu'un : modérateurs et la chaîne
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
      Soon: unit -> bool     // la dernière demande n'attendra pas la fin du morceau
      Miss: string -> unit   // une demande qui n'a rien trouvé
      Next: unit -> unit
      Theme: string -> unit
      /// Remplace un instrument dans les morceaux à venir (auteur) ; sans son : rend le sien. Sans instrument : rend tous les leurs.
      Swap: string -> (string * string option) option -> unit
      /// Un morceau choisi sur la page de l'heure qui vient (auteur) ; None : il attend déjà
      AskPiece: string -> int -> string -> string option
      /// Les versions des spectateurs, la plus récente d'abord, signées par ce pseudo ("" : toutes)
      VersionsBy: string -> Music.Version list
      /// Annule la dernière chose comprise de cette personne.
      Cancel: string -> Undo.Outcome
      /// Un morceau demandé par son numéro vient de partir (auteur, titre).
      Started: string -> string -> unit
      /// L'adresse publique de l'atelier (Page.fs), "" : fermé
      Page: string
      /// La liste de vœux, None : pas encore ouverte
      Wishes: unit -> Wishes.Wish option }

/// Un seul message (500 caractères au plus). `page` : l'adresse de l'atelier des arrangements, "" tant qu'il n'est pas ouvert au public ; elle finit
/// le message, sans point derrière, pour rester cliquable.
let aide (page: string) =
    "Pour choisir la musique : une phrase avec « bot » (bot, du Vivaldi), ou !play et des mots (!play orage, !play pas de piano) · !next, morceau suivant · "
    + "!change violon, mettre un autre instrument dans les prochains morceaux · !annule, se reprendre · !list vivaldi ou !list et un pseudo, chercher · !rules, les règles. "
    + "Il faut suivre la chaîne."
    + (if page = "" then "" else $" Pour aller plus loin, régler un morceau : {page}/hour · faire sa propre version : {page}")

/// Les règles du chat en un message ; le texte entier est dans osc/chat-rules.md, à garder d'accord avec celui-ci.
let regles =
    "Règles du chat : respectez tout le monde · ni insulte, ni haine, ni harcèlement, ni contenu sexuel · pas de pub, de spam ni d'infos privées · "
    + "critiquez la musique, pas les gens · laissez de la place aux demandes des autres · les modérateurs ont le dernier mot. "
    + "Le bot ne répond qu'aux phrases avec « bot » : « bot, mets du Beethoven ». "
    + "Aucune IA ne lit le chat et le bot ne garde pas vos messages. Bonne écoute !"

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

/// Compositeur : premier dossier après celui des œuvres (pieces/Vivaldi/…).
let private compositeur (m: Music.Movement) =
    match m.Work.Split '/' with
    | p when p.Length > 1 -> p[1]
    | _ -> m.Work

/// Un titre court, pour une liste : « Suite pour violoncelle seul n° 1 — Gigue » devient « Gigue ». Un mouvement qui n'a qu'un numéro et un tempo
/// garde le nom de l'œuvre (« Les Quatre Saisons, L'Été, III. Presto »).
let titreCourt (titre: string) =
    let remplacer (motif: string) (par: string) (s: string) = RegularExpressions.Regex.Replace(s, motif, par)
    let sansParentheses = (titre |> remplacer @"\s*\([^)]*\)" "").Trim()
    match sansParentheses.Split(" — ", 2) with
    | [| oeuvre; partie |] when RegularExpressions.Regex.IsMatch(partie, @"^[IVX]+\. |, [IVX]+\. ") -> $"{oeuvre}, {partie}"
    | [| _; partie |] -> partie |> remplacer @"^\d+\. " ""
    | _ -> sansParentheses |> remplacer @"^.*, n° \d+ : " ""

/// Pourquoi un changement ne peut pas être prévu à cette mesure, pour le chat et pour la page.
let pourquoiPas (mesure: int) (resultat: Music.ChatPlan) =
    match resultat with
    | Music.ChatPlan.Set _ -> ""
    | Music.ChatPlan.Passed ici ->
        let la = if ici > 0 then $", on est à la mesure {ici}" else ""
        $"trop tard pour la mesure {mesure}{la}."
    | Music.ChatPlan.Beyond derniere -> $"pas plus loin que la mesure {derniere} dans ce morceau."
    | Music.ChatPlan.Own -> "ce morceau garde ce que son arrangement a choisi."
    | Music.ChatPlan.Taken qui -> $"{qui} a déjà prévu ce genre de changement à la mesure {mesure}, choisissez-en une autre."
    | Music.ChatPlan.Mine -> $"vous avez déjà {Music.linesEach} changements en attente, c'est le maximum."
    | Music.ChatPlan.Full -> "trop de changements sont déjà prévus, réessayez dans un moment."
    | Music.ChatPlan.Settled -> "cet instrument a déjà été rechangé, et le morceau va partir ; les autres sont encore libres."
    | Music.ChatPlan.NotNow -> "pas en ce moment, réessayez au prochain morceau."
    | Music.ChatPlan.Gone -> "trop tard : c'est déjà joué, ou retiré."

type Service(music: Music, delaiChangement: TimeSpan, delaiListe: TimeSpan, maintenant: unit -> DateTime) =
    let verrou = obj ()
    let mutable dernierChangement = DateTime.MinValue
    let mutable derniereListe = DateTime.MinValue
    let mutable dernierEchange = DateTime.MinValue
    let mutable suite: string list = []   // ce que !more montrera

    let prets () = music.Bank() |> List.filter (fun m -> m.Status = "ready")

    /// Prochain message de la liste en cours, avec l'invitation à continuer s'il en reste.
    let page () =
        match suite with
        | [] -> [ "C'est tout, voir !list." ]
        | m :: reste ->
            suite <- reste
            [ if reste.IsEmpty then m elif m.EndsWith '.' then $"{m} La suite : !more" else $"{m} … !more pour la suite ({reste.Length})" ]

    let montrer (messages: string list) =
        suite <- messages
        page ()

    /// Les versions des spectateurs, trois par message : pour chacune, exactement ce qu'il faut taper. `pseudo` "" : celles de tout le monde.
    let versions (pseudo: string) =
        match music.VersionsBy pseudo with
        | [] -> None
        | l ->
            let noms = music.Bank() |> List.map (fun m -> m.File, (m.Composer.Trim().Split ' ' |> Array.last)) |> Map.ofList
            // le pseudo comme il s'écrit ; un bout de pseudo peut en désigner plusieurs, chacun est alors nommé
            let qui = if pseudo = "" then [] else l |> List.collect (fun a -> a.Authors |> List.filter (fun n -> n.Contains(pseudo, StringComparison.OrdinalIgnoreCase))) |> List.distinct
            let exact = qui |> List.filter (fun n -> String.Equals(n, pseudo, StringComparison.OrdinalIgnoreCase))
            let nom = match exact, qui with n :: _, _ | [], [ n ] -> Some n | _ -> None
            let une (a: Music.Version) =
                let de = match Map.tryFind a.Movement noms with Some c when c <> "" -> $" ({c})" | _ -> ""
                let par = if nom.IsNone && not a.Authors.IsEmpty then $" par {List.last a.Authors}" else ""
                $"!play v{a.Id} pour {titreCourt a.Title}{de}{par}"
            let debut =
                match nom, (l |> List.distinctBy (fun a -> a.Movement)).Length with
                | Some n, 1 -> $"{n} a fait sa version d'un morceau."
                | Some n, combien -> $"{n} a fait sa version de {combien} morceaux."
                | None, _ -> (if l.Length = 1 then "Une version de spectateur." else $"{l.Length} versions de spectateurs.")
            l |> List.chunkBySize 3
            |> List.mapi (fun i trois -> (if i = 0 then debut + " Tapez " else "Tapez ") + String.Join(", ", trois |> List.map une) + ".")
            |> montrer
            |> Some

    let liste (args: string) =
        // lettres et chiffres seulement : certains clients ajoutent un caractère invisible en fin de message
        let mots =
            (simple args |> String.map (fun c -> if Char.IsLetterOrDigit c then c else ' '))
                .Split([| ' ' |], StringSplitOptions.RemoveEmptyEntries)
        // un pseudo : lettres, chiffres et _ ; un @ devant dit que c'en est un
        let pseudo = args |> String.filter (fun c -> Char.IsAsciiLetterOrDigit c || c = '_')
        match prets () with
        | [] -> [ "Aucun morceau n'est prêt pour l'instant." ]
        | _ when args.TrimStart().StartsWith '@' ->
            versions pseudo |> Option.defaultValue [ $"Pas encore de version de {pseudo}." ]
        | _ when mots = [| "versions" |] -> versions "" |> Option.defaultValue [ "Pas encore de version de spectateur." ]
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
                let ou = simple (m.Work + " " + m.Title + " " + m.StyleWords)
                mots |> Array.forall ou.Contains
            match tous |> List.filter correspond with
            | [] when mots.Length = 1 && pseudo.Length >= 3 -> versions pseudo |> Option.defaultValue [ "Rien trouvé, voir !list." ]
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

    let theme (a: Author) (args: string) =
        // lettres du premier mot seulement : certains clients ajoutent un caractère invisible en fin de message
        let mot = (simple (args.Trim())).Split(' ')[0] |> String.filter Char.IsAsciiLetter
        let nom t = if t = "light" then "clair" else "sombre"
        if not (a.Moderator || a.Broadcaster) then $"@{a.Name} seuls les modérateurs peuvent changer le thème."
        else
            match mot with
            | "clair" | "light" | "creme" | "papier" -> music.Theme "light"; $"@{a.Name} thème clair."
            | "sombre" | "dark" | "noir" | "nuit" -> music.Theme "dark"; $"@{a.Name} thème sombre."
            | _ -> $"@{a.Name} thème actuel : {nom (music.State()).Theme}. Pour changer : !theme clair ou !theme sombre."

    /// « … mesure 40 », n'importe où dans la demande (« à la mesure 40 », « m40 », « bar 40 »).
    let viseUneMesure (args: string) =
        RegularExpressions.Regex.IsMatch(args, @"(?:^|\s)(?:mesure|mes\.?|bar|m)\s*\d{1,5}(?!\d)", RegularExpressions.RegexOptions.IgnoreCase)

    /// Ce qui règle un seul morceau se fait sur la page de l'heure qui vient : son adresse finit le message, pour rester cliquable.
    let surLaPage (a: Author) =
        let ou = if music.Page = "" then " (fermée en ce moment)." else $" : {music.Page}/hour"
        espacer (fun () -> [ $"@{a.Name} le tempo, l'écho et les instruments d'un morceau se règlent sur la page L'heure qui vient{ou}" ])

    /// Lire ce qu'on peut changer est ouvert à tous ; changer demande de suivre la chaîne.
    let changerInstrument (a: Author) (args: string) =
        let prioritaire = a.Moderator || a.Broadcaster
        let attente = dernierEchange + delaiChangement - maintenant ()
        // une longue liste (le piano) prend deux messages, envoyés à la suite
        let choix (i: Swaps.Instrument) =
            let messages = i.Choices |> List.mapi (fun n c -> $"{n + 1} {c.Name}") |> decouper 360
            messages |> List.mapi (fun n m ->
                (if n = 0 then $"À la place {i.Of} : {m}" else m)
                + (if n = messages.Length - 1 then $". Tapez !change {i.Name} et un numéro." else " …"))
        let quand = "dès le prochain morceau où c'est possible"
        let echanger (demande: (string * string option) option) (reponse: string) =
            if not (a.Follower || prioritaire) then [ $"@{a.Name} il faut suivre la chaîne pour changer un instrument." ]
            elif attente > TimeSpan.Zero && not prioritaire then
                [ $"@{a.Name} un instrument vient de changer, réessayez dans {int (ceil attente.TotalSeconds)} s." ]
            else
                music.Swap a.Name demande
                dernierEchange <- maintenant ()
                [ $"@{a.Name} {reponse}" ]
        // « direct » ou « mesure 40 » à la fin : le morceau en cours, donc la page
        let mots = args.Split(' ', StringSplitOptions.RemoveEmptyEntries) |> Array.filter (Seq.exists Char.IsLetterOrDigit)
        let unSeulMorceau =
            viseUneMesure args
            || (mots.Length > 1 && List.contains (mots[mots.Length - 1].ToLowerInvariant()) [ "direct"; "maintenant"; "now" ])
        if unSeulMorceau then surLaPage a
        else
        match Swaps.read args with
        | Swaps.Unknown ->
            let noms = Swaps.instruments |> List.map (fun i -> i.Name) |> String.concat " · "
            espacer (fun () -> [ $"Quel instrument remplacer ? {noms}. Tapez par exemple !change violon. Pour tout remettre : !change normal." ])
        | Swaps.Options i -> espacer (fun () -> choix i)
        | Swaps.NoSuchChoice i -> [ $"@{a.Name} je n'ai pas ce son, voir !change {i.Name}." ]
        | Swaps.Everything -> echanger None $"c'est noté, chaque instrument reprend sa place {quand}."
        | Swaps.Restore i -> echanger (Some(i.Id, None)) $"c'est noté, retour {i.Of} {quand}."
        | Swaps.Swap(i, c) ->
            echanger (Some(i.Id, Some c.Sound)) $"c'est noté : {c.Name} à la place {i.Of}, {quand}. Pour revenir : !change {i.Name} normal."

    let annuler (a: Author) (args: string) =
        // un nom : lettres, chiffres et « _ » ; certains clients ajoutent un caractère invisible
        let nom = (args.Trim().Split ' ')[0] |> String.filter (fun c -> Char.IsLetterOrDigit c || c = '_')
        let lui = nom <> "" && not (String.Equals(nom, a.Name, StringComparison.OrdinalIgnoreCase))
        if lui && not (a.Moderator || a.Broadcaster) then $"@{a.Name} seuls les modérateurs annulent la demande de quelqu'un d'autre."
        else
            match music.Cancel(if lui then nom else a.Name) with
            | Undo.Nothing -> if lui then $"@{a.Name} rien à annuler pour {nom}." else $"@{a.Name} rien à annuler."
            | Undo.Cancelled quoi -> $"@{a.Name} c'est annulé : {quoi}."
            | Undo.Shared quoi -> $"@{a.Name} c'est retiré, mais d'autres ont aussi parlé de {quoi}."
            | Undo.TooLate quoi -> $"@{a.Name} trop tard pour {quoi}, c'est déjà parti. !next passe au morceau suivant."

    let jouer (a: Author) (args: string) =
        // le premier mot seulement : certains clients ajoutent un caractère invisible en fin de message
        let mot = (args.Trim().Split ' ')[0]
        let numero = mot.Trim('"', '\'', '#', '«', '»')
        match Int32.TryParse numero with
        | false, _ when numero.Length > 1 && Char.ToLower numero[0] = 'v' && numero.Substring 1 |> Seq.forall Char.IsAsciiDigit ->
            match music.VersionsBy "" |> List.tryFind (fun v -> string v.Id = numero.Substring 1) with
            | None -> $"@{a.Name} pas de version {numero}, voir !list versions."
            | Some v ->
                changer a (fun () ->
                    match music.AskPiece v.Movement v.Id a.Name with
                    | Some titre ->
                        dernierChangement <- maintenant ()
                        $"@{a.Name} à suivre : {titre}, version {numero}."
                    | None -> $"@{a.Name} cette version attend déjà son tour.")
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
                    // le stream a jusqu'à 30 s de retard sur le chat : le dire évite de croire que rien ne se passe
                    let quand = if music.Soon() then "c'est noté, à entendre d'ici une minute environ" else "c'est noté, après ce morceau"
                    if sens = "" then $"@{a.Name} {quand}{compris} : {titre}." else $"@{a.Name} {quand}{compris} : {titre} ({sens}).")
        | true, n ->
            match prets () |> List.tryFind (fun m -> m.Number = n) with
            | None -> $"@{a.Name} pas de morceau {n}, voir !list."
            | Some m ->
                changer a (fun () ->
                    music.Play n
                    music.Started a.Name m.Title
                    dernierChangement <- maintenant ()
                    $"@{a.Name} à suivre : {m.Title}.")

    /// Un morceau ajouté depuis la page de l'heure qui vient : aux mêmes conditions que « !play ».
    member _.AjouterMorceau(auteur: Author, movement: string, version: int) : Result<string, string> =
        lock verrou (fun () ->
            let mutable fait = None
            let dit =
                changer auteur (fun () ->
                    match music.AskPiece movement version auteur.Name with
                    | Some titre ->
                        dernierChangement <- maintenant ()
                        fait <- Some titre
                        ""
                    | None -> "ce morceau attend déjà son tour.")
            match fait with
            | Some titre -> Ok titre
            | None -> Error(dit.Replace($"@{auteur.Name} ", "")))

    /// Réponses à écrire dans le chat ; [] : rien à dire (commande inconnue, ou liste déjà donnée à l'instant).
    member _.Traiter(auteur: Author, commande: string, args: string) : string list =
        // au journal : la réponse seulement, ni le pseudo ni ce qui était demandé
        let noter (reponses: string list) =
            for r in reponses do printfn "chat: !%s -> %s" (commande.ToLowerInvariant()) (r.Replace($"@{auteur.Name} ", ""))
            reponses
        lock verrou (fun () ->
            try
                match commande.ToLowerInvariant() with
                | "help"
                | "commands" -> espacer (fun () -> [ aide music.Page ])
                | "rules" -> espacer (fun () -> [ regles ])
                | "wishes" ->
                    match music.Wishes() with
                    | Some w -> espacer (fun () -> [ Wishes.message w ])
                    | None -> []
                | "list" -> espacer (fun () -> liste args)
                | "more" -> espacer page
                | "next" -> noter [ suivant auteur ]
                | "play" -> noter [ jouer auteur args ]
                | "annule" | "annuler" | "cancel" -> [ annuler auteur args ]
                | "change" -> changerInstrument auteur args
                | "echo" | "écho" | "tempo" | "open" -> surLaPage auteur
                | "theme" | "thème" -> [ theme auteur args ]
                | _ -> []
            with e ->
                eprintfn "Commande !%s : %s" commande e.Message
                [ $"@{auteur.Name} ça n'a pas marché." ])

/// Branché sur le serveur de musique.
let creer (service: Music.Service) (page: string) (stateDir: string) =
    Service(
        { Bank = service.Bank
          State = (fun () -> fst (service.Snapshot()))
          Play = (fun n -> service.Play(string n, false))
          Ask = (fun mots auteur -> service.Ask(mots, auteur))
          Refuse = (fun mots auteur -> service.Refuse(mots, auteur))
          Soon = service.Soon
          Miss = service.Miss
          Next = service.Next
          Theme = service.SetTheme
          Swap = (fun par demande -> (match demande with Some(i, son) -> service.Swap(i, son, par) | None -> service.SwapNone par))
          AskPiece = (fun movement version par -> service.AskPiece(movement, version, par))
          VersionsBy = service.VersionsBy
          Cancel = service.Cancel
          Started = (fun par titre -> service.Started(par, titre))
          Page = page
          Wishes = (fun () -> Wishes.read (IO.Path.Combine(stateDir, "wishes.json"))) },
        TimeSpan.FromSeconds 30.0,
        TimeSpan.FromSeconds 2.0,
        fun () -> DateTime.UtcNow
    )
