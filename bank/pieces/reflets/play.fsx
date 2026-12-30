#load "Rig.fs" "Piece.fs"
open Rig
let pd, presets, out = fsi.CommandLineArgs[1], fsi.CommandLineArgs[2], fsi.CommandLineArgs[3]
let mine = fsi.CommandLineArgs[4].Split ','
let stems = Piece.stems |> List.filter (fun s -> Array.contains s.Name mine)
let events = Piece.score |> List.filter (fun e -> Array.contains e.Stem mine)
let sw = System.Diagnostics.Stopwatch.StartNew()
render pd out presets stems Piece.total events
for s in stems do
    let k = events |> List.filter (fun e -> e.Stem = s.Name && e.Msg.StartsWith "midi_note ") |> List.map (fun e -> int (e.Msg.Split(' ')[2]))
    printfn "%-8s %4d notes, keys %d-%d" s.Name k.Length (List.min k) (List.max k)
printfn "rendered in %.0f s" sw.Elapsed.TotalSeconds
