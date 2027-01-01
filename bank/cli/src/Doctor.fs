/// Ce que la banque sait de chaque mouvement (descriptif, durée, état), la recherche par mots-clés,
/// et le diagnostic de la banque (bank doctor).
module Banque.Doctor

open System
open System.IO
open Tomlyn.Model
open Banque.Lieux

type Mouvement =
    { Numero: int
      Oeuvre: Oeuvre
      Mid: string
      Titre: string
      Compositeur: string      // champ composer du descriptif, "" s'il manque
      DeCote: bool             // hold = true : ni joué ni demandé, tant qu'on ne le reprend pas
      Manque: string           // ce qui empêche de le jouer ou de le demander (en anglais, comme le dock) ; "" : il est prêt
      Orchestrateurs: string list // qui a fait l'orchestration par défaut (orchestrated_by), vide si personne n'a signé
      Duree: float
      Styles: Styles.Style list // les siens, puis ceux dont ils viennent (styles.toml)
      Texte: string            // tout le texte du descriptif, normalisé, pour la recherche
      Descriptif: TomlTable option }
    /// Prêt : la musique de fond le joue et le chat peut le demander.
    member m.Pret = m.Manque = ""
    /// Pour les listes : ready, held, ou incomplete.
    member m.Statut = if m.Pret then "ready" elif m.DeCote then "held" else "incomplete"

let normaliser (s: string) =
    let d = s.ToLowerInvariant().Normalize(Text.NormalizationForm.FormD)
    let sb = Text.StringBuilder()
    for ch in d do
        match Globalization.CharUnicodeInfo.GetUnicodeCategory ch with
        | Globalization.UnicodeCategory.NonSpacingMark -> ()
        | _ -> sb.Append(if Char.IsLetterOrDigit ch then ch else ' ') |> ignore
    " " + Text.RegularExpressions.Regex.Replace(sb.ToString(), " +", " ").Trim() + " "

/// Toutes les chaînes d'une table TOML, récursivement (titres, tags, description, sonnet…).
let rec private chaines (v: obj) : string seq =
    seq {
        match v with
        | :? string as s -> yield s
        | :? TomlTable as t -> for kv in t do yield! chaines kv.Value
        | :? TomlTableArray as a -> for t in a do yield! chaines t
        | :? TomlArray as a -> for x in a do yield! chaines x
        | _ -> ()
    }

let private chaine (t: TomlTable) cle =
    match t.TryGetValue cle with
    | true, (:? string as s) -> s
    | _ -> ""

/// Clé de classement : compositeur (nom de famille), catalogue en ordre naturel (Op. 8 n° 2 avant
/// n° 10), puis numéro de mouvement. Le dossier du haut n'y entre pas.
let private cleDeClassement (o: Oeuvre) (m: string) (toml: TomlTable option) =
    let naturel (s: string) = Text.RegularExpressions.Regex.Replace(s, @"\d+", fun x -> x.Value.PadLeft(8, '0'))
    let compositeur = toml |> Option.map (fun t -> chaine t "composer") |> Option.defaultValue ""
    let nom = compositeur.Split(' ', StringSplitOptions.RemoveEmptyEntries) |> Array.tryLast |> Option.defaultValue ""
    let catalogue = toml |> Option.map (fun t -> chaine t "catalog") |> Option.defaultValue ""
    let numero =
        match toml |> Option.map (fun t -> t.TryGetValue "movement") with
        | Some(true, (:? int64 as n)) -> int n
        | _ -> Int32.MaxValue
    normaliser nom, normaliser compositeur, naturel catalogue, numero, naturel (Path.GetFileName o.Dossier), Path.GetFileName m

/// Une liste de chaînes du descriptif ; vide si elle manque.
let private liste (t: TomlTable) cle =
    match t.TryGetValue cle with
    | true, (:? TomlArray as a) -> [ for x in a do match x with :? string as s -> yield s | _ -> () ]
    | _ -> []

let mutable private sonsLus: (string * DateTime * Set<string>) option = None
/// Les noms des sons du catalogue, relus quand instrumentation.toml change ; vide s'il manque.
let private sonsConnus (racine: string) =
    let c = Path.Combine(racine, "instrumentation.toml")
    if not (File.Exists c) then Set.empty
    else
        let quand = File.GetLastWriteTimeUtc c
        match sonsLus with
        | Some(f, q, s) when f = c && q = quand -> s
        | _ ->
            let s = match Tomlyn.Toml.ToModel(File.ReadAllText c).TryGetValue "sounds" with | true, (:? TomlTable as t) -> t.Keys |> Set.ofSeq | _ -> Set.empty
            sonsLus <- Some(c, quand, s)
            s

/// Ce qui manque dans un descriptif pour que le morceau soit joué : des droits notés, et un son connu pour chaque voix.
let private manquesDuDescriptif (sons: Set<string>) (t: TomlTable) =
    [ match t.TryGetValue "rights" with
      | true, (:? TomlTable as r) when (chaine r "sequence_license").Trim() <> "" -> ()
      | _ -> yield "no license noted ([rights] sequence_license)"
      match t.TryGetValue "voices" with
      | true, (:? TomlTableArray as voix) ->
        for v in voix do
            match chaine v "sound" with
            | "" -> yield sprintf "voice %s has no sound" (chaine v "track")
            | s when not (sons.Contains s) -> yield sprintf "sound \"%s\" missing from instrumentation.toml" s
            | _ -> ()
      | _ -> yield "description without [[voices]]" ]

/// Tous les mouvements de la banque, numérotés dans l'ordre du catalogue (voir cleDeClassement).
let mouvementsDe (racine: string) =
    let catalogue = Styles.catalogue racine
    let sons = sonsConnus racine
    oeuvres racine
    |> List.collect (fun o -> mouvements o |> List.map (fun m -> o, m))
    |> List.map (fun (o, m) ->
        let d = descriptif m
        let toml = if File.Exists d then Some(Tomlyn.Toml.ToModel(File.ReadAllText d)) else None
        cleDeClassement o m toml, (o, m, toml))
    |> List.sortBy fst
    |> List.mapi (fun i (_, (o, m, toml)) ->
        let titre = toml |> Option.map (fun t -> chaine t "title") |> Option.filter ((<>) "") |> Option.defaultValue (Path.GetFileNameWithoutExtension m)
        let compositeur = toml |> Option.map (fun t -> chaine t "composer") |> Option.defaultValue ""
        let joue = joue m
        let styles =
            toml |> Option.map (fun t -> Styles.lignee catalogue (liste t "styles")) |> Option.defaultValue []
        let deCote = match toml |> Option.map (fun t -> t.TryGetValue "hold") with Some(true, (:? bool as b)) -> b | _ -> false
        let manque =
            if deCote then "on hold"
            elif not (File.Exists joue) then "no played version yet: bank run"
            else match toml with None -> "no description (.toml)" | Some t -> manquesDuDescriptif sons t |> List.tryHead |> Option.defaultValue ""
        let duree = Etapes.duree (if File.Exists joue then joue else m)
        let texte =
            normaliser (String.Join(" ", [ yield sansHaut o.Nom; yield Path.GetFileNameWithoutExtension m
                                           for s in styles do
                                               yield! Styles.noms s
                                               yield! s.Region
                                           match toml with Some t -> yield! chaines t | None -> () ]))
        { Numero = i + 1; Oeuvre = o; Mid = m; Titre = titre; Compositeur = compositeur; DeCote = deCote; Manque = manque
          Orchestrateurs = (toml |> Option.map (fun t -> liste t "orchestrated_by") |> Option.defaultValue [])
          Duree = duree; Styles = styles; Texte = texte; Descriptif = toml })

/// Place d'un mouvement dans l'arborescence des pages (tree.js). Groupe : l'œuvre, "" si elle n'a qu'un morceau dans la liste ;
/// Court : le titre sans le nom de l'œuvre.
type Rangement = { Mouvement: Mouvement; Compositeur: string; Groupe: string; Court: string }

/// Le compositeur et l'œuvre d'un mouvement, d'après son dossier ; les pièces d'un recueil (Kinderszenen/1, /2…) sont de la même œuvre.
let dossiers (m: Mouvement) =
    match m.Oeuvre.Nom.Split('/') |> List.ofArray with
    | _haut :: compositeur :: oeuvre :: _ -> compositeur, oeuvre
    | l -> List.last l, ""

/// Le chemin d'un mouvement dans la banque, sans le dossier du haut ni son extension : « Vivaldi/Spring/spring-1-allegro ».
let chemin (racine: string) (m: Mouvement) =
    sansHaut (Path.ChangeExtension(Path.GetRelativePath(racine, m.Mid), null).Replace('\\', '/'))

/// Range ces mouvements par compositeur et par œuvre, d'après leurs dossiers (pieces/<compositeur>/<œuvre>/…) ; les noms
/// montrés viennent des descriptifs : le nom le plus fréquent du compositeur, et ce que les titres d'une œuvre ont en commun.
let ranger (ms: Mouvement list) =
    let noms =
        ms |> List.groupBy (dossiers >> fst)
        |> List.map (fun (d, l) -> d, l |> List.map (fun m -> m.Compositeur) |> List.filter ((<>) "") |> List.countBy id |> List.sortByDescending snd |> List.tryHead |> Option.map fst |> Option.defaultValue d)
        |> Map.ofList
    let commun (titres: string list) =
        let debut = titres |> List.reduce (fun a b -> a.Substring(0, Seq.zip a b |> Seq.takeWhile (fun (x, y) -> x = y) |> Seq.length))
        match [ " — "; ", "; " n°" ] |> List.map (fun s -> debut.LastIndexOf(s, StringComparison.Ordinal)) |> List.max with
        | i when i > 0 -> debut.Substring(0, i).TrimEnd(' ', ',')
        | _ -> ""
    let groupes = ms |> List.groupBy dossiers |> List.map (fun (d, l) -> d, (if l.Length < 2 then "" else commun (l |> List.map (fun m -> m.Titre)))) |> Map.ofList
    ms |> List.map (fun m ->
        let groupe = groupes[dossiers m]
        { Mouvement = m; Compositeur = noms[fst (dossiers m)]; Groupe = groupe
          Court = if groupe = "" then m.Titre else m.Titre.Substring(groupe.Length).TrimStart(' ', '—', ',') })

/// En-tête d'un mouvement d'après son descriptif (le .toml à côté du MIDI) : « Compositeur — Titre », le titre
/// seul sans compositeur, le nom du fichier sans descriptif.
let enTete (mid: string) =
    let d = descriptif mid
    let toml = if File.Exists d then (try Some(Tomlyn.Toml.ToModel(File.ReadAllText d)) with _ -> None) else None
    let titre = toml |> Option.map (fun t -> chaine t "title") |> Option.filter ((<>) "") |> Option.defaultValue (Path.GetFileNameWithoutExtension mid)
    match toml |> Option.map (fun t -> chaine t "composer") |> Option.filter ((<>) "") with
    | Some c -> c + " — " + titre
    | None -> titre

/// Mouvements qui contiennent tous les mots (accents et majuscules ignorés).
let chercher (mots: string list) (ms: Mouvement list) =
    let mots = mots |> List.map (fun m -> (normaliser m).Trim()) |> List.filter ((<>) "")
    ms |> List.filter (fun m -> mots |> List.forall (fun w -> m.Texte.Contains(" " + w)))

// ── Lecture du descriptif ───────────────────────────────────────────────────────────────────────

let texteDe (t: TomlTable) cle = chaine t cle

let entierDe (t: TomlTable) cle =
    match t.TryGetValue cle with
    | true, (:? int64 as n) -> Some(int n)
    | _ -> None

let nombreDe (t: TomlTable) cle =
    match t.TryGetValue cle with
    | true, (:? float as x) -> Some x
    | true, (:? int64 as n) -> Some(float n)
    | _ -> None

let motsDe (t: TomlTable) cle =
    match t.TryGetValue cle with
    | true, (:? TomlArray as a) -> [ for x in a do match x with :? string as s -> yield s | _ -> () ]
    | _ -> []

let tableDe (t: TomlTable) cle =
    match t.TryGetValue cle with
    | true, (:? TomlTable as x) -> Some x
    | _ -> None

let tablesDe (t: TomlTable) cle =
    match t.TryGetValue cle with
    | true, (:? TomlTableArray as a) -> List.ofSeq a
    | _ -> []

/// Un passage du descriptif ([[passages]]) : ce que dit la musique entre deux mesures.
type Passage =
    { Rang: int                // 1 = le premier : bank play --passage <rang>
      Marque: string
      Debut: int option
      Fin: int option
      Tags: string list
      Intention: string
      Sonnet: string           // vers du programme attachés au passage (Vivaldi)
      Traduction: string
      Texte: string }          // son texte normalisé, pour la recherche

let passagesDe (m: Mouvement) =
    match m.Descriptif with
    | None -> []
    | Some t ->
        tablesDe t "passages"
        |> List.mapi (fun i p ->
            { Rang = i + 1; Marque = chaine p "mark"; Debut = entierDe p "start"; Fin = entierDe p "end"
              Tags = motsDe p "tags"; Intention = chaine p "intent"
              Sonnet = chaine p "sonnet"; Traduction = chaine p "translation"; Texte = normaliser (String.Join(" ", chaines p)) })

/// Passages d'un mouvement qui contiennent au moins un des mots : où la recherche a trouvé.
let passagesTrouves (mots: string list) (m: Mouvement) =
    let mots = mots |> List.map (fun w -> (normaliser w).Trim()) |> List.filter ((<>) "")
    passagesDe m |> List.filter (fun p -> mots |> List.exists (fun w -> p.Texte.Contains(" " + w)))

/// Mesures « a-b » d'un passage (son rang ou sa marque) ou d'une suite de passages (2-4), et un libellé.
let passageEnMesures (m: Mouvement) (spec: string) =
    let passages = passagesDe m
    if passages.IsEmpty then failwithf "%s: no passages described (bank info %d)" m.Titre m.Numero
    let liste = String.Join(", ", passages |> List.mapi (fun i p -> sprintf "%d%s" (i + 1) (if p.Marque = "" then "" else " (" + p.Marque + ")")))
    let trouver (s: string) =
        match passages |> List.tryFindIndex (fun p -> p.Marque <> "" && String.Equals(p.Marque, s, StringComparison.OrdinalIgnoreCase)) with
        | Some i -> i
        | None ->
            match Int32.TryParse s with
            | true, k when k >= 1 && k <= passages.Length -> k - 1
            | _ -> failwithf "no passage %s (passages: %s)" s liste
    let a, b =
        match spec.Split('-') with
        | [| x; y |] -> trouver x, trouver y
        | _ -> let i = trouver spec in i, i
    if b < a then failwithf "empty range %s (passages: %s)" spec liste
    match passages[a].Debut, passages[b].Fin with
    | Some d, Some f -> sprintf "%d-%d" d f, (if a = b then passages[a].Intention else sprintf "passages %d to %d" (a + 1) (b + 1))
    | _ -> failwithf "passage %s has no start or end bar" spec

// ── Diagnostic ──────────────────────────────────────────────────────────────────────────────────

type Constat = { Grave: bool; Ou: string; Quoi: string }

let diagnostiquer (racine: string) (ms: Mouvement list) =
    let sons = sonsConnus racine
    let styles = Styles.catalogue racine
    [ for KeyValue(id, s) in styles do
        for p in s.Parents do
            if not (styles.ContainsKey p) then yield { Grave = false; Ou = "styles.toml"; Quoi = sprintf "%s: unknown parent \"%s\"" id p }
      for o in oeuvres racine do
        let traces = Empreintes.lire o.Dossier
        match Etapes.etatConstruire racine o traces with
        | Empreintes.AJour -> ()
        | Empreintes.Jamais -> yield { Grave = false; Ou = o.Nom; Quoi = "build never fingerprinted: bank run " + Path.GetFileName o.Dossier }
        | Empreintes.Perime p -> yield { Grave = true; Ou = o.Nom; Quoi = "the score files changed since the piece was built (" + p + "): bank run" }
        | Empreintes.Retouche fs -> yield { Grave = true; Ou = o.Nom; Quoi = "edited by hand since the build: " + String.Join(", ", fs) }
      for m in ms do
        let ou = Path.GetFileNameWithoutExtension m.Mid
        let traces = Empreintes.lire m.Oeuvre.Dossier
        if not (File.Exists(evenements m.Mid)) then yield { Grave = true; Ou = ou; Quoi = "events missing: bank run" }
        match Etapes.etatInterpreter racine m.Mid traces with
        | Empreintes.AJour -> ()
        | Empreintes.Jamais -> yield { Grave = false; Ou = ou; Quoi = "played version never fingerprinted: bank run" }
        | Empreintes.Perime _ when not (File.Exists(joue m.Mid)) -> yield { Grave = true; Ou = ou; Quoi = "no played version yet: bank run" }
        // pas grave : on garde ce qu'on a entendu, une règle changée depuis ne doit pas obliger à tout recalculer
        | Empreintes.Perime _ -> yield { Grave = false; Ou = ou; Quoi = "computed before the score or the interpretation rules last changed; bank run would change some notes" }
        | Empreintes.Retouche fs -> yield { Grave = false; Ou = ou; Quoi = "played version edited by hand: " + String.Join(", ", fs) }
        match m.Descriptif with
        | None -> yield { Grave = true; Ou = ou; Quoi = "no description (.toml)" }
        | Some t ->
            if not styles.IsEmpty then
                match motsDe t "styles" with
                | [] -> yield { Grave = false; Ou = ou; Quoi = "no style" }
                | l -> for s in l do if not (styles.ContainsKey s) then yield { Grave = false; Ou = ou; Quoi = sprintf "style \"%s\" missing from styles.toml" s }
            for quoi in manquesDuDescriptif sons t do yield { Grave = true; Ou = ou; Quoi = quoi }
            match t.TryGetValue "to_listen" with
            | true, (:? TomlTable as a) ->
                match a.TryGetValue "points" with
                | true, (:? TomlArray as p) when p.Count > 0 -> yield { Grave = false; Ou = ou; Quoi = sprintf "%d point(s) to listen to" p.Count }
                | _ -> ()
            | _ -> () ]
