// Calcule les images du clip avec Mandelbulber (carte graphique). Reprend où il s'est arrêté.
//   dotnet fsi --optimize+ clip.fsx <dossier> <LxH> <images/s> <début> <fin> [pas en images]
#load "Score.fs" "Scene.fs" "Story.fs"
open System
open System.Diagnostics
open System.IO
let a = fsi.CommandLineArgs
let dir, size, fps, from, until = a[1], a[2], float a[3], float a[4], float a[5]
let step = if a.Length > 6 then int a[6] else 1
let program = "/Applications/mandelbulber2.app/Contents/MacOS/mandelbulber2"
let run (exe: string) (args: string list) =
    use p = Process.Start(ProcessStartInfo(exe, args, RedirectStandardOutput = true, RedirectStandardError = true))
    p.ErrorDataReceived.Add ignore
    p.BeginErrorReadLine()
    p.StandardOutput.ReadToEnd() |> ignore
    p.WaitForExit()
Directory.CreateDirectory dir |> ignore
let clock = Stopwatch.StartNew()
let frames = [| int (from * fps) .. step .. int (until * fps) - 1 |]
let render i =
    let file = Path.Combine(dir, sprintf "f%05d.png" i)
    if not (File.Exists file) then
        let part = Path.Combine(dir, sprintf "part%05d.png" i)
        match Story.at (float i / fps) with
        | None -> run "ffmpeg" [ "-v"; "error"; "-y"; "-f"; "lavfi"; "-i"; sprintf "color=black:s=%s" size; "-frames:v"; "1"; "-update"; "1"; part ]
        | Some scene ->
            let fract = Path.ChangeExtension(part, ".fract")
            File.WriteAllLines(fract, Scene.text scene)
            run program [ "-n"; "-C"; "-g"; "-f"; "png"; "-r"; size; "-o"; part; fract ]
            File.Delete fract
        if File.Exists part then File.Move(part, file) else eprintfn "no image: %d" i
Threading.Tasks.Parallel.ForEach(Collections.Concurrent.Partitioner.Create(frames, true), Threading.Tasks.ParallelOptions(MaxDegreeOfParallelism = 2), render) |> ignore
printfn "%d images, %.2f s each" frames.Length (clock.Elapsed.TotalSeconds / float (max 1 frames.Length))
