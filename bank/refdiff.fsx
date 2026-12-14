// Classe les écarts entre un MIDI de référence Mutopia et notre conversion, piste par piste : attaques
// décalées de moins d'une double croche (agréments placés autrement, voix décalée) ou vraies notes en plus
// ou en moins, puis les décalages groupés par valeur. À lire avec bank cmp (--ignore-durations).
//
//   dotnet fsi bank/refdiff.fsx <référence.mid> <candidat.mid>
//
// Instants en noires ; pour la mesure, chercher l'instant dans <mouvement>.events.tsv (lignes « measure »,
// en rondes : noires / 4).
#load "Midi.fs"
open Midi
let r, c = lire fsi.CommandLineArgs[1], lire fsi.CommandLineArgs[2]
let q (f: Fichier) t = float t / float f.Division
let att (f: Fichier) i = notes f.Pistes[i] |> fst |> List.map (fun n -> System.Math.Round(q f n.Debut, 4), n.Hauteur)
for i in 1 .. (min r.Pistes.Length c.Pistes.Length) - 1 do
    let a, b = att r i, att c i
    let sa, sb = set a, set b
    let manq = a |> List.filter (fun x -> not (sb.Contains x))
    let trop = b |> List.filter (fun x -> not (sa.Contains x))
    let mutable restes = trop
    let paires = ResizeArray<float>()
    let seules = ResizeArray<float * int>()
    for (t, h) in manq do
        match restes |> List.tryFind (fun (t2, h2) -> h2 = h && abs (t2 - t) < 0.26) with
        | Some x -> paires.Add(System.Math.Round(fst x - t, 3)); restes <- restes |> List.filter ((<>) x)
        | None -> seules.Add((t, h))
    printfn "track %d: %d missing, %d extra; %d shifted by less than a sixteenth; really missing %d, really extra %d"
        i manq.Length trop.Length paires.Count seules.Count restes.Length
    for d, n in paires |> Seq.countBy id |> Seq.sortByDescending snd do printfn "   shift %+.3f quarter: %d note(s)" d n
    for (t, h) in seules |> Seq.truncate 10 do printfn "   - quarter %.3f  note %d" t h
    for (t, h) in restes |> List.truncate 10 do printfn "   + quarter %.3f  note %d" t h
