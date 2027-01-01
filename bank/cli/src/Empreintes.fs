/// Empreintes, comme franz pipeline : chaque étape note l'empreinte de ce qu'elle a lu et de ce
/// qu'elle a écrit. Une étape est à refaire si une entrée a changé ; une sortie dont l'empreinte ne
/// correspond plus a été modifiée à la main (on le signale au lieu de l'écraser en silence).
/// Stockées dans <œuvre>/fingerprints.json (données de la banque, à côté de ce qu'elles décrivent).
module Banque.Empreintes

open System
open System.IO
open System.Security.Cryptography
open System.Text.Json

/// Ce qui décrit le morceau sans régler son rendu : description, tags, styles, humeur, mise de côté, auteurs de l'orchestration (clés de premier niveau,
/// description sur plusieurs lignes comprise), tables [program], [to_listen] et [[passages]].
let private tablesDescriptives = set [ "[[passages]]"; "[program]"; "[to_listen]" ]
let private clesDescriptives = Text.RegularExpressions.Regex(@"^(description|tags|styles|mood|hold|orchestrated_by)\s*=")
let private guillemets3 = String('"', 3)
let private sansDescription (lignes: string[]) =
    let mutable table = false        // dans une table descriptive
    let mutable premierNiveau = true // avant tout en-tête de table
    let mutable chaine = false       // dans une chaîne sur plusieurs lignes d'une clé descriptive
    lignes |> Array.filter (fun l ->
        let t = l.Trim()
        if chaine then
            if t.Contains guillemets3 then chaine <- false
            false
        elif t.StartsWith "[" then
            premierNiveau <- false
            table <- tablesDescriptives.Contains t
            not table
        elif table then false
        elif premierNiveau && clesDescriptives.IsMatch t then
            let i = t.IndexOf guillemets3
            if i >= 0 && t.IndexOf(guillemets3, i + 3) < 0 then chaine <- true
            false
        else true)

/// Empreinte d'un fichier. Dans un .toml, les lignes `sound` et `volume` (rendu des voix, réglé à l'écoute
/// par bank play) et ce qui décrit le morceau (sansDescription : sens, passages, programme, pour la
/// recherche et le choix des extraits) sont ignorés : aucune étape ne les lit, les changer ne doit rien
/// rendre périmé. ancienne : l'empreinte d'avant, qui comptait tout cela (traces déjà écrites), sauf
/// les clés venues après (styles, hold, orchestrated_by) : une ancienne trace ne peut pas les avoir comptées.
let private empreinte ancienne (chemin: string) =
    if not (File.Exists chemin) then "absent"
    else
        let octets =
            if chemin.EndsWith ".toml" then
                File.ReadAllLines chemin
                |> (if ancienne then Array.filter (fun l -> not (Text.RegularExpressions.Regex.IsMatch(l, @"^(styles|hold|orchestrated_by)\s*="))) else sansDescription)
                |> Array.filter (fun l -> not (Text.RegularExpressions.Regex.IsMatch(l, @"^\s*(sound|volume)\s*=")))
                |> String.concat "\n" |> Text.Encoding.UTF8.GetBytes
            else File.ReadAllBytes chemin
        Convert.ToHexString(SHA256.HashData octets).ToLowerInvariant().Substring(0, 16)

let fichier chemin = empreinte false chemin

let private ensembleAvec ancienne (chemins: string seq) =
    let texte =
        chemins |> Seq.distinct
        |> Seq.map (fun c -> Path.GetFileName c + "=" + empreinte ancienne c) |> Seq.sort |> String.concat "\n"
    Convert.ToHexString(SHA256.HashData(Text.Encoding.UTF8.GetBytes texte)).ToLowerInvariant().Substring(0, 16)

/// Empreinte d'un ensemble de fichiers (nom + contenu), indépendante de l'ordre donné et de
/// l'emplacement des dossiers : les lignes « nom=empreinte » sont triées, pas les chemins.
let ensemble chemins = ensembleAvec false chemins

/// Echelle : le tempo_scale avec lequel la version jouée a été faite (interprétation seulement) ; bank play
/// s'en sert pour enregistrer une vitesse même quand le descriptif a changé depuis.
type Trace = { Entrees: string; Sorties: Map<string, string>; Echelle: float option }

type Etat =
    | AJour
    | Perime of pourquoi: string
    | Jamais
    | Retouche of fichiers: string list   // sorties modifiées depuis la dernière étape

let private chemin (oeuvre: string) = Path.Combine(oeuvre, "fingerprints.json")

let lire (oeuvre: string) : Map<string, Trace> =
    let c = chemin oeuvre
    if not (File.Exists c) then Map.empty
    else
        let doc = JsonDocument.Parse(File.ReadAllText c).RootElement
        [ for e in doc.EnumerateObject() ->
            e.Name,
            { Entrees = e.Value.GetProperty("inputs").GetString()
              Sorties = [ for s in e.Value.GetProperty("outputs").EnumerateObject() -> s.Name, s.Value.GetString() ] |> Map.ofList
              Echelle = match e.Value.TryGetProperty "tempo_scale" with | true, v -> Some(v.GetDouble()) | _ -> None } ]
        |> Map.ofList

let ecrire (oeuvre: string) (traces: Map<string, Trace>) =
    let o = Collections.Generic.SortedDictionary<string, obj>()
    for KeyValue(k, t) in traces do
        let e = Collections.Generic.Dictionary<string, obj>()
        e["inputs"] <- t.Entrees
        e["outputs"] <- Collections.Generic.SortedDictionary<string, string>(t.Sorties)
        match t.Echelle with Some x -> e["tempo_scale"] <- x | None -> ()
        o[k] <- e
    File.WriteAllText(chemin oeuvre, JsonSerializer.Serialize(o, JsonSerializerOptions(WriteIndented = true)) + "\n")

/// État d'une étape `cle` de l'œuvre, d'après ses entrées et ses sorties actuelles.
let etat (traces: Map<string, Trace>) (cle: string) (entrees: string seq) (sorties: string list) =
    match traces.TryFind cle with
    | None -> Jamais
    | Some t ->
        let absentes = sorties |> List.filter (fun s -> not (File.Exists s))
        let retouchees =
            sorties |> List.filter (fun s -> File.Exists s && t.Sorties.TryFind(Path.GetFileName s) <> Some(fichier s))
        if not absentes.IsEmpty then Perime(sprintf "%s absent" (Path.GetFileName absentes.Head))
        elif ensemble entrees <> t.Entrees && ensembleAvec true entrees <> t.Entrees then Perime "an input changed"
        elif not retouchees.IsEmpty then Retouche(retouchees |> List.map Path.GetFileName)
        else AJour

let tracer (traces: Map<string, Trace>) (cle: string) (entrees: string seq) (sorties: string list) =
    traces.Add(cle, { Entrees = ensemble entrees; Sorties = sorties |> List.map (fun s -> Path.GetFileName s, fichier s) |> Map.ofList; Echelle = None })
