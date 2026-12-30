/// Rendu hors temps réel : un Pd sans carte son, un plugin par piste, une partition [qlist], un WAV par piste.
module Rig
open System
open System.Diagnostics
open System.Globalization
open System.IO
open System.Net.Sockets
open System.Text
open System.Threading

let sr = 48000
let inv = CultureInfo.InvariantCulture
type Stem = { Name: string; Plugin: string; Preset: string }
/// À `T` secondes, ce message pour le plugin de cette piste.
type Event = { T: float; Stem: string; Msg: string }

let note stem t (dur: float) (key: int) (vel: int) =
    [ { T = t; Stem = stem; Msg = sprintf "midi_note 1 %d %d" key (max 1 (min 127 vel)) }
      { T = t + dur; Stem = stem; Msg = sprintf "midi_noteoff 1 %d" key } ]

let render (pdBin: string) (out: string) (presets: string) (stems: Stem list) (seconds: float) (events: Event list) =
    Directory.CreateDirectory out |> ignore
    let port =
        let l = new TcpListener(Net.IPAddress.Loopback, 0)
        l.Start()
        let p = (l.LocalEndpoint :?> Net.IPEndPoint).Port
        l.Stop()
        p
    let score = Path.Combine(out, sprintf "score-%d.txt" port)
    let mutable last = 0.0
    File.WriteAllLines(score,
        events |> List.sortBy (fun e -> e.T, (if e.Msg.StartsWith "midi_note 1" then 1 else 0)) |> List.map (fun e ->
            let d = max 0.0 (e.T * 1000.0 - last)
            last <- last + d
            String.Format(inv, "{0:0.###} in-{1} {2};", d, e.Stem, e.Msg)))
    let count = stems.Length
    let digits = String.concat " " [ for i in 0 .. count - 1 -> string i ]
    let start = (stems |> List.map (fun s -> sprintf "\\; rec-%s start " s.Name) |> String.concat "") + "\\; score bang"
    let objs =
        [ "obj 10 10 declare -path vstplugin~ -lib vstplugin~"; sprintf "obj 10 40 netreceive %d" port; "obj 10 70 route plugin record list go pd"
          "obj 10 100 route " + digits; "obj 400 100 route " + digits; "obj 700 100 qlist"; "msg 800 100 " + start; "obj 900 100 s pd"
          "obj 700 70 r score"; "obj 600 10 loadbang"; "msg 600 40 \\; pd dsp 1" ]
        @ [ for i, s in List.indexed stems do
              sprintf "obj %d 140 vstplugin~ 0 2" (10 + 180 * i)
              sprintf "obj %d 170 print BOX%d" (100 + 180 * i) i
              sprintf "obj %d 200 writesf~ 2" (10 + 180 * i)
              sprintf "obj %d 110 r in-%s" (10 + 180 * i) s.Name
              sprintf "obj %d 180 r rec-%s" (100 + 180 * i) s.Name ]
    let wires =
        [ 1, 0, 2, 0; 2, 0, 3, 0; 2, 1, 4, 0; 2, 2, 5, 0; 2, 3, 6, 0; 2, 4, 7, 0; 8, 0, 5, 0; 9, 0, 10, 0 ]
        @ [ for i in 0 .. count - 1 do
              let b = 11 + 5 * i
              yield! [ 3, i, b, 0; 4, i, b + 2, 0; b, 0, b + 2, 0; b, 1, b + 2, 1; b, 2, b + 1, 0; b + 3, 0, b, 0; b + 4, 0, b + 2, 0 ] ]
    let patch = Path.Combine(out, sprintf "rig-%d.pd" port)
    File.WriteAllLines(patch,
        [ "#N canvas 0 50 950 400 12;"; "#X declare -path vstplugin~ -lib vstplugin~;" ]
        @ [ for o in objs -> sprintf "#X %s;" o ]
        @ [ for a, b, c, d in wires -> sprintf "#X connect %d %d %d %d;" a b c d ])
    let info = ProcessStartInfo(pdBin, [ "-nogui"; "-nrt"; "-stderr"; "-noaudio"; "-nomidi"; "-r"; string sr; "-open"; patch ])
    info.RedirectStandardError <- true
    info.RedirectStandardOutput <- true
    use pd = Process.Start info
    let console = Collections.Concurrent.ConcurrentQueue<string>()
    pd.ErrorDataReceived.Add(fun e -> if e.Data <> null then console.Enqueue e.Data)
    pd.OutputDataReceived.Add(fun e -> if e.Data <> null then console.Enqueue e.Data)
    pd.BeginErrorReadLine()
    pd.BeginOutputReadLine()
    let wait what (sec: float) cond =
        let c = Stopwatch.StartNew()
        while not (cond ()) do
            if pd.HasExited then failwithf "Pd stopped: %s\n%s" what (console |> Seq.rev |> Seq.truncate 6 |> String.concat "\n")
            if c.Elapsed.TotalSeconds > sec then failwithf "timeout: %s\n%s" what (String.concat "\n" (Seq.truncate 40 console))
            Thread.Sleep 50
    let wav (s: Stem) = Path.Combine(out, s.Name + ".wav")
    try
        let mutable c: TcpClient = null
        wait "Pd" 20.0 (fun () -> try c <- new TcpClient("127.0.0.1", port); true with _ -> false)
        let stream = c.GetStream()
        let send (m: string) =
            let b = Encoding.UTF8.GetBytes(m + ";\n")
            stream.Write(b, 0, b.Length)
        let plugin (f: string) =
            [ "/Library"; Path.Combine(Environment.GetFolderPath Environment.SpecialFolder.UserProfile, "Library") ]
            |> List.map (fun r -> Path.Combine(r, "Audio", "Plug-Ins", "VST3", f)) |> List.find Directory.Exists
        for i, s in List.indexed stems do send (sprintf "plugin %d open -p -t %s 1" i (plugin s.Plugin))
        wait "plugins" 60.0 (fun () -> stems |> List.indexed |> List.forall (fun (i, _) -> console |> Seq.exists (fun l -> l.StartsWith(sprintf "BOX%d: open 1" i))))
        for i, s in List.indexed stems do
            if s.Preset <> "" then send (sprintf "plugin %d program_read %s" i (Path.Combine(presets, s.Preset + ".vstpreset")))
            send (sprintf "record %d open -bytes 4 %s" i (wav s))
        send (sprintf "list read %s" score)
        Thread.Sleep 2500
        send "go"
        send (String.Format(inv, "pd fast-forward {0:0}", seconds * 1000.0))
        let need = int64 (seconds * float sr) * 8L
        let size s = if File.Exists(wav s) then FileInfo(wav s).Length else 0L
        wait "render" (seconds * 1.5 + 60.0) (fun () -> stems |> List.forall (fun s -> size s >= need))
        for i in 0 .. count - 1 do send (sprintf "record %d stop" i)
        Thread.Sleep 300
        for i in 0 .. count - 1 do send (sprintf "plugin %d close" i)
        Thread.Sleep 700
        send "pd quit"
        pd.WaitForExit 5000 |> ignore
    finally
        if not pd.HasExited then pd.Kill true
    for l in console do
        if l.Contains "rror" || l.Contains "no such" || l.Contains "couldn't" then eprintfn "pd: %s" l

/// Un WAV flottant stéréo : gauche, droite.
let read (path: string) =
    let b = File.ReadAllBytes path
    let d = (Encoding.Latin1.GetString(b, 0, min 4096 b.Length)).IndexOf("data", StringComparison.Ordinal) + 8
    let n = (b.Length - d) / 8
    Array.init n (fun i -> BitConverter.ToSingle(b, d + 8 * i)), Array.init n (fun i -> BitConverter.ToSingle(b, d + 8 * i + 4))
