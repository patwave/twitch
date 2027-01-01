/// Trouver quoi jouer d'après des mots, qui se cumulent pour préciser : « chasse », « vivaldi chasse », « automne mort ».
/// Un mot se cherche dans ce que raconte un passage (ses mots clés, son intention, ses vers) et dans son contexte (le
/// morceau, l'œuvre, le compositeur). Règles (PLAN.md, « Jouer un passage par son sens ») :
/// - tous les mots désignent un morceau (titre, compositeur…) : le morceau entier ;
/// - sinon, les passages où chaque mot se trouve, dont un au moins dans le passage lui-même ;
/// - un style (styles.toml) : ses morceaux et ceux des styles qui en viennent ; d'autres mots précisent (« baroque triste »). Un mot de sens
///   connu reste un sens : « romantique » veut dire l'amour, l'époque se dit « romantisme » ;
/// - à défaut, une région du monde (« brésil ») ;
/// - rien : on recommence avec les seuls mots reconnus (Listening.Vocabulaire.Comprendre) ; toujours rien, la musique enchaîne normalement.
module Banque.Meaning

open System
open System.IO

/// Mots des spectateurs → ceux des descriptifs. Un mot vaut par son début : « joie » trouve « joies », « chass » trouve
/// « chasse » et « chasseurs ». Trois lettres au plus : le mot entier.
let private synonymes =
    [ "triste tristesse deprime pleurer larmes chagrin malheureux", "melancoli nostalgi plainte lamento desillusion tristesse"
      "joyeux joyeuse joie content contente heureux heureuse gai gaie gaiete", "joie fete bonheur plaisir"
      "calme zen relax detente paisible tranquille repos cool", "calme apaisement serenite douceur"
      "doux douce tendre", "douceur tendresse"
      "dormir dodo sieste", "sommeil berceuse endormissement"
      "peur angoisse angoissant effrayant flippant horreur", "peur menace tension mystere"
      "sombre noir", "sombre ombre gravite nuit"
      "colere enerve rage violent violente bagarre", "colere fureur violence fracas"
      "amour amoureux amoureuse romantique calin", "amour tendresse passion desir"
      "drole rigolo rigolote marrant marrante rire blague", "humour malice ironie"
      "epique heroique puissant puissante", "eclat triomphe puissance fierte force"
      "rapide vite speed", "virtuosite vivacite vitesse galop course"
      "lent lente", "lenteur"
      "orage tempete tonnerre eclair eclairs", "orage tempete tonnerre foudre eclairs"
      "froid neige glace", "froid neige glace gel grelottement"
      "chaud chaleur canicule", "chaleur soleil langueur"
      "oiseau oiseaux", "oiseaux coucou tourterelle chardonneret"
      "danse danser danser", "danse valse"
      "fete soiree", "fete danse ivresse toast"
      "reve rever reveur reveuse", "reve reverie"
      "nuit lune", "nuit lune"
      "mystere mysterieux mysterieuse etrange bizarre", "mystere"
      "guerre bataille combat militaire", "soldat fanfare guerre marche" ]
    |> List.collect (fun (dits, ecrits) -> dits.Split ' ' |> List.ofArray |> List.map (fun d -> d, List.ofArray (ecrits.Split ' ')))
    |> Map.ofList

/// Mots sans portée : ils ne doivent rien empêcher de trouver.
let private vides =
    set (("de du des d la le les l un une au aux a en et ou avec dans sur pour par qui que ce cette moi je tu joue jouer jouez mets mettre veux "
         + "passage passages morceau morceaux musique quelque chose truc trucs genre plus tres bien peu fait faire svp stp merci the of and play something").Split(' '))

/// Un mot demandé et ses formes à chercher.
let private formes (mot: string) =
    let singulier = if mot.Length > 4 && (mot.EndsWith 's' || mot.EndsWith 'x') then mot.Substring(0, mot.Length - 1) else mot
    let autres = synonymes.TryFind mot |> Option.orElse (synonymes.TryFind singulier) |> Option.defaultValue []
    singulier :: autres

/// Un mot de spectateur dont on connaît le sens.
let connu (mot: string) = synonymes.ContainsKey mot

let private present (texte: string) (mot: string) =
    texte.Contains(if mot.Length <= 3 then " " + mot + " " else " " + mot)

/// Les mots qui comptent dans une demande.
let mots (demande: string) =
    (Doctor.normaliser demande).Split(' ', StringSplitOptions.RemoveEmptyEntries) |> List.ofArray |> List.filter (vides.Contains >> not) |> List.distinct

/// Ce mot, ou un de ses synonymes, est dans ce texte (normalisé par Doctor.normaliser) ; `exact` : le mot lui-même.
let dit (texte: string) (mot: string) = formes mot |> List.exists (present texte)
let ditExact (texte: string) (mot: string) = present texte (formes mot).Head

/// Ce qui désigne un morceau : titre, œuvre, compositeur, catalogue, nom de fichier.
let identite (m: Doctor.Mouvement) =
    let catalogue = m.Descriptif |> Option.map (fun t -> Doctor.texteDe t "catalog") |> Option.defaultValue ""
    Doctor.normaliser (String.Join(" ", [ m.Titre; m.Oeuvre.Nom; m.Compositeur; catalogue; Path.GetFileNameWithoutExtension m.Mid ]))

/// Son caractère général : les mots clés du morceau entier.
let private caractere (m: Doctor.Mouvement) =
    m.Descriptif |> Option.map (fun t -> Doctor.normaliser (String.Join(" ", Doctor.motsDe t "tags"))) |> Option.defaultValue ""

type Trouve =
    | Rien
    | Morceaux of Doctor.Mouvement list
    | Passages of (Doctor.Mouvement * Doctor.Passage) list

let private auSingulier (texte: string) =
    " " + String.Join(" ", texte.Split(' ', StringSplitOptions.RemoveEmptyEntries) |> Array.map (fun w -> if w.Length > 4 && (w.EndsWith 's' || w.EndsWith 'x') then w.Substring(0, w.Length - 1) else w)) + " "

/// Les expressions de `connues` que dit ce texte, la plus longue d'abord (« acid house » avant « house »), et ce qui reste du texte.
let private extraire (connues: string list) (texte: string) =
    ((([]: string list), auSingulier (Doctor.normaliser texte)), connues |> List.sortByDescending (fun e -> e.Length))
    ||> List.fold (fun (dites, t) e -> if t.Contains e then e :: dites, t.Replace(e, " ") else dites, t)

let rec chercher (mouvements: Doctor.Mouvement list) (demande: string) =
    let nommes (noms: Styles.Style -> string list) (m: Doctor.Mouvement) = m.Styles |> List.collect noms |> List.map (Doctor.normaliser >> auSingulier) |> List.distinct
    /// Les morceaux que désignent toutes les expressions dites, et le reste de la demande.
    let parStyle noms =
        let fiches = mouvements |> List.map (fun m -> m, nommes noms m)
        let connues = fiches |> List.collect snd |> List.distinct |> List.filter (fun e -> not (synonymes.ContainsKey(e.Trim())))
        match extraire connues demande with
        | [], _ -> None
        | dites, reste -> Some(fiches |> List.filter (fun (_, l) -> dites |> List.forall (fun e -> List.contains e l)) |> List.map fst, reste)
    let duStyle () =
        match parStyle Styles.noms with
        | Some(l, reste) when not l.IsEmpty -> if (mots reste).IsEmpty then Morceaux l else chercher l reste
        | _ -> Rien
    let deLaRegion () =
        match parStyle (fun s -> s.Region) with
        | Some(l, reste) when not l.IsEmpty && (mots reste).IsEmpty -> Morceaux l
        | _ -> Rien
    let mots = mots demande
    if mots.IsEmpty then Rien
    else
        // un nom de fichier exact, sinon les mots du titre ; un mot de sens connu (« danse », « nuit ») vise les passages, même dans un titre
        let exact = mouvements |> List.filter (fun m -> Path.GetFileNameWithoutExtension m.Mid = demande.Trim())
        let designes =
            if not exact.IsEmpty then exact
            elif mots |> List.forall synonymes.ContainsKey then []
            else mouvements |> List.filter (fun m -> let i = identite m in mots |> List.forall (ditExact i))
        let styles = if designes.IsEmpty then duStyle () else Rien
        if not designes.IsEmpty then Morceaux designes
        elif styles <> Rien then styles
        else
            let passages =
                [ for m in mouvements do
                    let contexte = identite m
                    let general = caractere m
                    for p in Doctor.passagesDe m do
                        if p.Debut.IsSome && p.Fin.IsSome
                           && mots |> List.exists (dit p.Texte)
                           && mots |> List.forall (fun w -> dit p.Texte w || ditExact contexte w || dit general w) then yield m, p ]
            if not passages.IsEmpty then Passages passages
            else
                match mouvements |> List.filter (fun m -> let t = identite m + caractere m in mots |> List.forall (dit t)) with
                | [] -> deLaRegion ()
                | l -> Morceaux l

/// Un passage plus court se prolonge avec les suivants du même morceau, ou à la fin du morceau avec les précédents (secondes).
let dureeMin = 20.0

/// Mesures à jouer pour ce passage (première, dernière) et leur durée, dans le fichier joué.
let etendue (fichier: string) (m: Doctor.Mouvement) (p: Doctor.Passage) =
    let f = Midi.lire fichier
    let debuts, carte = Excerpt.barStarts fichier f, Midi.carteTempo f
    let secondes t = Midi.secondes f.Division carte t
    let finMusique = f.Pistes |> List.collect (fun p -> fst (Midi.notes p)) |> List.fold (fun a n -> max a n.Fin) 0
    let duree a b = secondes (debuts.TryFind(b + 1) |> Option.defaultValue finMusique) - secondes debuts[a]
    let premiere = p.Debut.Value
    if not (debuts.ContainsKey premiere) then failwithf "%s: no bar %d" m.Titre premiere
    let suivants = Doctor.passagesDe m |> List.filter (fun q -> q.Fin.IsSome && q.Fin.Value > p.Fin.Value) |> List.sortBy (fun q -> q.Fin.Value)
    let rec allonger derniere = function
        | (q: Doctor.Passage) :: reste when duree premiere derniere < dureeMin -> allonger q.Fin.Value reste
        | _ -> derniere
    let derniere = allonger p.Fin.Value suivants
    let precedents = Doctor.passagesDe m |> List.choose (fun q -> q.Debut) |> List.filter (fun d -> d < premiere && debuts.ContainsKey d) |> List.sortDescending
    let rec reculer premiere = function
        | d :: reste when duree premiere derniere < dureeMin -> reculer d reste
        | _ -> premiere
    let premiere = reculer premiere precedents
    premiere, derniere, duree premiere derniere
