// Durée de lecture de fichiers MIDI (carte de tempo comprise), et total.
// Usage : dotnet fsi bank/duration.fsx fichier.mid [...]   (ou un dossier : tous les .mid sauf reference/)
open System
open System.IO

let be16 (b: byte[]) i = (int b[i] <<< 8) ||| int b[i + 1]
let be32 (b: byte[]) i = (int b[i] <<< 24) ||| (int b[i + 1] <<< 16) ||| (int b[i + 2] <<< 8) ||| int b[i + 3]
let rec vlq (b: byte[]) i acc =
    let c = int b[i]
    let v = (acc <<< 7) ||| (c &&& 0x7f)
    if c < 0x80 then v, i + 1 else vlq b (i + 1) v

/// Secondes jusqu'au dernier événement, en suivant les changements de tempo (toutes pistes).
let duree (chemin: string) =
    let b = File.ReadAllBytes chemin
    let ntr, division = be16 b 10, float (be16 b 12)
    let tempos = ResizeArray<int * int>()   // (tick, µs par noire)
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
                if ty = 0x51 then tempos.Add(tick, (int b[k] <<< 16) ||| (int b[k + 1] <<< 8) ||| int b[k + 2])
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
    let carte = tempos |> Seq.sortBy fst |> List.ofSeq
    let carte = if carte.IsEmpty || fst carte.Head > 0 then (0, 500000) :: carte else carte
    let bornes = (carte |> List.map fst |> List.tail) @ [ dernier ]
    List.zip carte bornes
    |> List.sumBy (fun ((t0, us), t1) -> float (max 0 (min t1 dernier - t0)) / division * float us / 1e6)

let fichiers =
    fsi.CommandLineArgs |> Array.skip 1 |> Array.collect (fun a ->
        if Directory.Exists a then
            Directory.GetFiles(a, "*.mid", SearchOption.AllDirectories)
            |> Array.filter (fun f -> not (f.Contains "/reference/")) |> Array.sort
        else [| a |])
let mutable total = 0.0
for f in fichiers do
    let s = duree f
    total <- total + s
    printfn "%3d:%02d  %s" (int s / 60) (int s % 60) (Path.GetFileName f)
printfn "total %d h %02d min %02d s (%d fichiers)" (int total / 3600) (int total % 3600 / 60) (int total % 60) fichiers.Length
