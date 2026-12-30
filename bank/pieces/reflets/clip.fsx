// Le clip : chaque image est calculée depuis la partition. Un ensemble de Julia posé sur l'eau, et son reflet.
//
//   dotnet fsi --optimize+ clip.fsx <son> <sortie.mp4> <largeur> <images/s> <début> <fin>      un extrait ou le clip entier
//   dotnet fsi --optimize+ clip.fsx <son> <dossier> <largeur> stills <t1,t2,…>                 des images
//
// - Le paramètre c du Julia est celui de l'orbite qu'on entend ; pendant la marée, c = r/2 - r²/4 : la suite logistique est la même équation.
// - Les gouttes sont les points de l'orbite, à leur place dans le plan ; l'astre suit la mélodie ; sous l'eau, la lumière passe par un ensemble de Cantor.
// - Photosensibilité : aucun changement brusque de lumière ; tout passe par un lissage d'au moins une demi-seconde.
#load "Rig.fs" "Piece.fs"
open System
open System.Diagnostics
open System.IO
open System.Numerics
open System.Threading.Tasks
open Piece

let args = fsi.CommandLineArgs
let sound, out, W = args[1], args[2], int args[3]
let H = W * 9 / 16
let clamp a b x = max a (min b x)
let smooth a b x = let u = clamp 0.0 1.0 ((x - a) / (b - a)) in u * u * (3.0 - 2.0 * u)

// ── ce qui bouge avec la musique, calculé d'avance à 60 pas par seconde ──
let events = Piece.events
let steps = int total * 60 + 1
/// Lissage exponentiel vers une cible qui change.
let follow (tau: float -> float) (start: float) (target: float -> float) =
    let a = Array.zeroCreate<float> steps
    let mutable y = start
    for i in 0 .. steps - 1 do
        let t = float i / 60.0
        y <- y + (1.0 - exp (-1.0 / (60.0 * tau t))) * (target t - y)
        a[i] <- y
    fun (t: float) ->
        let p = clamp 0.0 (float (steps - 2)) (t * 60.0)
        let i = int p
        a[i] + (a[i + 1] - a[i]) * (p - float i)
let drops = points.ToArray() |> Array.sortBy (fun (t, _, _, _) -> t)
let heard = drops |> Array.map (fun (t, c, _, _) -> t, c)
let siegel = parameter 1.0 (phi - 1.0)
let target t =
    if t >= tC && t < tD - 1.0 then (let r = rate (t + 0.5) in Complex(r / 2.0 - r * r / 4.0, 0.0))
    elif t >= tD - 1.0 && t < 165.0 then siegel
    elif t >= 165.0 && t < tE - 3.0 then Complex(-2.03 - 0.25 * (t - 165.0) / 31.0, 0.0)
    else
        match heard |> Array.tryFindBack (fun (s, _) -> s <= t + 0.6) with
        | Some(_, c) -> c
        | None -> parameter 0.9 0.5
/// Deux passages balayaient l'écran plus vite que la limite WCAG (3 clignotements par seconde) : la forme y prend son temps.
let slow t = if t > 143.0 && t < 163.0 then 2.2 elif t >= 163.0 && t < 180.0 then 6.0 elif t >= 216.0 && t < 240.0 then 4.5 else 1.1
let cx, cy = follow slow -0.7 (fun t -> (target t).Real), follow slow 0.0 (fun t -> (target t).Imaginary)
/// Une piste sonne-t-elle ? (1 ou 0, à lisser)
let spans stem =
    let l = events |> List.filter (fun e -> e.Stem = stem) |> List.sortBy (fun e -> e.T)
    [| for e in l do
        if e.Msg.StartsWith "midi_note " then
            let key = e.Msg.Split(' ')[2]
            let stop = l |> List.tryFind (fun x -> x.T > e.T && x.Msg = "midi_noteoff 1 " + key) |> Option.map (fun x -> x.T) |> Option.defaultValue (e.T + 1.0)
            yield e.T, stop, float (int key) |]
let sounding spans t = if spans |> Array.exists (fun (a, b, _) -> a <= t && t < b) then 1.0 else 0.0
let choir = follow (fun _ -> 0.5) 0.0 (sounding (spans "choir"))
let melody = Array.concat [ spans "flute"; spans "horn"; (spans "bell" |> Array.map (fun (a, _, k) -> a, a + 1.6, k)) ] |> Array.sortBy (fun (a, _, _) -> a)
let orbLight = follow (fun _ -> 0.7) 0.0 (sounding melody)
let orbKey = follow (fun _ -> 0.35) 68.0 (fun t -> match melody |> Array.tryFindBack (fun (a, _, _) -> a <= t) with Some(_, _, k) -> k | None -> 68.0)
let summit = follow (fun t -> if t < 165.0 then 1.6 else 4.0) 0.0 (fun t -> if t >= tD && t < 164.0 then 1.0 else 0.0)
let horizon = follow (fun _ -> 2.6) 0.62 (fun t -> if t > 163.0 && t < 196.0 then 0.13 elif t < 13.0 then 0.56 else 0.62)
let under = follow (fun _ -> 2.6) 0.0 (fun t -> if t > 163.0 && t < 196.0 then 1.0 else 0.0)
let zoom = follow (fun _ -> 5.0) 2.6 (fun t -> if t < tB then 2.1 elif t < tC then 1.75 elif t < tD then 2.15 elif t < 165.0 then 1.25 elif t < tE then 2.4 else 2.2)
let mist = follow (fun _ -> 6.0) 0.0 (fun t -> if t < 6.0 then 0.25 elif t < tEnd + 2.0 then 1.0 else 0.0)

let cantorBars = cantor -1.0 1.0 4
/// Lumière sous l'eau : ce que laisse passer l'ensemble de Cantor, à bords doux.
let shaft x = cantorBars |> List.sumBy (fun (a, b) -> smooth (a - 0.02) a x * (1.0 - smooth b (b + 0.02) x))

let frame (t: float) (rgb: byte[]) =
    let c = Complex(cx t, cy t)
    let cr, ci = c.Real, c.Imaginary
    let half = zoom t
    let hy = horizon t * float H
    let scale = 2.0 * half / float W
    let pow, sub, fog = summit t, under t, mist t
    let rows = int (ceil hy) + 1
    let top = Array.zeroCreate<single> (rows * W * 3)
    let limit = 170
    Parallel.For(0, rows, fun y ->
        let im = (hy - float y) * scale
        for x in 0 .. W - 1 do
            let re = (float x - float W / 2.0) * scale
            let mutable zr, zi, dr, di, n, trap = re, im, 1.0, 0.0, 0, 9.0
            while n < limit && zr * zr + zi * zi < 400.0 do
                let ndr = 2.0 * (zr * dr - zi * di)
                di <- 2.0 * (zr * di + zi * dr)
                dr <- ndr
                let nr = zr * zr - zi * zi + cr
                zi <- 2.0 * zr * zi + ci
                zr <- nr
                n <- n + 1
                trap <- min trap (zr * zr + zi * zi)
            let sky = 1.0 - float y / hy
            // le ciel : nuit bleue, plus claire vers l'horizon
            let mutable r, g, b = 0.002 + 0.016 * (1.0 - sky) ** 3.0, 0.004 + 0.026 * (1.0 - sky) ** 3.0, 0.011 + 0.045 * (1.0 - sky) ** 2.0
            if n < limit then
                let m = sqrt (zr * zr + zi * zi)
                let d = m * log m / (sqrt (dr * dr + di * di) + 1e-12) / scale * 1280.0 / float W
                let line = exp (-d * 0.55)
                let glow = 1.0 / (1.0 + d * 0.045)
                let nu = float n + 1.0 - log (log m) / log 2.0
                let haze = 0.5 + 0.5 * sin (nu * 0.55 - t * 0.25)
                let warm = 0.35 + 0.65 * pow
                r <- r + line * (0.72 + 0.45 * pow) + glow * glow * (0.06 + 0.34 * pow) + haze * 0.008 * glow
                g <- g + line * (0.55 + 0.25 * pow) + glow * glow * (0.07 + 0.20 * pow) + haze * 0.018 * glow
                b <- b + line * (0.30 - 0.05 * pow) * (1.6 - warm) + glow * glow * (0.10 + 0.02 * pow) + haze * 0.034 * glow
            else
                // l'intérieur : une eau plus profonde, éclairée par le passage de l'orbite près de zéro
                let q = exp (-3.2 * sqrt trap)
                r <- r + q * (0.05 + 0.55 * pow); g <- g + q * (0.13 + 0.32 * pow); b <- b + q * (0.20 + 0.06 * pow)
            let i = (y * W + x) * 3
            top[i] <- single (r * fog); top[i + 1] <- single (g * fog); top[i + 2] <- single (b * fog)) |> ignore
    /// Un point de lumière doux, ajouté au ciel (l'eau le reflète).
    let light px py (radius: float) r g b =
        let reach = radius * 7.5
        for y in max 0 (int (py - reach)) .. min (rows - 1) (int (py + reach)) do
            for x in max 0 (int (px - reach)) .. min (W - 1) (int (px + reach)) do
                let d2 = ((float x - px) ** 2.0 + (float y - py) ** 2.0) / (radius * radius)
                let v = exp (-d2 * 0.9) + 0.16 * exp (-d2 * 0.12)
                let i = (y * W + x) * 3
                top[i] <- top[i] + single (v * r); top[i + 1] <- top[i + 1] + single (v * g); top[i + 2] <- top[i + 2] + single (v * b)
    let px, unit = float W / 1280.0, float W
    let place (z: Complex) = float W / 2.0 + z.Real / scale, hy - z.Imaginary / scale
    // les gouttes : elles naissent sur l'orbite et retombent lentement
    let rings = ResizeArray<float * float * float>()
    for s, _, z, vel in drops do
        let age = t - s
        if age > -0.08 && age < 2.6 && z.Magnitude < 2.6 then
            let x, y = place (Complex(z.Real, abs z.Imaginary))
            let up = if t > tE then -26.0 * age else 9.0 * age * age
            let a = smooth -0.08 0.05 age * exp (-age * 1.7) * float vel / 70.0
            light x (min (y + up * px) (hy - 1.0)) (2.6 * px) (1.0 * a) (0.85 * a) (0.55 * a)
            if age > 0.0 then rings.Add(x, age, float vel / 70.0)
    // la marée : la suite logistique saute le long de la ligne d'eau
    for s, x in logistic do
        let age = t - s
        if age > -0.05 && age < 1.8 then
            let r = rate s
            let px', _ = place (Complex(r * (0.5 - x), 0.0))
            let a = smooth -0.05 0.06 age * exp (-age * 2.6)
            light px' (hy - 3.0 * px) (3.0 * px) (1.0 * a) (0.45 * a) (0.25 * a)
            if age > 0.0 then rings.Add(px', age, 0.6)
    // l'astre : la mélodie
    let orb = orbLight t * (1.0 - 0.75 * sub)
    if orb > 0.01 then
        let x = unit * (0.5 + 0.30 * sin (t * 0.045 + 3.4))
        let y = hy - (0.16 + 0.62 * (orbKey t - 48.0) / 40.0) * 0.62 * float H * (hy / (0.62 * float H))
        light x y (9.0 * px) (0.95 * orb) (0.90 * orb) (0.72 * orb)
    // l'eau : le ciel retourné, brisé par des vagues à toutes les échelles
    let image = Array.zeroCreate<single> (W * H * 3)
    let sound' = choir t
    Parallel.For(0, H, fun y ->
        for x in 0 .. W - 1 do
            let i = (y * W + x) * 3
            if float y < hy then
                for k in 0 .. 2 do image[i + k] <- top[i + k]
            else
                let below = (float y - hy) / px
                let depth = below / 720.0
                let far = 18.0 / (below + 6.0)
                let u = (float x - float W / 2.0) / px / 1280.0
                let mutable dx, dy, a, f = 0.0, 0.0, 1.0, 1.0
                for k in 0 .. 4 do
                    let p = far * 26.0 * f + t * (0.55 + 0.22 * float k) * (if k % 2 = 0 then 1.0 else -0.8)
                    dx <- dx + a * sin (p + u * 9.0 * f * (0.4 + far) + float k * 1.7)
                    dy <- dy + a * cos (p * 1.13 + u * 5.0 * f + float k)
                    a <- a * 0.6; f <- f * phi
                for rx, age, v in rings do
                    let ex, ey = (float x - rx) / px, (below - 46.0) * 3.4
                    let d = sqrt (ex * ex + ey * ey) - age * 95.0
                    dx <- dx + v * 2.2 * exp (-age * 1.3 - d * d / 260.0) * sin (d * 0.35)
                let calm = 1.0 + 1.2 * sub
                let sx = clamp 0.0 (float (W - 2)) (float x + dx * (1.5 + 46.0 * depth) * px * calm)
                let stretch = if sub > 0.01 then 1.0 + 3.0 * sub else 1.0
                let sy = clamp 0.0 (float (rows - 2)) (hy - (below * px) / stretch * 0.97 + dy * (1.0 + 13.0 * depth) * px)
                let x0, y0 = int sx, int sy
                let fx, fy = single (sx - float x0), single (sy - float y0)
                let shade = (0.80 - 0.50 * depth) * (1.0 - 0.45 * sub)
                let tint = [| 0.72; 0.92; 1.06 |]
                // rayons dans la nef engloutie
                let ray =
                    if sub < 0.02 then 0.0
                    else
                        let lean = u * 2.0 / (0.62 + 0.55 * depth) + 0.012 * dx
                        sub * shaft lean * exp (-depth * 1.5) * (0.10 + 0.55 * sound') * (0.75 + 0.25 * sin (depth * 40.0 - t * 0.7 + dx))
                let glint = (max 0.0 (dy - 1.25)) * 0.05 * (1.0 - sub) * far * fog
                for k in 0 .. 2 do
                    let at yy xx = top[(yy * W + xx) * 3 + k]
                    let v = (at y0 x0 * (1.0f - fx) + at y0 (x0 + 1) * fx) * (1.0f - fy) + (at (y0 + 1) x0 * (1.0f - fx) + at (y0 + 1) (x0 + 1) * fx) * fy
                    let abyss = [| 0.001; 0.008; 0.015 |][k] * fog
                    image[i + k] <- v * single (shade * tint[k]) + single (abyss + glint + ray * [| 0.42; 0.62; 0.60 |][k])) |> ignore
    let finale = smooth 0.0 3.0 t * (1.0 - smooth 240.0 249.0 t)
    Parallel.For(0, H, fun y ->
        for x in 0 .. W - 1 do
            let i = (y * W + x) * 3
            // tramage : sans lui, les dégradés sombres font des marches
            let noise = (float ((x * 73 + y * 151 + (x * y) % 97) % 256) / 256.0 - 0.5) * 1.2
            for k in 0 .. 2 do
                let v = 1.0 - exp (-1.7 * float image[i + k] * finale)
                rgb[i + k] <- byte (clamp 0.0 255.0 (235.0 * v ** (1.0 / 2.0) + noise + 0.5))) |> ignore

let ffmpeg (a: string list) =
    let info = ProcessStartInfo("ffmpeg", [ "-hide_banner"; "-loglevel"; "error"; "-y"; "-f"; "rawvideo"; "-pix_fmt"; "rgb24"; "-s"; sprintf "%dx%d" W H ] @ a)
    info.RedirectStandardInput <- true
    Process.Start info
let rgb = Array.zeroCreate<byte> (W * H * 3)
let clock = Stopwatch.StartNew()
if args[4] = "stills" then
    Directory.CreateDirectory out |> ignore
    for t in args[5].Split ',' do
        frame (float t) rgb
        use p = ffmpeg [ "-i"; "-"; "-frames:v"; "1"; Path.Combine(out, sprintf "%03d.png" (int (float t))) ]
        p.StandardInput.BaseStream.Write rgb
        p.StandardInput.Close()
        p.WaitForExit()
    printfn "%.2f s per frame" (clock.Elapsed.TotalSeconds / float (args[5].Split(',').Length))
else
    let fps, a, b = int args[4], float args[5], float args[6]
    use p =
        ffmpeg [ "-r"; string fps; "-i"; "-"; "-ss"; args[5]; "-t"; string (b - a); "-i"; sound; "-map"; "0:v"; "-map"; "1:a"; "-c:v"; "libx264"; "-preset"; "medium"; "-crf"; "18"
                 "-pix_fmt"; "yuv420p"; "-c:a"; "aac"; "-b:a"; "320k"; "-movflags"; "+faststart"; "-shortest"; out ]
    for i in 0 .. int ((b - a) * float fps) - 1 do
        frame (a + float i / float fps) rgb
        p.StandardInput.BaseStream.Write rgb
    p.StandardInput.Close()
    p.WaitForExit()
    printfn "%d frames in %.0f s" (int ((b - a) * float fps)) clock.Elapsed.TotalSeconds
