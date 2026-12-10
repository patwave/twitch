// Instrumentation d'un MIDI de la banque : pour chaque voix du descriptif, son canal MIDI et le rendu
// du son qu'elle a choisi. Bibliothèque, chargée par #load (play.fsx) ; ne s'exécute pas seule.
//
// <œuvre>.toml, [[voices]] track + instrument + sound → instrumentation.toml (racine de la banque),
// son → sfont { banque, programme } ; la piste MIDI du même nom donne le canal.
#r "nuget: Tomlyn, 0.19.0"
open System.IO
open Tomlyn
open Tomlyn.Model

/// Rendu soundfont d'un son : banque et programme General MIDI, comptés à partir de 0.
type RenduSfont = { Banque: int; Programme: int }

/// Une voix prête à jouer : canal MIDI (1 à 16, comme [sfont~]), nom affiché, son et son rendu.
type Voix = { Canal: int; Nom: string; Son: string; Rendu: RenduSfont }

let private table (t: TomlTable) (cle: string) =
    match t.TryGetValue cle with
    | true, (:? TomlTable as v) -> v
    | _ -> failwithf "table \"%s\" missing" cle

/// Catalogue instrumentation.toml : nom du son → rendu soundfont.
let lireCatalogue (racineBanque: string) =
    let sons = table (Toml.ToModel(File.ReadAllText(Path.Combine(racineBanque, "instrumentation.toml")))) "sounds"
    [ for KeyValue(nom, v) in sons do
        let sfont = table (v :?> TomlTable) "sfont"
        nom, { Banque = int (sfont["bank"] :?> int64); Programme = int (sfont["program"] :?> int64) } ]
    |> Map.ofList

let private be32 (b: byte[]) i = (int b[i] <<< 24) ||| (int b[i + 1] <<< 16) ||| (int b[i + 2] <<< 8) ||| int b[i + 3]
let rec private vlq (b: byte[]) i acc =
    let v = (acc <<< 7) ||| (int b[i] &&& 0x7F)
    if b[i] &&& 0x80uy <> 0uy then vlq b (i + 1) v else v, i + 1

/// Pour chaque piste d'un MIDI : son nom (méta FF 03) et le canal de son premier événement canal (0 à 15).
let canauxParPiste (midi: string) =
    let b = File.ReadAllBytes midi
    let pistes = ResizeArray()
    let mutable i = 8 + be32 b 4
    while i + 8 <= b.Length do
        let fin = i + 8 + be32 b (i + 4)
        if System.Text.Encoding.ASCII.GetString(b, i, 4) = "MTrk" then
            let mutable j = i + 8
            let mutable courant = 0uy
            let mutable nom = ""
            let mutable canal = -1
            while j < fin do
                let _, k = vlq b j 0
                j <- k
                match b[j] with
                | 0xFFuy ->
                    let len, k = vlq b (j + 2) 0
                    if b[j + 1] = 0x03uy && nom = "" then nom <- System.Text.Encoding.Latin1.GetString(b, k, len)
                    j <- k + len
                | 0xF0uy | 0xF7uy ->
                    let len, k = vlq b (j + 1) 0
                    j <- k + len
                | octet ->
                    let statut, donnees = if octet &&& 0x80uy <> 0uy then octet, j + 1 else courant, j
                    courant <- statut
                    if canal < 0 then canal <- int (statut &&& 0x0Fuy)
                    j <- donnees + (match statut &&& 0xF0uy with 0xC0uy | 0xD0uy -> 1 | _ -> 2)
            if canal >= 0 then pistes.Add((nom, canal))
        i <- fin
    List.ofSeq pistes

/// Voix d'un MIDI de la banque, d'après le descriptif <même nom>.toml et le catalogue. Une voix sans
/// `sound`, ou dont la piste n'existe pas dans le MIDI, est une erreur : mieux vaut le savoir avant de jouer.
let voixPour (racineBanque: string) (midi: string) =
    let descriptif = Path.ChangeExtension(midi.Replace(".played.mid", ".mid"), ".toml")
    if not (File.Exists descriptif) then failwithf "description missing: %s" descriptif
    let catalogue = lireCatalogue racineBanque
    let canaux = canauxParPiste midi |> Map.ofList
    match Toml.ToModel(File.ReadAllText descriptif).TryGetValue "voices" with
    | true, (:? TomlTableArray as voix) ->
        [ for v in voix do
            let piste = string v["track"]
            let son =
                match v.TryGetValue "sound" with
                | true, (:? string as s) -> s
                | _ -> failwithf "%s: voice %s has no sound" (Path.GetFileName descriptif) piste
            let rendu =
                match catalogue.TryFind son with
                | Some r -> r
                | None -> failwithf "%s: sound \"%s\" missing from instrumentation.toml" (Path.GetFileName descriptif) son
            let canal =
                match canaux.TryFind piste with
                | Some c -> c + 1
                | None -> failwithf "%s: track \"%s\" missing from the MIDI" (Path.GetFileName midi) piste
            { Canal = canal; Nom = string v["instrument"]; Son = son; Rendu = rendu } ]
    | _ -> failwithf "%s: no [[voices]]" (Path.GetFileName descriptif)
