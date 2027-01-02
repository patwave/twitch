// Les sons d'usine choisis des instruments Wright (synths/wright), mis au même niveau, pour le catalogue des sons.
//
//   dotnet fsi bank/wrightsounds.fsx <banque> [instrument…]     sans nom : tous ; environ 30 s chacun
//
// Le choix est dans synths.toml ([synth.sounds]) ; les sons viennent du programme wright-sounds (synths/build-wright.sh). Salle, écho et
// arpèges du plugin éteints : la salle commune s'applique. Sortie : <banque>/presets/<nom>.vstpreset. L'orgue a organpresets.fsx.

#load "cli/src/Pd.fs"
#load "synthrig.fs"
#r "nuget: Tomlyn, 0.19.0"

open System
open System.Diagnostics
open System.IO
open System.Text.Json.Nodes
open System.Threading
open Tomlyn
open Tomlyn.Model
open Synthrig

let bank, only =
    match fsi.CommandLineArgs |> List.ofArray with
    | _ :: bank :: only when File.Exists(Path.Combine(bank, "bank.json")) -> Path.GetFullPath bank, only
    | _ -> failwith "usage: dotnet fsi bank/wrightsounds.fsx <bank> [instrument...]"

type Sound = { Name: string; Preset: string; Set: TomlTable option }

let text (t: TomlTable) key = match t.TryGetValue key with | true, (:? string as s) -> s | _ -> ""
let synths =
    let model = Toml.ToModel(File.ReadAllText(Path.Combine(__SOURCE_DIRECTORY__, "synths.toml")))
    [ for drums, t in [ for key in [ "synth"; "kit" ] do for t in model[key] :?> TomlTableArray do yield key = "kit", t ] do
        let sounds =
            [ for KeyValue(name, s) in t["sounds"] :?> TomlTable do
                let s = s :?> TomlTable
                if text s "preset" <> "" then
                    { Name = name; Preset = text s "preset"; Set = (match s.TryGetValue "set" with | true, (:? TomlTable as x) -> Some x | _ -> None) } ]
        let knobs = [ for k in (if drums then TomlTableArray() else t["knob"] :?> TomlTableArray) do for p in k["params"] :?> TomlArray do (match p with :? TomlArray as p -> string p[0], int (p[1] :?> int64) | _ -> failwith "params") ]
        if not sounds.IsEmpty && (only.IsEmpty || List.contains (text t "id") only) then
            text t "id", text t "plugin", (match t.TryGetValue "lift" with | true, (:? int64 as n) -> float n | _ -> 0.0), sounds, knobs, drums ]
if synths.IsEmpty then failwithf "no such instrument: %s" (String.concat " " only)

/// Paramètres et sons d'usine d'un instrument, tels que son code les donne.
let factory (plugin: string) =
    let tool = Path.Combine(__SOURCE_DIRECTORY__, "..", "synths", "wright", "target", "release", "wright-sounds")
    if not (File.Exists tool) then failwith "wright-sounds is missing: run synths/build-wright.sh first"
    use p = Process.Start(ProcessStartInfo(tool, [ Path.GetFileNameWithoutExtension plugin ], RedirectStandardOutput = true))
    let json = p.StandardOutput.ReadToEnd()
    p.WaitForExit()
    if p.ExitCode <> 0 then failwithf "wright-sounds: %s" plugin
    JsonNode.Parse json

/// Éteints partout : la salle et l'écho du morceau suffisent. « mode » et « glide » : l'Analogwright joue alors toutes les notes d'un accord.
let quiet =
    [ "reverb", JsonNode.Parse """{"bool":false}"""; "delay", JsonNode.Parse """{"bool":false}"""
      "room", JsonNode.Parse """{"f32":0.0}"""; "spring", JsonNode.Parse """{"f32":0.0}""" ]
/// Un kit ne joue que nos notes : ni son propre rythme, ni les notes qu'il enverrait, ni un écho au tempo d'un autre.
let still = [ "runs", JsonNode.Parse "{\"i32\":0}"; "sends", JsonNode.Parse "{\"bool\":false}"; "echo_level", JsonNode.Parse "{\"f32\":0.0}" ]
let polyphonic = [ "mode", JsonNode.Parse """{"i32":0}"""; "glide", JsonNode.Parse """{"f32":0.0}""" ]

/// « volume », commun à tous les Wright, va de −60 à 12 dB, enregistré de 0 à 1.
let setVolume (state: JsonObject) decibels = state["params"].["volume"] <- JsonNode.Parse(sprintf """{"f32":%s}""" (((Math.Clamp(decibels, -60.0, 12.0) + 60.0) / 72.0).ToString Globalization.CultureInfo.InvariantCulture))

let run () =
    for id, plugin, lift, sounds, knobs, drums in synths do
        let made = factory plugin
        let parameters = made["params"].AsArray() |> Seq.map (fun p -> p["id"].GetValue<string>(), p) |> Map.ofSeq
        for name, index in knobs do
            match parameters.TryFind name with
            | Some p when p["index"].GetValue<int>() = index -> ()
            | Some p -> failwithf "%s: parameter %s is number %d, not %d (synths.toml)" id name (p["index"].GetValue<int>()) index
            | None -> failwithf "%s: no parameter %s (synths.toml)" id name
        use rig = new Rig()
        let all = [ 0 .. boxes - 1 ]
        rig.Open all plugin
        rig.WaitOpen all
        Thread.Sleep 1000
        let blankPath = Path.Combine(rig.Work, "blank.vstpreset")
        rig.Send(sprintf "plugin 0 program_write %s" blankPath)
        rig.WaitFor "the plugin state" 5.0 (fun () -> File.Exists blankPath && FileInfo(blankPath).Length > 1000L)
        Thread.Sleep 100
        let header, blank = readState blankPath
        let build (s: Sound) =
            let source =
                made["sounds"].AsArray() |> Seq.tryFind (fun x -> x["name"].GetValue<string>() = s.Preset)
                |> Option.defaultWith (fun () -> failwithf "%s: no factory sound \"%s\"" id s.Preset)
            let state = (blank.DeepClone()).AsObject()
            let set (name: string) (value: JsonNode) = if parameters.ContainsKey name then state["params"].[name] <- value.DeepClone()
            for KeyValue(name, p) in parameters do set name p["default"]
            for KeyValue(name, v) in source["values"].AsObject() do set name v
            for name, v in quiet do set name v
            if id = "analog" then for name, v in polyphonic do set name v
            if drums then for name, v in still do set name v
            for t in Option.toList s.Set do
                for KeyValue(name, v) in t do
                    if not (parameters.ContainsKey name) then failwithf "%s: no parameter %s" s.Name name
                    let node: JsonNode =
                        match v with
                        | :? bool as b -> JsonObject([ Collections.Generic.KeyValuePair("bool", JsonValue.Create b :> JsonNode) ])
                        | :? int64 as n -> JsonObject([ Collections.Generic.KeyValuePair("i32", JsonValue.Create(int n) :> JsonNode) ])
                        | v -> JsonObject([ Collections.Generic.KeyValuePair("f32", JsonValue.Create(v :?> float) :> JsonNode) ])
                    set name node
            state["fields"].["tables"] <- JsonValue.Create(source["tables"].ToJsonString())
            state["fields"].["sound"] <- JsonValue.Create s.Name
            state
        for group in sounds |> List.chunkBySize boxes do
            let states = group |> List.map build
            let levels = Array.zeroCreate<float> group.Length
            for pass in 1 .. 2 do
                List.zip group states |> List.iteri (fun b (s, state) ->
                    setVolume state levels[b]
                    let path = Path.Combine(rig.Work, s.Name + ".vstpreset")
                    writeState path header state
                    rig.Send(sprintf "plugin %d program_read %s" b path))
                Thread.Sleep 900
                // les sons graves se mesurent plus bas
                for bass in [ false; true ] do
                    let targets = group |> List.indexed |> List.filter (fun (_, s) -> (s.Name.EndsWith "-bass" || s.Name.EndsWith "-low") = bass) |> List.map fst
                    if not targets.IsEmpty then
                        // trois notes : chez un analogique, deux notes ne se ressemblent pas
                        // un kit : sa grosse caisse et sa caisse claire
                        [ for note in (if drums then [ 36; 38 ] elif bass then [ 43; 40; 46 ] else [ 60; 55; 64 ]) -> rig.Play targets note 1100 300 |> List.map (fun x -> 10.0 ** (loudest x / 10.0)) ]
                        |> List.transpose
                        |> List.iter2 (fun b powers ->
                            let heard = 10.0 * log10 (List.average powers)
                            printfn "pass %d  %-20s %6.1f dB at volume %5.1f" pass group[b].Name heard levels[b]
                            if heard < -90.0 then failwithf "%s is silent" group[b].Name
                            // un son qui bouge ne sort pas deux fois au même niveau : le second essai ne corrige qu'à moitié
                            levels[b] <- min 12.0 (levels[b] + (targetRms - heard) * (if pass = 1 then 1.0 else 0.5))) targets
            List.zip group states |> List.iteri (fun b (s, state) ->
                setVolume state (levels[b] + mixOffset + lift)
                writeState (Path.Combine(bank, "presets", s.Name + ".vstpreset")) header state)
run ()
