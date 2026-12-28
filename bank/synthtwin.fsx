// Fabrique le preset CA-72 (Idle Foundry, libre) d'une fiche de Minimoog.
//
//   dotnet fsi bank/synthtwin.fsx <banque>/synths/<nom>.toml [--listen <dossier>]
//
// La fiche décrit les boutons du Minimoog, positions de 0 à 10 (filtre de -5 à 5). Sortie, dans la banque :
//   presets/<nom>.vstpreset
// Le Minimoog UADx ne sert que d'étalon pour cet accord : il doit être installé ici, mais aucun son du catalogue ne l'utilise.
//
// Les deux synthés ont les mêmes boutons, mais pas les mêmes échelles (temps des enveloppes surtout). L'outil joue donc une
// note sur UADx, cherche les positions de CA-72 dont le son s'en approche le plus (niveau des harmoniques, toutes
// les 20 ms, à niveau global égal), puis amène les deux au même RMS par leur volume de sortie. L'ajustement se fait avec un seul
// oscillateur : à deux, leurs battements changent le niveau de 2 dB d'une prise à l'autre (mesuré le 2026-12-28).
//
// Pd (Pd-vst.app, sans son ni fenêtre) porte les plugins ; `--listen` garde un WAV de chaque synthé pour comparer.

#r "nuget: Tomlyn, 0.19.0"
#load "cli/src/Pd.fs"
#load "synthrig.fs"

open System
open System.Diagnostics
open System.Globalization
open System.IO
open System.Net.Sockets
open System.Text
open System.Text.RegularExpressions
open System.Threading
open Tomlyn
open Tomlyn.Model
open Synthrig

let inv = CultureInfo.InvariantCulture
let args = fsi.CommandLineArgs |> Array.skip 1
if args.Length = 0 then failwith "usage: dotnet fsi bank/synthtwin.fsx <bank>/synths/<name>.toml [--listen <folder>]"
let sheetPath = Path.GetFullPath args[0]
let listenDir = args |> Array.tryFindIndex ((=) "--listen") |> Option.map (fun i -> Path.GetFullPath args[i + 1])
let bankRoot = Directory.GetParent(Path.GetDirectoryName sheetPath).FullName
if not (File.Exists(Path.Combine(bankRoot, "bank.json"))) then failwithf "not a bank (no bank.json): %s" bankRoot
let name = Path.GetFileNameWithoutExtension sheetPath

// ── la fiche ──

let sheet = Toml.ToModel(File.ReadAllText sheetPath)

let section (key: string) =
    match sheet.TryGetValue key with
    | true, (:? TomlTable as t) -> Some t
    | true, x -> failwithf "%s: %s should be a table, got %O" name key x
    | _ -> None

let number (table: TomlTable) (key: string) (fallback: float) =
    match table.TryGetValue key with
    | true, x -> Convert.ToDouble(x, inv)
    | _ -> fallback

let word (table: TomlTable) (key: string) (fallback: string) =
    match table.TryGetValue key with
    | true, (:? string as s) -> s
    | true, x -> failwithf "%s: %s should be a word, got %O" name key x
    | _ -> fallback

/// Position d'un commutateur à six crans, de 0 à 1.
let notch (choices: string list) (what: string) (value: string) =
    match List.tryFindIndex ((=) value) choices with
    | Some i -> float i / float (choices.Length - 1)
    | None -> failwithf "%s: %s %s, expected one of %s" name what value (String.concat ", " choices)

let ranges = [ "lo"; "32"; "16"; "8"; "4"; "2" ]
let waves = [ "triangle"; "sharktooth"; "saw"; "square"; "wide"; "narrow" ]
let waves3 = [ "triangle"; "reverse-saw"; "saw"; "square"; "wide"; "narrow" ]

type Oscillator = { On: bool; Range: float; Wave: float; Level: float; Tune: float }

let oscillator key choices =
    match section key with
    | None -> { On = false; Range = 0.6; Wave = 0.4; Level = 0.0; Tune = 0.0 }
    | Some t ->
        { On = true
          Range = notch ranges (key + " range") (word t "range" "8")
          Wave = notch choices (key + " wave") (word t "wave" "saw")
          Level = number t "level" 8.0 / 10.0
          Tune = number t "tune" 0.0 }   // demi-tons

let osc1, osc2, osc3 = oscillator "osc1" waves, oscillator "osc2" waves, oscillator "osc3" waves3
let noise = section "noise"
let filter = section "filter" |> Option.defaultWith (fun () -> failwithf "%s: no [filter]" name)
let loudness = section "loudness" |> Option.defaultWith (fun () -> failwithf "%s: no [loudness]" name)
let keyboard = word filter "keyboard" "2/3"
let decaySwitch = if number loudness "release" 1.0 > 0.0 then 1.0 else 0.0
/// UADx est muet sous le do 36 (mesuré le 2026-12-28) ; CA-72 descend plus bas.
let uadLowest = 36
let testNote = int (number sheet "note" 48.0)
if testNote < uadLowest then failwithf "%s: note %d, UADx plays nothing below %d" name testNote uadLowest
/// RMS visé par les deux synthés pendant une note tenue, en dBFS.
let targetRms = number sheet "rms" -20.0

/// Les neuf boutons continus, de 0 à 1, dans l'ordre où l'ajustement les reprend.
let knobs =
    [| (number filter "cutoff" 0.0 + 5.0) / 10.0
       number filter "contour" 5.0 / 10.0
       number filter "decay" 4.0 / 10.0
       number filter "sustain" 5.0 / 10.0
       number filter "emphasis" 0.0 / 10.0
       number filter "attack" 0.0 / 10.0
       number loudness "decay" 4.0 / 10.0
       number loudness "sustain" 8.0 / 10.0
       number loudness "attack" 0.0 / 10.0 |]
let knobNames = [| "cutoff"; "contour"; "filter decay"; "filter sustain"; "emphasis"; "filter attack"; "loudness decay"; "loudness sustain"; "loudness attack" |]

let flag b = if b then 1.0 else 0.0
let noiseLevel = noise |> Option.map (fun t -> number t "level" 5.0 / 10.0)
let whiteNoise = noise |> Option.forall (fun t -> word t "color" "white" = "white")

// numéros des paramètres : relevés par `param_list` de vstplugin~ (UADx Minimoog, CA-72 0.3.2)
let uadKnobs = [| 36; 38; 30; 31; 37; 29; 27; 28; 26 |]
let freeKnobs = [| 29; 31; 33; 34; 30; 32; 36; 37; 35 |]

/// L’oscillateur 3 d’UADx sonne 0,39 demi-ton trop haut quand son bouton affiche 0 (mesuré le 2026-12-28 ; même valeur dans
/// synthsheet.fsx).
let uadOsc3Offset = -0.39

/// Réglages d'UADx. `solo` : le premier oscillateur seul. Le paramètre 23 à 1 : l’oscillateur 3 suit le clavier (à 0, sa hauteur est fixe).
let uadPanel solo decaySwitch detune (values: float[]) =
    let extra on = flag (on && not solo)
    [ 0, 0.0; 2, 0.0; 3, 0.5; 4, 0.0; 14, 0.0; 23, 1.0; 33, 0.0; 39, 0.0; 50, 0.0; 51, 0.0; 52, 0.0; 11, 1.0
      5, osc1.Range; 8, osc1.Wave; 16, osc1.Level
      12, extra osc2.On; 6, osc2.Range; 9, osc2.Wave; 17, osc2.Level; 24, 0.5 + (osc2.Tune + detune) / 16.0
      13, extra osc3.On; 7, osc3.Range; 10, osc3.Wave; 18, osc3.Level; 25, 0.5 + (osc3.Tune + uadOsc3Offset - detune) / 16.0
      15, extra noiseLevel.IsSome; 21, defaultArg noiseLevel 0.0; 22, flag whiteNoise
      34, flag (keyboard = "1/3" || keyboard = "full"); 35, flag (keyboard = "2/3" || keyboard = "full"); 32, decaySwitch ]
    @ [ for i in 0 .. 8 -> uadKnobs[i], values[i] ]

/// Accord des oscillateurs 2 et 3 de CA-72 (demi-tons) : celui de la fiche, puis corrigé pour battre comme UADx.
let mutable freeTune2, freeTune3 = osc2.Tune, osc3.Tune

/// Réglages de CA-72. Sa qualité (LO, la seule qui tient à plusieurs voix en direct) se règle à l’ouverture.
let freePanel solo decaySwitch detune (values: float[]) =
    let extra on = flag (on && not solo)
    [ 1, 0.0; 2, 0.0; 3, 0.0; 4, 1.0; 15, 0.0; 26, 0.0; 38, 1.0; 41, 0.0; 46, 0.0; 55, 0.0; 13, 1.0
      5, osc1.Range; 6, osc1.Wave; 14, osc1.Level
      17, extra osc2.On; 7, osc2.Range; 9, osc2.Wave; 18, osc2.Level; 8, 0.5 + (freeTune2 + detune) / 16.8
      22, extra osc3.On; 10, osc3.Range; 12, osc3.Wave; 23, osc3.Level; 11, 0.5 + (freeTune3 - detune) / 16.8
      19, extra noiseLevel.IsSome; 20, defaultArg noiseLevel 0.0; 21, flag (not whiteNoise)
      27, flag (keyboard = "1/3" || keyboard = "full"); 28, flag (keyboard = "2/3" || keyboard = "full"); 42, decaySwitch ]
    @ [ for i in 0 .. 8 -> freeKnobs[i], values[i] ]


// ── le banc : Pd et ses plugins ──

let rig = new Rig()
let work = rig.Work
let waitFor what (seconds: float) condition = rig.WaitFor what seconds condition
let send message = rig.Send message
let applyPanel box panel = rig.ApplyPanel box panel
let release b note = rig.Release b note
let play targets note held tail = rig.Play targets note held tail

let decibels x = 10.0 * log10 (x + 1e-12)

/// Tranche de mesure : au moins 20 ms et au moins quatre périodes entières (en dessous, une harmonique déborde sur sa voisine et le
/// niveau dépend de la phase). Une tranche commence toutes les 20 ms.
let period =
    let octave = match int (round (osc1.Range * 5.0)) with 0 -> -3.0 | n -> float n - 3.0
    float sampleRate / (440.0 * 2.0 ** ((float testNote - 69.0) / 12.0 + octave))
let periods = max 4.0 (ceil (0.02 * float sampleRate / period))
let frame = int (round (periods * period))
let hop = sampleRate / 50
let harmonics = [| 1; 2; 3; 4; 6; 8; 12; 16; 24 |] |> Array.filter (fun h -> float h / period < 0.35)

/// Niveau (dB) des harmoniques de la note, tranche par tranche, depuis l'attaque.
let profile (x: float[]) =
    let peak = x |> Array.fold (fun m v -> max m (abs v)) 0.0
    let onset = if peak < 1e-4 then 0 else x |> Array.findIndex (fun v -> abs v > 0.05 * peak)
    Array.init (max 0 ((x.Length - onset - frame) / hop + 1)) (fun f ->
        harmonics |> Array.map (fun h ->
            let w = 2.0 * Math.PI * float h * periods / float frame
            let mutable re, im = 0.0, 0.0
            for i in 0 .. frame - 1 do
                let hann = 1.0 - cos (2.0 * Math.PI * float i / float frame)
                let v = x[onset + f * hop + i] * hann
                re <- re + v * cos (w * float i)
                im <- im + v * sin (w * float i)
            decibels ((re * re + im * im) / float frame ** 2.0)))

/// Écart moyen (dB) entre deux profils, à niveau global égal ; rien ne compte sous -50 dB du plus fort.
let distance (reference: float[][]) (candidate: float[][]) =
    let count = min reference.Length candidate.Length
    let total (p: float[][]) = p |> Array.take count |> Array.averageBy (Array.sumBy (fun d -> 10.0 ** (d / 10.0))) |> decibels
    let shift = total reference - total candidate
    let top = reference |> Array.collect id |> Array.max
    let clip (d: float) = max (top - 50.0) d
    seq { for f in 0 .. count - 1 do
            for b in 0 .. harmonics.Length - 1 -> abs (clip (reference[f][b]) - clip (candidate[f][b] + shift)) }
    |> Seq.average

/// Part de l'énergie de la note jouée qui est bien sur ses harmoniques (celles de l'oscillateur 1) : près de 0 si une autre note sonne.
let onPitch note (x: float[]) =
    let start = sampleRate / 2
    let w0 = 2.0 * Math.PI / period * 2.0 ** (float (note - testNote) / 12.0)
    let length = sampleRate / 12   // courte : une note juste à quelques centièmes de ton près doit passer
    let energy = Seq.averageBy (fun i -> x[start + i] ** 2.0) (seq { 0 .. length - 1 })
    [ 1 .. 6 ]
    |> List.sumBy (fun h ->
        let mutable re, im = 0.0, 0.0
        for i in 0 .. length - 1 do
            let v = x[start + i] * (1.0 - cos (2.0 * Math.PI * float i / float length))
            re <- re + v * cos (w0 * float h * float i)
            im <- im + v * sin (w0 * float h * float i)
        2.0 * (re * re + im * im) / float length ** 2.0)
    |> fun harmonic -> harmonic / (energy + 1e-12)

/// Fréquence d'un oscillateur seul, cherchée autour de sa valeur attendue sur la troisième harmonique (toutes les ondes l'ont).
let frequency (expected: float) (x: float[]) =
    let start, length = sampleRate / 5, sampleRate
    let power f =
        let w = 2.0 * Math.PI * 3.0 * f / float sampleRate
        let mutable re, im = 0.0, 0.0
        for i in 0 .. length - 1 do
            let v = x[start + i] * (1.0 - cos (2.0 * Math.PI * float i / float length))
            re <- re + v * cos (w * float i)
            im <- im + v * sin (w * float i)
        re * re + im * im
    // du quart de hertz au millième, à plus ou moins un demi-ton
    let rec search centre width step =
        let best = [ centre - width .. step .. centre + width ] |> List.maxBy power
        if step < 0.002 then best else search best step (step / 8.0)
    search expected (expected * 0.03) 0.12

/// RMS (dBFS) de la note tenue, sans son attaque ni sa fin.
let heldRms (x: float[]) =
    let peak = x |> Array.fold (fun m v -> max m (abs v)) 1e-6
    let onset = x |> Array.findIndex (fun v -> abs v >= 0.05 * peak)
    let length = sampleRate * 12 / 10
    decibels (Seq.averageBy (fun i -> x[onset + i] ** 2.0) (seq { 0 .. min (length - 1) (x.Length - onset - 1) }))

try
    rig.Open [ 0 ] "uaudio_minimoog.vst3"
    rig.Open [ 1 .. boxes - 1 ] "CA-72.vst3"
    rig.WaitOpen [ 0 .. boxes - 1 ]
    Thread.Sleep 4000   // UADx se dit ouvert avant d’être prêt
    // qualité LO, gain automatique coupé : une seule fois, un changement de qualité fait taire CA-72 un instant.
    // Entropy à 0 : ce bouton imite la dispersion des composants, et deux CA-72 aux mêmes réglages diffèrent alors de
    // 1 à 4 dB (mesuré le 2026-12-28) ; à 0, ils sont identiques.
    for b in 1 .. 4 do applyPanel b ([ 59, 0.0; 57, 0.0; 48, 0.0 ] @ freePanel true 0.0 0.0 knobs)
    Thread.Sleep 1500
    play [ 1 .. 4 ] testNote 300 250 |> ignore

    // 1. le jumeau : un seul oscillateur, en dent de scie quelle que soit l'onde de la fiche (toutes les harmoniques, le filtre
    // s'y voit entier), et sans relâchement (sinon la fin d'une note couvre l'attaque de la suivante). On part des positions
    // de la fiche et on bouge un bouton à la fois, quatre positions à la fois ; seul un mieux est gardé.
    let held, tail = 900, 250
    let sawtooth = 0.4
    // la fin de la note ne compte pas : les deux synthés la coupent, chacun à sa façon
    let profile (x: float[]) = profile x |> Array.truncate ((held * sampleRate / 1000 - frame) / hop - 2)
    let compare (candidates: float[] list) =
        candidates |> List.iteri (fun i c -> applyPanel (i + 1) (freePanel true 0.0 0.0 c @ [ (6, sawtooth) ]))
        Thread.Sleep 250
        play [ 1 .. candidates.Length ] testNote held tail |> List.map profile
    applyPanel 0 (uadPanel true 0.0 0.0 knobs @ [ (8, sawtooth) ])
    Thread.Sleep 400
    play [ 0 ] testNote 200 tail |> ignore
    let reference = play [ 0 ] testNote held tail |> List.head |> profile
    if reference |> Array.forall (Array.forall (fun d -> d < -80.0)) then failwith "UADx is silent"
    let mutable best = knobs
    let first = distance reference (List.head (compare [ knobs ]))
    let mutable error = first
    for step in [ 0.12; 0.05; 0.02 ] do
        for k in [ 0; 1; 4; 3; 2; 5; 7; 6; 8 ] do
            let candidates =
                [ for s in [ -2.0; -1.0; 1.0; 2.0 ] ->
                      best |> Array.mapi (fun i v -> if i = k then Math.Clamp(v + s * step, 0.0, 1.0) else v) ]
            for c, p in List.zip candidates (compare candidates) do
                let e = distance reference p
                if e < error - 0.02 then
                    error <- e
                    best <- c
    let again = play [ 0 ] testNote held tail |> List.head |> profile
    let last = distance reference (List.head (compare [ best ]))
    // les deux synthés suivent-ils le clavier ?
    for n in [ testNote + 7; testNote; testNote + 12 ] do
        for b, x in List.zip [ 0; 1 ] (play [ 0; 1 ] n 1100 tail) do
            if onPitch n x < 0.5 then failwithf "%s: note %d is not the one heard on %s (%.2f)" name n (if b = 0 then "UADx" else "CA-72") (onPitch n x)
    printfn "%s: difference between the two synths %.1f dB -> %.1f dB (UADx with itself: %.1f dB)" name first last (distance reference again)
    for i in 0 .. 8 do
        if abs (best[i] - knobs[i]) > 0.001 then printfn "   %-17s %4.1f on UADx, %4.1f on CA-72" knobNames[i] (10.0 * knobs[i]) (10.0 * best[i])

    // 2. les battements : chaque oscillateur seul, puis CA-72 réaccordé pour garder l'écart qu'a UADx (son bouton d'accord n'est pas exact :
    // 0,06 à 0,1 demi-ton de trop sur l’oscillateur 2, donc un battement deux fois plus rapide ; mesuré le 2026-12-28)
    let hertz (o: Oscillator) = float sampleRate / period * 2.0 ** ((o.Range - osc1.Range) * 5.0)
    let alone which =
        let only = [ for k in 1 .. 3 -> flag (k = which) ]
        let o = [ osc1; osc2; osc3 ][which - 1]
        applyPanel 0 (uadPanel false 0.0 0.0 knobs @ List.zip [ 11; 12; 13 ] only @ [ (15, 0.0) ])
        applyPanel 1 (freePanel false 0.0 0.0 best @ List.zip [ 13; 17; 22 ] only @ [ (19, 0.0) ])
        Thread.Sleep 250
        play [ 0; 1 ] testNote 1300 tail |> List.map (frequency (hertz o * 2.0 ** (o.Tune / 12.0)))
    let interval (o: Oscillator) (high: float) (low: float) = 12.0 * Math.Log2(high / low) - 12.0 * Math.Log2(hertz o / hertz osc1)
    let others = [ if osc2.On then 2, osc2
                   if osc3.On then 3, osc3 ]
    if not others.IsEmpty then
        for pass in 1 .. 3 do
            let first = alone 1
            for which, o in others do
                let both = alone which
                let uad, free = interval o both[0] first[0], interval o both[1] first[1]
                if pass < 3 then
                    if which = 2 then freeTune2 <- freeTune2 + uad - free else freeTune3 <- freeTune3 + uad - free
                if pass <> 2 then
                    printfn "   osc%d against osc1 (%s): UADx %+.3f, CA-72 %+.3f semitones, beating %.2f and %.2f Hz" which (if pass = 1 then "before" else "after") uad free
                        (abs (hertz o * (2.0 ** (uad / 12.0) - 1.0))) (abs (hertz o * (2.0 ** (free / 12.0) - 1.0)))

    // 3. le son complet, au même RMS (oscillateurs désaccordés d'un demi-ton pendant la mesure :
    // leurs battements, sinon lents de plusieurs secondes, s'y moyennent)
    applyPanel 0 (uadPanel false 0.0 0.5 knobs)
    applyPanel 1 (freePanel false 0.0 0.5 best)
    Thread.Sleep 400
    let notes = [ max uadLowest (testNote - 5); testNote; testNote + 7 ]
    let measure () =
        let takes = notes |> List.map (fun n -> play [ 0; 1 ] n 1300 250)
        [ 0; 1 ] |> List.map (fun i -> takes |> List.averageBy (fun t -> heldRms t[i]))
    let mutable uadVolume, freeLevel = 0.35, 0.0
    let setVolumes () =
        applyPanel 0 [ (40, uadVolume) ]
        applyPanel 1 [ (56, (freeLevel + 30.0) / 42.0) ]
        Thread.Sleep 250
    for _ in 1 .. 4 do
        setVolumes ()
        let levels = measure ()
        printfn "   volume %.2f -> %.1f dB, level %.1f -> %.1f dB" uadVolume levels[0] freeLevel levels[1]
        uadVolume <- Math.Clamp(uadVolume * 10.0 ** ((targetRms - levels[0]) / 40.0), 0.02, 1.0)
        freeLevel <- Math.Clamp(freeLevel + targetRms - levels[1], -30.0, 12.0)
    setVolumes ()
    let levels = measure ()
    printfn "   RMS of a held note: UADx %.1f dB, CA-72 %.1f dB (target %.1f)" levels[0] levels[1] targetRms
    if levels |> List.exists (fun l -> abs (l - targetRms) > 1.5) then printfn "   WARNING: more than 1.5 dB from the target"

    // 4. les presets, avec le vrai désaccord et le relâchement
    applyPanel 0 (uadPanel false decaySwitch 0.0 knobs)
    applyPanel 1 (freePanel false decaySwitch 0.0 best @ [ (56, (max -30.0 (freeLevel + mixOffset) + 30.0) / 42.0) ])
    Thread.Sleep 400
    let presets = Path.Combine(bankRoot, "presets")
    Directory.CreateDirectory presets |> ignore
    let files = [ (1, Path.Combine(presets, name + ".vstpreset")) ]
    let started = DateTime.UtcNow
    for b, file in files do send (sprintf "plugin %d program_write %s" b file)
    waitFor "the presets" 10.0 (fun () -> files |> List.forall (fun (_, f) -> File.Exists f && File.GetLastWriteTimeUtc f >= started.AddSeconds -1.0 && FileInfo(f).Length > 0L))
    for _, file in files do printfn "   %s" (Path.GetRelativePath(bankRoot, file))

    // 5. de quoi comparer à l'oreille
    match listenDir with
    | None -> ()
    | Some dir ->
        Directory.CreateDirectory dir |> ignore
        let targets = [ 0, "uad"; 1, "free" ]
        for b, label in targets do send (sprintf "record %d open -bytes 3 %s" b (Path.Combine(dir, sprintf "%s-%s.wav" name label)))
        Thread.Sleep 100
        for b, _ in targets do send (sprintf "record %d start" b)
        for offset, ms in [ 0, 700; 7, 350; 12, 350; 10, 700; 5, 350; 3, 350; 0, 1500 ] do
            for b, _ in targets do send (sprintf "plugin %d midi_note 1 %d 100" b (testNote + offset))
            Thread.Sleep(ms - 40)
            for b, _ in targets do release b (testNote + offset)
            Thread.Sleep 40
        Thread.Sleep 700
        for b, _ in targets do send (sprintf "record %d stop" b)
        Thread.Sleep 200
finally
    (rig :> IDisposable).Dispose()
