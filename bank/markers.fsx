// Repères d'un MIDI en mesures : changements de mesure, de tempo, marqueurs, et nombre total de mesures.
// Usage : dotnet fsi bank/markers.fsx fichier.mid [...] [--tempo]
// Le rubato (changements de tempo à moins d'une mesure d'écart) est résumé en une ligne ; --tempo : tout lister.
open System
open System.IO
open System.Text

let be16 (b: byte[]) i = (int b[i] <<< 8) ||| int b[i + 1]
let be32 (b: byte[]) i = (int b[i] <<< 24) ||| (int b[i + 1] <<< 16) ||| (int b[i + 2] <<< 8) ||| int b[i + 3]
let rec vlq (b: byte[]) i acc =
    let c = int b[i]
    let v = (acc <<< 7) ||| (c &&& 0x7f)
    if c < 0x80 then v, i + 1 else vlq b (i + 1) v

type Evt =
    | Mesure of int * int
    | Tempo of float
    | Marqueur of string
    | Levee of int

let analyser toutLeTempo (chemin: string) =
    let b = File.ReadAllBytes chemin
    let ntr, division = be16 b 10, be16 b 12
    let evts = ResizeArray<int * Evt>()
    let mutable dernier = 0
    let mutable i = 14
    for _ in 1 .. ntr do
        let fin = i + 8 + be32 b (i + 4)
        let mutable j, tick, run = i + 8, 0, 0
        while j < fin do
            let d, k = vlq b j 0
            tick <- tick + d
            j <- k
            let s = int b[j]
            if s = 0xff then
                let ty = int b[j + 1]
                let l, k = vlq b (j + 2) 0
                match ty with
                | 0x58 -> evts.Add(tick, Mesure(int b[k], pown 2 (int b[k + 1])))
                | 0x51 -> evts.Add(tick, Tempo(60e6 / float ((int b[k] <<< 16) ||| (int b[k + 1] <<< 8) ||| int b[k + 2])))
                | 0x06 -> evts.Add(tick, Marqueur(Encoding.Latin1.GetString(b, k, l)))
                | 0x01 when tick = 0 && Encoding.ASCII.GetString(b, k, l).StartsWith "pickup " ->
                    evts.Add(tick, Levee(int (Encoding.ASCII.GetString(b, k, l).Substring 7)))
                | _ -> ()
                j <- k + l
            elif s = 0xf0 || s = 0xf7 then
                let l, k = vlq b (j + 1) 0
                j <- k + l
            else
                if s &&& 0x80 <> 0 then
                    run <- s
                    j <- j + 1
                let hi = run &&& 0xf0
                j <- j + (if hi = 0xc0 || hi = 0xd0 then 1 else 2)
        dernier <- max dernier tick
        i <- fin
    // Numéro de mesure d'un tick, en suivant les changements de mesure
    let changements = evts |> Seq.choose (fun (t, e) -> match e with Mesure(n, d) -> Some(t, n, d) | _ -> None) |> Seq.sortBy (fun (t, _, _) -> t) |> List.ofSeq
    let changements = if changements.IsEmpty || (let t, _, _ = changements.Head in t > 0) then (0, 4, 4) :: changements else changements
    // levée (méta « pickup », posé par tempo.fsx) : la première mesure commence avant 0, la levée est la mesure 0
    let levee = evts |> Seq.tryPick (fun (_, e) -> match e with Levee n -> Some n | _ -> None) |> Option.defaultValue 0
    let changements =
        match changements with
        | (0, n, d) :: reste when levee > 0 -> (levee - division * 4 * n / d, n, d) :: reste
        | l -> l
    let mesureDe tick =
        let rec go acc (lst: (int * int * int) list) =
            match lst with
            | (t0, n, d) :: reste ->
                let longueur = division * 4 * n / d
                let fin = match reste with (t1, _, _) :: _ -> min t1 tick | [] -> tick
                if reste.IsEmpty || (let t1, _, _ = reste.Head in tick < t1) then acc + float (tick - t0) / float longueur
                else go (acc + float (fin - t0) / float longueur) reste
            | [] -> acc
        go 0.0 changements + (if levee > 0 then 0.0 else 1.0)
    printfn "%s" (Path.GetFileName chemin)
    let fmt (m: float) = if abs (m - Math.Round m) < 1e-9 then sprintf "%d" (int (Math.Round m)) else sprintf "%.2f" m
    let tries = evts |> Seq.sortBy fst |> Seq.distinct |> List.ofSeq
    // Rubato de la version jouée : des changements de tempo à moins d'une mesure d'écart forment
    // une courbe, résumée en une ligne (début, tempo min-max, fin) ; --tempo les liste tous.
    let tempos = tries |> List.choose (fun (t, e) -> match e with Tempo b -> Some(t, b) | _ -> None)
    let courbes =
        tempos |> List.fold (fun acc (t, b) ->
            match acc with
            | ((t0, _) :: _ as c) :: reste when not toutLeTempo && mesureDe t - mesureDe t0 < 1.0 -> ((t, b) :: c) :: reste
            | _ -> [ (t, b) ] :: acc) []
        |> List.rev |> List.map List.rev
    let lignes =
        (courbes |> List.map (fun c -> fst c.Head, Choice1Of2 c))
        @ (tries |> List.filter (fun (_, e) -> match e with Tempo _ -> false | _ -> true) |> List.map (fun (t, e) -> t, Choice2Of2 e))
        |> List.sortBy (fun (t, l) -> t, (match l with Choice2Of2 _ -> 0 | _ -> 1))
    for t, l in lignes do
        let pos = "bar " + fmt (mesureDe t)
        match l with
        | Choice1Of2 [ _, b ] -> printfn "  %-14s tempo %.0f per quarter" pos b
        | Choice1Of2 c ->
            let bpms = List.map snd c
            printfn "  %-14s tempo %.0f-%.0f per quarter (rubato, %d changes, up to bar %s)"
                pos (List.min bpms) (List.max bpms) c.Length (fmt (mesureDe (fst (List.last c))))
        | Choice2Of2(Mesure(n, d)) -> printfn "  %-14s time %d/%d" pos n d
        | Choice2Of2(Tempo bpm) -> printfn "  %-14s tempo %.0f per quarter" pos bpm
        | Choice2Of2(Marqueur s) -> printfn "  %-14s MARK %s" pos s
        | Choice2Of2(Levee n) -> printfn "  %-14s pickup of %g quarter(s), bar 0" pos (float n / float division)
    printfn "  end: %.2f bars" (mesureDe dernier - 1.0)

let args = fsi.CommandLineArgs |> Array.skip 1
let toutLeTempo = args |> Array.contains "--tempo"
for p in args |> Array.filter (fun a -> not (a.StartsWith "--")) do analyser toutLeTempo p
