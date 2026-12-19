// Emote animée « œil à bonnet » : un globe oculaire coiffé d'un bonnet à pompon qui danse.
// Génère oeil-112.gif, oeil-56.gif, oeil-28.gif (+ apercu.png si un dossier est donné en argument).
//
//   dotnet fsi emotes/oeil/oeil.fsx [dossier-apercu]
//
// Tout est dessiné en coordonnées « unité » (0..1, y vers le bas) puis mis à l'échelle de chaque taille :
// les contours gardent une épaisseur minimale lisible à 28 px.

#r "nuget: SixLabors.ImageSharp.Drawing, 3.1.3"

open System
open System.IO
open System.Numerics
open SixLabors.ImageSharp
open SixLabors.ImageSharp.PixelFormats
open SixLabors.ImageSharp.Processing
open SixLabors.ImageSharp.Drawing
open SixLabors.ImageSharp.Drawing.Processing
open SixLabors.ImageSharp.Formats
open SixLabors.ImageSharp.Formats.Gif

// ── Réglages ────────────────────────────────────────────────────────────────
let frames = 40 // images par boucle (Twitch : 60 max)
let delayCs = 5 // durée d'une image en centièmes de seconde → boucle de 2 s
let beats = 4.0 // temps de danse par boucle
let loopSeconds = float frames * float delayCs / 100.0

let hex (s: string) = Color.ParseHex s
let outline = hex "#1b1420"
let scleraLight = hex "#ffffff"
let scleraShade = hex "#d8d2cc"
let vein = hex "#c8323c"
let irisLight = hex "#5aa9f0"
let irisDark = hex "#1c4f9c"
let pupil = hex "#120d14"
let hatRed = hex "#d63a45"
let hatShade = hex "#9e2531"
let cuffRed = hex "#b52c38"
let rib = hex "#87202b"
let pomLight = hex "#fff6dc"
let pomShade = hex "#e3cf9f"

// ── Géométrie du personnage (coordonnées locales, avant danse) ─────────────
let eyeC = Vector2(0.5f, 0.64f)
let eyeR = 0.335f
let pivot = Vector2(0.5f, 0.975f) // point de contact au sol : centre de l'écrasement et du balancement
let fit = 0.84f // réduction globale pour laisser la place au rebond et au pompon
let pomAnchorLocal = Vector2(0.5f, 0.13f) // sommet du bonnet
let pomR = 0.105f

// ── Mouvement de danse ─────────────────────────────────────────────────────
type Pose =
    { Bounce: float32 // montée (unités)
      Squash: float32 // > 0 : écrasé au sol
      Lean: float32 // radians, > 0 : penche à droite
      Shift: float32 // décalage horizontal
      Gaze: float32 } // -1 gauche … 1 droite

let pose (t: float) =
    let b = t * beats
    let s = sin (Math.PI * b) // alterne de signe à chaque temps
    let toBeat = b - Math.Round b // distance au temps le plus proche
    { Bounce = float32 (0.05 * abs s)
      Squash = float32 (0.10 * exp (-(toBeat * toBeat) / 0.012) - 0.03 * abs s)
      Lean = float32 (0.20 * s)
      Shift = float32 (0.025 * s)
      Gaze = float32 (0.9 * s) }

/// Matrice locale → canevas unité pour une pose.
let bodyMatrix (p: Pose) =
    Matrix3x2.CreateTranslation(-pivot)
    * Matrix3x2.CreateScale(1.0f + p.Squash, 1.0f - p.Squash)
    * Matrix3x2.CreateRotation(p.Lean)
    * Matrix3x2.CreateScale(fit)
    * Matrix3x2.CreateTranslation(pivot + Vector2(p.Shift, -p.Bounce))

// ── Pompon : ressort amorti qui suit le sommet du bonnet avec retard ───────
// Simulé sur plusieurs boucles pour tomber sur un régime périodique, puis échantillonné.
let pomOffsets: Vector2[] =
    let omega = 2.0 * Math.PI * 2.3 // fréquence propre (Hz) : bas = plus de retard
    let zeta = 0.16 // amortissement : bas = ballote davantage
    let k = float32 (omega * omega)
    let c = float32 (2.0 * zeta * omega)
    let restLocal = Vector2(0.0f, -0.045f) // le pompon tient au-dessus du sommet
    let maxDist = pomR * 0.82f // distance max au sommet du bonnet : le pompon reste accroché
    let anchorAt (t: float) = Vector2.Transform(pomAnchorLocal, bodyMatrix (pose (t - floor t)))
    let target (t: float) =
        let m = bodyMatrix (pose (t - floor t))
        Vector2.Transform(pomAnchorLocal, m) + Vector2.TransformNormal(restLocal, m)
    let steps = 4000 // pas par boucle
    let dt = float32 (loopSeconds / float steps)
    let mutable pos = target 0.0
    let mutable vel = Vector2.Zero
    let out = Array.zeroCreate frames
    for loop in 0..5 do
        for i in 0 .. steps - 1 do
            let t = float i / float steps
            let tgt = target t
            let acc = k * (tgt - pos) - c * vel
            vel <- vel + acc * dt
            pos <- pos + vel * dt
            let a = anchorAt t
            let d = pos - a
            if d.Length() > maxDist then
                pos <- a + Vector2.Normalize d * maxDist
                vel <- vel - Vector2.Dot(vel, Vector2.Normalize d) * Vector2.Normalize d // butée : on garde la vitesse tangentielle
            if loop = 5 && i % (steps / frames) = 0 then
                out[i / (steps / frames)] <- pos - tgt
    printfn "Pompon : écart max au repos %.3f" (out |> Array.map (fun o -> o.Length()) |> Array.max)
    out

// ── Formes ─────────────────────────────────────────────────────────────────
let pf (v: Vector2) = PointF(v.X, v.Y)

let stop (r: float32) (c: Color) =
    let mutable c = c
    ColorStop(r, &c)

let circle (c: Vector2) (r: float32) : IPath = EllipsePolygon(c.X, c.Y, r * 2.0f, r * 2.0f)

let cubic (pts: Vector2 list) : IPath =
    let pb = PathBuilder()
    let rec go (ps: Vector2 list) =
        match ps with
        | a :: b :: c :: d :: rest ->
            pb.AddCubicBezier(pf a, pf b, pf c, pf d) |> ignore
            go (d :: rest)
        | _ -> ()
    go pts
    pb.Build()

let closed (pts: Vector2 list) : IPath =
    let pb = PathBuilder()
    let rec go (ps: Vector2 list) =
        match ps with
        | a :: b :: c :: d :: rest ->
            pb.AddCubicBezier(pf a, pf b, pf c, pf d) |> ignore
            go (d :: rest)
        | _ -> ()
    go pts
    pb.CloseFigure() |> ignore
    pb.Build()

let inline v x y = Vector2(float32 x, float32 y)

// Bonnet : dôme puis revers côtelé, en coordonnées locales.
let dome =
    closed [ v 0.215 0.40; v 0.19 0.20; v 0.33 0.115; v 0.5 0.115
             v 0.67 0.115; v 0.81 0.20; v 0.785 0.40
             v 0.785 0.40; v 0.60 0.42; v 0.40 0.42; v 0.215 0.40 ]

let cuffTop x = 0.355 + 0.05 * (1.0 - pown ((x - 0.5) / 0.31) 2) // bords incurvés : le bonnet entoure le globe
let cuffBottom x = 0.455 + 0.06 * (1.0 - pown ((x - 0.5) / 0.31) 2)

let cuff =
    closed [ v 0.19 (cuffTop 0.19); v 0.35 (cuffTop 0.5 + 0.03); v 0.65 (cuffTop 0.5 + 0.03); v 0.81 (cuffTop 0.81)
             v 0.83 0.40; v 0.83 0.45; v 0.81 (cuffBottom 0.81)
             v 0.65 (cuffBottom 0.5 + 0.035); v 0.35 (cuffBottom 0.5 + 0.035); v 0.19 (cuffBottom 0.19)
             v 0.17 0.45; v 0.17 0.40; v 0.19 (cuffTop 0.19) ]

let ribs =
    [ for x in 0.25..0.0625..0.76 ->
          let x = float32 x
          let top = float32 (cuffTop (float x)) + 0.012f
          let bot = float32 (cuffBottom (float x)) - 0.012f
          cubic [ Vector2(x, top); Vector2(x, top + 0.02f); Vector2(x, bot - 0.02f); Vector2(x, bot) ] ]

let knit =
    [ for dx in [ -0.17; 0.0; 0.17 ] ->
          cubic [ v (0.5 + dx * 0.15) 0.14; v (0.5 + dx * 0.9) 0.18; v (0.5 + dx * 1.15) 0.30; v (0.5 + dx * 1.1) 0.39 ] ]

let veins =
    [ for (deg, len, bend) in [ (25.0, 0.42, 0.06); (70.0, 0.34, -0.05); (115.0, 0.38, 0.05); (155.0, 0.40, -0.06); (-8.0, 0.30, 0.04); (188.0, 0.32, -0.04) ] ->
          let a = deg * Math.PI / 180.0
          let dir = v (cos a) (sin a)
          let n = v (-sin a) (cos a)
          let p0 = eyeC + dir * (eyeR * 0.98f)
          let p3 = eyeC + dir * (eyeR * (1.0f - float32 len))
          let p1 = Vector2.Lerp(p0, p3, 0.35f) + n * float32 bend
          let p2 = Vector2.Lerp(p0, p3, 0.7f) - n * float32 (bend * 0.6)
          cubic [ p0; p1; p2; p3 ] ]

let fluff (c: Vector2) (r: float32) (spin: float32) : IPath =
    let pts =
        [| for i in 0..71 ->
               let a = float32 i / 72.0f * MathF.Tau
               let rr = r * (1.0f + 0.10f * MathF.Sin(9.0f * a + spin))
               PointF(c.X + rr * MathF.Cos a, c.Y + rr * MathF.Sin a) |]
    Polygon(pts)

// Recadrage global, calculé plus bas d'après l'encombrement réel de toutes les images.
let mutable frameFit = Matrix3x2.Identity
let mutable fitScale = 1.0f

// ── Rendu d'une image ──────────────────────────────────────────────────────
let render (size: int) (frame: int) : Image<Rgba32> =
    let t = float frame / float frames
    let p = pose t
    let s = float32 size
    let m = bodyMatrix p * frameFit * Matrix3x2.CreateScale(s)
    let m4 = Matrix4x4(m)
    let tf (path: IPath) = path.Transform(m4)
    let pt (x: Vector2) = pf (Vector2.Transform(x, m))
    let px w = max 1.5f (w * s * fitScale) // épaisseur en pixels, plancher lisible
    let detailed = size >= 56
    let img = new Image<Rgba32>(size, size)

    img.Mutate(fun ctx ->
        ctx.Paint(fun canvas ->
            let stroke (c: Color) (w: float32) (path: IPath) = canvas.Draw(Pens.Solid(c, w), tf path)

            // Globe
            let shade =
                RadialGradientBrush(pt (eyeC + v -0.09 -0.10), eyeR * fit * fitScale * s * 1.25f, GradientRepetitionMode.None,
                                    stop 0.0f scleraLight, stop 0.55f scleraLight, stop 1.0f scleraShade)
            canvas.Fill(shade, tf (circle eyeC eyeR))

            if detailed then
                for vn in veins do
                    stroke (vein.WithAlpha 0.75f) (max 0.8f (0.011f * s * fitScale)) vn

            // Iris : regarde du côté où le globe penche
            let irisC = eyeC + v (0.105f * p.Gaze) 0.055
            let irisR = 0.14f
            let irisBrush =
                RadialGradientBrush(pt irisC, irisR * fit * fitScale * s, GradientRepetitionMode.None,
                                    stop 0.0f irisLight, stop 0.7f irisLight, stop 1.0f irisDark)
            canvas.Fill(irisBrush, tf (circle irisC irisR))
            stroke outline (px 0.018f) (circle irisC irisR)
            canvas.Fill(Brushes.Solid pupil, tf (circle irisC 0.066f))
            canvas.Fill(Brushes.Solid scleraLight, tf (circle (irisC + v -0.045 -0.045) (if detailed then 0.03f else 0.04f)))

            stroke outline (px 0.03f) (circle eyeC eyeR)

            // Bonnet
            let hatBrush =
                RadialGradientBrush(pt (v 0.42 0.20), 0.38f * fit * fitScale * s, GradientRepetitionMode.None,
                                    stop 0.0f hatRed, stop 0.6f hatRed, stop 1.0f hatShade)
            canvas.Fill(hatBrush, tf dome)
            if detailed then
                for k in knit do
                    stroke hatShade (0.012f * s * fitScale) k
            stroke outline (px 0.028f) dome
            canvas.Fill(Brushes.Solid cuffRed, tf cuff)
            if detailed then
                for r in ribs do
                    stroke rib (max 1.0f (0.014f * s * fitScale)) r
            stroke outline (px 0.028f) cuff

            // Pompon (position simulée, hors de la matrice du corps)
            let anchor = Vector2.Transform(pomAnchorLocal, bodyMatrix p)
            let up = Vector2.TransformNormal(v 0.0 -0.045, bodyMatrix p)
            let c = Vector2.Transform(anchor + up + pomOffsets[frame], frameFit) * s
            let r = pomR * fit * fitScale * s
            let spin = pomOffsets[frame].X * 40.0f
            let pomBrush =
                RadialGradientBrush(pf (c - Vector2(r * 0.3f, r * 0.35f)), r * 1.3f, GradientRepetitionMode.None,
                                    stop 0.0f pomLight, stop 0.55f pomLight, stop 1.0f pomShade)
            let pom = fluff c r spin
            canvas.Fill(pomBrush, pom)
            canvas.Draw(Pens.Solid(outline, max 1.5f (0.026f * s * fitScale)), pom))
        |> ignore)

    // GIF : transparence tout ou rien. Les bords à demi transparents deviennent opaques (ce sont surtout
    // les contours sombres), ce qui évite le halo sur le chat en thème sombre comme en thème clair.
    img.ProcessPixelRows(fun acc ->
        for y in 0 .. acc.Height - 1 do
            let row = acc.GetRowSpan y
            for x in 0 .. row.Length - 1 do
                let px = row[x]
                row[x] <- if px.A < 110uy then Rgba32(0uy, 0uy, 0uy, 0uy) else Rgba32(px.R, px.G, px.B, 255uy))
    img

// ── Recadrage : mesurer l'encombrement sur toutes les images, puis remplir le cadre ─
let margin = 0.025f
do
    let n = 256
    let mutable x0, y0, x1, y1 = n, n, 0, 0
    for f in 0 .. frames - 1 do
        use img = render n f
        img.ProcessPixelRows(fun acc ->
            for y in 0 .. n - 1 do
                let row = acc.GetRowSpan y
                for x in 0 .. n - 1 do
                    if row[x].A > 0uy then
                        x0 <- min x0 x; x1 <- max x1 x; y0 <- min y0 y; y1 <- max y1 y)
    let u i = float32 i / float32 n
    let w, h = u (x1 + 1) - u x0, u (y1 + 1) - u y0
    let k = (1.0f - 2.0f * margin) / max w h
    frameFit <-
        Matrix3x2.CreateTranslation(-(u x0 + w / 2.0f), -(u (y1 + 1)))
        * Matrix3x2.CreateScale(k)
        * Matrix3x2.CreateTranslation(0.5f, 1.0f - margin)
    fitScale <- k
    printfn "Encombrement mesuré %.0f %% × %.0f %% du cadre → agrandi ×%.2f" (w * 100.0f) (h * 100.0f) k

// ── Export ─────────────────────────────────────────────────────────────────
let here = __SOURCE_DIRECTORY__

let exportGif (size: int) =
    let gif = new Image<Rgba32>(size, size)
    gif.Metadata.GetGifMetadata().RepeatCount <- 0us
    for f in 0 .. frames - 1 do
        use img = render size f
        let meta = img.Frames.RootFrame.Metadata.GetGifMetadata()
        meta.FrameDelay <- delayCs
        meta.DisposalMode <- FrameDisposalMode.RestoreToBackground
        gif.Frames.AddFrame(img.Frames.RootFrame) |> ignore
    gif.Frames.RemoveFrame 0 // image vide de départ
    let path = Path.Combine(here, $"oeil-{size}.gif")
    gif.SaveAsGif(path, GifEncoder(ColorTableMode = Nullable FrameColorTableMode.Global))
    gif.Dispose()
    let info = FileInfo path
    printfn "%s : %d images, %.1f Ko%s" info.Name frames (float info.Length / 1024.0) (if info.Length > 1_048_576L then "  ⚠ dépasse 1 Mo" else "")

for size in [ 112; 56; 28 ] do
    exportGif size

// Planche d'aperçu : toutes les images à 112 px sur fond sombre puis clair, puis 56 et 28 px.
match fsi.CommandLineArgs |> Array.tryItem 1 with
| Some dir ->
    let cols = 10
    let rows = frames / cols
    let cell = 116
    let sheet = new Image<Rgba32>(cols * cell, rows * cell * 2 + 2 * 64)
    sheet.Mutate(fun ctx ->
        ctx.Paint(fun canvas ->
            canvas.Fill(Brushes.Solid(hex "#18181b"), Rectangle(0, 0, cols * cell, rows * cell))
            canvas.Fill(Brushes.Solid(hex "#ffffff"), Rectangle(0, rows * cell, cols * cell, rows * cell + 128))
            canvas.Fill(Brushes.Solid(hex "#18181b"), Rectangle(0, rows * cell * 2 + 64, cols * cell, 64)))
        |> ignore)
    for f in 0 .. frames - 1 do
        use img = render 112 f
        let p = Point((f % cols) * cell + 2, (f / cols) * cell + 2)
        sheet.Mutate(fun ctx -> ctx.DrawImage(img, p, 1.0f) |> ignore)
        sheet.Mutate(fun ctx -> ctx.DrawImage(img, Point(p.X, p.Y + rows * cell), 1.0f) |> ignore)
    for f in 0..2..19 do
        use i56 = render 56 f
        use i28 = render 28 f
        let x = (f / 2) * cell
        sheet.Mutate(fun ctx -> ctx.DrawImage(i56, Point(x + 4, rows * cell * 2 + 4), 1.0f).DrawImage(i28, Point(x + 70, rows * cell * 2 + 18), 1.0f) |> ignore)
        sheet.Mutate(fun ctx -> ctx.DrawImage(i56, Point(x + 4, rows * cell * 2 + 68), 1.0f).DrawImage(i28, Point(x + 70, rows * cell * 2 + 82), 1.0f) |> ignore)
    let out = Path.Combine(dir, "apercu.png")
    sheet.SaveAsPng out
    printfn "Aperçu : %s" out
| None -> ()
