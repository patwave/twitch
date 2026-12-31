// Rythmes joués par de vrais batteurs : Groove MIDI Dataset (Google Magenta, CC BY 4.0), https://magenta.tensorflow.org/datasets/groove
// Gillick et al., « Learning to Groove with Inverse Sequence Transformations », ICML 2019.
// Bibliothèque, chargée par #load (style.fsx) : lit la collection et choisit une interprétation dont les appuis tombent avec ceux du morceau.
#load "MidiLib.fsx"
open System
open System.IO

/// Un coup : position en doubles croches (décalages du batteur compris), pièce, force.
type Stroke = { At: float; Piece: int; Force: float }
type Take = { File: string; Style: string; Drummer: string; Bpm: float; Strokes: Stroke[]; Bars: int }

/// Les pièces de la batterie électronique ramenées à celles des kits.
let piece key =
    match key with
    | 40 -> 38 | 22 -> 42 | 26 -> 46 | 50 -> 48 | 45 | 47 -> 47 | 58 -> 43 | 52 | 55 | 57 -> 49 | 59 -> 51 | k -> k

let private read path =
    let b = File.ReadAllBytes path
    let division = float (MidiLib.be16 b 12)
    let strokes = ResizeArray()
    let mutable i = 14
    for _ in 1 .. MidiLib.be16 b 10 do
        let stop = i + 8 + MidiLib.be32 b (i + 4)
        let mutable j, tick, run = i + 8, 0, 0
        while j < stop do
            let d, k = MidiLib.vlq b j 0
            tick <- tick + d
            j <- k
            let s = int b[j]
            if s = 0xff then
                let l, k = MidiLib.vlq b (j + 2) 0
                j <- k + l
            elif s >= 0xf0 then
                let l, k = MidiLib.vlq b (j + 1) 0
                j <- k + l
            else
                if s >= 0x80 then
                    run <- s
                    j <- j + 1
                if run &&& 0xf0 = 0x90 && b[j + 1] > 0uy then strokes.Add { At = float tick / division * 4.0; Piece = piece (int b[j]); Force = float b[j + 1] }
                j <- j + (if run &&& 0xf0 = 0xc0 || run &&& 0xf0 = 0xd0 then 1 else 2)
        i <- stop
    strokes.ToArray() |> Array.sortBy _.At

/// Les prises à quatre temps d'une sorte (« beat » ou « fill ») dont l'allure est proche ; les formules de jazz sont écartées.
let load (dir: string) kind pace =
    File.ReadAllLines(Path.Combine(dir, "info.csv")) |> Array.skip 1 |> Array.map _.Split(',')
    |> Array.filter (fun c -> c[5] = kind && c[6] = "4-4" && not (List.exists (fun (s: string) -> c[3].StartsWith s) [ "jazz"; "punk"; "country"; "blues" ]) && abs (Math.Log(float c[4] / pace)) < 0.2)
    |> Array.map (fun c ->
        let s = read (Path.Combine(dir, c[7]))
        { File = c[7]; Style = c[3]; Drummer = c[0]; Bpm = float c[4]; Strokes = s; Bars = int (ceil ((if s.Length = 0 then 0.0 else (Array.last s).At + 0.5) / 16.0)) })

let private step (s: Stroke) = int (round s.At)
/// Appuis d'une mesure : grosse caisse et caisse claire frappée, sur seize pas.
let private backbone (take: Take) bar =
    let v = Array.zeroCreate 32
    for s in take.Strokes do
        let p = step s - bar * 16
        if p >= 0 && p < 16 then
            if s.Piece = 36 then v[p] <- 1.0
            elif s.Piece = 38 && s.Force > 60.0 then v[16 + p] <- 1.0
    v
let private alike (a: float[]) (b: float[]) =
    let dot x y = Array.fold2 (fun t p q -> t + p * q) 0.0 x y
    let n = sqrt (dot a a * dot b b)
    if n = 0.0 then 0.0 else dot a b / n

/// Une mesure tient-elle ? Elle ressemble à une voisine, garde une cymbale ou un charleston, et n'est pas un solo de toms.
type Measure = { Steady: float; Rich: float; Weight: float[] }
let measures (take: Take) =
    let backbones = Array.init take.Bars (backbone take)
    let byBar = take.Strokes |> Array.groupBy (fun s -> step s / 16) |> dict
    Array.init take.Bars (fun b ->
        let here = match byBar.TryGetValue b with | true, s -> s | _ -> [||]
        let near = [ b - 2; b - 1; b + 1; b + 2 ] |> List.filter (fun k -> k >= 0 && k < take.Bars) |> List.map (fun k -> alike backbones[b] backbones[k])
        let time = here |> Array.filter (fun s -> List.contains s.Piece [ 42; 44; 46; 51; 53 ]) |> Array.map (fun s -> step s % 16 / 4) |> Array.distinct |> Array.length
        let toms = here |> Array.filter (fun s -> List.contains s.Piece [ 41; 43; 47; 48 ]) |> Array.length
        let off = Seq.sum (seq { for p in 0 .. 15 do if p % 4 <> 0 then yield (if p % 2 = 1 then 1.5 else 1.0) * (backbones[b][p] + backbones[b][16 + p]) })
        let ghosts = here |> Array.filter (fun s -> s.Piece = 38 && s.Force <= 60.0) |> Array.length
        { Steady = (if near.IsEmpty then 0.0 else List.max near) - (if time < 4 then 0.3 * float (4 - time) else 0.0) - 0.05 * float (max 0 (toms - 3))
          Rich = off + 0.5 * float ghosts + 0.1 * float here.Length
          Weight = Array.init 16 (fun p -> backbones[b][p] + 0.7 * backbones[b][16 + p]) })

/// Une prise pour plusieurs passages : la même personne joue tout le niveau, et chaque passage prend l'endroit de la prise qui lui va.
/// `spans` : nombre de mesures et accents du morceau (seize pas) de chaque passage ; `rich` : de 0 (dépouillé) à 1 (riche).
let choose (takes: Take[]) (rich: float * float) (spans: (int * float[]) list) =
    let all = takes |> Array.filter (fun t -> t.Bars >= 8) |> Array.map (fun t -> t, measures t)
    let level = all |> Array.collect (fun (_, m) -> m |> Array.filter (fun x -> x.Steady > 0.6) |> Array.map _.Rich) |> Array.sort
    let at q = level[int (q * float (level.Length - 1))]
    let low, high = at (fst rich), at (snd rich)
    all |> Array.choose (fun (take, m) ->
        let places =
            spans |> List.map (fun (bars, accents) ->
                let bars = min bars take.Bars
                [ for s in 0 .. 4 .. take.Bars - bars do
                    let part = m[s .. s + bars - 1]
                    let r = part |> Array.averageBy _.Rich
                    let outside = (max 0.0 (low - r) + max 0.0 (r - high)) / (high - low + 0.1)
                    let fit = alike (Array.init 16 (fun p -> part |> Array.sumBy (fun x -> x.Weight[p]))) accents
                    (part |> Array.averageBy _.Steady) + 0.6 * fit - outside, s, fit, r ] |> function [] -> (-9.0, 0, 0.0, 0.0) | l -> List.max l)
        // assez de matière pour ne pas tourner en boucle
        let short = spans |> List.sumBy (fun (bars, _) -> max 0.0 (1.0 - float take.Bars / float bars))
        Some((places |> List.averageBy (fun (score, _, _, _) -> score)) - short, take, places))
    |> Array.sortByDescending (fun (score, _, _) -> score)

/// Les coups d'une prise à partir d'une mesure ; elle recommence si elle est trop courte.
let excerpt (take: Take) from bars =
    let turn = min bars take.Bars
    [ for b in 0 .. turn .. bars - 1 do
        for s in take.Strokes do
            let p = s.At - float (from * 16)
            if p >= -0.4 && p < float (min turn (bars - b) * 16) - 0.4 then { s with At = p + float (b * 16) } ]
