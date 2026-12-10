// Sonde MIDI : pistes, canaux, programmes, contrôleurs, nombre de notes et méta-événements.
// Les contrôleurs s'affichent « numéro×nombre » : à l'acquisition, repérer les CC 91 (reverb, ignoré par
// le lecteur Pd) et 93 (chorus), qui ajoutent des effets de la soundfont.
// Usage : dotnet fsi banque/mididump.fsx fichier.mid [...]
open System
open System.IO
open System.Text

let be16 (b: byte[]) i = (int b[i] <<< 8) ||| int b[i + 1]
let be32 (b: byte[]) i = (int b[i] <<< 24) ||| (int b[i + 1] <<< 16) ||| (int b[i + 2] <<< 8) ||| int b[i + 3]

let rec vlq (b: byte[]) i acc =
    let c = int b[i]
    let v = (acc <<< 7) ||| (c &&& 0x7f)
    if c < 0x80 then v, i + 1 else vlq b (i + 1) v

let nomMeta =
    dict [ 1, "texte"; 2, "copyright"; 3, "nom"; 4, "instrument"; 5, "paroles"; 6, "MARQUEUR"; 7, "cue"
           0x51, "tempo"; 0x58, "mesure"; 0x59, "tonalité" ]

let valeurMeta ty (data: byte[]) =
    if ty < 10 then Encoding.Latin1.GetString data
    elif ty = 0x51 then
        let us = (int data[0] <<< 16) ||| (int data[1] <<< 8) ||| int data[2]
        sprintf "%.1f bpm" (60e6 / float us)
    else data |> Array.map (sbyte >> string) |> String.concat " "

let sonder (chemin: string) =
    let b = File.ReadAllBytes chemin
    let ntr = be16 b 10
    printfn "%s  format %d, %d pistes, division %d" chemin (be16 b 8) ntr (be16 b 12)
    let mutable i = 14
    for t in 0 .. ntr - 1 do
        let fin = i + 8 + be32 b (i + 4)
        let mutable j = i + 8
        let mutable tick = 0
        let mutable run = 0
        let mutable notes = 0
        let canaux = Collections.Generic.SortedSet<int>()
        let progs = Collections.Generic.SortedSet<int>()
        let ctls = Collections.Generic.SortedDictionary<int, int>()
        let metas = ResizeArray()
        while j < fin do
            let d, k = vlq b j 0
            tick <- tick + d
            j <- k
            let s = int b[j]
            if s = 0xff then
                let ty = int b[j + 1]
                let l, k = vlq b (j + 2) 0
                if nomMeta.ContainsKey ty then metas.Add(tick, nomMeta[ty], valeurMeta ty b[k .. k + l - 1])
                j <- k + l
            elif s = 0xf0 || s = 0xf7 then
                let l, k = vlq b (j + 1) 0
                j <- k + l
            else
                if s &&& 0x80 <> 0 then
                    run <- s
                    j <- j + 1
                let hi = run &&& 0xf0
                if hi = 0x90 && b[j + 1] > 0uy then notes <- notes + 1
                if hi = 0xc0 then progs.Add(int b[j]) |> ignore
                if hi = 0xb0 then ctls[int b[j]] <- (match ctls.TryGetValue(int b[j]) with | true, n -> n + 1 | _ -> 1)
                canaux.Add(run &&& 0x0f) |> ignore
                j <- j + (if hi = 0xc0 || hi = 0xd0 then 1 else 2)
        let cc = ctls |> Seq.map (fun kv -> sprintf "%d×%d" kv.Key kv.Value) |> String.concat " "
        printfn "  piste %d : notes=%d canaux=%A programmes=%A contrôleurs=[%s] fin=%d" t notes (List.ofSeq canaux) (List.ofSeq progs) cc tick
        for (tk, n, v) in (if t = 0 then Seq.truncate 200 metas else Seq.truncate 12 metas) do printfn "    %8d  %-10s %s" tk n v
        if metas.Count > 12 then printfn "    ... + %d méta" (metas.Count - 12)
        i <- fin

for p in fsi.CommandLineArgs |> Array.skip 1 do sonder p
