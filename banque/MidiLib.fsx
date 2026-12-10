// Lecture des notes d'un fichier MIDI : (début en noires, hauteur, durée en noires), piste par piste.
// Bibliothèque, chargée par #load (mesures.fsx) ; ne s'exécute pas seule.
open System
open System.IO

let be16 (b: byte[]) i = (int b[i] <<< 8) ||| int b[i + 1]
let be32 (b: byte[]) i = (int b[i] <<< 24) ||| (int b[i + 1] <<< 16) ||| (int b[i + 2] <<< 8) ||| int b[i + 3]

let rec vlq (b: byte[]) i acc =
    let c = int b[i]
    let v = (acc <<< 7) ||| (c &&& 0x7f)
    if c < 0x80 then v, i + 1 else vlq b (i + 1) v

type Note = { Debut: decimal; Hauteur: int; Duree: decimal }

/// Notes de chaque piste, en noires (indépendant de la division du fichier).
let lireNotes (chemin: string) =
    let b = File.ReadAllBytes chemin
    let ntr = be16 b 10
    let division = decimal (be16 b 12)
    let mutable i = 14
    [ for _ in 1 .. ntr do
        let fin = i + 8 + be32 b (i + 4)
        let mutable j = i + 8
        let mutable tick = 0
        let mutable run = 0
        let ouvertes = Collections.Generic.Dictionary<int * int, Collections.Generic.Queue<int>>()
        let notes = ResizeArray<Note>()
        let fermer canal hauteur =
            match ouvertes.TryGetValue((canal, hauteur)) with
            | true, q when q.Count > 0 ->
                let d = q.Dequeue()
                notes.Add { Debut = decimal d / division; Hauteur = hauteur; Duree = decimal (tick - d) / division }
            | _ -> ()
        while j < fin do
            let d, k = vlq b j 0
            tick <- tick + d
            j <- k
            let s = int b[j]
            if s = 0xff then
                let l, k = vlq b (j + 2) 0
                j <- k + l
            elif s = 0xf0 || s = 0xf7 then
                let l, k = vlq b (j + 1) 0
                j <- k + l
            else
                if s &&& 0x80 <> 0 then
                    run <- s
                    j <- j + 1
                let hi, canal = run &&& 0xf0, run &&& 0x0f
                if hi = 0x90 && b[j + 1] > 0uy then
                    let cle = (canal, int b[j])
                    if not (ouvertes.ContainsKey cle) then ouvertes[cle] <- Collections.Generic.Queue()
                    ouvertes[cle].Enqueue tick
                elif hi = 0x80 || hi = 0x90 then fermer canal (int b[j])
                j <- j + (if hi = 0xc0 || hi = 0xd0 then 1 else 2)
        i <- fin
        yield notes |> Seq.sortBy (fun n -> n.Debut, n.Hauteur) |> List.ofSeq ]
    |> List.filter (not << List.isEmpty)

