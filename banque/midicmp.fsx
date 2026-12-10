// Compare deux fichiers MIDI note par note, piste par piste.
// Une note = (début en noires, hauteur, durée en noires). Les canaux, noms de pistes et
// vélocités sont ignorés : on vérifie que la musique est la même, pas l'emballage.
// Les pistes sans note (piste de contrôle) sont écartées, puis appariées dans l'ordre.
// Usage : dotnet fsi banque/midicmp.fsx reference.mid candidat.mid [--ignore-durations]  → code 0 si identiques.
// --ignore-durations : ne compare que les attaques (début et hauteur), pour isoler un écart d'articulation.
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

let nomNote h = [| "do"; "do#"; "ré"; "ré#"; "mi"; "fa"; "fa#"; "sol"; "sol#"; "la"; "la#"; "si" |][h % 12] + string (h / 12 - 1)
let montrer n = sprintf "noire %M  %s (%d)  durée %M" n.Debut (nomNote n.Hauteur) n.Hauteur n.Duree

let sansDurees = fsi.CommandLineArgs |> Array.contains "--ignore-durations"
let normaliser = List.map (List.map (fun n -> if sansDurees then { n with Duree = 0m } else n))
let reference, candidat = normaliser (lireNotes fsi.CommandLineArgs[1]), normaliser (lireNotes fsi.CommandLineArgs[2])
let mutable ecarts = 0
if reference.Length <> candidat.Length then
    printfn "nombre de pistes avec notes différent : %d contre %d" reference.Length candidat.Length
    ecarts <- ecarts + 1
for p, (r, c) in List.zip (List.truncate candidat.Length reference) (List.truncate reference.Length candidat) |> List.indexed do
    let rs, cs = set r, set c
    let manquantes, enTrop = Set.difference rs cs, Set.difference cs rs
    if manquantes.IsEmpty && enTrop.IsEmpty then
        printfn "piste %d : identique (%d notes)" (p + 1) r.Length
    else
        ecarts <- ecarts + 1
        printfn "piste %d : %d notes absentes du candidat, %d en trop (sur %d / %d)" (p + 1) manquantes.Count enTrop.Count r.Length c.Length
        for n in Seq.truncate 5 manquantes do printfn "    - %s" (montrer n)
        for n in Seq.truncate 5 enTrop do printfn "    + %s" (montrer n)
exit (if ecarts = 0 then 0 else 1)
