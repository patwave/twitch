// Mixage : volumes et places dessinés, bande ralentie et retournée, salle calculée, puis niveau final.
#load "Rig.fs" "Piece.fs"
open System
open System.IO
open System.Numerics
open System.Threading.Tasks
open Rig
open Piece
let stemsDir, out = fsi.CommandLineArgs[1], fsi.CommandLineArgs[2]
let n = int (total * float sr)
let sw = Diagnostics.Stopwatch.StartNew()

/// Une ligne brisée : [temps, dB].
let line (points: (float * float) list) =
    let p = Array.ofList points
    fun t ->
        if t <= fst p[0] then snd p[0]
        elif t >= fst p[p.Length - 1] then snd p[p.Length - 1]
        else
            let i = Array.findIndex (fun (x, _) -> x > t) p
            let (a, u), (b, v) = p[i - 1], p[i]
            u + (v - u) * (t - a) / (b - a)
/// Fonction de Weierstrass, entre -1 et 1 : la même vague à toutes les échelles.
let weierstrass t = (seq { 0 .. 6 } |> Seq.sumBy (fun k -> 0.6 ** float k * cos (phi ** (2.0 * float k) * 2.0 * Math.PI * t / 21.0 + float k))) / 2.0

type Track = { Stem: string; Peak: float; Gain: float -> float; Pan: float -> float; Room: float; Cut: float -> float }
let flat x = fun (_: float) -> x
let sway period depth phase = fun t -> depth * sin (2.0 * Math.PI * (t / period + phase))
let open' = flat 20000.0
let track stem peak gain pan room = { Stem = stem; Peak = peak; Gain = gain; Pan = pan; Room = room; Cut = open' }
let tracks =
    [ { track "sea" -22.5 (fun t -> line [ 0.0, -40.0; 5.0, -4.0; 50.0, -3.0; 70.0, -9.0; 89.0, -8.0; 130.0, 0.0; 143.5, 4.0; 150.0, -2.0; 175.0, -5.0; 215.0, -1.0; 233.0, -4.0; 246.0, -50.0 ] t + 5.0 * weierstrass t) (sway 34.0 0.5 0.0) 0.25
        with Cut = fun t -> line [ 0.0, 9.0; 60.0, 11.5; 89.0, 10.0; 144.0, 13.8; 166.0, 8.8; 199.0, 9.0; 220.0, 12.3; 240.0, 9.0 ] t + 0.8 * weierstrass t |> fun o -> 2.0 ** o }
      { track "drone" -29.0 (line [ 0.0, -25.0; 13.0, 0.0; 50.0, 0.0; 56.0, -20.0; 163.0, -20.0; 172.0, 2.0; 225.0, -2.0; 236.0, -30.0 ]) (sway 55.0 0.3 0.25) 0.5 with Cut = flat 1800.0 }
      track "hum" -29.5 (line [ 0.0, 0.0; 55.0, 0.0; 60.0, -4.0; 89.0, -4.0; 199.0, -1.0; 232.0, -3.0; 240.0, -30.0 ]) (sway 21.0 0.25 0.5) 0.6
      track "flute" -26.0 (line [ 60.0, 0.0; 199.0, 0.0; 212.0, 2.0 ]) (flat -0.15) 0.55
      track "horn" -23.0 (line [ 89.0, -5.0; 131.0, 0.0 ]) (flat 0.3) 0.6
      track "celesta" -22.0 (flat 0.0) (sway 8.0 0.7 0.0) 0.5
      track "glass" -23.0 (flat 0.0) (sway 13.0 0.6 0.3) 0.6
      track "harp" -23.0 (line [ 55.0, -2.0; 86.0, 1.0; 200.0, -3.0 ]) (sway 5.0 0.6 0.5) 0.4
      track "rain" -32.0 (line [ 55.0, -20.0; 60.0, 0.0; 84.0, 0.0; 90.0, -60.0; 198.0, -60.0; 204.0, -4.0; 226.0, -8.0; 236.0, -60.0 ]) (sway 3.4 0.8 0.0) 0.5
      track "pulse" -24.0 (line [ 89.0, -14.0; 100.0, -4.0; 130.0, 0.0; 143.0, 3.0 ]) (sway 2.1 0.5 0.0) 0.3
      track "bubble" -30.0 (line [ 97.0, -4.0; 140.0, 2.0 ]) (sway 5.0 0.8 0.0) 0.4
      track "socket" -31.0 (line [ 110.0, -5.0; 140.0, 1.0 ]) (sway 1.3 0.9 0.0) 0.4
      track "zap" -29.0 (line [ 100.0, -6.0; 143.0, 0.0 ]) (sway 1.7 0.9 0.0) 0.6
      track "tom" -26.0 (line [ 115.0, -6.0; 143.0, 0.0 ]) (sway 3.0 0.5 0.0) 0.4
      track "riser" -25.0 (line [ 123.0, -20.0; 143.8, 2.0; 144.2, -60.0 ]) (flat 0.0) 0.4
      track "boom" -19.0 (flat 0.0) (flat 0.0) 0.4
      track "crash" -25.0 (flat 0.0) (flat 0.0) 0.7
      track "choir" -21.5 (line [ 89.0, -5.0; 143.0, -3.0; 144.0, 0.0; 164.0, 0.0; 165.0, -3.0; 200.0, -6.0 ]) (flat 0.0) 0.6
      track "organ" -23.0 (flat 0.0) (flat 0.0) 0.6
      track "low" -23.5 (flat 0.0) (flat 0.0) 0.4
      track "bell" -22.0 (line [ 144.0, 0.0; 200.0, -2.0 ]) (sway 9.0 0.5 0.0) 0.7 ]

/// Niveau (dB) des 400 ms les plus fortes.
let loudest (l: float32[]) (r: float32[]) =
    let w = sr * 2 / 5
    [ for i in 0 .. l.Length / w - 1 -> (let mutable s = 0.0 in (for k in i * w .. 4 .. i * w + w - 1 do s <- s + float l[k] * float l[k] + float r[k] * float r[k]); 10.0 * log10 (s * 4.0 / float w / 2.0 + 1e-15)) ] |> List.max

let dryL, dryR, wetL, wetR = Array.zeroCreate<float> n, Array.zeroCreate<float> n, Array.zeroCreate<float> n, Array.zeroCreate<float> n
let arc = line [ 0.0, -9.0; 34.0, -8.0; 55.0, -8.0; 72.0, -5.0; 86.0, -4.5; 90.0, -10.0; 110.0, -7.5; 128.0, -5.0; 143.8, -3.5; 144.0, -0.5; 160.0, -2.0; 172.0, -6.0; 199.0, -8.5; 233.0, -10.0 ]
let gate = obj ()
let levels = Collections.Concurrent.ConcurrentBag<string * float[]>()
let add label at (l: float32[]) (r: float32[]) peak (gain: float -> float) (pan: float -> float) (cut: float -> float) room =
    let base' = peak - loudest l r
    let count = min l.Length (n - at)
    let a, b = Array.zeroCreate<float> count, Array.zeroCreate<float> count
    let mutable g, gl, gr, k, y1, y2, z1, z2 = 0.0, 0.0, 0.0, 1.0, 0.0, 0.0, 0.0, 0.0
    let mutable tl, tr = 0.0, 0.0
    for i in 0 .. count - 1 do
        if i % 64 = 0 then
            let t = float (at + i) / float sr
            let p = (pan t + 1.0) * Math.PI / 4.0
            g <- 10.0 ** ((base' + gain t + arc t) / 20.0)
            tl <- g * cos p * 1.414; tr <- g * sin p * 1.414
            k <- 1.0 - exp (-2.0 * Math.PI * min 20000.0 (cut t) / float sr)
        gl <- gl + 0.005 * (tl - gl); gr <- gr + 0.005 * (tr - gr)
        y1 <- y1 + k * (float l[i] - y1); y2 <- y2 + k * (y1 - y2)
        z1 <- z1 + k * (float r[i] - z1); z2 <- z2 + k * (z1 - z2)
        a[i] <- gl * y2; b[i] <- gr * z2
    let edges = [| 0; 55; 89; 120; 144; 165; 199; 233 |]
    levels.Add(label, edges |> Array.pairwise |> Array.map (fun (u, v) -> (let e = seq { max 0 (u * sr - at) .. 97 .. min (count - 1) (v * sr - at) } |> Seq.sumBy (fun i -> a[i] ** 2.0 + b[i] ** 2.0) in 10.0 * log10 (e * 97.0 / float ((v - u) * sr) + 1e-9))))
    lock gate (fun () ->
        for i in 0 .. count - 1 do
            dryL[at + i] <- dryL[at + i] + a[i]; dryR[at + i] <- dryR[at + i] + b[i]
            wetL[at + i] <- wetL[at + i] + room * a[i]; wetR[at + i] <- wetR[at + i] + room * b[i])

let stem name = read (Path.Combine(stemsDir, name + ".wav"))
/// Bande : le passage [a, b] lu à une autre vitesse (négative : à l'envers), avec fondus.
let tape name a b speed fadeIn fadeOut =
    let l, r = stem name
    let len = int ((b - a) / abs speed * float sr)
    let pick (x: float32[]) = Array.init len (fun i ->
        let s = float i * abs speed
        let p = if speed > 0.0 then a * float sr + s else b * float sr - s - 2.0
        let k = int p
        let f = p - float k
        let e = min 1.0 (min (float i / (fadeIn * float sr)) (float (len - i) / (fadeOut * float sr)))
        float32 (e * (float x[k] * (1.0 - f) + float x[k + 1] * f)))
    pick l, pick r
let at t = int (t * float sr)
let place t (l, r) peak pan room cut = add (sprintf "tape@%.0f" t) (at t) l r peak (flat 0.0) pan (flat cut) room

let jobs =
    [ for t in tracks -> fun () -> (let l, r = stem t.Stem in add t.Stem 0 l r t.Peak t.Gain t.Pan t.Cut t.Room)
      // la harpe et le célesta de la section B, quatre fois plus lents : les reflets vus sous l'eau
      yield fun () -> place 166.0 (tape "harp" 72.0 81.0 0.25 4.0 10.0) -24.0 (sway 21.0 0.6 0.0) 0.8 3500.0
      yield fun () -> place 172.0 (tape "celesta" 56.0 64.0 0.25 5.0 9.0) -26.0 (sway 13.0 0.7 0.5) 0.8 4000.0
      // vagues à l'envers : elles montent et se coupent net
      yield fun () -> place 141.0 (tape "crash" 144.0 147.0 -1.0 1.5 0.01) -24.0 (flat 0.0) 0.3 12000.0
      yield fun () -> place 51.0 (tape "glass" 16.5 24.5 -2.0 1.0 0.05) -28.0 (sway 4.0 0.8 0.0) 0.6 9000.0
      yield fun () -> place 85.0 (tape "harp" 81.0 89.0 -2.0 1.0 0.05) -25.0 (sway 4.0 0.8 0.0) 0.5 9000.0
      // la mer, une octave et demie plus bas, sous la cathédrale
      yield fun () -> place 146.0 (tape "sea" 21.0 42.0 0.5 5.0 14.0) -28.0 (sway 21.0 0.4 0.0) 0.5 700.0 ]
Parallel.ForEach(jobs, ParallelOptions(MaxDegreeOfParallelism = 5), fun (j: unit -> unit) -> j ()) |> ignore

// ── la salle : un bruit qui s'éteint en 6 s, de plus en plus sombre ; aucune mesure de salle réelle ──
let fft (x: Complex[]) =
    let n = x.Length
    let mutable j = 0
    for i in 1 .. n - 1 do
        let mutable bit = n >>> 1
        while j &&& bit <> 0 do j <- j ^^^ bit; bit <- bit >>> 1
        j <- j ^^^ bit
        if i < j then (let t = x[i] in x[i] <- x[j]; x[j] <- t)
    let mutable len = 2
    while len <= n do
        let half = len / 2
        let w = Array.init half (fun k -> Complex.FromPolarCoordinates(1.0, -2.0 * Math.PI * float k / float len))
        for i in 0 .. len .. n - 1 do
            for k in 0 .. half - 1 do
                let u, v = x[i + k], x[i + k + half] * w[k]
                x[i + k] <- u + v; x[i + k + half] <- u - v
        len <- len * 2
let room seed (x: float[]) =
    let size, irLen = 1 <<< 20, 6 * sr
    let rnd = Random(seed: int)
    let ir = Array.zeroCreate<Complex> size
    let mutable y = 0.0
    let pre = sr * 25 / 1000
    for i in 0 .. irLen - 1 do
        let t = float i / float sr
        let k = 0.55 * exp (-t * 0.8) + 0.04
        y <- y + k * (rnd.NextDouble() * 2.0 - 1.0 - y)
        ir[i + pre] <- Complex(y * exp (-t * 1.45) * min 1.0 (t / 0.03) / sqrt k, 0.0)
    let energy = sqrt (ir |> Array.sumBy (fun c -> c.Real * c.Real))
    for i in 0 .. size - 1 do ir[i] <- ir[i] / energy
    fft ir
    let hop = size - irLen - pre
    let y = Array.zeroCreate<float> n
    for start in 0 .. hop .. n - 1 do
        let b = Array.init size (fun i -> if i < hop && start + i < n then Complex(x[start + i], 0.0) else Complex.Zero)
        fft b
        for i in 0 .. size - 1 do b[i] <- Complex.Conjugate(b[i] * ir[i])
        fft b
        for i in 0 .. size - 1 do if start + i < n then y[start + i] <- y[start + i] + b[i].Real / float size
    y
let rooms = [| (1, wetL); (2, wetR) |] |> Array.Parallel.map (fun (s, x) -> room s x)
let hp (x: float[]) =
    let mutable s = 0.0
    x |> Array.map (fun v -> s <- s + 0.0033 * (v - s); v - s)
let L, R = hp (Array.init n (fun i -> dryL[i] + 0.9 * rooms[0][i])), hp (Array.init n (fun i -> dryR[i] + 0.9 * rooms[1][i]))
// niveau final : crête à -1,5 dB après un limiteur doux avec anticipation
let peak = Array.init n (fun i -> max (abs L[i]) (abs R[i]))
let gain = 10.0 ** (float fsi.CommandLineArgs[3] / 20.0)
let ceiling, look = 0.84, 240
let need = Array.init n (fun i -> min 1.0 (ceiling / (gain * peak[i] + 1e-9)))
let held = Array.zeroCreate<float> n
let mutable g = 1.0
let queue = Collections.Generic.LinkedList<int>()
let mutable reduced = 1.0
for i in 0 .. n - 1 + look do
    if i < n then
        while queue.Count > 0 && need[queue.Last.Value] >= need[i] do queue.RemoveLast()
        queue.AddLast i |> ignore
    if i >= look then
        while queue.First.Value < i - look do queue.RemoveFirst()
        let m = need[queue.First.Value]
        g <- if m < g then g + 0.03 * (m - g) else g + 0.00006 * (m - g)
        held[i - look] <- g
        reduced <- min reduced g
do
    use w = new BinaryWriter(File.Create out)
    let bytes = n * 8
    w.Write("RIFF"B); w.Write(36 + bytes); w.Write("WAVEfmt "B); w.Write 16; w.Write 3s; w.Write 2s; w.Write sr; w.Write(sr * 8); w.Write 8s; w.Write 32s
    w.Write("data"B); w.Write bytes
    for i in 0 .. n - 1 do
        let fade = min 1.0 (float (n - i) / float (3 * sr))
        w.Write(float32 (fade * gain * held[i] * L[i])); w.Write(float32 (fade * gain * held[i] * R[i]))
printfn "limiter: %.1f dB at most; %.0f s" (20.0 * log10 reduced) sw.Elapsed.TotalSeconds
for s, v in Seq.sort levels do printfn "%-10s %s" s (v |> Array.map (fun x -> if x < -70.0 then "     ." else sprintf "%6.0f" x) |> String.concat "")
