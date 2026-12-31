// Redessine la mélodie d'une réplique sans toucher au timbre ni au débit (TD-PSOLA).
//   dotnet fsi --optimize+ shape.fsx <entrée.wav> <sortie.wav> <place:demi-tons> <place:demi-tons> …     place : 0 au début de la voix, 1 à la fin
open System
open System.IO
let args = fsi.CommandLineArgs
let b = File.ReadAllBytes args[1]
let s = (seq { 12 .. b.Length - 8 } |> Seq.find (fun i -> b[i] = 100uy && b[i+1] = 97uy && b[i+2] = 116uy && b[i+3] = 97uy)) + 8
let sr = 24000.0
let x = Array.init ((b.Length - s) / 2) (fun i -> float (BitConverter.ToInt16(b, s + 2 * i)) / 32768.0)
let curve = args[3..] |> Array.map (fun a -> let p = a.Split ':' in float p[0], float p[1])
let at u =
    if u <= fst curve[0] then snd curve[0]
    else
        match curve |> Array.pairwise |> Array.tryFind (fun ((a, _), (z, _)) -> u >= a && u <= z) with
        | Some((a, va), (z, vz)) -> let w = (u - a) / (z - a) in va + (vz - va) * w * w * (3.0 - 2.0 * w)
        | None -> snd (Array.last curve)
let level i = let a, z = max 0 (i - 480), min (x.Length - 1) (i + 480) in Array.averageBy (fun v -> v * v) x[a..z]
let top = seq { 0 .. 480 .. x.Length - 1 } |> Seq.map level |> Seq.max
let voicedAt = seq { 0 .. 240 .. x.Length - 1 } |> Seq.filter (fun i -> level i > 0.0015 * top) |> Array.ofSeq
let first, last = float (Array.head voicedAt), float (Array.last voicedAt)
/// Période (échantillons) et voisement, tous les 10 ms.
let track =
    Array.init (x.Length / 240 + 1) (fun k ->
        let i = max 0 (k * 240 - 600)
        if i + 1700 >= x.Length || level (k * 240) < 0.0015 * top then 0
        else
            let c lag = (let mutable t, p, q = 0.0, 0.0, 0.0 in (for j in 0 .. 1199 do t <- t + x[i+j] * x[i+j+lag]; p <- p + x[i+j] ** 2.0; q <- q + x[i+j+lag] ** 2.0); t / sqrt (p * q + 1e-12))
            let r, lag = seq { for lag in 150 .. 400 -> c lag, lag } |> Seq.max
            if r > 0.55 then lag else 0)
let median = Array.init track.Length (fun k -> if track[k] = 0 then 0 else (let w = track[max 0 (k-3) .. min (track.Length-1) (k+3)] |> Array.filter ((<) 0) |> Array.sort in w[w.Length / 2]))
let period i = median[min (median.Length - 1) (i / 240)]
// marques d'analyse : une par période, sur la crête la plus proche
let marks = ResizeArray<int * int>()
let mutable i = 0
while i < x.Length do
    let p = period i
    if p = 0 then marks.Add(i, 0); i <- i + 120
    else
        let a, z = max 0 (i - p / 4), min (x.Length - 1) (i + p / 4)
        let peak = if marks.Count > 0 && snd marks[marks.Count - 1] > 0 then seq { a .. z } |> Seq.maxBy (fun j -> x[j]) else seq { i .. min (x.Length - 1) (i + p) } |> Seq.maxBy (fun j -> x[j])
        marks.Add(peak, p); i <- peak + p
let y, weight = Array.zeroCreate<float> x.Length, Array.zeroCreate<float> x.Length
let mutable t, m = 0.0, 0
while t < float x.Length do
    while m + 1 < marks.Count && abs (float (fst marks[m+1]) - t) <= abs (float (fst marks[m]) - t) do m <- m + 1
    let c, p = marks[m]
    let half = if p = 0 then 120 else p
    for j in -half .. half do
        let o, n = c + j, int (round t) + j
        if o >= 0 && o < x.Length && n >= 0 && n < y.Length then
            let w = 0.5 + 0.5 * cos (Math.PI * float j / float half)
            y[n] <- y[n] + w * x[o]; weight[n] <- weight[n] + w
    t <- t + (if p = 0 then 120.0 else float p / 2.0 ** (at ((t - first) / (last - first)) / 12.0))
for n in 0 .. y.Length - 1 do y[n] <- if weight[n] > 0.3 then y[n] / weight[n] else y[n]
let out = new BinaryWriter(File.Create args[2])
let text (v: string) = out.Write(Text.Encoding.ASCII.GetBytes v)
text "RIFF"; out.Write(36 + 2 * y.Length); text "WAVEfmt "; out.Write 16; out.Write 1s; out.Write 1s; out.Write 24000; out.Write 48000; out.Write 2s; out.Write 16s; text "data"; out.Write(2 * y.Length)
for v in y do out.Write(int16 (32767.0 * max -1.0 (min 1.0 v)))
out.Close()
