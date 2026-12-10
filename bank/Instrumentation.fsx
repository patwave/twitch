// Instrumentation d'un MIDI de la banque : pour chaque voix du descriptif, son canal MIDI et le rendu
// du son qu'elle a choisi. Bibliothèque, chargée par #load (play.fsx) ; ne s'exécute pas seule.
//
// <œuvre>.toml, [[voices]] track + instrument + sound → instrumentation.toml (racine de la banque),
// son → sfont { banque, programme } ; la piste MIDI du même nom donne le canal.
#r "nuget: Tomlyn, 0.19.0"
open System.IO
open Tomlyn
open Tomlyn.Model

/// Rendu soundfont d'un son : banque (à partir de 0, comme dans la soundfont) et programme General MIDI
/// numéroté de 1 à 128, comme dans les tables GM (41 = Violin). Pd reçoit le programme moins 1.
type RenduSfont = { Banque: int; Programme: int }

/// Noms General MIDI des programmes 1 à 128 (banque 0).
let nomsGM =
    [| "Acoustic Grand Piano"; "Bright Acoustic Piano"; "Electric Grand Piano"; "Honky-tonk Piano"
       "Electric Piano 1"; "Electric Piano 2"; "Harpsichord"; "Clavinet"; "Celesta"; "Glockenspiel"
       "Music Box"; "Vibraphone"; "Marimba"; "Xylophone"; "Tubular Bells"; "Dulcimer"; "Drawbar Organ"
       "Percussive Organ"; "Rock Organ"; "Church Organ"; "Reed Organ"; "Accordion"; "Harmonica"
       "Tango Accordion"; "Acoustic Guitar (nylon)"; "Acoustic Guitar (steel)"; "Electric Guitar (jazz)"
       "Electric Guitar (clean)"; "Electric Guitar (muted)"; "Overdriven Guitar"; "Distortion Guitar"
       "Guitar Harmonics"; "Acoustic Bass"; "Electric Bass (finger)"; "Electric Bass (pick)"
       "Fretless Bass"; "Slap Bass 1"; "Slap Bass 2"; "Synth Bass 1"; "Synth Bass 2"; "Violin"; "Viola"
       "Cello"; "Contrabass"; "Tremolo Strings"; "Pizzicato Strings"; "Orchestral Harp"; "Timpani"
       "String Ensemble 1"; "String Ensemble 2"; "Synth Strings 1"; "Synth Strings 2"; "Choir Aahs"
       "Voice Oohs"; "Synth Voice"; "Orchestra Hit"; "Trumpet"; "Trombone"; "Tuba"; "Muted Trumpet"
       "French Horn"; "Brass Section"; "Synth Brass 1"; "Synth Brass 2"; "Soprano Sax"; "Alto Sax"
       "Tenor Sax"; "Baritone Sax"; "Oboe"; "English Horn"; "Bassoon"; "Clarinet"; "Piccolo"; "Flute"
       "Recorder"; "Pan Flute"; "Blown Bottle"; "Shakuhachi"; "Whistle"; "Ocarina"; "Lead 1 (square)"
       "Lead 2 (sawtooth)"; "Lead 3 (calliope)"; "Lead 4 (chiff)"; "Lead 5 (charang)"; "Lead 6 (voice)"
       "Lead 7 (fifths)"; "Lead 8 (bass + lead)"; "Pad 1 (new age)"; "Pad 2 (warm)"; "Pad 3 (polysynth)"
       "Pad 4 (choir)"; "Pad 5 (bowed)"; "Pad 6 (metallic)"; "Pad 7 (halo)"; "Pad 8 (sweep)"
       "FX 1 (rain)"; "FX 2 (soundtrack)"; "FX 3 (crystal)"; "FX 4 (atmosphere)"; "FX 5 (brightness)"
       "FX 6 (goblins)"; "FX 7 (echoes)"; "FX 8 (sci-fi)"; "Sitar"; "Banjo"; "Shamisen"; "Koto"; "Kalimba"
       "Bagpipe"; "Fiddle"; "Shanai"; "Tinkle Bell"; "Agogo"; "Steel Drums"; "Woodblock"; "Taiko Drum"
       "Melodic Tom"; "Synth Drum"; "Reverse Cymbal"; "Guitar Fret Noise"; "Breath Noise"; "Seashore"
       "Bird Tweet"; "Telephone Ring"; "Helicopter"; "Applause"; "Gunshot" |]

/// Nom GM d'un rendu (banque 0 seulement ; les autres banques dépendent de la soundfont).
let nomGM (r: RenduSfont) =
    if r.Banque = 0 && r.Programme >= 1 && r.Programme <= 128 then nomsGM[r.Programme - 1] else sprintf "bank %d" r.Banque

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
        let programme = int (sfont["program"] :?> int64)
        if programme < 1 || programme > 128 then failwithf "instrumentation.toml: %s: program %d, expected 1-128 (General MIDI numbering)" nom programme
        nom, { Banque = int (sfont["bank"] :?> int64); Programme = programme } ]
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
