// Repères d'un MIDI en mesures : changements de mesure, de tempo, marqueurs, et nombre total de mesures.
// Usage : dotnet fsi banque/reperes.fsx fichier.mid [...]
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

let analyser (chemin: string) =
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
    let mesureDe tick =
        let rec go acc (lst: (int * int * int) list) =
            match lst with
            | (t0, n, d) :: reste ->
                let longueur = division * 4 * n / d
                let fin = match reste with (t1, _, _) :: _ -> min t1 tick | [] -> tick
                if reste.IsEmpty || (let t1, _, _ = reste.Head in tick < t1) then acc + float (tick - t0) / float longueur
                else go (acc + float (fin - t0) / float longueur) reste
            | [] -> acc
        go 0.0 changements + 1.0
    printfn "%s" (Path.GetFileName chemin)
    for t, e in evts |> Seq.sortBy fst |> Seq.distinct do
        let m = mesureDe t
        let pos = if abs (m - Math.Round m) < 1e-9 then sprintf "mesure %d" (int (Math.Round m)) else sprintf "mesure %.2f" m
        match e with
        | Mesure(n, d) -> printfn "  %-14s mesure %d/%d" pos n d
        | Tempo bpm -> printfn "  %-14s tempo %.0f à la noire" pos bpm
        | Marqueur s -> printfn "  %-14s REPÈRE %s" pos s
    printfn "  fin : %.2f mesures" (mesureDe dernier - 1.0)

for p in fsi.CommandLineArgs |> Array.skip 1 do analyser p
