// Niveau perçu des synthés du catalogue, tous sur la même petite phrase, et remontée des trop faibles.
//   dotnet fsi bank/synthlevels.fsx <banque> <plugin.vst3> [--raise <LUFS>]   # un plugin par lancement, moins d'une minute ; les plugins peuvent tourner ensemble
// Sans --raise, il mesure seulement. Avec, les sons à plus de 1,5 dB sous le niveau donné y sont amenés par leur bouton de
// volume, dans leur preset ; aucun n'est baissé. Mesure : pondération K (ITU-R BS.1770), blocs de 400 ms, vélocité 76, sans salle.
#r "nuget: Tomlyn, 0.19.0"
#load "Midi.fs" "Excerpt.fs" "SynthKnobs.fs" "Expert.fs" "Instrumentation.fs" "cli/src/Pd.fs" "synthrig.fs"
open System
open System.IO
open System.Text
open System.Text.Json.Nodes
open System.Threading
open Synthrig

let root, plugin, target =
    match List.tail (List.ofArray fsi.CommandLineArgs) with
    | [ bank; plugin ] when File.Exists(Path.Combine(bank, "bank.json")) -> Path.GetFullPath bank, plugin, None
    | [ bank; plugin; "--raise"; level ] when File.Exists(Path.Combine(bank, "bank.json")) -> Path.GetFullPath bank, plugin, Some(float level)
    | _ -> failwith "usage: dotnet fsi bank/synthlevels.fsx <bank> <plugin.vst3> [--raise <LUFS>]"

let sounds =
    let aside = Instrumentation.lireHorsPartitions root
    Instrumentation.lireCatalogue root |> Map.toList
    |> List.filter (fun (name, r) -> r.Vst = plugin && not (aside.ContainsKey name))
    |> List.map (fun (name, r) -> name, Path.Combine(root, r.Preset))
if sounds.IsEmpty then failwithf "no sound of the catalogue uses %s" plugin

// pondération K (BS.1770, 48 kHz)
let biquad (b0, b1, b2, a1, a2) (x: float[]) =
    let y = Array.zeroCreate x.Length
    let mutable x1, x2, y1, y2 = 0., 0., 0., 0.
    for i in 0 .. x.Length - 1 do
        let v = b0 * x[i] + b1 * x1 + b2 * x2 - a1 * y1 - a2 * y2
        x2 <- x1; x1 <- x[i]; y2 <- y1; y1 <- v; y[i] <- v
    y
let k x = x |> biquad (1.53512485958697, -2.69169618940638, 1.19839281085285, -1.69065929318241, 0.73248077421585) |> biquad (1.0, -2.0, 1.0, -1.99004745483398, 0.99007225036621)
/// moyenne des blocs de 400 ms à moins de 10 dB du plus fort
let loudness (chans: float[][]) =
    let w = chans |> Array.map k
    let step = 4800
    let e = [| for i in 0 .. w[0].Length / step - 4 -> w |> Array.sumBy (fun c -> let mutable s = 0. in (for j in i * step .. i * step + 4 * step - 1 do s <- s + c[j] * c[j]); s / float (4 * step)) |]
    let top = Array.max e
    -0.691 + 10. * log10 (e |> Array.filter (fun v -> v > top / 10.) |> Array.average |> fun p -> p + 1e-12)
let readTake path =
    let bytes = File.ReadAllBytes path
    let d = (Encoding.Latin1.GetString bytes).IndexOf("data", StringComparison.Ordinal) + 8
    let n = (bytes.Length - d) / 8
    [| for c in 0 .. 1 -> Array.init n (fun i -> float (BitConverter.ToSingle(bytes, d + 8 * i + 4 * c))) |]

/// Volume de sortie en dB : « level » chez CA-72 et l'orgue, « volume » (−60 à 12 dB, enregistré de 0 à 1) chez les autres Wright.
let raiseBy decibels (source: string) (destination: string) =
    let header, state = readState source
    let p = state["params"]
    let write (name: string) (v: float) = p[name] <- JsonNode.Parse(sprintf """{"f32":%s}""" (v.ToString Globalization.CultureInfo.InvariantCulture))
    let value (name: string) = p[name].["f32"].GetValue<float>()
    if plugin = "CA-72.vst3" then write "level" (min 12.0 (value "level" + decibels))
    else write "volume" (min 1.0 (value "volume" + decibels / 72.0))
    writeState destination header state

do
    use rig = new Rig()
    let all = [ 0 .. boxes - 1 ]
    rig.Open all plugin
    rig.WaitOpen all
    Thread.Sleep 1500
    for group in sounds |> List.chunkBySize boxes do
        let ids = [ 0 .. group.Length - 1 ]
        let measure (paths: string list) =
            paths |> List.iteri (fun b path -> rig.Send(sprintf "plugin %d program_read %s" b path))
            Thread.Sleep 1000
            let take b = Path.Combine(rig.Work, sprintf "take%d.wav" b)
            for b in ids do rig.Send(sprintf "record %d open -bytes 4 %s" b (take b))
            Thread.Sleep 60
            for b in ids do rig.Send(sprintf "record %d start" b)
            for note, ms in [ 60, 250; 64, 250; 67, 250; 65, 250; 62, 500; 60, 1000 ] do
                for b in ids do rig.Send(sprintf "plugin %d midi_note 1 %d 76" b note)
                Thread.Sleep(ms - 20)
                for b in ids do rig.Send(sprintf "plugin %d midi_noteoff 1 %d" b note)
                Thread.Sleep 20
            Thread.Sleep 300
            for b in ids do rig.Send(sprintf "record %d stop" b)
            Thread.Sleep 150
            ids |> List.map (take >> readTake >> loudness)
        // deux prises : un son qui bouge ne sort pas deux fois au même niveau
        let twice paths = List.map2 (fun a b -> (a + b) / 2.0) (measure paths) (measure paths)
        let before = twice (List.map snd group)
        let gains = before |> List.map (fun l -> match target with Some t when l < t - 1.5 -> t - l | _ -> 0.0)
        if gains |> List.forall ((=) 0.0) then
            List.iter2 (fun (name, _) l -> printfn "%-26s %6.1f LUFS" name l) group before
        else
            let trials =
                List.map2 (fun (name, path) gain ->
                    if gain = 0.0 then path
                    else
                        let trial = Path.Combine(rig.Work, name + ".vstpreset")
                        raiseBy gain path trial
                        trial) group gains
            let after = twice trials
            for ((name, path), gain, trial), (b, a) in List.zip (List.zip3 group gains trials) (List.zip before after) do
                if gain = 0.0 then printfn "%-26s %6.1f LUFS" name b
                elif abs (a - b - gain) > 2.0 then printfn "%-26s %6.1f LUFS, asked for %+.1f dB, got %+.1f: preset left as it was" name b gain (a - b)
                else
                    File.Copy(trial, path, true)
                    printfn "%-26s %6.1f -> %.1f LUFS (%+.1f dB)" name b a gain
