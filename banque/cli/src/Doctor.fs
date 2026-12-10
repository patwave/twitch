/// Ce que la banque sait de chaque mouvement (descriptif, durée, état), la recherche par mots-clés,
/// et le diagnostic de la banque (banque doctor).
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
      Statut: string
      Duree: float
      Texte: string            // tout le texte du descriptif, normalisé, pour la recherche
      Descriptif: TomlTable option }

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

/// Tous les mouvements de la banque, numérotés dans l'ordre (œuvre, puis fichier).
let mouvementsDe (racine: string) =
    oeuvres racine
    |> List.collect (fun o -> mouvements o |> List.map (fun m -> o, m))
    |> List.mapi (fun i (o, m) ->
        let d = descriptif m
        let toml = if File.Exists d then Some(Tomlyn.Toml.ToModel(File.ReadAllText d)) else None
        let titre = toml |> Option.map (fun t -> chaine t "titre") |> Option.filter ((<>) "") |> Option.defaultValue (Path.GetFileNameWithoutExtension m)
        let statut = toml |> Option.map (fun t -> chaine t "statut") |> Option.defaultValue "?"
        let joue = joue m
        let duree = Etapes.duree (if File.Exists joue then joue else m)
        let texte =
            normaliser (String.Join(" ", [ yield o.Nom; yield Path.GetFileNameWithoutExtension m
                                           match toml with Some t -> yield! chaines t | None -> () ]))
        { Numero = i + 1; Oeuvre = o; Mid = m; Titre = titre; Statut = statut; Duree = duree; Texte = texte; Descriptif = toml })

/// Mouvements qui contiennent tous les mots (accents et majuscules ignorés).
let chercher (mots: string list) (ms: Mouvement list) =
    let mots = mots |> List.map (fun m -> (normaliser m).Trim()) |> List.filter ((<>) "")
    ms |> List.filter (fun m -> mots |> List.forall (fun w -> m.Texte.Contains(" " + w)))

// ── Diagnostic ──────────────────────────────────────────────────────────────────────────────────

type Constat = { Grave: bool; Ou: string; Quoi: string }

let diagnostiquer (racine: string) (ms: Mouvement list) =
    let sons =
        let c = Path.Combine(racine, "instrumentation.toml")
        if File.Exists c then
            match Tomlyn.Toml.ToModel(File.ReadAllText c).TryGetValue "sons" with
            | true, (:? TomlTable as t) -> t.Keys |> Set.ofSeq
            | _ -> Set.empty
        else Set.empty
    [ for o in oeuvres racine do
        let traces = Empreintes.lire o.Dossier
        match Etapes.etatConstruire racine o traces with
        | Empreintes.AJour -> ()
        | Empreintes.Jamais -> yield { Grave = false; Ou = o.Nom; Quoi = "construction jamais tracée : banque run " + Path.GetFileName o.Dossier }
        | Empreintes.Perime p -> yield { Grave = true; Ou = o.Nom; Quoi = "construction périmée (" + p + ") : banque run" }
        | Empreintes.Retouche fs -> yield { Grave = true; Ou = o.Nom; Quoi = "modifié à la main depuis la construction : " + String.Join(", ", fs) }
      for m in ms do
        let ou = Path.GetFileNameWithoutExtension m.Mid
        let traces = Empreintes.lire m.Oeuvre.Dossier
        if not (File.Exists(evenements m.Mid)) then yield { Grave = true; Ou = ou; Quoi = "événements absents : banque run" }
        match Etapes.etatInterpreter racine m.Mid traces with
        | Empreintes.AJour -> ()
        | Empreintes.Jamais -> yield { Grave = false; Ou = ou; Quoi = "version jouée jamais tracée : banque run" }
        | Empreintes.Perime p -> yield { Grave = true; Ou = ou; Quoi = "version jouée périmée (" + p + ")" }
        | Empreintes.Retouche fs -> yield { Grave = false; Ou = ou; Quoi = "version jouée retouchée à la main : " + String.Join(", ", fs) }
        match m.Descriptif with
        | None -> yield { Grave = true; Ou = ou; Quoi = "pas de descriptif (.toml)" }
        | Some t ->
            match t.TryGetValue "voix" with
            | true, (:? TomlTableArray as voix) ->
                for v in voix do
                    let son = chaine v "son"
                    if son = "" then yield { Grave = true; Ou = ou; Quoi = sprintf "voix %s sans son" (chaine v "piste") }
                    elif not (sons.Contains son) then yield { Grave = true; Ou = ou; Quoi = sprintf "son « %s » absent de instrumentation.toml" son }
            | _ -> yield { Grave = true; Ou = ou; Quoi = "descriptif sans [[voix]]" }
            match t.TryGetValue "a_ecouter" with
            | true, (:? TomlTable as a) ->
                match a.TryGetValue "points" with
                | true, (:? TomlArray as p) when p.Count > 0 -> yield { Grave = false; Ou = ou; Quoi = sprintf "%d point(s) à écouter" p.Count }
                | _ -> ()
            | _ -> () ]
