// Lit un preset du Minimoog UADx et en écrit la fiche, que synthtwin.fsx sait ensuite régler sur les deux synthés.
//
//   dotnet fsi bank/synthsheet.fsx <preset.vstpreset> <banque>/synths/<nom>.toml
//
// Le preset vient de n'importe quel hôte VST3 qui enregistre des .vstpreset. Ce que la fiche ne sait pas dire
// (modulation, glissando, retour, vélocité) est signalé à l'écran et perdu.

#load "cli/src/Pd.fs"

open System
open System.Collections.Concurrent
open System.Diagnostics
open System.Globalization
open System.IO
open System.Net.Sockets
open System.Text
open System.Threading

let inv = CultureInfo.InvariantCulture
let presetPath, sheetPath =
    match fsi.CommandLineArgs |> Array.skip 1 with
    | [| p; s |] -> Path.GetFullPath p, Path.GetFullPath s
    | _ -> failwith "usage: dotnet fsi bank/synthsheet.fsx <preset.vstpreset> <bank>/synths/<name>.toml"
if not (File.Exists presetPath) then failwithf "preset not found: %s" presetPath
if File.Exists sheetPath then failwithf "sheet already there: %s" sheetPath
if presetPath.Contains ' ' then failwith "no space allowed in the preset path (Pd message)"

let port =
    let l = new TcpListener(Net.IPAddress.Loopback, 0)
    l.Start()
    let p = (l.LocalEndpoint :?> Net.IPEndPoint).Port
    l.Stop()
    p
let patchPath = Path.Combine(Path.GetTempPath(), sprintf "synthsheet-%d.pd" Environment.ProcessId)
File.WriteAllLines(patchPath,
    [ "#N canvas 0 50 400 200 12;"; "#X declare -path vstplugin~ -lib vstplugin~;"
      "#X obj 10 10 declare -path vstplugin~ -lib vstplugin~;"; sprintf "#X obj 10 40 netreceive %d;" port
      "#X obj 10 70 vstplugin~ 0 2;"; "#X obj 100 100 print BOX;"; "#X connect 1 0 2 0;"; "#X connect 2 2 3 0;" ])

let plugin =
    [ "/Library"; Path.Combine(Environment.GetFolderPath Environment.SpecialFolder.UserProfile, "Library") ]
    |> List.map (fun root -> Path.Combine(root, "Audio", "Plug-Ins", "VST3", "uaudio_minimoog.vst3"))
    |> List.tryFind Directory.Exists
    |> Option.defaultWith (fun () -> failwith "plugin not found: uaudio_minimoog.vst3")

let pd =
    let found = Banque.Pd.trouverPd None
    let binary = if Directory.Exists found then Path.Combine(found, "Contents", "Resources", "bin", "pd") else found
    let info = ProcessStartInfo(binary, [ "-nogui"; "-stderr"; "-noaudio"; "-nomidi"; "-open"; patchPath ])
    info.RedirectStandardError <- true
    Process.Start info
let console = ConcurrentQueue<string>()
pd.ErrorDataReceived.Add(fun e -> if e.Data <> null then console.Enqueue e.Data)
pd.BeginErrorReadLine()

let waitFor what (seconds: float) (condition: unit -> bool) =
    let clock = Stopwatch.StartNew()
    while not (condition ()) do
        if pd.HasExited then failwithf "Pd stopped while waiting for %s" what
        if clock.Elapsed.TotalSeconds > seconds then failwithf "timeout: %s" what
        Thread.Sleep 20

/// Valeur (0 à 1) de chaque paramètre du plugin, une fois le preset chargé.
let readKnobs () =
    let mutable client: TcpClient option = None
    waitFor "Pd" 20.0 (fun () -> try client <- Some(new TcpClient("127.0.0.1", port)); true with :? SocketException -> false)
    let stream = client.Value.GetStream()
    let send (message: string) = stream.Write(Encoding.UTF8.GetBytes(message + ";\n"))
    send (sprintf "open -p -t %s 1" plugin)
    waitFor "the plugin" 60.0 (fun () -> console |> Seq.exists (fun l -> l.StartsWith "BOX: open 1"))
    Thread.Sleep 4000   // UADx se dit ouvert avant d'être prêt
    send (sprintf "program_read %s 1" presetPath)
    waitFor "the preset" 10.0 (fun () -> console |> Seq.exists (fun l -> l.StartsWith "BOX: program_read"))
    if console |> Seq.exists (fun l -> l.StartsWith "BOX: program_read 0") then failwith "the plugin refuses this preset"
    Thread.Sleep 1000
    console.Clear()
    for i in 0 .. 52 do send (sprintf "param_get %d" i)
    let states () =
        console
        |> Seq.map (fun l -> l.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        |> Seq.filter (fun w -> w.Length >= 4 && w[1] = "param_state")
        |> Seq.map (fun w -> int w[2], Double.Parse(w[3], inv))
        |> Map.ofSeq
    waitFor "the knobs" 10.0 (fun () -> (states ()).Count = 53)
    states ()

let knobs =
    try readKnobs ()
    finally
        if not pd.HasExited then pd.Kill true
        File.Delete patchPath

let on i = knobs[i] >= 0.5
let text (x: float) = Math.Round(x, 2).ToString inv
let knob i = text (10.0 * knobs[i])
let notch (choices: string list) i = choices[int (round (knobs[i] * 5.0))]
let ranges = [ "lo"; "32"; "16"; "8"; "4"; "2" ]
let waves second = [ "triangle"; second; "saw"; "square"; "wide"; "narrow" ]

// l’oscillateur 3 d’UADx sonne 0,39 demi-ton au-dessus de ce que dit son bouton (voir synthtwin.fsx)
let offset i = if i = 25 then 0.39 else 0.0
let oscillator name active range wave level tune second =
    if not (on active) then []
    else
        let detune = match tune with Some i -> sprintf ", tune = %s" (text (16.0 * (knobs[i] - 0.5) + offset i)) | None -> ""
        [ sprintf "%s = { range = \"%s\", wave = \"%s\", level = %s%s }" name (notch ranges range) (notch (waves second) wave) (knob level) detune ]
let oscillators =
    oscillator "osc1" 11 5 8 16 None "sharktooth"
    @ oscillator "osc2" 12 6 9 17 (Some 24) "sharktooth"
    @ oscillator "osc3" 13 7 10 18 (Some 25) "reverse-saw"
let keyboard = match on 34, on 35 with | true, true -> "full" | true, false -> "1/3" | false, true -> "2/3" | _ -> "off"

let sheet =
    [ sprintf "# D'après le preset UADx « %s ». Positions des boutons du Minimoog, 0 à 10 ; presets fabriqués par" (Path.GetFileNameWithoutExtension presetPath)
      "# twitch/bank/synthtwin.fsx."
      "note = 48          # note d'essai (MIDI), à choisir dans le registre du son" ]
    @ oscillators
    @ (if on 15 then [ sprintf "noise = { level = %s, color = \"%s\" }" (knob 21) (if on 22 then "white" else "pink") ] else [])
    @ [ sprintf "filter = { cutoff = %s, emphasis = %s, contour = %s, attack = %s, decay = %s, sustain = %s, keyboard = \"%s\" }"
            (text (10.0 * knobs[36] - 5.0)) (knob 37) (knob 38) (knob 29) (knob 30) (knob 31) keyboard
        sprintf "loudness = { attack = %s, decay = %s, sustain = %s, release = %d }" (knob 26) (knob 27) (knob 28) (if on 32 then 1 else 0) ]

Directory.CreateDirectory(Path.GetDirectoryName sheetPath) |> ignore
File.WriteAllLines(sheetPath, sheet)
printfn "%s" sheetPath
let lost =
    [ if on 4 || on 33 then "modulation"
      if on 2 && knobs[1] > 0.0 then "glide"
      if on 13 && not (on 23) then "oscillator 3 off the keyboard"
      if on 14 && knobs[19] > 0.0 then "feedback"
      if knobs[50] > 0.0 || knobs[51] > 0.0 || knobs[52] > 0.0 then "velocity"
      if not (on 11) then "oscillator 1 off (synthtwin always plays it)" ]
if not lost.IsEmpty then printfn "WARNING: not kept: %s" (String.concat ", " lost)
