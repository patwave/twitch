// Les six sons de l'orgue Pipewright (synths/pipewright), mis au même niveau, pour le catalogue des sons.
//
//   dotnet fsi bank/organpresets.fsx <banque>
//
// Registrations tirées de celles d'usine (Wright Instruments, crates/keys/src/pipe/sounds.rs, licence MIT). Tous leurs jeux sont posés
// sur le clavier « Choir », le seul que les voix jouent : la boîte d'expression et le tremblant agissent ainsi sur tous.
// Église du plugin à zéro : la salle commune s'applique. Sortie : <banque>/presets/<nom>.vstpreset.

#load "cli/src/Pd.fs"
#load "synthrig.fs"

open System
open System.IO
open System.Text
open System.Text.Json.Nodes
open System.Threading
open Synthrig

let bank =
    match fsi.CommandLineArgs |> List.ofArray with
    | [ _; bank ] when File.Exists(Path.Combine(bank, "bank.json")) -> Path.GetFullPath bank
    | _ -> failwith "usage: dotnet fsi bank/organpresets.fsx <bank>"

/// Rangs : numéros de la table RANKS (crates/keys/src/pipe/ranks.rs). Trem : profondeur du tremblant (0 à 1).
type Registration = { Name: string; Ranks: int list; Trem: float }
let registrations =
    [ { Name = "organ-flutes"; Ranks = [ 19; 28 ]; Trem = 0.0 }                       // Bourdon 8, Chimney flute 4
      { Name = "organ-cromorne"; Ranks = [ 72; 28 ]; Trem = 0.0 }                     // Cromorne 8, Chimney flute 4
      { Name = "organ-oboe"; Ranks = [ 70; 21 ]; Trem = 0.4 }                         // Oboe 8, Chimney flute 8
      { Name = "organ-principal"; Ranks = [ 3 ]; Trem = 0.0 }                         // Principal 8
      { Name = "organ-plenum"; Ranks = [ 3; 7; 13; 50 ]; Trem = 0.0 }                 // Principal 8, Octave 4, Fifteenth 2, Mixture V
      { Name = "organ-pedal"; Ranks = [ 17; 24 ]; Trem = 0.0 } ]                      // Sub bass 16, Bass flute 8

/// Place des jeux d'origine (USUAL, pipe/mod.rs) ; les 14 du « Choir » viennent après ceux de « Great » et de « Swell ».
let usual =
    [| 1; 3; 4; 20; 22; 38; 7; 27; 12; 13; 50; 54; 62; 66
       18; 15; 21; 39; 43; 8; 29; 32; 53; 64; 67; 70; 74; 77
       19; 6; 41; 44; 28; 30; 31; 33; 34; 51; 72; 73; 71; 80
       16; 2; 17; 37; 6; 24; 46; 9; 10; 58; 61; 63; 66; 77 |]
let choir = 28

let readState (path: string) =
    let bytes = File.ReadAllBytes path
    let list = int (BitConverter.ToInt64(bytes, 40))
    let offset, size = int (BitConverter.ToInt64(bytes, list + 12)), int (BitConverter.ToInt64(bytes, list + 20))
    bytes[0..39], (JsonNode.Parse(Encoding.UTF8.GetString(bytes, offset, size))).AsObject()

let writeState (path: string) (header: byte[]) (state: JsonObject) =
    let options = Text.Json.JsonSerializerOptions(Encoder = Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping)
    let data = Encoding.UTF8.GetBytes(state.ToJsonString options)
    use w = new BinaryWriter(File.Create path)
    w.Write header
    w.Write(int64 (48 + data.Length))
    w.Write data
    w.Write(Encoding.ASCII.GetBytes "List")
    w.Write 1
    w.Write(Encoding.ASCII.GetBytes "Comp")
    w.Write 48L
    w.Write(int64 data.Length)

let setNumber (state: JsonObject) (name: string) (value: float) = (state["params"].[name]).["f32"] <- JsonValue.Create value
let setSwitch (state: JsonObject) (name: string) (value: bool) = (state["params"].[name]).["bool"] <- JsonValue.Create value
/// « level » va de −24 à 24 dB, enregistré de 0 à 1.
let setLevel state decibels = setNumber state "level" ((Math.Clamp(decibels, -24.0, 24.0) + 24.0) / 48.0)

let build (blank: JsonObject) (r: Registration) =
    let state = (blank.DeepClone()).AsObject()
    let placed = Array.copy usual
    r.Ranks |> List.iteri (fun i rank -> placed[choir + i] <- rank)
    for division in [ "great"; "swell"; "choir"; "pedal" ] do
        for i in 1 .. 14 do setSwitch state (sprintf "%s%d" division i) (division = "choir" && i <= r.Ranks.Length)
    for coupler in [ "s_g"; "c_g"; "c_s"; "g_p"; "s_p"; "c_p"; "trem_g"; "trem_s"; "solo"; "deep"; "tutti" ] do setSwitch state coupler false
    // toujours branché : sa force à zéro l'arrête, et bouge ainsi sous une note tenue
    setSwitch state "trem_c" true
    setNumber state "trem_deep" r.Trem
    (state["params"].["play"]).["i32"] <- JsonValue.Create 2
    setNumber state "feet_below" 0.0
    setNumber state "space_mix" 0.0
    setNumber state "far" 0.0
    setNumber state "spread" 0.4
    setNumber state "blower" 0.0   // la soufflerie ferait un souffle sans fin sous la musique
    let tables = JsonObject()
    tables["stops"] <- JsonValue.Create(placed |> Array.map string |> String.concat " ")
    state["fields"]["tables"] <- JsonValue.Create(tables.ToJsonString())
    state["fields"]["sound"] <- JsonValue.Create r.Name
    state

/// RMS (dBFS) des 400 ms les plus forts, comme synthpresets.fsx.
let loudest (x: float[]) =
    let step = sampleRate / 20
    [| for i in 0 .. x.Length / step - 1 -> Seq.averageBy (fun k -> x[i * step + k] ** 2.0) (seq { 0 .. step - 1 }) |]
    |> Array.windowed 8 |> Array.map Array.average |> Array.max |> fun p -> 10.0 * log10 (p + 1e-12)
let targetRms = -20.0
/// 6 dB de plus que les autres synthés : sur la même pièce (Invention 4), l'orgue sortait à −29 LUFS et le Moog à −23 (mesuré le 2026-12-29).
let organOffset = mixOffset + 6.0

let run () =
    use rig = new Rig()
    let all = [ 0 .. boxes - 1 ]
    rig.Open all "pipewright.vst3"
    rig.WaitOpen all
    Thread.Sleep 1000
    let blankPath = Path.Combine(rig.Work, "blank.vstpreset")
    rig.Send(sprintf "plugin 0 program_write %s" blankPath)
    rig.WaitFor "the plugin state" 5.0 (fun () -> File.Exists blankPath && FileInfo(blankPath).Length > 1000L)
    Thread.Sleep 100
    let header, blank = readState blankPath
    for group in registrations |> List.chunkBySize boxes do
        let states = group |> List.map (build blank)
        let levels = Array.zeroCreate<float> group.Length
        for pass in 1 .. 3 do
            List.zip group states |> List.iteri (fun b (r, state) ->
                setLevel state levels[b]
                let path = Path.Combine(rig.Work, r.Name + ".vstpreset")
                writeState path header state
                rig.Send(sprintf "plugin %d program_read %s" b path))
            Thread.Sleep 700
            // la pédale joue des basses : une note plus grave
            for bass in [ false; true ] do
                let targets = group |> List.indexed |> List.filter (fun (_, r) -> (r.Name = "organ-pedal") = bass) |> List.map fst
                if not targets.IsEmpty then
                    rig.Play targets (if bass then 43 else 60) 1300 300
                    |> List.iter2 (fun b x ->
                        let heard = loudest x
                        printfn "pass %d  %-16s %6.1f dB at level %5.1f" pass group[b].Name heard levels[b]
                        if heard < -90.0 then failwithf "%s is silent" group[b].Name
                        if pass < 3 then levels[b] <- levels[b] + targetRms - heard) targets
        List.zip group states |> List.iteri (fun b (r, state) ->
            setLevel state (levels[b] + organOffset)
            if levels[b] + organOffset < -24.0 then printfn "%s: level limited to -24 dB" r.Name
            writeState (Path.Combine(bank, "presets", r.Name + ".vstpreset")) header state)
run ()
