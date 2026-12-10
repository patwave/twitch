// Nombre de notes par mesure et par piste (mesure constante supposée : lue dans le premier méta 0x58).
// Usage : dotnet fsi banque/mesures.fsx fichier.mid
#load "MidiLib.fsx"
open System.IO
let chemin = fsi.CommandLineArgs[1]
let b = File.ReadAllBytes chemin
// cherche le premier méta de mesure FF 58 04
let idx = Seq.findIndex (fun i -> b[i] = 0xFFuy && b[i+1] = 0x58uy && b[i+2] = 4uy) (seq { 0 .. b.Length - 4 })
let num, den = int b[idx+3], pown 2 (int b[idx+4])
let noiresParMesure = decimal num * 4m / decimal den
printfn "mesure %d/%d" num den
let pistes = MidiLib.lireNotes chemin
let nb = pistes |> List.collect id |> List.map (fun n -> int ((n.Debut + n.Duree) / noiresParMesure) + 1) |> List.max
printfn "mes. %s" (pistes |> List.mapi (fun i _ -> sprintf "p%d" (i+1)) |> String.concat "  ")
for m in 1 .. nb do
    let c = pistes |> List.map (fun p -> p |> List.filter (fun n -> int (n.Debut / noiresParMesure) + 1 = m) |> List.length)
    printfn "%4d  %s" m (c |> List.map (sprintf "%2d") |> String.concat "  ")
