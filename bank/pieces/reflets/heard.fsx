// chaque note écrite s'entend-elle ? énergie à sa hauteur juste après l'attaque, comparée à juste avant et au plus fort de la piste
#load "Rig.fs" "Piece.fs"
open System
open Rig
for s in fsi.CommandLineArgs |> Array.skip 2 do
    let l, r = read (IO.Path.Combine(fsi.CommandLineArgs[1], s + ".wav"))
    let power (t: float) key =
        let n, at = 7200, int (t * float sr)
        let w = 2.0 * Math.PI * 440.0 * 2.0 ** ((float key - 69.0) / 12.0) / float sr
        let mutable a, b = 0.0, 0.0
        for i in 0 .. n - 1 do
            let x = (0.5 - 0.5 * cos (2.0 * Math.PI * float i / float n)) * float (l[at + i] + r[at + i])
            a <- a + x * cos (w * float i); b <- b + x * sin (w * float i)
        10.0 * log10 (a * a + b * b + 1e-9)
    let notes = Piece.events |> List.filter (fun e -> e.Stem = s && e.Msg.StartsWith "midi_note ") |> List.map (fun e -> e.T, int (e.Msg.Split(' ')[2]))
    let p = notes |> List.map (fun (t, k) -> t, k, max (power (t + 0.03) k) (power (t + 0.03) (k + 12)))
    let top = p |> List.map (fun (_, _, v) -> v) |> List.max
    let weak = p |> List.filter (fun (_, _, v) -> v < top - 35.0)
    printfn "%-8s %d notes, %d too weak %s" s notes.Length weak.Length (weak |> List.truncate 6 |> List.map (fun (t, k, v) -> sprintf "%.1fs/%d(%.0f)" t k (v - top)) |> String.concat " ")
