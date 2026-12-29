/// Découpe un enregistrement de claps en un fichier par clap (01.wav, 02.wav…, mono, 48 kHz), pour osc/src/Applause.fs.
/// dotnet fsi bank/claps.fsx <recording> <output folder>
/// Un clap commence où le son dépasse d'un coup ce qui le précède ; il dure 300 ms, fondu à la fin. L'écart entre claps forts et doux est réduit de moitié.
open System
open System.Diagnostics
open System.IO

let rate = 48000
let recording, folder =
    match fsi.CommandLineArgs with
    | [| _; r; f |] -> r, f
    | _ -> eprintfn "usage: dotnet fsi bank/claps.fsx <recording> <output folder>"; exit 1

let ffmpeg (args: string list) =
    let p = Process.Start(ProcessStartInfo("ffmpeg", [ "-loglevel"; "error"; "-nostdin"; "-y" ] @ args, RedirectStandardOutput = true))
    use m = new MemoryStream()
    p.StandardOutput.BaseStream.CopyTo m
    p.WaitForExit()
    if p.ExitCode <> 0 then failwith "ffmpeg failed"
    m.ToArray()

let sound =
    let b = ffmpeg [ "-i"; recording; "-ac"; "1"; "-ar"; string rate; "-f"; "f32le"; "-" ]
    Array.init (b.Length / 4) (fun i -> BitConverter.ToSingle(b, i * 4))
let ms = rate / 1000
let level = Array.init (sound.Length / ms) (fun k -> Seq.init ms (fun i -> abs sound[k * ms + i]) |> Seq.max)
let length = 300
let starts =
    let l = ResizeArray<int>()
    for k in 5 .. level.Length - length do
        if level[k] > 0.05f && level[k] > 5.0f * Array.average level[k - 5 .. k - 2] && (l.Count = 0 || k - l[l.Count - 1] > 120) then l.Add k
    List.ofSeq l

Directory.CreateDirectory folder |> ignore
for i, k in List.indexed starts do
    let clap = sound[(k - 3) * ms .. (k - 3 + length) * ms - 1]
    let peak = clap |> Array.map abs |> Array.max
    let gain = 0.7f / sqrt peak   // 0,7 : le plus fort de tous à −3 dB
    let raw = Path.GetTempFileName()
    File.WriteAllBytes(raw, clap |> Array.collect (fun v -> BitConverter.GetBytes(v * gain)))
    ffmpeg [ "-f"; "f32le"; "-ar"; string rate; "-ac"; "1"; "-i"; raw; "-af"; "highpass=f=80,afade=t=in:d=0.001,afade=t=out:st=0.2:d=0.1"; "-c:a"; "pcm_s16le"; Path.Combine(folder, sprintf "%02d.wav" (i + 1)) ] |> ignore
    File.Delete raw
printfn "%d claps" starts.Length
