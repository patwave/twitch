/// Commandes du chat sur la musique : !help, !rules, !wishes, !list, !more, !next, !play <numéro>. Sans réseau ni Pd : `Traiter` reçoit
/// un auteur et une commande, et rend les réponses à écrire dans le chat, en français : elles s'adressent aux spectateurs.
/// - !help (ou !commands) : tout le monde, la liste des commandes et l'adresse de l'atelier des arrangements
/// - !rules : tout le monde, les règles du chat en un message (le texte entier : osc/chat-rules.md)
/// - !wishes : tout le monde, la liste de vœux et la page de dons (Wishes.fs) ; muette tant qu'il n'y a pas de page
/// - !list, !more : tout le monde ; la banque peut être très grande, donc on y navigue, un message à la fois :
///   !list donne les compositeurs, !list <mots> cherche des morceaux, !more donne la suite de la dernière liste.
///   Morceaux validés seulement, avec les numéros de bank list (ceux du dock)
/// - !play <mots> : un passage qui raconte cela, ou un morceau par son nom, à la fin du passage qu'on entend ; les mots se cumulent
/// - !theme clair, !theme sombre : modérateurs et la chaîne ; les couleurs de la présentation
/// - !change <instrument> : tout le monde, par quoi on peut le remplacer ; !change <instrument> <numéro ou nom> : followers, modérateurs et la
///   chaîne, le remplace dans les morceaux à venir (Swaps.fs), et tout de suite avec « direct » à la fin, avec un délai commun entre deux choix ; !change normal : tout comme avant
/// - !tempo : tout le monde, l'aide ; !tempo 80, lent, rapide, +, -, normal : followers, modérateurs et la chaîne, sur le morceau en cours, jusqu'à sa fin
/// - !open : modérateurs et la chaîne ; pendant un arrangement, !change en change les instruments jusqu'à la fin du morceau, et la version du chat est gardée
/// - !echo : tout le monde, l'aide ; !echo on, off, digital, analog, tape : followers, modérateurs et la chaîne, sur le morceau en cours, jusqu'à sa fin
/// - !tempo, !echo et !change acceptent « mesure 40 » à la fin : le changement attend cette mesure du morceau en cours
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
      /// Remplace un instrument dans les morceaux à venir ; sans son : rend le sien. Sans instrument : rend tous les leurs. `true` : dans celui en cours
      /// aussi ; rend vrai s'il le peut.
      Swap: string -> bool -> (string * string option) option -> bool
      /// Le tempo entendu (%), et le changer pour le morceau en cours (auteur)
      Tempo: unit -> int
      SetTempo: string -> Music.TempoWish -> Music.ChatTempo
      /// La mesure en cours, et celle où un instrument changé maintenant se fera entendre ; 0 : on ne sait pas
      Bar: unit -> int
      /// Croît à chaque morceau qui commence
      Piece: unit -> int64
      NextBar: unit -> int
      /// Un changement à cette mesure du morceau en cours : auteur, mesure, changement
      Plan: string -> int -> Music.Planned -> Music.ChatPlan
      /// Un morceau choisi sur la page de l'heure qui vient (auteur) ; None : il attend déjà
      AskPiece: string -> string -> string option
      /// L'arrangement en cours, ouvert au chat
      Open: unit -> Music.ChatOpen
      IsOpen: unit -> bool
      /// Un de ses instruments ; faux : rien n'a changé
      OpenSwap: string -> (string * string option) option -> bool
      /// Un écho sur le morceau en cours, de ce type (rang dans Instrumentation.typesEcho) ; None : sans.
      Echo: string -> int option -> Music.ChatEcho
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
    "Commandes : !play orage ou !play vivaldi chasse (des mots, un titre, un auteur, un style) · !play 28 (un numéro) · "
    + $"!play pas de piano (l'éviter {int Conversation.dureeRefus.TotalMinutes} min) · !next · !change violon (un autre instrument) · !echo · !tempo · !annule · "
    + "!list vivaldi (chercher) · !more (la suite) · !rules. Pour choisir ou changer, il faut suivre la chaîne."
    + (if page = "" then "" else $" Faites votre version d'un morceau : {page}")

/// Les règles du chat en un message ; le texte entier est dans osc/chat-rules.md, à garder d'accord avec celui-ci.
let regles =
    "Règles du chat : respectez tout le monde · ni insulte, ni haine, ni harcèlement, ni contenu sexuel · pas de pub, de spam ni d'infos privées · "
    + "critiquez la musique, pas les gens · laissez de la place aux demandes des autres · les modérateurs ont le dernier mot. "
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

/// Compositeur : premier dossier après le statut (validated/Vivaldi/…).
let private compositeur (m: Music.Movement) =
    match m.Work.Split '/' with
    | p when p.Length > 1 -> p[1]
    | _ -> m.Work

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
    | Music.ChatPlan.NotNow -> "pas en ce moment, réessayez au prochain morceau."
    | Music.ChatPlan.Gone -> "trop tard : c'est déjà joué, ou retiré."

type Service(music: Music, delaiChangement: TimeSpan, delaiListe: TimeSpan, maintenant: unit -> DateTime) =
    let verrou = obj ()
    let mutable dernierChangement = DateTime.MinValue
    let mutable derniereListe = DateTime.MinValue
    let mutable dernierEchange = DateTime.MinValue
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
                let ou = simple (m.Work + " " + m.Title + " " + m.StyleWords)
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

    /// « … mesure 40 », n'importe où dans la demande (« à la mesure 40 », « m40 », « bar 40 ») : ce qui reste, et la mesure.
    let avecMesure (args: string) : string * int option =
        let m = RegularExpressions.Regex.Match(args, @"(?:^|\s)(?:(?:à|a|de|dès|des)\s+)?(?:la\s+)?(?:mesure|mes\.?|bar|m)\s*(\d{1,5})(?!\d)", RegularExpressions.RegexOptions.IgnoreCase)
        if m.Success then (args.Remove(m.Index, m.Length)).Trim(), Some(int m.Groups[1].Value) else args, None

    /// La réponse à un changement demandé pour une mesure. `quoi` : « tempo à 80 % ».
    let prevoir (a: Author) (mesure: int) (quoi: string) (voulu: Music.Planned) =
        match music.Plan a.Name mesure voulu with
        | Music.ChatPlan.Set ici ->
            let la = if ici > 0 then $" (on est à la mesure {ici})" else ""
            // un instrument change à la mesure que le lecteur a le temps de préparer, parfois la suivante
            let ou = match voulu with Music.Planned.Swap _ -> "vers" | _ -> "à"
            true, [ $"@{a.Name} c'est noté : {quoi} {ou} la mesure {mesure}{la}." ]
        | non -> false, [ $"@{a.Name} {pourquoiPas mesure non}" ]

    // les effets du chat s'enchaînent vite : le bot confirme le premier de chaque sorte dans un morceau, puis se tait ; un refus se dit toujours
    let confirmes = Collections.Generic.Dictionary<string, int64>()
    let uneFois (sorte: string) (reponses: string list) =
        let morceau = music.Piece()
        match confirmes.TryGetValue sorte with
        | true, m when m = morceau -> []
        | _ ->
            confirmes[sorte] <- morceau
            reponses

    /// « à partir de la mesure 24 », ou rien si on ne la connaît pas.
    let depuis () = match music.Bar() with 0 -> "" | n -> $" à partir de la mesure {n}"

    /// Lire ce qu'on peut changer est ouvert à tous ; changer demande de suivre la chaîne.
    let changerInstrument (a: Author) (args: string) =
        let prioritaire = a.Moderator || a.Broadcaster
        let attente = dernierEchange + delaiChangement - maintenant ()
        // une longue liste (le piano) prend deux messages, envoyés à la suite
        let choix (i: Swaps.Instrument) =
            let messages = i.Choices |> List.mapi (fun n c -> $"{n + 1} {c.Name}") |> decouper 360
            messages |> List.mapi (fun n m ->
                (if n = 0 then $"À la place {i.Of} : {m}" else m)
                + (if n = messages.Length - 1 then $". Tapez !change {i.Name} et un numéro, puis direct pour l'entendre tout de suite." else " …"))
        // « direct » à la fin : dans le morceau en cours aussi
        let args, mesure = avecMesure args
        let mots = args.Split(' ', StringSplitOptions.RemoveEmptyEntries) |> Array.filter (Seq.exists Char.IsLetterOrDigit)
        let direct = mots.Length > 1 && List.contains (mots[mots.Length - 1].ToLowerInvariant()) [ "direct"; "maintenant"; "now" ]
        let args = if direct then String.Join(" ", Array.take (mots.Length - 1) mots) else args
        // il se fait à une mesure à venir, le temps de préparer le son
        let bientot () = match music.NextBar() with 0 -> "dans quelques secondes" | n -> $"vers la mesure {n}"
        let echanger (demande: (string * string option) option) (reponse: string -> string) =
            if not (a.Follower || prioritaire) then [ $"@{a.Name} il faut suivre la chaîne pour changer un instrument." ]
            elif attente > TimeSpan.Zero && not prioritaire then
                [ $"@{a.Name} un instrument vient de changer, réessayez dans {int (ceil attente.TotalSeconds)} s." ]
            elif mesure.IsSome then
                let pris, dit = prevoir a mesure.Value "changement d'instrument" (Music.Planned.Swap demande)
                if pris then dernierEchange <- maintenant ()
                dit
            elif music.IsOpen() then
                let vers = bientot ()
                // un choix sans effet ne prend pas le tour des autres
                if music.OpenSwap a.Name demande then
                    dernierEchange <- maintenant ()
                    let dit = reponse vers
                    [ $"@{a.Name} {dit}" ]
                else [ $"@{a.Name} rien ne change : cette partie a déjà ce son, il ne sait pas la jouer, ou le morceau va finir." ]
            else
                let vers = bientot ()
                let maintenant' = music.Swap a.Name direct demande
                dernierEchange <- maintenant ()
                let quand =
                    if maintenant' then vers + ", puis dans les morceaux suivants"
                    elif direct then "dès le prochain morceau où c'est possible (pas dans celui-ci)"
                    else "dès le prochain morceau où c'est possible"
                [ $"@{a.Name} {reponse quand}" ]
        match Swaps.read args with
        | Swaps.Unknown ->
            let noms = Swaps.instruments |> List.map (fun i -> i.Name) |> String.concat " · "
            espacer (fun () -> [ $"Quel instrument remplacer ? {noms}. Tapez par exemple !change violon. Pour tout remettre : !change normal." ])
        | Swaps.Options i -> espacer (fun () -> choix i)
        | Swaps.NoSuchChoice i -> [ $"@{a.Name} je n'ai pas ce son, voir !change {i.Name}." ]
        | Swaps.Everything -> echanger None (fun quand -> $"c'est noté, chaque instrument reprend sa place {quand}.")
        | Swaps.Restore i -> echanger (Some(i.Id, None)) (fun quand -> $"c'est noté, retour {i.Of} {quand}.")
        | Swaps.Swap(i, c) ->
            echanger (Some(i.Id, Some c.Sound)) (fun quand -> $"c'est noté : {c.Name} à la place {i.Of}, {quand}. Pour revenir : !change {i.Name} normal.")

    let ouvrir (a: Author) =
        if not (a.Moderator || a.Broadcaster) then $"@{a.Name} seuls les modérateurs ouvrent un arrangement au chat."
        else
            match music.Open() with
            | Music.ChatOpen.Done(titre, auteurs, instruments) ->
                let de = if auteurs.IsEmpty then "" else " de " + String.Join(", ", List.truncate 3 auteurs)
                let noms = String.Join(" · ", instruments)
                $"À vous d'améliorer la version{de} : {titre} ! Tapez !change et un instrument pour voir les choix : {noms}. "
                + "À la fin du morceau, la version du chat est gardée ; l'originale ne bouge pas."
            | Music.ChatOpen.Already -> $"@{a.Name} c'est déjà ouvert, jusqu'à la fin du morceau."
            | Music.ChatOpen.NotArrangement -> $"@{a.Name} ce morceau n'est pas un arrangement : !change … direct y marche déjà."
            | Music.ChatOpen.NotNow -> $"@{a.Name} pas en ce moment, réessayez pendant un arrangement."

    /// L'aide est ouverte à tous ; mettre ou enlever l'écho demande de suivre la chaîne, sans délai : la musique ne s'interrompt pas.
    let echo (a: Author) (args: string) =
        let args, mesure = avecMesure args
        let regler (genre: int option) (nom: string) (fait: string -> string) =
            if not (a.Follower || a.Moderator || a.Broadcaster) then [ $"@{a.Name} il faut suivre la chaîne pour changer l'écho." ]
            elif mesure.IsSome then prevoir a mesure.Value (if genre.IsSome then "écho " + nom else "écho enlevé") (Music.Planned.Echo genre) |> snd
            else
                match music.Echo a.Name genre with
                | Music.ChatEcho.Done -> uneFois "echo" [ $"@{a.Name} {fait (depuis ())}" ]
                | Music.ChatEcho.Next -> [ $"@{a.Name} c'est noté : écho {nom} dès que le morceau suivant commence." ]
                | Music.ChatEcho.NoEcho -> [ $"@{a.Name} il n'y a pas d'écho à enlever." ]
                | Music.ChatEcho.OwnEcho -> [ $"@{a.Name} ce morceau a déjà son propre écho, choisi avec sa version." ]
                | Music.ChatEcho.NotNow -> [ $"@{a.Name} pas en ce moment, réessayez au prochain morceau." ]
        let mettre genre nom = regler (Some genre) nom (fun depuis -> $"écho {nom}{depuis}, jusqu'à la fin du morceau. Pour l'enlever : !echo off.")
        // lettres du premier mot seulement : certains clients ajoutent un caractère invisible en fin de message
        match (simple (args.Trim())).Split(' ')[0] |> String.filter Char.IsAsciiLetter with
        | "on" | "digital" | "numerique" -> mettre 0 "numérique"
        | "analog" | "analogique" | "analogue" -> mettre 1 "analogique"
        | "tape" | "bande" -> mettre 2 "à bande"
        | "off" | "stop" | "non" -> regler None "" (fun depuis -> $"écho enlevé{depuis}.")
        | _ ->
            espacer (fun () ->
                [ "L'écho sur le morceau en cours, jusqu'à sa fin : !echo on · !echo digital (net) · !echo analog (plus sourd) · !echo tape (à bande, qui ondule) · "
                  + "!echo off (l'enlever) · à une mesure : !echo tape mesure 40. Il faut suivre la chaîne." ])

    /// Comme l'écho : l'aide est ouverte à tous, changer demande de suivre la chaîne, sans délai.
    let changerTempo (a: Author) (args: string) =
        let args, mesure = avecMesure args
        let regler (voeu: Music.TempoWish) =
            if not (a.Follower || a.Moderator || a.Broadcaster) then [ $"@{a.Name} il faut suivre la chaîne pour changer le tempo." ]
            elif mesure.IsSome then
                let voulu = Music.Planned.Tempo voeu
                prevoir a mesure.Value (Music.plannedLabel voulu) voulu |> snd
            else
                match music.SetTempo a.Name voeu, voeu with
                | Music.ChatTempo.Done v, Music.TempoWish.Normal -> uneFois "tempo" [ $"@{a.Name} retour au tempo normal ({v} %%){depuis ()}." ]
                | Music.ChatTempo.Done v, voeu ->
                    let limite =
                        match voeu with
                        | Music.TempoWish.Percent p when p < v -> ", c'est le minimum"
                        | Music.TempoWish.Percent p when p > v -> ", c'est le maximum"
                        | _ -> ""
                    let dit = [ $"@{a.Name} tempo à {v} %%{depuis ()}{limite}, jusqu'à la fin du morceau. Pour revenir : !tempo normal." ]
                    if limite <> "" then dit else uneFois "tempo" dit
                | Music.ChatTempo.Next, _ -> [ $"@{a.Name} c'est noté : le tempo change dès que le morceau suivant commence." ]
                | Music.ChatTempo.NotNow, _ -> [ $"@{a.Name} pas en ce moment, réessayez au prochain morceau." ]
        // lettres, chiffres et signes du premier mot seulement : certains clients ajoutent un caractère invisible en fin de message
        let mot = (simple (args.Trim())).Split(' ')[0] |> String.filter (fun c -> Char.IsAsciiLetterOrDigit c || c = '+' || c = '-')
        let chiffres = mot |> String.filter Char.IsAsciiDigit
        match mot with
        | "lent" | "slow" -> regler (Music.TempoWish.Percent 75)
        | "rapide" | "vite" | "fast" -> regler (Music.TempoWish.Percent 125)
        | "+" | "plus" -> regler (Music.TempoWish.Step 10)
        | "-" | "moins" -> regler (Music.TempoWish.Step -10)
        | "normal" | "off" -> regler Music.TempoWish.Normal
        // « +20 » et « -20 » : autant de plus ou de moins
        | m when chiffres <> "" && chiffres.Length <= 6 && m.TrimStart('+', '-') = chiffres ->
            match m[0] with
            | '+' -> regler (Music.TempoWish.Step(int chiffres))
            | '-' -> regler (Music.TempoWish.Step(-(int chiffres)))
            | _ -> regler (Music.TempoWish.Percent(int chiffres))
        | _ ->
            let v = music.Tempo()
            espacer (fun () ->
                [ $"Le tempo du morceau en cours est à {v} %%. Pour le changer jusqu'à sa fin : !tempo 80 (de 50 à 150) · !tempo lent · !tempo rapide · "
                  + "!tempo + · !tempo - · !tempo normal · à une mesure : !tempo 80 mesure 40. Il faut suivre la chaîne." ])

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
                    // le stream a jusqu'à 30 s de retard sur le chat : le dire évite de croire que rien ne se passe
                    let quand = if music.Soon() then "c'est noté, à entendre d'ici une minute environ" else "c'est noté, après ce morceau"
                    if sens = "" then $"@{a.Name} {quand}{compris} : {titre}." else $"@{a.Name} {quand}{compris} : {titre} ({sens}).")
        | true, n ->
            match valides () |> List.tryFind (fun m -> m.Number = n) with
            | None -> $"@{a.Name} pas de morceau {n}, voir !list."
            | Some m ->
                changer a (fun () ->
                    music.Play n
                    music.Started a.Name m.Title
                    dernierChangement <- maintenant ()
                    $"@{a.Name} à suivre : {m.Title}.")

    /// Un morceau ajouté depuis la page de l'heure qui vient : aux mêmes conditions que « !play ».
    member _.AjouterMorceau(auteur: Author, movement: string) : Result<string, string> =
        lock verrou (fun () ->
            let mutable fait = None
            let dit =
                changer auteur (fun () ->
                    match music.AskPiece movement auteur.Name with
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
                | "echo" | "écho" -> echo auteur args
                | "tempo" -> changerTempo auteur args
                | "open" -> [ ouvrir auteur ]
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
          Swap = (fun par direct demande -> match demande with Some(i, son) -> service.Swap(i, son, direct, par) | None -> service.SwapNone(direct, par))
          Tempo = (fun () -> service.Tempo)
          SetTempo = (fun par voeu -> service.ChatTempo(voeu, par))
          Bar = (fun () -> service.Bar)
          Piece = (fun () -> service.Piece)
          NextBar = (fun () -> service.NextBar)
          Plan = (fun par mesure quoi -> service.Plan(mesure, quoi, par))
          AskPiece = (fun movement par -> service.AskPiece(movement, par))
          Open = service.Open
          IsOpen = (fun () -> service.IsOpen)
          OpenSwap = (fun par demande -> service.OpenSwap(demande, par))
          Echo = (fun par genre -> service.ChatEcho(genre, par))
          Cancel = service.Cancel
          Started = (fun par titre -> service.Started(par, titre))
          Page = page
          Wishes = (fun () -> Wishes.read (IO.Path.Combine(stateDir, "wishes.json"))) },
        TimeSpan.FromSeconds 30.0,
        TimeSpan.FromSeconds 2.0,
        fun () -> DateTime.UtcNow
    )
