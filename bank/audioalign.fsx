// Comparer notre interprétation à un enregistrement : durée et niveau de chaque mesure.
//
//   dotnet fsi bank/audioalign.fsx <partition.mid> <jouée.mid> <enregistrement> [--from <mesure>] [--to <mesure>]
//
// L'enregistrement (tout format lu par ffmpeg) et la partition sont réduits à leur harmonie, instant par
// instant (chroma : l'énergie de chacune des 12 classes de hauteur, toutes les 100 ms), puis alignés par
// déformation temporelle (DTW). On en tire l'instant où l'interprète commence chaque mesure, donc la durée de
// ses mesures (son tempo, ses rubatos), et le niveau sonore de chacune (dB, relatif à sa mesure la plus forte).
// En face : la durée de nos mesures dans la version jouée, et leur vélocité moyenne.
// L'enregistrement n'est ni copié ni modifié.
#r "nuget: MathNet.Numerics, 5.0.0"
#load "Midi.fs"
open System
open System.Diagnostics
open System.IO
open MathNet.Numerics.IntegralTransforms

let args = fsi.CommandLineArgs |> Array.skip 1
let option nom = args |> Array.tryFindIndex ((=) nom) |> Option.map (fun i -> args[i + 1])
let partition, jouee, audio = args[0], args[1], args[2]

let sr = 22050
let pas = 0.1                                   // secondes par trame
let hop = int (float sr * pas)
let fenetre = 4096

// ── Audio : décodage par ffmpeg, mono, 22 050 Hz ────────────────────────────────────────────────
let echantillons =
    let psi = ProcessStartInfo("ffmpeg", RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false)
    for a in [ "-v"; "error"; "-i"; audio; "-ac"; "1"; "-ar"; string sr; "-f"; "f32le"; "-" ] do psi.ArgumentList.Add a
    use p = Process.Start psi
    use ms = new MemoryStream()
    p.StandardOutput.BaseStream.CopyTo ms
    p.WaitForExit()
    if p.ExitCode <> 0 then failwithf "ffmpeg: %s" (p.StandardError.ReadToEnd())
    let b = ms.ToArray()
    Array.init (b.Length / 4) (fun i -> BitConverter.ToSingle(b, i * 4))

let normaliser (v: float[]) =
    let n = sqrt (v |> Array.sumBy (fun x -> x * x))
    if n < 1e-9 then Array.zeroCreate 12 else v |> Array.map (fun x -> x / n)

let hann = Array.init fenetre (fun i -> 0.5 - 0.5 * cos (2.0 * Math.PI * float i / float (fenetre - 1)))
// demi-ton (numéro MIDI) de chaque case de fréquence utile, de A1 à B6 : au-delà, chaque demi-ton couvre des
// dizaines de cases et leur bruit de fond noie les notes
let demiTonDeCase =
    Array.init (fenetre / 2) (fun k ->
        let fq = float k * float sr / float fenetre
        if fq < 55.0 || fq > 2000.0 then -1 else int (round (69.0 + 12.0 * Math.Log2(fq / 440.0))))
let casesParDemiTon = demiTonDeCase |> Array.filter (fun d -> d >= 0) |> Array.countBy id |> Map.ofArray
let trames = (echantillons.Length - fenetre) / hop
let chromaAudio, niveauAudio =
    let c = Array.zeroCreate<float[]> trames
    let n = Array.zeroCreate<float> trames
    let buf = Array.zeroCreate<MathNet.Numerics.Complex32> fenetre
    for t in 0 .. trames - 1 do
        let d = t * hop
        let mutable e = 0.0
        for i in 0 .. fenetre - 1 do
            let x = echantillons[d + i]
            e <- e + float (x * x)
            buf[i] <- MathNet.Numerics.Complex32(x * float32 hann[i], 0.0f)
        n[t] <- e / float fenetre
        Fourier.Forward(buf, FourierOptions.Matlab)
        // énergie moyenne de chaque demi-ton, puis repliée sur les 12 classes de hauteur
        let parDemiTon = Collections.Generic.Dictionary<int, float>()
        for k in 1 .. fenetre / 2 - 1 do
            let d = demiTonDeCase[k]
            if d >= 0 then
                let e = float (buf[k].Magnitude) ** 2.0 / float casesParDemiTon[d]
                parDemiTon[d] <- (match parDemiTon.TryGetValue d with | true, x -> x | _ -> 0.0) + e
        let v = Array.zeroCreate 12
        for KeyValue(d, e) in parDemiTon do v[d % 12] <- v[d % 12] + e
        // compression logarithmique sur la trame ramenée à son maximum (la FFT n'est pas normalisée)
        let mx = max 1e-12 (Array.max v)
        c[t] <- normaliser (v |> Array.map (fun x -> log (1.0 + 100.0 * x / mx)))
    c, n

// ── Partition : chroma des notes qui sonnent (déclin de piano), au tempo de la partition ─────────
let fp = Midi.lire partition
let carteP = Midi.carteTempo fp
let secP = Midi.secondes fp.Division carteP
let notesP = fp.Pistes |> List.collect (fun p -> fst (Midi.notes p)) |> List.map (fun n -> secP n.Debut, secP n.Fin, n.Hauteur, n.Velocite)
let finP = notesP |> List.map (fun (_, f, _, _) -> f) |> List.max
let tramesP = int (finP / pas) + 1
let chromaP =
    Array.init tramesP (fun t ->
        let x = float t * pas
        let v = Array.zeroCreate 12
        for (d, f, h, vel) in notesP do
            // la note sonne de son attaque à sa fin plus un demi-seconde de résonance, en déclinant
            if d <= x && x < f + 0.5 then v[h % 12] <- v[h % 12] + float vel / 127.0 * exp (-(x - d) / 2.0)
        normaliser v)

// ── DTW : coût 1 - cosinus, pas (1,1) pesé 2, (1,0) et (0,1) pesés 1 (symétrique) ───────────────────────────────────────────────
let n, m = tramesP, trames
let cout i j = 1.0 - Array.fold2 (fun s a b -> s + a * b) 0.0 chromaP[i] chromaAudio[j]
let D = Array2D.create (n + 1) (m + 1) Double.PositiveInfinity
D[0, 0] <- 0.0
for i in 1 .. n do
    for j in 1 .. m do
        let c = cout (i - 1) (j - 1)
        D[i, j] <- min (D[i - 1, j - 1] + 2.0 * c) (min (D[i - 1, j] + c) (D[i, j - 1] + c))
// remontée du chemin : trame de partition → première trame d'enregistrement
let correspondance = Array.create n -1
let mutable i, j = n, m
while i > 0 && j > 0 do
    correspondance[i - 1] <- j - 1
    let a, b, c = D[i - 1, j - 1], D[i - 1, j], D[i, j - 1]
    if a <= b && a <= c then (i <- i - 1; j <- j - 1) elif b <= c then i <- i - 1 else j <- j - 1
let tempsAudio (x: float) = float correspondance[min (n - 1) (max 0 (int (x / pas)))] * pas

// ── Mesures : début dans la partition, dans l'enregistrement, dans notre version jouée ──────────
let sigs = Midi.signatures fp
let debutsMesures =
    // tick de début de chaque mesure, d'après la position des notes (la première note de chaque mesure
    // ne suffit pas : on prend le tick de la mesure par Midi.position sur une grille fine)
    let finTick = fp.Pistes |> List.collect (fun p -> fst (Midi.notes p)) |> List.map (fun n -> n.Fin) |> List.max
    [ for t in 0 .. fp.Division / 8 .. finTick -> let (mes, _, _, _) = Midi.position fp.Division sigs t in mes, t ]
    |> List.distinctBy fst
let fj = Midi.lire jouee
let secJ = Midi.secondes fj.Division (Midi.carteTempo fj)
let notesJ = fj.Pistes |> List.collect (fun p -> fst (Midi.notes p))
let de = option "--from" |> Option.map int |> Option.defaultValue 1
let a = option "--to" |> Option.map int |> Option.defaultValue Int32.MaxValue
let lignes =
    debutsMesures |> List.pairwise |> List.filter (fun ((mes, _), _) -> mes >= de && mes <= a)
    |> List.map (fun ((mes, t0), (_, t1)) ->
        let a0, a1 = tempsAudio (secP t0), tempsAudio (secP t1)
        let niveau =
            let i0, i1 = int (a0 / pas), max (int (a0 / pas) + 1) (int (a1 / pas))
            niveauAudio[i0 .. min (trames - 1) i1] |> Array.average
        let vel = notesJ |> List.filter (fun n -> n.Debut >= t0 && n.Debut < t1) |> List.map (fun n -> float n.Velocite)
        mes, a1 - a0, secJ t1 - secJ t0, niveau, (if vel.IsEmpty then nan else List.average vel))
let maxNiveau = lignes |> List.map (fun (_, _, _, nv, _) -> nv) |> List.max
printfn "recording: %s — %.0f s ; played version: %.0f s" (Path.GetFileName audio) (float echantillons.Length / float sr) (secJ (notesJ |> List.map (fun n -> n.Fin) |> List.max))
printfn "bar   recording s   ours s   ratio   recording dB   our velocity"
for (mes, da, dj, nv, vel) in lignes do
    printfn "%3d   %8.2f   %8.2f   %5.2f   %8.1f        %5.0f" mes da dj (da / dj) (10.0 * log10 (nv / maxNiveau)) vel
