/// Écouter une phrase de chat : quels morceaux évoque-t-elle ? Contrairement à une demande (Meaning.chercher), où chaque mot compte, on
/// ne garde que ce qu'on reconnaît : un titre, un compositeur, la version d'un arrangeur, un mot de sens. Règles : PLAN.md, « Suivre la
/// conversation ». Sans réseau ni état : la mémoire est dans osc/src/Conversation.fs.
module Banque.Listening

open System

type Nature =
    | Titre
    | Version       // « la version de … » : les arrangements de quelqu'un
    | Compositeur
    | Sens

/// Ce qu'une phrase évoque. Mots : ce qui a été reconnu, écrit comme dans la banque ; Choix : un passage par morceau, ou le morceau entier.
type Sujet =
    { Nature: Nature
      Mots: string list
      Choix: (Doctor.Mouvement * Doctor.Passage list) list
      Auteur: string }   // Version : de qui

/// Ce dont on ne veut pas : « pas de vivaldi », « sans piano », « rien de triste ». Une humeur écarte les morceaux qu'elle décrit en entier et,
/// dans les autres, les passages où elle se trouve. Un instrument se juge sur les sons joués : un arrangement peut l'avoir retiré, ou ajouté.
type Refus =
    { Dits: string list
      Instruments: string list         // « violon », « piano »
      Morceaux: Doctor.Mouvement list
      Passage: Doctor.Passage -> bool }

type Ecoute =
    | Rien
    | Envie of Sujet
    | Rejet of Refus
    | Inconnu of string list             // on demande de la musique, mais aucun mot n'est reconnu

let private mots' (s: string) = s.Split([| ' '; '\n' |], StringSplitOptions.RemoveEmptyEntries)

/// Mots de titres trop courants pour désigner un morceau à eux seuls ; avec le nom du compositeur, ils comptent (« l'air de Bach »).
let private ordinaires =
    set (mots' "suite orchestre concerto violon violons cor deux trois quatre premier deuxieme troisieme acte livre majeur mineur bemol diese
                air canon romance voiles vent plaine regrets enfermes pierres porteur grosses parle trop saisons roses clair danseuses choeur
                chapitres tournes tournent sons tous sens celle jambes lune fevrier janvier mars avril juin juillet aout septembre octobre novembre decembre
                allegro allegretto andante largo larghetto adagio presto vivace molto troppo tempo piano forte assai tanto dans pour apres avec")

/// Mots de sens qui, dans une conversation, parlent presque toujours d'autre chose.
let private banals =
    set (mots' "coucou cool vite rapide noir rire blague marrant marrante drole content contente contents bizarre puissant puissante repos speed
                fin retour attente silence question surprise depart entree appel mouvement jeu force bois solo piano forte tutti effort pensee
                vide ciel chute descente montee sommet animation contraste rupture transition ouverture conclusion resolution majeur mineur
                battement timbale respiration souvenir envol seuil refrain desir mort bete chien chiens solitude insistance reflexion plaisir
                simplicite jeunesse fatigue epuisement ralenti course crescendo")

/// Mots de tous les jours : mis en mot clé d'un arrangement, ils le feraient revenir à chaque phrase. !play les trouve quand même.
let private quotidiens =
    set (mots' "bonjour bonsoir salut coucou hello bienvenue merci desole pardon bravo super genial genre grave cela comme comment pourquoi quand quoi quel quelle
                quels quelles encore toujours jamais aussi alors apres avant depuis pendant maintenant aujourd hier demain matin midi soir soiree journee semaine
                mois annee heure heures minute minutes temps fois jour jours chose choses truc trucs gens monde personne personnes tout toute tous toutes rien
                beaucoup trop tres bien mieux mauvais bonne bonnes bons beau belle grand grande petit petite nouveau nouvelle vrai vraie faux meme autre autres
                etre etait suis sommes etes sont sera serait avoir avait avons avez faire fais fait faites font aller vais vont voir vois voit savoir sais sait
                dire dis disent dit parler parle pouvoir peux peut peuvent vouloir veux veut voulez aime aimer adore adorer trouve trouver pense penser croire
                crois regarder regarde ecoute ecouter entendre entends mettre mets jouer joue joues chercher cherche arriver arrive partir pars venir viens vient
                prendre prends donner donne passer passe rester reste attends attendre manger mange boire dormir travail boulot maison ecole famille copain copine
                pote potes amis amie fille garcon mere pere frere soeur bebe chat chaine stream streamer streaming live twitch viewer viewers follow follower
                followers abonne abonnes modo modos emote emotes video videos image lien page site compte pseudo message ordi telephone ecran micro volume
                musique musiques morceau morceaux chanson chansons version versions arrangement arrangements playlist titre titres note notes instrument instruments
                moins plus assez presque vraiment peut juste seulement ensemble dedans dehors dessus dessous partout ici ailleurs voila voici ouais d'accord
                francais france play next list help")

/// Formules de politesse et tournures qui contiennent un mot de sens.
let private tournures =
    [ "du tout"; "pas la joie"; "pas la peine"; "pas de souci"; "pas de soucis"; "pas de probleme"; "sans souci"; "sans probleme"; "sans doute"; "bonne nuit"; "bonne soiree"; "bonne fete"; "mort de rire"; "morte de rire"; "ca fait peur"; "j ai peur que"; "au calme"; "a la fete"; "tout doux" ]

/// Ce qui suit est refusé.
let private negations =
    [ "pas de"; "pas d"; "pas des"; "pas du"; "pas l"; "pas le"; "pas la"; "pas les"; "sans"; "sauf"; "ni"; "aucun"; "aucune"; "rien de"; "rien d"; "jamais de"; "marre de"; "marre du"; "marre des"; "marre d"; "assez de"; "assez du"; "ras le bol de"
      "ras le bol du"; "stop"; "evite"; "evitez"; "aime pas"; "aimes pas"; "deteste"; "supporte pas"; "veux pas"; "veut pas"
      "annule"; "annulez"; "oublie"; "oubliez"; "laisse tomber" ]
/// Ces tournures n'en sont pas : « pourquoi pas de l'orgue », « c'est pas du Bach ? ».
let private faussesNegations = [ "pourquoi pas de"; "pourquoi pas d"; "pourquoi pas du"; "c est pas de"; "c est pas d"; "c est pas du"; "pas nul"; "pas moche"; "pas mal"; "pas horrible";
                                  "est pas"; "es pas"; "etait pas"; "pourquoi pas"; "connais pas"; "connait pas"; "connaissais pas"; "savais pas"; "sais pas"; "entends pas"; "trouve pas"; "vois pas" ]
/// Un refus s'arrête là, et l'envie reprend : « pas de piano mais du violon ».
let private reprises = [ "mais"; "plutot"; "par contre"; "et du"; "et de la"; "et un"; "et une"; "et mets"; "et joue"; "avec"; "je veux"; "je prefere" ]
/// Un avis sur tout ce que dit la phrase : « vivaldi c'est nul ».
let private avis = [ "nul"; "nulle"; "nuls"; "naze"; "marre"; "horrible"; "moche"; "insupportable"; "saoule"; "soule"; "chiant"; "chiante"; "aime pas"; "aimes pas"; "deteste"; "supporte pas" ]

/// Une demande de musique sans commande : si rien n'est reconnu, ses mots valent d'être notés.
let private demandes = [ "joue"; "jouer"; "joues"; "jouez"; "mets"; "met"; "mettre"; "mettez"; "ecouter"; "entendre"; "passe nous"; "passer" ]

/// La phrase s'adresse au bot : le mot « bot » y est, seul, n'importe où (« bot, du Vivaldi », « un peu de Bach stp le bot »). Rend la phrase
/// sans lui ; None : on bavarde, et le bavardage ne demande rien.
let adresse (message: string) =
    let bot = Text.RegularExpressions.Regex(@"(?<![\p{L}\p{N}_])@?bot(?![\p{L}\p{N}_])", Text.RegularExpressions.RegexOptions.IgnoreCase)
    if bot.IsMatch message then Some(bot.Replace(message, " ").Trim([| ' '; ','; ':'; ';' |])) else None

let private contient (texte: string) (m: string) = texte.Contains(" " + m + " ")
let private singulier (m: string) = if m.Length > 4 && (m.EndsWith 's' || m.EndsWith 'x') then m.Substring(0, m.Length - 1) else m

/// Au singulier, même court : « cors ».
let private singulier' (m: string) = if m.Length >= 4 && m.EndsWith 's' && m <> "hautbois" then m.Substring(0, m.Length - 1) else m

/// Fautes de frappe entre deux mots : lettre en trop, en moins, changée, ou deux lettres voisines échangées.
let private fautes (a: string) (b: string) =
    let d = Array2D.init (a.Length + 1) (b.Length + 1) (fun i j -> if i = 0 then j elif j = 0 then i else 0)
    for i in 1 .. a.Length do
        for j in 1 .. b.Length do
            let cout = if a[i - 1] = b[j - 1] then 0 else 1
            d[i, j] <- min (min (d[i - 1, j] + 1) (d[i, j - 1] + 1)) (d[i - 1, j - 1] + cout)
            if i > 1 && j > 1 && a[i - 1] = b[j - 2] && a[i - 2] = b[j - 1] then d[i, j] <- min d[i, j] (d[i - 2, j - 2] + 1)
    d[a.Length, b.Length]

/// Le même mot, à une faute près s'il est assez long (deux à partir de huit lettres). Le début doit y être (deux lettres, une pour un mot
/// long) : « copin » n'est pas Chopin. `deux` : le nombre de lettres à partir duquel deux fautes passent.
let private semblable' (deux: int) (connu: string) (ecrit: string) =
    let ecrit' = singulier ecrit
    let connu' = singulier connu
    connu' = ecrit'
    || (connu'.Length >= 6 && ecrit'.Length >= 5 && (let n = (if connu'.Length >= 9 then 1 else 2) in ecrit'.Substring(0, n) = connu'.Substring(0, n))
        && fautes connu' ecrit' <= (if connu'.Length >= deux then 2 else 1))
let private semblable = semblable' 8
/// Un mot de titre est un mot ordinaire : à deux fautes près, « caravan » serait Carnaval.
let private semblableTitre = semblable' 10

type private Fiche =
    { Mouvement: Doctor.Mouvement
      Compositeur: string            // son nom de famille
      Expressions: string list       // « clair de lune »
      Rares: string list             // « gymnopedie » : désigne à lui seul
      Courants: string list          // « air » : seulement avec le compositeur
      Instruments: string list       // « violon », « piano »
      Caractere: string              // ses mots clés, normalisés
      Passages: Doctor.Passage list }

/// Familles d'instruments, et autres noms d'un instrument.
let private familles =
    Map [ "corde", [ "violon"; "alto"; "violoncelle"; "contrebasse" ]; "cuivre", [ "cor"; "trompette"; "trombone"; "tuba" ]
          "vent", [ "flute"; "hautbois"; "clarinette"; "basson"; "saxophone"; "cor"; "trompette"; "trombone"; "tuba" ]
          "percussion", [ "timbale"; "vibraphone"; "marimba"; "xylophone"; "glockenspiel" ]; "clavier", [ "piano"; "clavecin"; "orgue"; "celesta" ]
          "synthetiseur", [ "synthe" ]; "saxo", [ "saxophone" ] ]

/// Ce qu'on entend dans un son du catalogue, d'après les mots de son nom.
let private motsDesSons =
    Map [ "violin", [ "violon" ]; "fiddle", [ "violon" ]; "viola", [ "alto" ]; "cello", [ "violoncelle" ]; "contrabass", [ "contrebasse" ]; "bass", [ "contrebasse" ]
          "strings", [ "violon"; "alto"; "violoncelle"; "contrebasse" ]; "piano", [ "piano" ]; "ravel", [ "piano" ]; "harpsichord", [ "clavecin" ]; "organ", [ "orgue" ]
          "celesta", [ "celesta" ]; "flute", [ "flute" ]; "piccolo", [ "flute" ]; "oboe", [ "hautbois" ]; "clarinet", [ "clarinette" ]; "bassoon", [ "basson" ]; "sax", [ "saxophone" ]
          "horn", [ "cor" ]; "trumpet", [ "trompette" ]; "trombone", [ "trombone" ]; "tuba", [ "tuba" ]; "timpani", [ "timbale" ]; "vibraphone", [ "vibraphone" ]
          "marimba", [ "marimba" ]; "xylophone", [ "xylophone" ]; "glockenspiel", [ "glockenspiel" ]; "harp", [ "harpe" ]; "guitar", [ "guitare" ]; "choir", [ "choeur" ]
          "accordion", [ "accordeon" ]; "synth", [ "synthe" ]; "saw", [ "synthe" ]; "pad", [ "synthe" ]; "glass", [ "synthe" ] ]
let private nommables = motsDesSons |> Map.toList |> List.collect snd |> set |> Set.union (familles |> Map.toList |> List.map fst |> set)
let private duSon (son: string) = son.Split '-' |> List.ofArray |> List.collect (fun w -> motsDesSons.TryFind w |> Option.defaultValue [])

/// Mots des noms de voix qui ne sont pas des instruments.
let private precisions = set (mots' "main gauche droite basse continue jouee joue principal solo con sordini bemol grave tenu chant")
let private duNom (nom: string) =
    (Doctor.normaliser nom).Split(' ', StringSplitOptions.RemoveEmptyEntries) |> List.ofArray |> List.filter (fun w -> w.Length >= 3) |> List.map singulier' |> List.filter (precisions.Contains >> not)

/// Les instruments d'un morceau. `sons` : ceux d'un arrangement, voix → son (vide : le morceau de la banque).
let instrumentsJoues (sons: Map<string, string>) (m: Doctor.Mouvement) : string list =
    match m.Descriptif |> Option.map (fun t -> t.TryGetValue "voices") with
    | Some(true, (:? Tomlyn.Model.TomlTableArray as voix)) ->
        [ for v in voix do
            let texte cle = match v.TryGetValue cle with | true, (:? string as s) -> s | _ -> ""
            let joue voix = match sons.TryFind voix with Some son -> duSon son | None -> duNom (texte "instrument")
            yield! joue (texte "track")
            if v.ContainsKey "solo" then yield! joue (Instrumentation.nomSolo (texte "track")) ]
        |> List.distinct
    | _ -> []

/// Ce que la banque sait nommer. À refaire quand elle change.
type Vocabulaire(mouvements: Doctor.Mouvement list) =
    let nomDe (m: Doctor.Mouvement) = (Doctor.normaliser m.Compositeur).Trim().Split ' ' |> Array.last
    let fiches =
        mouvements |> List.map (fun m ->
            let segments = m.Titre.Split([| '—'; '('; ')'; ':'; ','; '.'; '–' |]) |> List.ofArray |> List.map (fun s -> (Doctor.normaliser s).Trim())
            let sansArticle (s: string) =
                [ "les "; "le "; "la "; "l " ] |> List.tryFind s.StartsWith |> Option.map (fun a -> s.Substring a.Length) |> Option.defaultValue s
            let expressions = segments |> List.map sansArticle |> List.filter (fun s -> Meaning.mots s |> List.filter (fun w -> w.Length > 2) |> List.length >= 2)
            let mots = Meaning.mots m.Titre |> List.filter (fun w -> w.Length >= 3 && Seq.forall Char.IsLetter w && w <> "non")   // « ma non troppo »
            let rares, courants = mots |> List.partition (fun w -> w.Length >= 5 && not (ordinaires.Contains w) && not (Meaning.connu w && not (w = "printemps")))
            { Mouvement = m; Compositeur = nomDe m; Expressions = expressions; Rares = rares; Courants = courants
              Instruments = instrumentsJoues Map.empty m
              Caractere = m.Descriptif |> Option.map (fun t -> Doctor.normaliser (String.Join(" ", Doctor.motsDe t "tags"))) |> Option.defaultValue ""
              Passages = Doctor.passagesDe m |> List.filter (fun p -> p.Debut.IsSome && p.Fin.IsSome) })
    let compositeurs = fiches |> List.map (fun f -> f.Compositeur) |> List.distinct
    // mots clés des descriptifs, d'un seul mot : « chasse », « neige »
    let etiquettes =
        fiches |> List.collect (fun f -> (f.Passages |> List.collect (fun p -> p.Tags)) @ (f.Mouvement.Descriptif |> Option.map (fun t -> Doctor.motsDe t "tags") |> Option.defaultValue []))
        |> List.map (fun t -> (Doctor.normaliser t).Trim()) |> List.filter (fun t -> t.Length >= 4 && not (t.Contains ' ')) |> List.map singulier |> set

    /// Ce qu'évoque un texte, sans regarder s'il le veut ou le refuse.
    let analyser (message: string) (arrangeurs: string list) : Ecoute =
        let brut = Doctor.normaliser (String.Join(" ", mots' message |> Array.filter (fun m -> not (m.Contains "://"))))
        // sans les pseudos interpellés : « @orage salut »
        let sansPseudos = Doctor.normaliser (String.Join(" ", mots' message |> Array.filter (fun m -> not (m.StartsWith '@' || m.Contains "://"))))
        let texte = tournures |> List.fold (fun (t: string) x -> t.Replace(" " + x + " ", " ")) sansPseudos
        let ecrits = texte.Split(' ', StringSplitOptions.RemoveEmptyEntries)
        let version =
            if [ "version"; "versions"; "arrangement"; "arrangements"; "arrange"; "remix" ] |> List.exists (contient brut) then
                arrangeurs |> List.tryFind (fun a -> let n = (Doctor.normaliser a).Trim() in n <> "" && [ "de "; "d "; "par " ] |> List.exists (fun p -> contient brut (p + n)))
            else None
        let nommes = compositeurs |> List.filter (fun c -> ecrits |> Array.exists (semblable c))
        let duCompositeur (f: Fiche) = nommes.IsEmpty || List.contains f.Compositeur nommes
        // un titre : une expression entière, un mot rare, ou un mot courant près du nom du compositeur
        let ete = [ "l ete"; "cet ete"; "en ete"; "d ete" ] |> List.exists (contient texte)
        let motsTitre (f: Fiche) =
            let e = f.Expressions |> List.filter (contient texte)
            let r = f.Rares |> List.filter (fun w -> ecrits |> Array.exists (semblableTitre w))
            let c = if nommes.IsEmpty then [] else f.Courants |> List.filter (fun w -> w <> "ete" && ecrits |> Array.exists (fun x -> singulier x = singulier w))
            let s = if ete && List.contains "ete" f.Courants then [ "ete" ] else []
            // le plus précis suffit
            if not e.IsEmpty then e else r @ c @ s
        // « clair de lune de Beethoven » : le titre l'emporte sur un compositeur qui n'est pas le sien
        let titres =
            let parmi l = l |> List.choose (fun f -> match motsTitre f with [] -> None | l -> Some(f, l))
            match parmi (fiches |> List.filter duCompositeur) with
            | [] when not nommes.IsEmpty -> parmi (fiches |> List.map (fun f -> { f with Courants = [] }))
            | l -> l
        // les morceaux qui répondent au plus de mots : « l'hiver, largo » n'en garde qu'un ; puis le numéro, « gymnopédie 2 »
        let titres =
            if titres.IsEmpty then []
            else
                let expr = titres |> List.filter (fun (f, l) -> l |> List.exists (fun w -> List.contains w f.Expressions))
                let titres = if expr.IsEmpty then titres else expr
                let plus = titres |> List.map (fun (_, l) -> l.Length) |> List.max
                let titres = titres |> List.filter (fun (_, l) -> l.Length = plus)
                let numeros = ecrits |> Array.filter (fun w -> w.Length <= 2 && Seq.forall Char.IsDigit w)
                match titres |> List.filter (fun (f, _) -> let t = Doctor.normaliser f.Mouvement.Titre in numeros |> Array.exists (fun n -> contient t ("n " + n))) with
                | [] -> titres
                | l -> l
        let dansTitre = titres |> List.collect snd |> List.collect (fun e -> e.Split ' ' |> List.ofArray) |> List.map singulier |> set
        let sens =
            ecrits |> List.ofArray |> List.distinct |> List.filter (fun w ->
                w.Length >= 4 && not (banals.Contains w || banals.Contains(singulier w)) && not (dansTitre.Contains(singulier w))
                && (Meaning.connu w || Meaning.connu (singulier w) || etiquettes.Contains(singulier w)))
        let passages (liste: Fiche list) =
            let avec (tousLesMots: bool) =
                liste |> List.choose (fun f ->
                    let bon (p: Doctor.Passage) = if tousLesMots then sens |> List.forall (Meaning.dit p.Texte) else sens |> List.exists (Meaning.dit p.Texte)
                    match f.Passages |> List.filter bon with
                    | [] -> None
                    | l -> Some(f.Mouvement, l))
            if sens.IsEmpty then [] else (match avec true with [] -> avec false | l -> l)
        let entiers l = l |> List.map (fun (f: Fiche) -> f.Mouvement, [])
        let evoques = if titres.IsEmpty then (if nommes.IsEmpty then [] else fiches |> List.filter duCompositeur) else titres |> List.map fst
        begin
            match version with
            | Some a -> Envie { Nature = Version; Mots = [ a ]; Choix = entiers evoques; Auteur = a }
            | None ->
                if not titres.IsEmpty then
                    // un mot de sens précise l'endroit : « l'orage du Printemps »
                    let precis = passages (titres |> List.map fst)
                    Envie { Nature = Titre; Mots = (titres |> List.collect snd |> List.distinct) @ (nommes |> List.filter (fun c -> titres |> List.exists (fun (f, _) -> f.Compositeur = c))) @ (if precis.IsEmpty then [] else sens)
                            Choix = (if precis.IsEmpty then entiers (List.map fst titres) else precis); Auteur = "" }
                elif not nommes.IsEmpty then
                    let precis = passages evoques
                    Envie { Nature = Compositeur; Mots = nommes @ (if precis.IsEmpty then [] else sens)
                            Choix = (if precis.IsEmpty then entiers evoques else precis); Auteur = "" }
                else
                    match passages fiches with
                    | [] ->
                        if demandes |> List.exists (contient texte) then
                            match Meaning.mots texte |> List.filter (fun w -> w.Length >= 4 && Seq.forall Char.IsLetter w && not (List.contains w demandes) && not (ordinaires.Contains w)) with
                            | [] -> Rien
                            | l -> Inconnu(List.truncate 5 l)
                        else Rien
                    | l -> Envie { Nature = Sens; Mots = sens; Choix = l; Auteur = "" }
        end

    /// Ce que refuse ce bout de phrase ; None : rien de connu.
    let refuser (texte: string) : Refus option =
        let ecrits = (Doctor.normaliser texte).Split(' ', StringSplitOptions.RemoveEmptyEntries) |> List.ofArray
        let instruments =
            ecrits |> List.map singulier' |> List.distinct |> List.choose (fun w ->
                let vises = familles.TryFind w |> Option.defaultValue [ w ]
                if nommables.Contains w || fiches |> List.exists (fun f -> f.Instruments |> List.exists (fun i -> List.contains i vises)) then Some(w, vises) else None)
        let reste = String.Join(" ", ecrits |> List.filter (fun w -> not (instruments |> List.exists (fun (i, _) -> i = singulier' w))))
        let mots, morceaux, passage =
            match analyser reste [] with
            | Envie s when s.Nature = Sens ->
                s.Mots, fiches |> List.filter (fun f -> s.Mots |> List.exists (Meaning.dit f.Caractere)) |> List.map (fun f -> f.Mouvement),
                (fun (p: Doctor.Passage) -> s.Mots |> List.exists (Meaning.dit p.Texte))
            | Envie s -> s.Mots, List.map fst s.Choix, (fun _ -> false)
            | _ -> [], [], (fun _ -> false)
        match List.map fst instruments @ mots with
        | [] -> None
        | dits -> Some { Dits = dits; Instruments = instruments |> List.collect snd |> List.distinct; Morceaux = morceaux |> List.distinctBy (fun m -> m.Mid); Passage = passage }

    let reunirRefus (l: Refus list) =
        match l with
        | [] -> None
        | l ->
            Some { Dits = l |> List.collect (fun r -> r.Dits) |> List.distinct; Instruments = l |> List.collect (fun r -> r.Instruments) |> List.distinct
                   Morceaux = l |> List.collect (fun r -> r.Morceaux) |> List.distinctBy (fun m -> m.Mid)
                   Passage = fun p -> l |> List.exists (fun r -> r.Passage p) }

    let propositions (message: string) =
        message.Split([| ','; ';'; '!'; '?'; '\n' |], StringSplitOptions.RemoveEmptyEntries) |> List.ofArray |> List.collect (fun p -> p.Split ". " |> List.ofArray)
        |> List.map (fun p -> tournures |> List.fold (fun (t: string) x -> t.Replace(" " + x + " ", " ")) (Doctor.normaliser p))
    // la première de ces expressions dans le texte : ce qui la précède, ce qui la suit
    let couper (expressions: string list) (t: string) =
        expressions |> List.choose (fun e -> match t.IndexOf(" " + e + " ") with -1 -> None | i -> Some(i, -e.Length, e)) |> List.sort |> List.tryHead
        |> Option.map (fun (i, _, e) -> t.Substring(0, i) + " ", t.Substring(i + e.Length + 1))

    /// Parmi ces mots clés d'arrangements, ceux qu'une phrase dit, et qu'elle ne refuse pas (« pas de cirque », « le cirque c'est nul »). Le mot
    /// entier, de quatre lettres au moins, sauf les mots de tous les jours.
    member _.MotsCles(message: string, connus: string list) : string list =
        let rec voulu (t: string) =
            if faussesNegations |> List.exists (contient t) then t
            else
                match couper negations t with
                | None -> t
                | Some(avant, apres) -> avant + (match couper reprises apres with Some(_, suite) -> voulu suite | None -> " ")
        let sansPseudos = String.Join(" ", mots' message |> Array.filter (fun m -> not (m.StartsWith '@' || m.Contains "://")))
        let dits =
            propositions sansPseudos |> List.filter (fun p -> not (avis |> List.exists (contient p)) || faussesNegations |> List.exists (contient p))
            |> List.map (fun p -> " " + String.Join(" ", (voulu p).Split(' ', StringSplitOptions.RemoveEmptyEntries) |> Array.map singulier) + " ")
        connus |> List.distinct |> List.filter (fun k ->
            let mots = (Doctor.normaliser k).Split(' ', StringSplitOptions.RemoveEmptyEntries)
            let courant (w: string) = w.Length < 4 || [ quotidiens; banals; ordinaires ] |> List.exists (fun l -> l.Contains w || l.Contains(singulier w))
            mots.Length > 0 && not (Array.forall courant mots) && dits |> List.exists (fun d -> contient d (String.Join(" ", mots |> Array.map singulier))))

    /// Sépare ce qu'une phrase demande de ce qu'elle refuse : « triste sans piano » → « triste », et le piano refusé.
    member _.Separer(message: string) : string * Refus option =
        let rec lire (t: string) : string list * Refus list =
            let faux = faussesNegations |> List.exists (contient t)
            match (if faux then None else couper negations t) with
            | None -> [ t ], []
            | Some(avant, apres) ->
                let refuse, suite = match couper (reprises @ negations) apres with Some(r, _) -> r, apres.Substring(r.Length - 1) | None -> apres, ""
                let suite = match couper reprises suite with Some(x, s) when x.Trim() = "" -> s | _ -> suite
                let v, n = if suite.Trim() = "" then [], [] else lire suite
                match refuser refuse with
                | Some r -> avant :: v, r :: n
                | None when avis |> List.exists (contient t) -> [ t ], n     // « vivaldi j'aime pas »
                | None -> avant :: refuse :: v, n
        // « non pas beethoven » : sans « de », seulement devant un mot que la banque connaît (« pas grave » : non)
        let nomme (w: string) =
            w.Length >= 4 && (nommables.Contains(singulier' w) || (match analyser w [] with Envie _ -> true | _ -> false))
        let completer (p: string) =
            let rec suivre = function
                | "pas" :: ("trop" | "tres" | "si" | "aussi" | "vraiment") :: w :: reste when nomme w -> "pas" :: "de" :: w :: suivre reste
                | "pas" :: w :: reste when nomme w -> "pas" :: "de" :: w :: suivre reste
                | w :: reste -> w :: suivre reste
                | [] -> []
            " " + String.Join(" ", p.Split(' ', StringSplitOptions.RemoveEmptyEntries) |> List.ofArray |> suivre) + " "
        let lus = propositions message |> List.map completer |> List.map (fun p ->
            let voulus, refus = lire p
            let voulu = String.Join(" ", voulus)
            // un avis sur la phrase, quand rien n'a été refusé expressément
            if refus.IsEmpty && avis |> List.exists (contient p) && not (faussesNegations |> List.exists (contient p)) then
                match refuser voulu with
                | Some r -> "", [ r ], false
                | None -> "", [], true
            else voulu, refus, false)
        let voulu = String.Join(" ", lus |> List.map (fun (v, _, _) -> v))
        let refus = lus |> List.collect (fun (_, r, _) -> r)
        // « clair de lune, bof c'est nul » : l'avis porte sur ce qui précède
        if refus.IsEmpty && lus |> List.exists (fun (_, _, orphelin) -> orphelin) then "", refuser voulu
        elif refus.IsEmpty then message, None
        else voulu, reunirRefus refus

    /// `arrangeurs` : ceux dont on peut demander « la version ».
    member this.Ecouter(message: string, arrangeurs: string list) : Ecoute =
        let message = String.Join(" ", mots' message |> Array.filter (fun m -> not (m.Contains "://")))
        match this.Separer message with
        | voulu, None -> analyser voulu arrangeurs
        | voulu, Some r ->
            match analyser voulu arrangeurs with
            | Envie s ->
                match s.Choix |> List.choose (fun (m, p) -> Vocabulaire.Garder(r, Map.empty, m, p)) with
                | [] when s.Nature <> Version -> Rejet r
                | l -> Envie { s with Choix = l; Mots = s.Mots @ ("sans" :: r.Dits) }
            | _ -> Rejet r

    /// Ce qui reste d'un morceau et de ses passages après un refus ; None : rien. `sons` : ceux d'un arrangement (vide : l'original).
    static member Garder(r: Refus, sons: Map<string, string>, m: Doctor.Mouvement, passages: Doctor.Passage list) =
        if r.Morceaux |> List.exists (fun x -> x.Mid = m.Mid) then None
        elif not r.Instruments.IsEmpty && instrumentsJoues sons m |> List.exists (fun i -> List.contains i r.Instruments) then None
        else
            match passages, passages |> List.filter (r.Passage >> not) with
            | _ :: _, [] -> None
            | _, l -> Some(m, l)

    /// Une demande réduite aux mots qui trouvent quelque chose ensemble : un mot inconnu ne fait pas tout ignorer. "" : rien n'est reconnu.
    /// `trouve` : ces mots donnent-ils quelque chose ?
    member _.Comprendre(demande: string, trouve: string -> bool) : string =
        let ecoute = analyser demande []
        if trouve demande then demande
        else
            let reunir (mots: string list) =
                // ajoutés un à un, dans l'ordre : chacun reste s'il s'accorde avec les précédents
                mots |> List.fold (fun garde w -> if trouve (String.Join(" ", garde @ [ w ])) then garde @ [ w ] else garde) []
            let numeros = Meaning.mots demande |> List.filter (Seq.forall Char.IsDigit)
            match ecoute with
            | Envie s when trouve (String.Join(" ", s.Mots)) -> String.Join(" ", s.Mots @ (reunir (s.Mots @ numeros) |> List.filter (fun w -> List.contains w numeros)))
            | Envie s -> String.Join(" ", reunir s.Mots)
            | _ -> String.Join(" ", reunir (Meaning.mots demande |> List.filter (fun w -> w.Length >= 4)))
