// Instrumentation d'un MIDI de la banque : pour chaque voix du descriptif, son canal MIDI et le rendu
// du son qu'elle a choisi. Compilé dans la commande bank (bank play).
//
// <œuvre>.toml, [[voices]] track + instrument + sound → instrumentation.toml (racine de la banque),
// son → sfont { banque, programme } ; la piste MIDI du même nom donne le canal.
module Instrumentation
open System.IO
open Tomlyn
open Tomlyn.Model

/// Rendu soundfont d'un son : banque (à partir de 0, comme dans la soundfont) et programme General MIDI
/// numéroté de 1 à 128, comme dans les tables GM (41 = Violin). Pd reçoit le programme moins 1.
/// Trille : comment ce son rend un trille marqué legato par ornaments.fsx — "notes" (tel quel), "bend"
/// (une note tenue, les autres hauteurs au pitch bend : un seul coup d'archet), "legato" (instrument qui
/// enchaîne lui-même, contrôleur 68). TrilleVelocite : ajoutée à la note tenue d'un trille au pitch bend — un
/// échantillon tenu s'épanouit, les notes rapides qui l'entourent n'en jouent que l'attaque : sans elle, le trille
/// sonne plus près et plus fort que la phrase (valeur propre à chaque soundfont). Soundfont : le fichier qui
/// rend ce son (`font` du son, sinon `soundfont` en tête du catalogue), cherché par Pd dans stream-midi/soundfonts.
/// Resonance : en noires, durée pendant laquelle une note d'un son pincé ou frappé continue de sonner après
/// son relâchement écrit (`ring` ; 0 = relâchée telle quelle) — jusqu'à la même hauteur rejouée au plus.
type RenduSfont = { Soundfont: string; Banque: int; Programme: int; Trille: string; TrilleVelocite: int; Resonance: float }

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

/// Une voix prête à jouer : piste MIDI, canal (1 à 16, comme [sfont~]), nom affiché, son, son rendu et
/// volume (contrôleur 7, 0 à 127 ; 100 sans `volume` dans le descriptif, le niveau de la soundfont).
/// Jumeau : canal où phrase.fsx envoie une note répétée sur deux (même son, même volume, même coupure).
type Voix = { Piste: string; Canal: int; Jumeau: int option; Nom: string; Son: string; Rendu: RenduSfont; Volume: int }

/// Canaux d'une voix : le sien et son jumeau.
let canauxDe (v: Voix) = v.Canal :: Option.toList v.Jumeau

/// Volume d'une voix quand le descriptif n'en donne pas.
let volumeParDefaut = 100

let private table (t: TomlTable) (cle: string) =
    match t.TryGetValue cle with
    | true, (:? TomlTable as v) -> v
    | _ -> failwithf "table \"%s\" missing" cle

/// Catalogue instrumentation.toml : nom du son → rendu soundfont.
let lireCatalogue (racineBanque: string) =
    let modele = Toml.ToModel(File.ReadAllText(Path.Combine(racineBanque, "instrumentation.toml")))
    let parDefaut =
        match modele.TryGetValue "soundfont" with
        | true, (:? string as s) -> s
        | _ -> failwith "instrumentation.toml: soundfont missing (the default soundfont file)"
    let sons = table modele "sounds"
    [ for KeyValue(nom, v) in sons do
        let sfont = table (v :?> TomlTable) "sfont"
        let programme = int (sfont["program"] :?> int64)
        if programme < 1 || programme > 128 then failwithf "instrumentation.toml: %s: program %d, expected 1-128 (General MIDI numbering)" nom programme
        let trille =
            match sfont.TryGetValue "trill" with
            | true, (:? string as s) when List.contains s [ "notes"; "bend"; "legato" ] -> s
            | true, x -> failwithf "instrumentation.toml: %s: trill %O, expected notes, bend or legato" nom x
            | _ -> "notes"
        let trilleVel = match sfont.TryGetValue "trill_velocity" with | true, (:? int64 as n) -> int n | _ -> 0
        let fichier = match sfont.TryGetValue "font" with | true, (:? string as s) -> s | _ -> parDefaut
        let resonance = match sfont.TryGetValue "ring" with | true, (:? int64 as n) -> float n | true, (:? float as x) -> x | _ -> 0.0
        nom, { Soundfont = fichier; Banque = int (sfont["bank"] :?> int64); Programme = programme; Trille = trille; TrilleVelocite = trilleVel; Resonance = resonance } ]
    |> Map.ofList

let private be32 (b: byte[]) i = (int b[i] <<< 24) ||| (int b[i + 1] <<< 16) ||| (int b[i + 2] <<< 8) ||| int b[i + 3]
let rec private vlq (b: byte[]) i acc =
    let v = (acc <<< 7) ||| (int b[i] &&& 0x7F)
    if b[i] &&& 0x80uy <> 0uy then vlq b (i + 1) v else v, i + 1

/// Pour chaque piste d'un MIDI : son nom (méta FF 03), le canal de son premier événement canal (0 à 15) et
/// le deuxième canal qu'elle utilise, s'il y en a un (jumeau des notes répétées, posé par phrase.fsx).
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
            let canaux = ResizeArray<int>()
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
                    let c = int (statut &&& 0x0Fuy)
                    if not (canaux.Contains c) then canaux.Add c
                    j <- donnees + (match statut &&& 0xF0uy with 0xC0uy | 0xD0uy -> 1 | _ -> 2)
            if canaux.Count > 0 then pistes.Add((nom, (canaux[0], (if canaux.Count > 1 then Some canaux[1] else None))))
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
                | Some (c, _) -> c + 1
                | None -> failwithf "%s: track \"%s\" missing from the MIDI" (Path.GetFileName midi) piste
            let volume =
                match v.TryGetValue "volume" with
                | true, (:? int64 as n) when n >= 0L && n <= 127L -> int n
                | true, x -> failwithf "%s: voice %s: volume %O, expected 0-127" (Path.GetFileName descriptif) piste x
                | _ -> volumeParDefaut
            let jumeau = canaux.TryFind piste |> Option.bind snd |> Option.map ((+) 1)
            { Piste = piste; Canal = canal; Jumeau = jumeau; Nom = string v["instrument"]; Son = son; Rendu = rendu; Volume = volume } ]
    | _ -> failwithf "%s: no [[voices]]" (Path.GetFileName descriptif)

/// Écrit le son et le volume de chaque voix dans le descriptif du MIDI, à la place de ses lignes `sound`
/// et `volume` (ajoutée sous `sound` si absente ; retirée si c'est le volume par défaut). Le reste du
/// fichier est gardé à l'octet : commentaires, ordre, mise en forme.
let enregistrerReglages (midi: string) (voix: Voix list) =
    let descriptif = Path.ChangeExtension(midi.Replace(".played.mid", ".mid"), ".toml")
    let lignes = File.ReadAllLines descriptif
    let cle (l: string) = let t = l.TrimStart() in if t.Contains "=" then t.Substring(0, t.IndexOf '=').Trim() else ""
    let valeur (l: string) = l.Substring(l.IndexOf '=' + 1).Trim().Trim('"')
    // blocs [[voices]] : de leur en-tête à l'en-tête suivant
    let debuts = [ for i in 0 .. lignes.Length - 1 do if lignes[i].Trim().StartsWith "[" then yield i ] @ [ lignes.Length ]
    let res = ResizeArray<string>(lignes |> Array.take debuts.Head)
    for (a, b) in List.pairwise debuts do
        let bloc = lignes[a .. b - 1]
        let piste = bloc |> Array.tryFind (fun l -> cle l = "track") |> Option.map valeur
        match bloc[0].Trim(), piste |> Option.bind (fun p -> voix |> List.tryFind (fun v -> v.Piste = p)) with
        | "[[voices]]", Some v ->
            for l in bloc do
                match cle l with
                | "volume" -> ()
                | "sound" ->
                    res.Add(sprintf "sound = \"%s\"" v.Son)
                    if v.Volume <> volumeParDefaut then res.Add(sprintf "volume = %d" v.Volume)
                | _ -> res.Add l
        | _ -> res.AddRange bloc
    File.WriteAllLines(descriptif, res)
    descriptif

/// tempo_scale du descriptif d'un MIDI (1 s'il n'en a pas) : multiplie les tempos des indications (tempo.fsx).
let lireEchelleTempo (midi: string) =
    let descriptif = Path.ChangeExtension(midi.Replace(".played.mid", ".mid"), ".toml")
    match (Toml.ToModel(File.ReadAllText descriptif)).TryGetValue "tempo_scale" with
    | true, (:? float as x) -> x
    | true, (:? int64 as n) -> float n
    | _ -> 1.0

/// Écrit tempo_scale dans le descriptif (retiré s'il vaut 1) : à la place de la ligne existante, sinon
/// sous tempo_marking, sinon avant la première table. Le reste du fichier est gardé à l'octet.
let enregistrerEchelleTempo (midi: string) (echelle: float) =
    let descriptif = Path.ChangeExtension(midi.Replace(".played.mid", ".mid"), ".toml")
    let lignes = File.ReadAllLines descriptif |> List.ofArray
    let cle (l: string) = let t = l.TrimStart() in if t.Contains "=" then t.Substring(0, t.IndexOf '=').Trim() else ""
    let nouvelle = if echelle = 1.0 then [] else [ sprintf "tempo_scale = %s" (echelle.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)) ]
    let premiereTable = lignes |> List.tryFindIndex (fun l -> l.TrimStart().StartsWith "[") |> Option.defaultValue lignes.Length
    let tete, reste = List.splitAt premiereTable lignes
    let tete =
        match tete |> List.tryFindIndex (fun l -> cle l = "tempo_scale") with
        | Some i -> List.take i tete @ nouvelle @ List.skip (i + 1) tete
        | None ->
            match tete |> List.tryFindIndex (fun l -> cle l = "tempo_marking") with
            | Some i -> List.take (i + 1) tete @ nouvelle @ List.skip (i + 1) tete
            | None -> tete @ nouvelle
    File.WriteAllLines(descriptif, tete @ reste)
    descriptif
