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
/// Volume : volume par défaut des voix de ce son (contrôleur 7 ; `volume` du son, sinon 100) — l'équilibre
/// entre sons d'une soundfont (un hautbois y sonne aussi fort qu'un pupitre de cordes). Le `volume` d'une
/// voix du descriptif l'emporte.
/// Sfz : instrument SFZ qui rend ce son (`sfz = { file = ... }` au lieu de `sfont`), joué par un [else/sfz~] propre à
/// la voix, à sec ; "" pour un son de soundfont (Soundfont, Banque et Programme ne servent alors qu'à lui).
/// Vst : plugin VST qui rend ce son (`vst = { plugin = "uaudio_ravel.vst3", preset? }`), joué par le
/// [vstplugin~] de la voix ; son fichier se cherche dans les dossiers de plugins de macOS (cheminPlugin).
/// Preset : réglage du plugin, chemin relatif à la banque ; par défaut presets/<nom du son>.vstpreset
/// (la touche p de bank play l'écrit).
/// Salle : envoi de la voix vers la salle commune du lecteur (`hall`, 0-127) ; par défaut 0 pour une soundfont,
/// qui porte déjà sa salle dans ses échantillons, et 64 pour un SFZ, enregistré sec.
/// Compression : seuil (dB plein échelle), ratio et gain de rattrapage (dB) du compresseur de la voix
/// (`compress = { threshold, ratio, gain? }`), qui règle avec le volume et la salle la distance de la voix
/// (un soliste devant : dynamique resserrée, puis remonté) ; ratio 1 = aucune.
type RenduSfont = { Soundfont: string; Banque: int; Programme: int; Trille: string; TrilleVelocite: int; Resonance: float; Volume: int; Sfz: string; Vst: string; Preset: string; Salle: int; Seuil: float; Ratio: float; Gain: float; Courbe: (float * float) list }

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
    if r.Sfz <> "" then Path.GetFileNameWithoutExtension r.Sfz
    elif r.Vst <> "" then Path.GetFileNameWithoutExtension r.Vst
    elif r.Banque = 0 && r.Programme >= 1 && r.Programme <= 128 then nomsGM[r.Programme - 1] else sprintf "bank %d" r.Banque

/// Une voix prête à jouer : piste MIDI, canal (1 à 16, comme [sfont~]), nom affiché, son, son rendu et
/// volume (contrôleur 7, 0 à 127 ; 100 sans `volume` dans le descriptif, le niveau de la soundfont).
/// Jumeau : canal où phrase.fsx envoie une note répétée sur deux (même son, même volume, même coupure).
type Voix = { Piste: string; Canal: int; Jumeau: int option; Nom: string; Son: string; Rendu: RenduSfont; Volume: int }

/// Canaux d'une voix : le sien et son jumeau.
let canauxDe (v: Voix) = v.Canal :: Option.toList v.Jumeau

/// Volume d'une voix quand le descriptif n'en donne pas.
let volumeParDefaut = 100   // sans `volume`, ni dans la voix ni dans son son

let private table (t: TomlTable) (cle: string) =
    match t.TryGetValue cle with
    | true, (:? TomlTable as v) -> v
    | _ -> failwithf "table \"%s\" missing" cle

/// Catalogue instrumentation.toml : nom du son → rendu (soundfont `sfont`, ou instrument SFZ `sfz`).
let lireCatalogue (racineBanque: string) =
    let modele = Toml.ToModel(File.ReadAllText(Path.Combine(racineBanque, "instrumentation.toml")))
    let parDefaut =
        match modele.TryGetValue "soundfont" with
        | true, (:? string as s) -> s
        | _ -> failwith "instrumentation.toml: soundfont missing (the default soundfont file)"
    let sons = table modele "sounds"
    [ for KeyValue(nom, v) in sons do
        let t = v :?> TomlTable
        let estVst = t.ContainsKey "vst"
        // un son VST se traite comme un SFZ : instrument propre à la voix, ni banque ni programme
        let estSfz = t.ContainsKey "sfz" || estVst
        let sfont = table t (if estVst then "vst" elif estSfz then "sfz" else "sfont")
        let vst =
            if not estVst then ""
            else match sfont.TryGetValue "plugin" with | true, (:? string as s) -> s | _ -> failwithf "instrumentation.toml: %s: vst without plugin" nom
        let preset =
            if not estVst then ""
            else match sfont.TryGetValue "preset" with | true, (:? string as s) -> s | _ -> Path.Combine("presets", nom + ".vstpreset")
        let sfz =
            if not estSfz || estVst then ""
            else match sfont.TryGetValue "file" with | true, (:? string as s) -> s | _ -> failwithf "instrumentation.toml: %s: sfz without file" nom
        let programme = if estSfz then 1 else int (sfont["program"] :?> int64)
        if programme < 1 || programme > 128 then failwithf "instrumentation.toml: %s: program %d, expected 1-128 (General MIDI numbering)" nom programme
        let trille =
            match sfont.TryGetValue "trill" with
            | true, (:? string as s) when List.contains s [ "notes"; "bend"; "legato" ] -> s
            | true, x -> failwithf "instrumentation.toml: %s: trill %O, expected notes, bend or legato" nom x
            | _ -> "notes"
        let trilleVel = match sfont.TryGetValue "trill_velocity" with | true, (:? int64 as n) -> int n | _ -> 0
        let fichier = if estSfz then "" else match sfont.TryGetValue "font" with | true, (:? string as s) -> s | _ -> parDefaut
        let resonance = match sfont.TryGetValue "ring" with | true, (:? int64 as n) -> float n | true, (:? float as x) -> x | _ -> 0.0
        let volume = match sfont.TryGetValue "volume" with | true, (:? int64 as n) when n >= 0L && n <= 127L -> int n | true, x -> failwithf "instrumentation.toml: %s: volume %O, expected 0-127" nom x | _ -> 100
        let salle = match sfont.TryGetValue "hall" with | true, (:? int64 as n) when n >= 0L && n <= 127L -> int n | true, x -> failwithf "instrumentation.toml: %s: hall %O, expected 0-127" nom x | _ -> (if estVst then 0 elif estSfz then 64 else 0)   // un plugin porte souvent sa propre salle (micros d'ambiance)
        let banque = if estSfz then 0 else int (sfont["bank"] :?> int64)
        let nombre (x: obj) = match x with :? float as f -> f | :? int64 as n -> float n | _ -> failwithf "instrumentation.toml: %s: compress: number expected, got %O" nom x
        let seuil, ratio, gain =
            match sfont.TryGetValue "compress" with
            | true, (:? TomlTable as c) ->
                nombre c["threshold"], nombre c["ratio"], (match c.TryGetValue "gain" with | true, g -> nombre g | _ -> 0.0)
            | true, x -> failwithf "instrumentation.toml: %s: compress %O, expected { threshold, ratio, gain? }" nom x
            | _ -> 0.0, 1.0, 0.0
        if ratio < 1.0 then failwithf "instrumentation.toml: %s: compress ratio %g, expected >= 1" nom ratio
        // courbe de vélocité : [[écrite, jouée], …], points croissants, interpolée entre eux (bank play) ; les
        // vélocités sont réglées sur FluidR3, un autre son les traduit
        let courbe =
            match sfont.TryGetValue "velocity_curve" with
            | true, (:? TomlArray as a) ->
                let pts =
                    [ for x in a ->
                        match x with
                        | :? TomlArray as p when p.Count = 2 -> nombre p[0], nombre p[1]
                        | _ -> failwithf "instrumentation.toml: %s: velocity_curve point %O, expected [written, played]" nom x ]
                if pts |> List.pairwise |> List.exists (fun ((a, _), (b, _)) -> b <= a) then
                    failwithf "instrumentation.toml: %s: velocity_curve points must have increasing written velocities" nom
                pts
            | true, x -> failwithf "instrumentation.toml: %s: velocity_curve %O, expected [[written, played], …]" nom x
            | _ -> []
        nom, { Soundfont = fichier; Banque = banque; Programme = programme; Trille = trille; TrilleVelocite = trilleVel; Resonance = resonance; Volume = volume; Sfz = sfz; Vst = vst; Preset = preset; Salle = salle; Seuil = seuil; Ratio = ratio; Gain = gain; Courbe = courbe } ]
    |> Map.ofList

/// Instrument propre à la voix (SFZ ou VST), joué hors des soundfonts du lecteur.
let instrumentPropre (r: RenduSfont) = r.Sfz <> "" || r.Vst <> ""

/// Chemin d'un plugin : un chemin donné tel quel, sinon son nom cherché dans les dossiers de plugins de macOS
/// (système puis utilisateur ; VST3 puis VST), jusqu'à deux niveaux de sous-dossiers.
let cheminPlugin (plugin: string) =
    if Path.IsPathRooted plugin then plugin
    else
        let maison = System.Environment.GetFolderPath System.Environment.SpecialFolder.UserProfile
        let dossiers =
            [ for racine in [ "/Library/Audio/Plug-Ins"; Path.Combine(maison, "Library", "Audio", "Plug-Ins") ] do
                for format in [ "VST3"; "VST" ] -> Path.Combine(racine, format) ]
        let rec chercher profondeur (d: string) =
            if not (Directory.Exists d) then None
            else
                let ici = Path.Combine(d, plugin)
                if Directory.Exists ici || File.Exists ici then Some ici
                elif profondeur = 0 then None
                else Directory.GetDirectories d |> Array.filter (fun s -> not (s.EndsWith ".vst3" || s.EndsWith ".vst"))
                     |> Array.tryPick (chercher (profondeur - 1))
        match dossiers |> List.tryPick (chercher 2) with
        | Some c -> c
        | None -> failwithf "plugin not found in the plugin folders: %s" plugin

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
                | _ -> rendu.Volume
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
                    if v.Volume <> v.Rendu.Volume then res.Add(sprintf "volume = %d" v.Volume)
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

/// Écrit une clé d'en-tête du descriptif d'un MIDI (`ligne` = None la retire) : à la place de la ligne existante,
/// sinon sous la clé `apres`, sinon avant la première table. Le reste du fichier est gardé à l'octet.
let private ecrireCleEnTete (midi: string) (cleVoulue: string) (apres: string) (ligne: string option) =
    let descriptif = Path.ChangeExtension(midi.Replace(".played.mid", ".mid"), ".toml")
    let lignes = File.ReadAllLines descriptif |> List.ofArray
    let cle (l: string) = let t = l.TrimStart() in if t.Contains "=" then t.Substring(0, t.IndexOf '=').Trim() else ""
    let nouvelle = Option.toList ligne
    let premiereTable = lignes |> List.tryFindIndex (fun l -> l.TrimStart().StartsWith "[") |> Option.defaultValue lignes.Length
    let tete, reste = List.splitAt premiereTable lignes
    let tete =
        match tete |> List.tryFindIndex (fun l -> cle l = cleVoulue) with
        | Some i -> List.take i tete @ nouvelle @ List.skip (i + 1) tete
        | None ->
            match tete |> List.tryFindIndex (fun l -> cle l = apres) with
            | Some i -> List.take (i + 1) tete @ nouvelle @ List.skip (i + 1) tete
            | None -> tete @ nouvelle
    File.WriteAllLines(descriptif, tete @ reste)
    descriptif

/// Écrit tempo_scale dans le descriptif (retiré s'il vaut 1), sous tempo_marking.
let enregistrerEchelleTempo (midi: string) (echelle: float) =
    let ligne = if echelle = 1.0 then None else Some(sprintf "tempo_scale = %s" (echelle.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)))
    ecrireCleEnTete midi "tempo_scale" "tempo_marking" ligne

/// Une salle de halls.toml (racine de la banque) : nom court (clé, pour les touches et le chat), nom affiché,
/// et sa réponse impulsionnelle mesurée (`ir`, chemin sous soundfonts sans « -<fréquence>.wav », préparée par
/// bank/hall-ir.fsx), que le lecteur convolue avec les voix SFZ.
type Salle = { Cle: string; Nom: string; Reponse: string }

/// Salles du catalogue, dans l'ordre du fichier, et le nom de la salle par défaut.
let lireSalles (racineBanque: string) =
    let fichier = Path.Combine(racineBanque, "halls.toml")
    let modele = Toml.ToModel(File.ReadAllText fichier)
    let salles =
        [ for KeyValue(cle, v) in table modele "halls" do
            let t = v :?> TomlTable
            let texte k = match t.TryGetValue k with | true, (:? string as s) -> Some s | _ -> None
            match texte "ir" with
            | Some ir -> yield { Cle = cle; Nom = defaultArg (texte "name") cle; Reponse = ir }
            | None -> failwithf "halls.toml: %s: ir missing (impulse response, see bank/hall-ir.fsx)" cle ]
    let parDefaut =
        match modele.TryGetValue "default" with
        | true, (:? string as s) when salles |> List.exists (fun s' -> s'.Cle = s) -> s
        | true, x -> failwithf "halls.toml: default %O is not a hall" x
        | _ -> failwith "halls.toml: default missing"
    salles, parDefaut

/// Salle choisie par le descriptif d'un MIDI (`hall`), s'il en choisit une.
let lireSalle (midi: string) =
    let descriptif = Path.ChangeExtension(midi.Replace(".played.mid", ".mid"), ".toml")
    match (Toml.ToModel(File.ReadAllText descriptif)).TryGetValue "hall" with
    | true, (:? string as s) -> Some s
    | _ -> None

/// Écrit la salle dans le descriptif (`hall`, sous tempo_marking).
let enregistrerSalle (midi: string) (cle: string) =
    ecrireCleEnTete midi "hall" "tempo_marking" (Some(sprintf "hall = \"%s\"" cle))

