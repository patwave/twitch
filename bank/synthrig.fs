/// Banc de mesure des synthés, commun à synthtwin.fsx et synthpresets.fsx : Pd (Pd-vst.app, sans son ni fenêtre) porte cinq plugins,
/// numérotés de 0 à 4, qu'on règle, qu'on joue et qu'on enregistre par messages.
module Synthrig

open System
open System.Diagnostics
open System.Globalization
open System.IO
open System.Net.Sockets
open System.Text
open System.Text.Json.Nodes
open System.Threading

let boxes = 5
/// Les presets se mesurent forts (−20 dB), puis s'écrivent 19 dB plus bas : un arrangement à quatre synthés sort alors au volume perçu
/// des pianos (−24 LUFS ; pianos de −31 à −22, mesurés le 2026-12-28). Sans cela, ils écrasent le limiteur.
let mixOffset = -19.0
let sampleRate = 48000
let private inv = CultureInfo.InvariantCulture

/// L'état d'un preset (.vstpreset) d'un plugin nih-plug ou dérivé : son en-tête et son JSON.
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

/// RMS (dBFS) des 400 ms les plus forts.
let loudest (x: float[]) =
    let step = sampleRate / 20
    [| for i in 0 .. x.Length / step - 1 -> Seq.averageBy (fun k -> x[i * step + k] ** 2.0) (seq { 0 .. step - 1 }) |]
    |> Array.windowed 8 |> Array.map Array.average |> Array.max |> fun p -> 10.0 * log10 (p + 1e-12)
let targetRms = -20.0

type Rig() =
    let work = Path.Combine(Path.GetTempPath(), sprintf "synthrig-%d" Environment.ProcessId)
    do Directory.CreateDirectory work |> ignore

    let port =
        let l = new TcpListener(Net.IPAddress.Loopback, 0)
        l.Start()
        let p = (l.LocalEndpoint :?> Net.IPEndPoint).Port
        l.Stop()
        p

    let patch =
        let objects =
            [ "obj 10 10 declare -path vstplugin~ -lib vstplugin~"; sprintf "obj 10 40 netreceive %d" port
              "obj 10 70 route plugin record"; "obj 10 100 route 0 1 2 3 4"; "obj 400 100 route 0 1 2 3 4"
              "obj 600 10 loadbang"; "msg 600 40 \\; pd dsp 1" ]
            @ [ for i in 0 .. boxes - 1 do
                    sprintf "obj %d 140 vstplugin~ 0 2" (10 + 180 * i)
                    sprintf "obj %d 170 print BOX%d" (100 + 180 * i) i
                    sprintf "obj %d 200 writesf~ 2" (10 + 180 * i) ]
        let wires =
            [ 1, 0, 2, 0; 2, 0, 3, 0; 2, 1, 4, 0; 5, 0, 6, 0 ]
            @ [ for i in 0 .. boxes - 1 do
                    let plugin = 7 + 3 * i
                    yield! [ 3, i, plugin, 0; plugin, 2, plugin + 1, 0; 4, i, plugin + 2, 0; plugin, 0, plugin + 2, 0; plugin, 1, plugin + 2, 1 ] ]
        [ "#N canvas 0 50 950 260 12;"; "#X declare -path vstplugin~ -lib vstplugin~;" ]
        @ [ for o in objects -> sprintf "#X %s;" o ]
        @ [ for a, b, c, d in wires -> sprintf "#X connect %d %d %d %d;" a b c d ]
    let patchPath = Path.Combine(work, "rig.pd")
    do File.WriteAllLines(patchPath, patch)

    let pluginPath (file: string) =
        [ "/Library"; Path.Combine(Environment.GetFolderPath Environment.SpecialFolder.UserProfile, "Library") ]
        |> List.map (fun root -> Path.Combine(root, "Audio", "Plug-Ins", "VST3", file))
        |> List.tryFind Directory.Exists
        |> Option.defaultWith (fun () -> failwithf "plugin not found: %s" file)

    let pd =
        let found = Banque.Pd.trouverPd None
        let binary = if Directory.Exists found then Path.Combine(found, "Contents", "Resources", "bin", "pd") else found
        let info = ProcessStartInfo(binary, [ "-nogui"; "-stderr"; "-noaudio"; "-nomidi"; "-r"; string sampleRate; "-open"; patchPath ])
        info.RedirectStandardError <- true
        info.RedirectStandardOutput <- true
        Process.Start info
    let console = Collections.Concurrent.ConcurrentQueue<string>()
    do pd.ErrorDataReceived.Add(fun e -> if e.Data <> null then console.Enqueue e.Data)
    do pd.OutputDataReceived.Add ignore
    do pd.BeginErrorReadLine()
    do pd.BeginOutputReadLine()

    let waitFor what (seconds: float) (condition: unit -> bool) =
        let clock = Stopwatch.StartNew()
        while not (condition ()) do
            if pd.HasExited then failwithf "Pd stopped while waiting for %s" what
            if clock.Elapsed.TotalSeconds > seconds then failwithf "timeout: %s" what
            Thread.Sleep 20

    let connection =
        let mutable client: TcpClient option = None
        waitFor "Pd" 20.0 (fun () ->
            try
                client <- Some(new TcpClient("127.0.0.1", port))
                true
            with :? SocketException -> false)
        client.Value.GetStream()

    let send (message: string) =
        let bytes = Encoding.UTF8.GetBytes(message + ";\n")
        connection.Write(bytes, 0, bytes.Length)

    let applyPanel box panel =
        for (index: int), (value: float) in panel do
            send (String.Format(inv, "plugin {0} param_set {1} {2:0.#####}", box, index, value))

    // ── enregistrer et mesurer ──

    /// Fin de note : un vrai note off. CA-72 ignore le note on de vélocité 0 (mesuré le 2026-12-28), et sa note, la plus grave ayant
    /// la priorité, bloque alors toutes les suivantes.
    let release b note = send (sprintf "plugin %d midi_noteoff 1 %d" b note)

    /// Joue une note dans ces boîtes et rend, pour chacune, ses échantillons (moyenne des deux canaux).
    let play (targets: int list) note (held: int) (tail: int) =
        for b in targets do send (sprintf "record %d open -bytes 4 %s" b (Path.Combine(work, sprintf "take%d.wav" b)))
        Thread.Sleep 60
        for b in targets do send (sprintf "record %d start" b)
        Thread.Sleep 40
        for b in targets do send (sprintf "plugin %d midi_note 1 %d 100" b note)
        Thread.Sleep held
        for b in targets do release b note
        Thread.Sleep tail
        for b in targets do send (sprintf "record %d stop" b)
        Thread.Sleep 150
        targets |> List.map (fun b ->
            let bytes = File.ReadAllBytes(Path.Combine(work, sprintf "take%d.wav" b))
            let data = (Encoding.Latin1.GetString bytes).IndexOf("data", StringComparison.Ordinal) + 8
            Array.init ((bytes.Length - data) / 8) (fun i ->
                float (BitConverter.ToSingle(bytes, data + 8 * i) + BitConverter.ToSingle(bytes, data + 8 * i + 4)) / 2.0))

    member _.Work = work
    member _.Console = console
    member _.WaitFor what seconds condition = waitFor what seconds condition
    member _.Send message = send message
    member _.ApplyPanel box panel = applyPanel box panel
    member _.Release b note = release b note
    member _.Play targets note held tail = play targets note held tail
    /// Ouvre ce plugin dans ces boîtes, sans attendre.
    member _.Open targets plugin = for b in targets do send (sprintf "plugin %d open -p -t %s 1" b (pluginPath plugin))
    member _.WaitOpen targets =
        waitFor "the plugins" 60.0 (fun () -> targets |> List.forall (fun b -> console |> Seq.exists (fun l -> l.StartsWith(sprintf "BOX%d: open 1" b))))
    interface IDisposable with
        member _.Dispose() =
            if not pd.HasExited then pd.Kill true
            pd.WaitForExit 3000 |> ignore
            Directory.Delete(work, true)
