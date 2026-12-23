// Recentre l'image stéréo d'un instrument SFZ : dans VSCO 2 CE, elle change d'un fichier à l'autre, et l'instrument saute de place
// d'une note à la suivante. Chaque région reçoit un `pan` qui annule l'écart de niveau gauche - droite de son échantillon.
//
//   dotnet fsi bank/sfzcenter.fsx <instrument.sfz> [--out <name.sfz>]
//
// L'écart est mesuré sur les 2 premières secondes ; la largeur de la prise reste, seul son centre bouge. La place du pupitre
// se choisit ensuite dans le descriptif (`place` d'une voix, contrôleur 10). Écrit <instrument>-center.sfz à côté de l'original.
// À lancer en dernier, après sfzstroke.fsx.
open System
open System.IO

let args = fsi.CommandLineArgs |> Array.skip 1
if args.Length < 1 || args[0].StartsWith "--" then
    eprintfn "usage: dotnet fsi bank/sfzcenter.fsx <instrument.sfz> [--out <name.sfz>]"
    exit 1
let source = Path.GetFullPath args[0]
let dossier = Path.GetDirectoryName source
let sortie =
    let nom = match args |> Array.tryFindIndex ((=) "--out") with Some i -> args[i + 1] | None -> Path.GetFileNameWithoutExtension source + "-center.sfz"
    Path.Combine(dossier, nom)
let inv = Globalization.CultureInfo.InvariantCulture

/// Écart de niveau gauche - droite (dB) des 2 premières secondes d'un WAV 16 ou 24 bits ; 0 en mono.
let ecart (chemin: string) =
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
    if canaux < 2 then 0.0 else
    let valeur k =
        match bits with
        | 16 -> float (BitConverter.ToInt16(b, k)) / 32768.0
        | 24 -> float (((int b[k] <<< 8) ||| (int b[k + 1] <<< 16) ||| (int b[k + 2] <<< 24)) >>> 8) / 8388608.0
        | _ -> failwithf "%s: %d-bit samples are not supported" (Path.GetFileName chemin) bits
    let trame = canaux * bits / 8
    let n = min (taille / trame) (freq * 2)
    let energie c = 1e-12 + Seq.sum (seq { for t in 0 .. n - 1 -> let v = valeur (debut + t * trame + c * bits / 8) in v * v })
    10.0 * log10 (energie 0 / energie 1)
let ecarts = Collections.Generic.Dictionary<string, float>()
let ecartDe c = match ecarts.TryGetValue c with | true, e -> e | _ -> let e = ecart c in ecarts[c] <- e; e

let mutable prefixe = ""
let lignes =
    [ for l in File.ReadAllLines source do
        let t = l.Trim()
        if t.StartsWith "default_path=" then prefixe <- t.Substring 13
        yield l
        if t.StartsWith "sample=" then
            let e = ecartDe (Path.Combine(dossier, (prefixe + t.Substring 7).Replace('\\', '/')))
            // panoramique à puissance constante : droite / gauche = tan(angle), angle de 0 à 90° pour pan de -100 à 100
            yield sprintf "pan=%s" ((100.0 * (4.0 / Math.PI * atan (10.0 ** (e / 20.0)) - 1.0)).ToString("0", inv)) ]
File.WriteAllLines(sortie, lignes)
let v = ecarts.Values
printfn "%s: %d samples centered, left - right was %+.1f dB on average (%+.1f to %+.1f)" (Path.GetFileName sortie) v.Count (Seq.average v) (Seq.min v) (Seq.max v)
