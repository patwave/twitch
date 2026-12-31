// La grotte autour des voix. Tout est calculé, sauf les voix.
//   dotnet fsi --optimize+ cave.fsx <dossier des voix> <sortie.wav> 3          (3 : gain final en dB)
#load "Score.fs"
open System
open System.Diagnostics
open System.IO
open System.Numerics
open Score

let voices, out = fsi.CommandLineArgs[1], fsi.CommandLineArgs[2]
let sr = 48000
let rate = float sr
let n = int (total * rate)
let tau = 2.0 * Math.PI
let db x = 10.0 ** (x / 20.0)
let clock = Stopwatch.StartNew()
let silence () = Array.zeroCreate<float> n
let smooth a b x = let u = max 0.0 (min 1.0 ((x - a) / (b - a))) in u * u * (3.0 - 2.0 * u)
let clampUnit x = max 0.0 (min 1.0 x)
let noise seed = let r = Random(seed: int) in fun () -> r.NextDouble() * 2.0 - 1.0

/// Passe-bas à quatre pôles dont la coupure bouge.
let lowpass (cut: float -> float) (x: float[]) =
    let y = Array.zeroCreate<float> x.Length
    let mutable a, b, c, d, k = 0.0, 0.0, 0.0, 0.0, 0.0
    for i in 0 .. x.Length - 1 do
        if i % 64 = 0 then k <- 1.0 - exp (-tau * min 20000.0 (cut (float i / rate)) / rate)
        a <- a + k * (x[i] - a); b <- b + k * (a - b); c <- c + k * (b - c); d <- d + k * (c - d)
        y[i] <- d
    y
/// Résonance (deux pôles) dont la fréquence bouge.
let resonate (freq: float -> float) (q: float) (x: float[]) =
    let y = Array.zeroCreate<float> x.Length
    let mutable low, band, f = 0.0, 0.0, 0.0
    for i in 0 .. x.Length - 1 do
        if i % 64 = 0 then f <- 2.0 * sin (Math.PI * min 7000.0 (freq (float i / rate)) / rate)
        low <- low + f * band
        band <- band + f * (x[i] - low - band / q)
        y[i] <- band / q
    y
/// Niveau (dB) des 400 ms les plus fortes, ramené à celui demandé.
let leveled target (x: float[]) =
    let w = sr * 2 / 5
    let loudest = [ for i in 0 .. x.Length / w - 1 -> (let mutable s = 0.0 in (for k in i * w .. 4 .. i * w + w - 1 do s <- s + x[k] * x[k]); s * 4.0 / float w) ] |> List.max
    let g = db target / sqrt (loudest + 1e-15)
    x |> Array.map ((*) g)

// ── les voix ──
let load (l: Line) =
    let trim =
        if l.To > 0.0 then sprintf "atrim=%g:%g,asetpts=PTS-STARTPTS" l.From l.To
        else "silenceremove=start_periods=1:start_threshold=-48dB:start_silence=0.08,areverse,silenceremove=start_periods=1:start_threshold=-48dB:start_silence=0.12,areverse"
    let filter = sprintf "%s,atempo=%g,afade=in:d=0.03,areverse,afade=in:d=0.05,areverse" trim l.Speed
    let info = ProcessStartInfo("ffmpeg", [ "-v"; "error"; "-i"; Path.Combine(voices, l.File + ".flac"); "-af"; filter; "-ar"; string sr; "-ac"; "1"; "-f"; "f32le"; "-" ], RedirectStandardOutput = true)
    use p = Process.Start info
    use m = new MemoryStream()
    p.StandardOutput.BaseStream.CopyTo m
    p.WaitForExit()
    let b = m.ToArray()
    if b.Length = 0 then failwithf "no sound in %s" l.File
    // une réplique courte n'a pas 400 ms : on complète avant de mesurer
    Array.init (max (b.Length / 4) (sr / 2)) (fun i -> if i < b.Length / 4 then float (BitConverter.ToSingle(b, 4 * i)) else 0.0) |> leveled -20.0
let behindL, behindR, nearL, nearR = silence (), silence (), silence (), silence ()
let ends = Collections.Generic.List<float * float>()
for l in lines do
    let x = load l
    ends.Add(l.T, float x.Length / rate)
    let p = (l.Pan + 1.0) * Math.PI / 4.0
    let toL, toR = (if l.Side = Behind then behindL, behindR else nearL, nearR)
    let start = int (l.T * rate)
    // tout près de l'oreille, l'autre côté entend un peu plus tard
    let late = if l.Side = Near then int (0.0006 * rate * abs l.Pan) else 0
    for i in 0 .. x.Length - 1 do
        let a, b = (if l.Pan > 0.0 then late, 0 else 0, late)
        if start + i + a < n then toL[start + i + a] <- toL[start + i + a] + 1.414 * cos p * x[i]
        if start + i + b < n then toR[start + i + b] <- toR[start + i + b] + 1.414 * sin p * x[i]

// ── la lampe : un accord mince, qui ne suit personne ──
let lamp =
    let r = Random 7
    let partials = [| 3.0; 5.01; 7.03; 9.0; 11.05; 13.1; 17.0; 19.2; 23.1 |] |> Array.map (fun k -> 55.0 * k, 1.0 / k ** 0.7, r.NextDouble() * tau, 0.03 + 0.06 * r.NextDouble(), r.NextDouble() * tau)
    fun side ->
        Array.Parallel.init n (fun i ->
            let t = float i / rate
            partials |> Array.sumBy (fun (f, a, p, slow, q) -> a * (0.55 + 0.45 * sin (tau * slow * t + q + side * 1.9)) * sin (tau * f * t + p + side)))
        |> leveled -29.0
let lampL, lampR = lamp 0.0, lamp 1.0

// ── les gouttes : intervalles de la suite logistique, chacune sa hauteur ──
let drops =
    let r = Random 21
    let mutable t, x = 4.0, 0.37
    [ while t < 121.0 do
        yield t, 700.0 + 1100.0 * r.NextDouble(), 1.4 * r.NextDouble() - 0.7, 0.4 + 0.6 * r.NextDouble()
        x <- 3.93 * x * (1.0 - x)
        t <- t + 1.8 + 8.5 * x
      yield 169.6, 940.0, 0.5, 0.45
      yield 187.2, 1210.0, -0.4, 0.5
      yield 196.4, 860.0, 0.3, 0.5 ]
let drop (t0, f, pan, force) (l: float[]) (r: float[]) =
    let rnd = noise (int (f * 10.0))
    let p = (pan + 1.0) * Math.PI / 4.0
    let mutable phase = 0.0
    for i in 0 .. sr / 3 do
        let t = float i / rate
        phase <- phase + tau * f * (1.0 + 0.22 * (1.0 - exp (-t * 55.0))) / rate
        let v = force * (sin phase * exp (-t * 38.0) * smooth 0.0 0.0015 t + 0.12 * rnd () * exp (-t * 240.0))
        let k = int (t0 * rate) + i
        if k < n then l[k] <- l[k] + v * cos p; r[k] <- r[k] + v * sin p
let dropL, dropR, loneL, loneR = silence (), silence (), silence (), silence ()
for d in drops do drop d dropL dropR
drop (lonelyDrop, 620.0, 0.1, 1.0) loneL loneR

// ── le mur qui bouge : la pierre accroche et lâche ──
let speed = Array.init n (fun i -> let t = float i / rate in abs (isOpen (t + 0.02) - isOpen (t - 0.02)) / 0.04)
let groan =
    let r = Random 33
    let hits = Array.init n (fun i -> if r.NextDouble() < (4.0 + 90.0 * speed[i]) / rate then (r.NextDouble() + 0.3) * sqrt speed[i] else 0.0)
    let modes = [| 41.0, 14.0, 1.0; 67.0, 16.0, 0.8; 103.0, 18.0, 0.5; 171.0, 14.0, 0.3; 298.0, 10.0, 0.14; 720.0, 6.0, 0.05 |]
    let parts = modes |> Array.Parallel.map (fun (f, q, a) -> resonate (fun t -> f * (1.0 + 0.10 * isOpen t)) q hits |> leveled (20.0 * log10 a))
    Array.init n (fun i -> parts |> Array.sumBy (fun p -> p[i])) |> leveled -25.0
// il se ferme pour de bon : un seul coup, très grave
let thud =
    let x, r = silence (), noise 5
    for i in 0 .. 3 * sr do
        let t = float i / rate
        x[int (167.0 * rate) + i] <- sin (tau * (34.0 * t + 0.9 * (1.0 - exp (-t * 14.0)))) * exp (-t * 2.6) + 0.25 * r () * exp (-t * 60.0)
    leveled -19.0 (lowpass (fun _ -> 900.0) x)

// ── quelqu'un cherche une prise contre la pierre ──
let rub =
    let r, rough = noise 11, noise 12
    let strokes = [ 90.0, 2.2, 0.5; 93.4, 1.6, 0.6; 96.6, 3.0, 0.8; 101.2, 1.2, 0.7; 103.3, 4.4, 1.0 ]
    let mutable g = 0.0
    let x =
        Array.init n (fun i ->
            let t = float i / rate
            let e = strokes |> List.sumBy (fun (a, d, v) -> if t > a && t < a + d then v * smooth 0.0 0.3 (t - a) * smooth 0.0 0.5 (a + d - t) else 0.0)
            if i % 90 = 0 then g <- 0.5 * g + 0.5 * (abs (rough ())) ** 2.5
            if e = 0.0 then 0.0 else e * g * r ())
    resonate (fun t -> 900.0 + 500.0 * sin (t * 1.7) + 300.0 * sin (t * 4.1)) 1.2 x |> lowpass (fun _ -> 1900.0) |> leveled -32.0

// ── notre souffle ──
let breath from until seed =
    let r, v = noise seed, Random(seed + 1)
    let e = silence ()
    let voice = silence ()   // 1 : on inspire, 0 : on expire
    let mutable t = from
    while t < until do
        let i', o = 1.5 + 0.35 * v.NextDouble(), 1.9 + 0.6 * v.NextDouble()
        let blow a d force inhale =
            for k in int (a * rate) .. min (n - 1) (int ((a + d) * rate)) do
                let u = clampUnit ((float k / rate - a) / d)
                e[k] <- (if inhale then force * sin (Math.PI * u ** 1.25) ** 1.5 else force * smooth 0.0 0.16 u * (1.0 - u) ** 1.4)
                voice[k] <- if inhale then 1.0 else 0.0
        blow t i' 0.8 true
        if t + i' + 0.15 < until then blow (t + i' + 0.15) o 1.0 false
        t <- t + i' + 0.15 + o + 0.7 + 0.5 * v.NextDouble()
    let x = Array.init n (fun k -> e[k] * r ())
    let tone k = resonate (fun t -> let i = min (n - 1) (int (t * rate)) in if voice[i] > 0.5 then fst k else snd k) 1.6 x
    let a, b = tone (1650.0, 780.0), tone (3300.0, 1900.0)
    Array.init n (fun k -> a[k] + 0.5 * b[k]), e
let ours, _ = breath 1.5 held 51
// retenu net : pas de fin d'expiration après « Ce n'est pas moi »
let breathGain = interpolate [ 0.0, -44.0; 60.0, -40.0; 100.0, -34.0; 118.0, -29.0; 130.0, -29.0 ]
let oursLeveled = leveled 0.0 ours |> Array.mapi (fun i v -> let t = float i / rate in v * db (breathGain t) * (1.0 - smooth (held - 0.12) held t))
// la dernière expiration va jusqu'au bout
let lastBreath = 202.0
let beyond, beyondForce = breath crossed lastBreath 61
let beyondLeveled = leveled -19.0 beyond |> Array.mapi (fun i v -> v * smooth crossed (crossed + 6.0) (float i / rate))

// ── l'air de la grotte ──
let air seed =
    let r = noise seed
    Array.init n (fun _ -> r ()) |> lowpass (fun t -> 170.0 + 60.0 * sin (t * 0.21 + float seed) + 40.0 * sin (t * 0.077)) |> leveled -45.0

// ── les salles : une seule grotte pour les voix et les bruits ; l'immense ne s'entend qu'à la grande ouverture, vide ──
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
        let w = Array.init half (fun k -> Complex.FromPolarCoordinates(1.0, -tau * float k / float len))
        for i in 0 .. len .. n - 1 do
            for k in 0 .. half - 1 do
                let u, v = x[i + k], x[i + k + half] * w[k]
                x[i + k] <- u + v; x[i + k + half] <- u - v
        len <- len * 2
/// Réponse : des échos séparés d'abord, puis un bruit qui s'éteint, de plus en plus sombre.
let room seed (seconds: float) (dark: float) (echoes: (float * float) list) (x: float[]) =
    let size, irLen = 1 <<< 20, int (1.2 * seconds * rate)
    let r = noise seed
    let ir = Array.zeroCreate<Complex> size
    let mutable y = 0.0
    for i in 0 .. irLen - 1 do
        let t = float i / rate
        let k = dark * exp (-t * 1.1) + 0.03
        y <- y + k * (r () - y)
        ir[i] <- Complex(y * exp (-6.9 * t / seconds) * smooth 0.01 0.07 t / sqrt k, 0.0)
    let energy = sqrt (ir |> Array.sumBy (fun c -> c.Real * c.Real))
    for i in 0 .. irLen - 1 do ir[i] <- ir[i] / energy
    for (t, a) in echoes do (let i = int (t * rate) in ir[i] <- ir[i] + Complex(a, 0.0))
    fft ir
    let hop = size - irLen
    let y = Array.zeroCreate<float> n
    for start in 0 .. hop .. n - 1 do
        let b = Array.init size (fun i -> if i < hop && start + i < n then Complex(x[start + i], 0.0) else Complex.Zero)
        fft b
        for i in 0 .. size - 1 do b[i] <- Complex.Conjugate(b[i] * ir[i])
        fft b
        for i in 0 .. size - 1 do if start + i < n then y[start + i] <- y[start + i] + b[i].Real / float size
    y
let sum (parts: (float * float[]) list) = Array.Parallel.init n (fun i -> parts |> List.sumBy (fun (g, x) -> g * x[i]))

// derrière le mur
let hallL, hallR =
    let send v lone = sum [ 0.06, v; 0.5, lone ]
    let a = [| (3, send behindL loneL, [ 0.041, 0.25; 0.097, 0.16 ]); (4, send behindR loneR, [ 0.053, 0.22; 0.119, 0.15 ]) |] |> Array.Parallel.map (fun (s, x, e) -> room s 5.5 0.45 e x)
    a[0], a[1]
/// Le mur : fermé, il ne laisse que le grave ; ouvert, tout passe. Étroit, le son vient d'un point.
let wall (x: float[]) = lowpass (fun t -> 210.0 * (62.0 ** (isOpen t ** 0.7))) x |> Array.mapi (fun i v -> v * db (-9.0 * (1.0 - isOpen (float i / rate))))
// au troisième passage, elle a la bouche contre la fente : presque plus de salle
let close t = smooth 111.0 113.0 t * (1.0 - smooth 124.0 127.0 t)
let passed =
    [| (behindL, hallL, lampL, loneL); (behindR, hallR, lampR, loneR) |]
    |> Array.Parallel.map (fun (v, h, l, d) ->
        Array.init n (fun i ->
            let t = float i / rate
            let c = close t
            1.6 * (1.0 - c) * v[i] + (0.75 - 0.5 * c) * h[i] + l[i] * (1.0 - smooth 167.0 168.0 t) + 0.9 * d[i] * db -19.0 / 0.35)
        |> wall)
let throughL, throughR =
    Array.init n (fun i -> let w = 0.25 + 0.75 * isOpen (float i / rate) in let m = 0.5 * (passed[0][i] + passed[1][i]) in m * 1.08 + w * (passed[0][i] - m)),
    Array.init n (fun i -> let w = 0.25 + 0.75 * isOpen (float i / rate) in let m = 0.5 * (passed[0][i] + passed[1][i]) in m * 0.92 + w * (passed[1][i] - m))
/// Par la fente : sa voix nue, sans le mur, presque sans grave.
let slit =
    let v = sum [ 0.5, behindL; 0.5, behindR ]
    let grave = lowpass (fun _ -> 130.0) v
    Array.init n (fun i -> 1.25 * close (float i / rate) * (v[i] - 0.8 * grave[i]))
/// Notre souffle, entendu à travers la pierre.
let crossedBreath = beyondLeveled |> lowpass (fun _ -> 1500.0) |> leveled -33.0
// notre côté
let dl, dr = (let a = leveled -31.0 (sum [ 1.0, dropL; 1.0, dropR ]) in let g = (a |> Array.sumBy abs) / (1e-9 + (sum [ 1.0, dropL; 1.0, dropR ] |> Array.sumBy abs)) in Array.map ((*) g) dropL, Array.map ((*) g) dropR)
let rubPan = interpolate [ 90.0, -0.8; 107.0, -0.1 ]
let caveL, caveR =
    let send d th (_: int) = sum [ 1.0, d; 0.17, th; 0.1, slit; 0.5, crossedBreath; 0.5, groan; 0.4, thud; 0.6, rub ]
    let a = [| (13, send dl throughL 0, [ 0.013, 0.3; 0.029, 0.2 ]); (14, send dr throughR 1, [ 0.017, 0.28; 0.037, 0.2 ]) |] |> Array.Parallel.map (fun (s, x, e) -> room s 2.4 0.6 e x)
    a[0], a[1]
let airL, airR = air 41, air 42
/// Après le dernier coup, le noir est sec : la salle se retire avant qu'ils parlent.
let dry t = 1.0 - 0.9 * smooth 171.0 174.5 t * (1.0 - smooth 183.0 187.0 t)
let mix (th: float[]) (d: float[]) (cave: float[]) (a: float[]) (near: float[]) side =
    Array.Parallel.init n (fun i ->
        let t = float i / rate
        let p = (rubPan t + 1.0) * Math.PI / 4.0
        let r = (if side = 0 then cos p else sin p) * rub[i]
        // l'air s'arrête avec notre souffle, et ne revient que lorsque le mur s'ouvre
        let still = 1.0 - 0.92 * smooth held (held + 0.4) t * (1.0 - smooth 134.0 142.0 t)
        th[i] + 0.5 * d[i] + dry t * 0.62 * cave[i] + dry t * still * a[i] + groan[i] + thud[i] + r + 1.15 * near[i] + oursLeveled[i] + slit[i] + 0.7 * crossedBreath[i])
let L, R = mix throughL dl caveL airL nearL 0, mix throughR dr caveR airR nearR 1

// ── niveau final : crête à -1,5 dB, sans rien écraser d'autre que les pointes ──
let gain = db (if fsi.CommandLineArgs.Length > 3 then float fsi.CommandLineArgs[3] else 0.0)
let ceiling, look = 0.84, 240
let need = Array.init n (fun i -> min 1.0 (ceiling / (gain * max (abs L[i]) (abs R[i]) + 1e-9)))
let kept = Array.zeroCreate<float> n
let queue = Collections.Generic.LinkedList<int>()
let mutable g, reduced = 1.0, 1.0
for i in 0 .. n - 1 + look do
    if i < n then
        while queue.Count > 0 && need[queue.Last.Value] >= need[i] do queue.RemoveLast()
        queue.AddLast i |> ignore
    if i >= look then
        while queue.First.Value < i - look do queue.RemoveFirst()
        let m = need[queue.First.Value]
        g <- if m < g then g + 0.03 * (m - g) else g + 0.00006 * (m - g)
        kept[i - look] <- g
        reduced <- min reduced g
do
    use w = new BinaryWriter(File.Create out)
    w.Write("RIFF"B); w.Write(36 + n * 8); w.Write("WAVEfmt "B); w.Write 16; w.Write 3s; w.Write 2s; w.Write sr; w.Write(sr * 8); w.Write 8s; w.Write 32s
    w.Write("data"B); w.Write(n * 8)
    for i in 0 .. n - 1 do
        let fade = 1.0 - smooth (total - 4.0) (total - 0.5) (float i / rate)
        w.Write(float32 (fade * gain * kept[i] * L[i])); w.Write(float32 (fade * gain * kept[i] * R[i]))
printfn "limiter: %.1f dB at most; %.0f s" (20.0 * log10 reduced) clock.Elapsed.TotalSeconds
let edges = [| 0.; 19.; 32.; 46.; 64.; 84.; 109.; 122.4; 129.; 143.; 158.; 171.; 184.; 202. |]
let show name (x: float[]) =
    printfn "%-8s %s" name (edges |> Array.pairwise |> Array.map (fun (a, b) -> (let u, v = int (a * rate), int (b * rate) in let e = seq { u .. 23 .. v - 1 } |> Seq.averageBy (fun i -> x[i] * x[i]) in sprintf "%6.0f" (max -99.0 (10.0 * log10 (e + 1e-12))))) |> String.concat "")
printfn "%-8s %s" "from" (edges[.. edges.Length - 2] |> Array.map (sprintf "%6.0f") |> String.concat "")
show "through" throughL; show "drops" dl; show "cave" caveL; show "air" airL; show "groan" groan; show "rub" rub; show "breath" oursLeveled; show "slit" slit; show "crossed" crossedBreath; show "near" nearL; show "all" L
printfn "last breath ends at %.1f s" (float (Array.findIndexBack (fun v -> v > 0.01) beyondForce) / rate)
for (t, d) in ends do printf "%.1f-%.1f  " t (t + d)
printfn ""
