// Toucher d'un synthé : la vélocité à lui envoyer, note par note, pour que les nuances écrites gardent leur équilibre.
//   dotnet fsi bank/synthtouch.fsx measure <banque> <son>                                   # une minute au plus : presets/<son>.levels.tsv
//   dotnet fsi bank/synthtouch.fsx table <banque> <son> --like <son> [--contrast 0.45]      # immédiat : presets/<son>.touch.tsv
// `measure` relève le niveau perçu du son (pondération K, ITU-R BS.1770, bloc de 400 ms le plus fort), note tenue 0,8 s.
// `table` compare deux relevés : le son suit la force du modèle (un piano) à chaque hauteur, puis l'écart entre doux et fort est
// réduit à `--contrast` (1 : celui du modèle) en remontant le doux ; le fort ne bouge pas. Le lecteur lit la table par la ligne
// `touch = "presets/<son>.touch.tsv"` du son, dans instrumentation.toml. Rien n'est propre à un morceau.
#r "nuget: Tomlyn, 0.19.0"
#load "Midi.fs" "Excerpt.fs" "SynthKnobs.fs" "Expert.fs" "Instrumentation.fs" "cli/src/Pd.fs" "synthrig.fs"
open System
open System.IO
open System.Text
open System.Threading
open Synthrig

let usage = "usage: dotnet fsi bank/synthtouch.fsx measure <bank> <sound> | table <bank> <sound> --like <sound> [--contrast <0..1>]"
let args = List.tail (List.ofArray fsi.CommandLineArgs)
let option name = args |> List.tryFindIndex ((=) name) |> Option.map (fun i -> args[i + 1])
let action, root, sound =
    match args with
    | action :: bank :: sound :: _ when List.contains action [ "measure"; "table" ] && File.Exists(Path.Combine(bank, "bank.json")) -> action, Path.GetFullPath bank, sound
    | _ -> failwith usage
let catalogue = Instrumentation.lireCatalogue root
let levelsOf name = Path.Combine(root, "presets", name + ".levels.tsv")
let velocities = [ 25; 45; 65; 90; 115 ]
let invariant (v: float) = v.ToString("0.0", Globalization.CultureInfo.InvariantCulture)

// pondération K (BS.1770, 48 kHz)
let biquad (b0, b1, b2, a1, a2) (x: float[]) =
    let y = Array.zeroCreate x.Length
    let mutable x1, x2, y1, y2 = 0., 0., 0., 0.
    for i in 0 .. x.Length - 1 do
        let v = b0 * x[i] + b1 * x1 + b2 * x2 - a1 * y1 - a2 * y2
        x2 <- x1; x1 <- x[i]; y2 <- y1; y1 <- v; y[i] <- v
    y
let k x = x |> biquad (1.53512485958697, -2.69169618940638, 1.19839281085285, -1.69065929318241, 0.73248077421585) |> biquad (1.0, -2.0, 1.0, -1.99004745483398, 0.99007225036621)
let loudest (channels: float[][]) =
    let w = channels |> Array.map k
    let step = 2400
    let power = [| for i in 0 .. w[0].Length / step - 1 -> w |> Array.sumBy (fun c -> let mutable s = 0. in (for j in i * step .. (i + 1) * step - 1 do s <- s + c[j] * c[j]); s / float step) |]
    -0.691 + 10. * log10 ((power |> Array.windowed 8 |> Array.map Array.average |> Array.max) + 1e-12)
let readTake path =
    let bytes = File.ReadAllBytes path
    let d = (Encoding.Latin1.GetString bytes).IndexOf("data", StringComparison.Ordinal) + 8
    let n = (bytes.Length - d) / 8
    [| for c in 0 .. 1 -> Array.init n (fun i -> float (BitConverter.ToSingle(bytes, d + 8 * i + 4 * c))) |]

let measure () =
    let r = catalogue[sound]
    if r.Vst = "" then failwithf "%s is not played by a plugin" sound
    // le grand piano prend trop de mémoire pour cinq boîtes : une seule, et moins de notes
    let heavy = r.Vst.StartsWith "uaudio"
    let count = if heavy then 1 else boxes
    let notes = if heavy then [ 36; 48; 60; 69; 78; 87 ] else [ 33 .. 5 .. 93 ]
    use rig = new Rig()
    let all = [ 0 .. count - 1 ]
    rig.Open all r.Vst
    rig.WaitOpen all
    Thread.Sleep(if heavy then 6000 else 1500)
    let preset = Path.Combine(root, r.Preset)
    if File.Exists preset then
        for b in all do rig.Send(sprintf "plugin %d program_read %s" b preset)
        Thread.Sleep 1000
    let lines =
        [ yield "note\tvelocity\tlevel"
          for note in notes do
            for group in List.chunkBySize count velocities do
                let ids = [ 0 .. group.Length - 1 ]
                let take b = Path.Combine(rig.Work, sprintf "take%d.wav" b)
                for b in ids do rig.Send(sprintf "record %d open -bytes 4 %s" b (take b))
                Thread.Sleep 50
                for b in ids do rig.Send(sprintf "record %d start" b)
                Thread.Sleep 30
                List.iter2 (fun b v -> rig.Send(sprintf "plugin %d midi_note 1 %d %d" b note v)) ids group
                Thread.Sleep 800
                for b in ids do rig.Release b note
                Thread.Sleep 350
                for b in ids do rig.Send(sprintf "record %d stop" b)
                Thread.Sleep 120
                yield! List.map2 (fun b v -> sprintf "%d\t%d\t%s" note v (invariant (loudest (readTake (take b))))) ids group ]
    File.WriteAllLines(levelsOf sound, lines)
    printfn "%s: %d notes measured" sound (lines.Length - 1)

let table () =
    let like = match option "--like" with Some s -> s | None -> failwith usage
    let contrast = match option "--contrast" with Some c -> float c | None -> 0.45
    if contrast <= 0.0 || contrast > 1.0 then failwithf "--contrast %g, expected above 0 and up to 1" contrast
    /// interpolation linéaire, prolongée aux bouts
    let along (points: (float * float) list) x =
        let pairs = List.pairwise points
        let (x0, y0), (x1, y1) = pairs |> List.tryFind (fun (_, (b, _)) -> x <= b) |> Option.defaultValue (List.last pairs)
        y0 + (y1 - y0) * (x - x0) / (x1 - x0)
    let levels name =
        if not (File.Exists(levelsOf name)) then failwithf "%s is not measured yet: run measure first" name
        let rows = File.ReadAllLines(levelsOf name) |> List.ofArray |> List.tail |> List.map (fun l -> let c = l.Split '\t' in float c[0], (float c[1], float c[2]))
        let byNote = rows |> List.groupBy fst |> List.map (fun (n, l) -> n, List.map snd l)
        fun (note: float) (velocity: float) -> along [ for n, l in byNote -> n, along l velocity ] note
    let own, model = levels sound, levels like
    let curve = catalogue[like].Courbe
    let modelAt note velocity = model note (if curve.IsEmpty then velocity else along curve velocity)
    // le son garde son niveau d'ensemble : écart moyen avec le modèle, au milieu du clavier et des nuances
    let offset = [ for n in 45 .. 5 .. 85 do for v in 30 .. 10 .. 100 -> own (float n) (float v) - modelAt (float n) (float v) ] |> List.average
    let forte = modelAt 65.0 100.0 + offset
    let goal note velocity = forte + contrast * (modelAt note velocity + offset - forte)
    let written = [ 1; 10; 20; 30; 40; 50; 60; 70; 80; 90; 100; 110; 127 ]
    let lines =
        [ yield "note\twritten\tplayed"
          for note in 33 .. 5 .. 93 do
            for v in written do
                let g = goal (float note) (float v)
                yield sprintf "%d\t%d\t%d" note v ([ 1 .. 127 ] |> List.minBy (fun p -> abs (own (float note) (float p) - g))) ]
    File.WriteAllLines(Path.Combine(root, "presets", sound + ".touch.tsv"), lines)
    printfn "%s follows %s, contrast %g: presets/%s.touch.tsv" sound like contrast sound

if action = "measure" then measure () else table ()
