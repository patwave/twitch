// Égalise à la demande les prises d'un instrument SFZ : les prises alternées d'une même note n'ont pas le même niveau, et un soliste
// qui les enchaîne passe devant puis derrière l'orchestre sans que la partition le demande. Chaque région de l'articulation <label>
// reçoit la correction qui l'amène au niveau moyen, dosée par le contrôleur 24 (0 : prises telles quelles ; 127 : toutes au même niveau).
//
//   dotnet fsi bank/sfzeven.fsx <instrument.sfz> <label>
//
// Niveau mesuré gauche et droite ensemble, volume et panoramique de la région compris, de 0,1 à 1,2 s après son départ. Les régions des
// trilles (contrôleur 102) ne changent pas. Réécrit l'instrument sur place ; à lancer en dernier, après sfzcenter.fsx. C'est `even`
// d'une voix du descriptif qui envoie le contrôleur (Player.fs).
open System
open System.IO

let args = fsi.CommandLineArgs |> Array.skip 1
if args.Length <> 2 then
    eprintfn "usage: dotnet fsi bank/sfzeven.fsx <instrument.sfz> <label>"
    exit 1
let source = Path.GetFullPath args[0]
let label = args[1]
let dossier = Path.GetDirectoryName source
let inv = Globalization.CultureInfo.InvariantCulture
let cle = "volume_oncc24="

/// Énergies moyennes gauche et droite d'un WAV 16 ou 24 bits, de 0,1 à 1,2 s après l'échantillon `depart`.
let energies (chemin: string) (depart: int) =
    let b = File.ReadAllBytes chemin
    let mutable i, canaux, freq, bits, debut, taille = 12, 0, 0, 0, 0, 0
    while i < b.Length - 8 do
        let id = Text.Encoding.ASCII.GetString(b, i, 4)
        let l = BitConverter.ToInt32(b, i + 4)
        if id = "fmt " then
            canaux <- int (BitConverter.ToInt16(b, i + 10))
            freq <- BitConverter.ToInt32(b, i + 12)
            bits <- int (BitConverter.ToInt16(b, i + 22))
        elif id = "data" then
            debut <- i + 8
            taille <- min l (b.Length - debut)
        i <- i + 8 + l + (l &&& 1)
    let valeur k =
        match bits with
        | 16 -> float (BitConverter.ToInt16(b, k)) / 32768.0
        | 24 -> float (((int b[k] <<< 8) ||| (int b[k + 1] <<< 16) ||| (int b[k + 2] <<< 24)) >>> 8) / 8388608.0
        | _ -> failwithf "%s: %d-bit samples are not supported" (Path.GetFileName chemin) bits
    let trame = canaux * bits / 8
    let n = taille / trame
    let a, z = min (n - 1) (depart + freq / 10), min (n - 1) (depart + freq * 12 / 10)
    let energie c = Seq.average (seq { for t in a .. z -> let v = valeur (debut + t * trame + c * bits / 8) in v * v })
    energie 0, energie (min 1 (canaux - 1))

/// Blocs du fichier : un en-tête (<region>, <group>…) et ses lignes.
let blocs =
    let l = ResizeArray<ResizeArray<string>>()
    l.Add(ResizeArray())
    for ligne in File.ReadAllLines source |> Array.filter (fun l -> not (l.StartsWith cle)) do
        if ligne.TrimStart().StartsWith "<" then l.Add(ResizeArray())
        l[l.Count - 1].Add ligne
    l
let texte (nom: string) (b: seq<string>) = b |> Seq.tryFindBack (fun l -> l.Trim().StartsWith(nom + "=")) |> Option.map (fun l -> l.Trim().Substring(nom.Length + 1))
let nombre nom defaut b = texte nom b |> Option.map (fun (s: string) -> Double.Parse(s, inv)) |> Option.defaultValue defaut

let mutable prefixe = ""
let mutable vise = false
let niveaux =
    [ for k in 0 .. blocs.Count - 1 do
        let b = blocs[k]
        texte "default_path" b |> Option.iter (fun p -> prefixe <- p)
        let tete = if b.Count = 0 then "" else b[0].Trim()
        if tete.StartsWith "<group>" then vise <- texte "sw_label" b |> Option.exists (fun s -> s.Contains label)
        elif vise && tete.StartsWith "<region>" && nombre "locc102" 0.0 b = 0.0 then
            match texte "sample" b with
            | Some e ->
                let g, d = energies (Path.Combine(dossier, (prefixe + e).Replace('\\', '/'))) (int (nombre "offset" 0.0 b))
                let angle = (nombre "pan" 0.0 b / 100.0 + 1.0) * Math.PI / 4.0
                k, 10.0 * log10 (1e-12 + g * cos angle ** 2.0 + d * sin angle ** 2.0) + nombre "volume" 0.0 b
            | None -> () ]
if niveaux.IsEmpty then
    eprintfn "%s: no region on '%s'" (Path.GetFileName source) label
    exit 1
let cible = niveaux |> List.averageBy snd
for k, n in niveaux do
    // juste après la dernière ligne utile de la région
    let b = blocs[k]
    let fin = (b |> Seq.findIndexBack (fun l -> l.Trim() <> "")) + 1
    b.Insert(fin, cle + (max -9.0 (min 9.0 (cible - n))).ToString("0.0", inv))
File.WriteAllLines(source, blocs |> Seq.collect id)
let v = niveaux |> List.map (fun (_, n) -> n - cible)
printfn "%s: %d regions on '%s', levels from %+.1f to %+.1f dB, evened by controller 24" (Path.GetFileName source) v.Length label (List.min v) (List.max v)
