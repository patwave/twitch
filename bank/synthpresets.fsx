// Les presets d'usine de CA-72, mis au même niveau et rangés par catégorie, pour le catalogue des sons.
//
//   dotnet fsi bank/synthpresets.fsx <banque> <presets.toml de CA-72>
//
// presets.toml vient du dépôt de CA-72, à la version installée (crates/ca72-plugin/sounds/presets.toml, licence Apache 2.0) :
// il donne les étiquettes, que le plugin n'enregistre pas. Sorties : <banque>/presets/<nom>.vstpreset, et à l'écran les entrées
// à coller dans instrumentation.toml.
//
// Le plugin n'offre pas ses presets à l'hôte ; il sait passer au suivant sur un contrôleur MIDI, réglage gardé par poste. On lui donne
// donc un dossier de réglages temporaire (IDLE_FOUNDRY_SHARED), on le fait défiler, et chaque état enregistré dit son nom.

#r "nuget: Tomlyn, 0.19.0"
#load "cli/src/Pd.fs"
#load "synthrig.fs"

open System
open System.IO
open System.Text
open System.Text.Json.Nodes
open System.Threading
open Tomlyn
open Tomlyn.Model
open Synthrig

let bank, soundsPath =
    match fsi.CommandLineArgs |> List.ofArray with
    | [ _; bank; sounds ] when File.Exists(Path.Combine(bank, "bank.json")) -> Path.GetFullPath bank, sounds
    | _ -> failwith "usage: dotnet fsi bank/synthpresets.fsx <bank> <presets.toml of CA-72>"

/// Même niveau que les sons de synthtwin.fsx.
let targetRms = -20.0
let plugin = "CA-72.vst3"

// ── un .vstpreset : en-tête (offset de la liste en 40), état du plugin (du JSON), liste des morceaux ──

let readState (path: string) =
    let bytes = File.ReadAllBytes path
    let list = int (BitConverter.ToInt64(bytes, 40))
    if Encoding.ASCII.GetString(bytes, list, 4) <> "List" then failwithf "%s: not a preset" path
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

let field (state: JsonObject) (name: string) = (state["fields"].[name]).GetValue<string>()
let number (state: JsonObject) (name: string) = (state["params"].[name].["f32"]).GetValue<float>()
let setNumber (state: JsonObject) (name: string) (value: float) = state["params"][name]["f32"] <- JsonValue.Create value
let presetName state = (JsonNode.Parse(field state "preset")).GetValue<string>()

// ── ce que dit le dépôt ──

type Factory = { Name: string; Tags: string list; Values: TomlTable }
let factory =
    [ for t in (Toml.ToModel(File.ReadAllText soundsPath)["preset"] :?> TomlTableArray) ->
        { Name = string t["name"]; Tags = [ for x in (t["tags"] :?> TomlArray) -> string x ]; Values = t["values"] :?> TomlTable } ]

/// Catégorie du dock : la première étiquette reconnue, dans cet ordre.
let categories =
    [ "drums", "drums"; "fx", "effects"; "arp", "arpeggios"; "bass", "bass"; "lead", "lead"; "brass", "brass"; "woodwind", "woodwind"
      "strings", "strings"; "pad", "pads"; "organ", "keys"; "keys", "keys"; "bell", "bells"; "fat", "lead" ]
let category (f: Factory) =
    categories |> List.tryFind (fun (tag, _) -> List.contains tag f.Tags) |> Option.map snd |> Option.defaultValue "other"
/// Le son libre qui remplace le synthé quand il ne peut pas jouer.
let fallback c = if List.contains c [ "pads"; "strings"; "bells"; "effects"; "woodwind" ] then "generaluser-gs-11-097-mystery-pad" else "generaluser-gs-11-101-bright-saw-stack"
let testNote c = if c = "bass" then 40 elif c = "drums" then 48 else 60
let slug (name: string) = name.ToLowerInvariant().Replace(' ', '-')

let decibels x = 10.0 * log10 (x + 1e-12)
/// RMS (dBFS) des 400 ms les plus forts : la même mesure pour un son tenu et pour un son frappé.
let loudest (x: float[]) =
    let step = sampleRate / 20
    let slices = [| for i in 0 .. x.Length / step - 1 -> Seq.averageBy (fun k -> x[i * step + k] ** 2.0) (seq { 0 .. step - 1 }) |]
    slices |> Array.windowed 8 |> Array.map Array.average |> Array.max |> decibels

let run () =
    let settings = Directory.CreateTempSubdirectory("synthpresets-").FullName
    Directory.CreateDirectory(Path.Combine(settings, "CA-72")) |> ignore
    File.WriteAllText(Path.Combine(settings, "CA-72", "settings.toml"), "format = 1\n[preset_actions]\nnext_preset = { channel = 1, cc = 20 }\n")
    Environment.SetEnvironmentVariable("IDLE_FOUNDRY_SHARED", settings)
    use _ = { new IDisposable with member _.Dispose() = Directory.Delete(settings, true) }
    use rig = new Rig()
    let all = [ 0 .. boxes - 1 ]
    rig.Open all plugin
    rig.WaitOpen all
    Thread.Sleep 1500
    let temporary name = Path.Combine(rig.Work, name + ".vstpreset")
    let save b name =
        let path = temporary name
        File.Delete path
        rig.Send(sprintf "plugin %d program_write %s" b path)
        rig.WaitFor name 5.0 (fun () -> File.Exists path && FileInfo(path).Length > 1000L)
        Thread.Sleep 40
        readState path

    // 1. défiler
    let header, _ = save 0 "start"
    let states = Collections.Generic.Dictionary<string, JsonObject>()
    let mutable turns = 0
    while states.Count < factory.Length && turns < factory.Length + 5 do
        turns <- turns + 1
        rig.Send "plugin 0 midi_cc 1 20 127"
        Thread.Sleep 60
        rig.Send "plugin 0 midi_cc 1 20 0"
        Thread.Sleep 300
        let _, state = save 0 "current"
        states[presetName state] <- state
    let missing = factory |> List.filter (fun f -> not (states.ContainsKey f.Name))
    if not missing.IsEmpty then failwithf "presets never seen (%d of %d): %s" missing.Length factory.Length (missing |> List.map (fun f -> f.Name) |> String.concat ", ")
    // l'état enregistré doit porter les valeurs du dépôt : sinon il a été lu avant la fin du chargement
    for f in factory do
        for key in [ "cutoff"; "emphasis"; "loudness_decay"; "filter_decay"; "osc2_frequency" ] do
            match f.Values.TryGetValue key with
            | true, v when abs (Convert.ToDouble v - number states[f.Name] key) > 0.01 -> failwithf "%s: %s is %g, expected %O" f.Name key (number states[f.Name] key) v
            | _ -> ()

    // 2. le même niveau pour tous : on joue, on corrige LEVEL, on rejoue
    for state in states.Values do state["params"]["quality"]["string"] <- JsonValue.Create "lo"
    let levels = Collections.Generic.Dictionary<string, float>()
    for note, sameNote in factory |> List.groupBy (category >> testNote) do
        for group in List.chunkBySize boxes sameNote do
            for pass in 1 .. 2 do
                group |> List.iteri (fun b f ->
                    let path = temporary (slug f.Name)
                    writeState path header states[f.Name]
                    rig.Send(sprintf "plugin %d program_read %s" b path))
                Thread.Sleep 700
                rig.Play [ 0 .. group.Length - 1 ] note 1300 200
                |> List.iteri (fun b x ->
                    let f = group[b]
                    let level = loudest x
                    levels[f.Name] <- level
                    if pass = 1 then setNumber states[f.Name] "level" (Math.Clamp(number states[f.Name] "level" + targetRms - level, -30.0, 12.0)))
    let folder = Path.Combine(bank, "presets")
    for state in states.Values do setNumber state "level" (max -30.0 (number state "level" + mixOffset))
    for f in factory do writeState (Path.Combine(folder, slug f.Name + ".vstpreset")) header states[f.Name]
    levels

let levels = run ()
for c, group in factory |> List.groupBy category do
    for f in group do
        eprintfn "%-26s %-10s %.1f dB%s" f.Name c levels[f.Name] (if abs (levels[f.Name] - targetRms) > 2.0 then "   off target" else "")
for c, group in factory |> List.groupBy category |> List.sortBy fst do
    for f in group do
        printfn "\n[sounds.%s]\nfamily = \"synths\"\ncategory = \"%s\"\ntags = [%s]\nvst = { plugin = \"%s\", fallback = \"%s\" }" (slug f.Name) c
            (f.Tags |> List.map (sprintf "\"%s\"") |> String.concat ", ") plugin (fallback c)
