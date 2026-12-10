// Bibliothèque des outils d'interprétation : table de référence (interpretation.toml de la banque),
// événements de la partition (<mouvement>.evenements.tsv, produit par construire.fsx) et passage du
// temps de la partition (rondes) aux ticks du MIDI.
#r "nuget: Tomlyn, 0.19.0"
#load "Midi.fsx"

open System
open System.IO
open Tomlyn.Model

/// Racine de la banque : premier dossier, en remontant depuis `depart`, qui contient banque.json.
let rec racineBanque (depart: string) =
    if File.Exists(Path.Combine(depart, "banque.json")) then depart
    else
        match Directory.GetParent depart with
        | null -> failwithf "banque.json introuvable au-dessus de %s" depart
        | parent -> racineBanque parent.FullName

// ── Table de référence ───────────────────────────────────────────────────────────────────────────

type Table = TomlTable

let lireTable (racine: string) : Table =
    Tomlyn.Toml.ToModel(File.ReadAllText(Path.Combine(racine, "interpretation.toml")))

let section (t: Table) (chemin: string) =
    chemin.Split('.') |> Array.fold (fun (acc: TomlTable) k -> acc[k] :?> TomlTable) t

let nombre (t: TomlTable) (cle: string) =
    match t[cle] with
    | :? int64 as i -> float i
    | :? float as f -> f
    | v -> failwithf "%s : nombre attendu, trouvé %A" cle v

let plage (t: TomlTable) (cle: string) =
    match t.TryGetValue cle with
    | true, (:? TomlArray as a) -> Some(Convert.ToDouble a[0], Convert.ToDouble a[1])
    | _ -> None

// ── Événements de la partition ───────────────────────────────────────────────────────────────────

type Evenement =
    { Rondes: float          // position en rondes (sans les notes d'ornement)
      Grace: bool            // note d'ornement (appoggiature, acciaccature…)
      Portee: string
      Voix: string
      Type: string
      Valeurs: string list }

let lireEvenements (chemin: string) =
    File.ReadAllLines chemin
    |> Array.filter (fun l -> l <> "")
    |> Array.map (fun l ->
        let c = l.Split('\t')
        let m = c[0]
        // « 0.5-0.0625 » : position principale, puis durée de grâce négative
        let i = m.IndexOf('-', 1)
        let principal = if i > 0 then m.Substring(0, i) else m
        { Rondes = float principal
          Grace = i > 0
          Portee = c[1]
          Voix = c[2]
          Type = c[3]
          Valeurs = List.ofArray c[4..] })
    |> List.ofArray

/// Chemin des événements d'un MIDI de la banque : même nom, extension .evenements.tsv.
let cheminEvenements (mid: string) =
    let d = Path.GetDirectoryName mid
    let n = Path.GetFileNameWithoutExtension(mid).Replace(".joue", "")
    Path.Combine(d, n + ".evenements.tsv")

let tick (division: int) (rondes: float) = int (round (rondes * 4.0 * float division))

/// Texte normalisé pour la recherche de termes : minuscules, sans accents ni ponctuation.
let normaliser (s: string) =
    let d = s.ToLowerInvariant().Normalize(Text.NormalizationForm.FormD)
    let sb = Text.StringBuilder()
    for ch in d do
        match Globalization.CharUnicodeInfo.GetUnicodeCategory ch with
        | Globalization.UnicodeCategory.NonSpacingMark -> ()
        | _ -> sb.Append(if Char.IsLetter ch then ch else ' ') |> ignore
    " " + Text.RegularExpressions.Regex.Replace(sb.ToString(), " +", " ").Trim() + " "

/// Une graine stable tirée d'un texte (nom de piste…) : le même fichier donne toujours le même rendu.
let graine (s: string) =
    s |> Seq.fold (fun (h: uint32) c -> (h ^^^ uint32 c) * 16777619u) 2166136261u |> int
