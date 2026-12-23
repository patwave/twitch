// Met toutes les notes d'une articulation au même niveau dans un instrument SFZ, sans rien changer d'autre à son jeu.
//
//   dotnet fsi bank/sfzlevel.fsx <instrument.sfz> <label> [--out <name.sfz>]
//
// Pourquoi : les échantillons de VSCO 2 CE n'ont pas le même niveau. Mesuré sur la couche forte du violon solo, de 0,1 à 1,1 s : le do
// grave est 7 dB au-dessus du sol suivant, et 9 au-dessus du mi aigu ; une trille grave écrase une trille aiguë.
//
// Pour chaque couche de vélocité, le niveau moyen reste le même. Une note de trille (contrôleur 102) part plus loin dans l'échantillon
// (offset_oncc102) et ne dure que 0,1 s : elle a sa propre correction, mesurée sur les 120 ms qui suivent ce départ (volume_oncc102).
// Sans --out, écrit <instrument>-level.sfz à côté de l'original.
open System
open System.IO

let args = fsi.CommandLineArgs |> Array.skip 1
let option nom = args |> Array.tryFindIndex ((=) nom) |> Option.map (fun i -> args[i + 1])
if args.Length < 2 || args[0].StartsWith "--" || args[1].StartsWith "--" then
    eprintfn "usage: dotnet fsi bank/sfzlevel.fsx <instrument.sfz> <label> [--out <name.sfz>]"
    exit 1
let inv = Globalization.CultureInfo.InvariantCulture
let source = Path.GetFullPath args[0]
let dossier = Path.GetDirectoryName source
let label = args[1]
let sortie = Path.Combine(dossier, option "--out" |> Option.defaultValue (Path.GetFileNameWithoutExtension source + "-level.sfz"))

/// Énergie de chaque échantillon d'un WAV 16 ou 24 bits (canaux ensemble), et sa fréquence.
let lireWav (chemin: string) =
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
    freq, Array.init (min (taille / trame) (freq * 3)) (fun t -> Seq.sum (seq { for c in 0 .. canaux - 1 -> let v = valeur (debut + t * trame + c * bits / 8) in v * v }))
let niveau (freq: int, e: float[]) debut duree =
    let a = min (int (debut * float freq)) (e.Length - 2)
    10.0 * log10 (1e-12 + Array.average e[a .. min (e.Length - 1) (a + int (duree * float freq))])

let lignes = File.ReadAllLines source
let texte nom (b: string[]) = b |> Array.tryFindBack (fun l -> l.Trim().StartsWith(nom + "=")) |> Option.map (fun l -> (l.Trim().Substring(nom.Length + 1).Split "//")[0] |> fun s -> s.Trim())
let debuts = [| for i in 0 .. lignes.Length - 1 do if lignes[i].TrimStart().StartsWith "<" then yield i |]
/// Blocs (un en-tête et ses lignes) avec le dossier des échantillons et le groupe en cours.
let blocs =
    let mutable prefixe, groupe = "", [||]
    [| for k in 0 .. debuts.Length - 1 do
        let b = lignes[debuts[k] .. (if k + 1 < debuts.Length then debuts[k + 1] else lignes.Length) - 1]
        texte "default_path" b |> Option.iter (fun p -> prefixe <- p)
        if b[0].Trim().StartsWith "<group>" then groupe <- b
        yield b, prefixe, groupe |]
let nombre (s: string) = Double.Parse(s, inv)
let mesures =
    blocs |> Array.mapi (fun i (b, prefixe, groupe) ->
        match b[0].Trim().StartsWith "<region>", texte "sample" b, texte "sw_label" groupe with
        | true, Some s, Some l when l.Contains label ->
            let w = lireWav (Path.Combine(dossier, (prefixe + s).Replace('\\', '/')))
            let volume = texte "volume" b |> Option.orElse (texte "volume" groupe) |> Option.map nombre |> Option.defaultValue 0.0
            let depart = texte "offset_oncc102" b |> Option.orElse (texte "offset_oncc102" groupe) |> Option.map nombre |> Option.defaultValue 0.0
            Some(i, (texte "lovel" b, texte "hivel" b), volume, niveau w 0.1 1.0, niveau w (depart / float (fst w)) 0.12)
        | _ -> None)
    |> Array.choose id
if mesures.Length = 0 then
    eprintfn "%s: no region on '%s'" (Path.GetFileName source) label
    exit 1
let cibles = mesures |> Array.groupBy (fun (_, c, _, _, _) -> c) |> Array.map (fun (c, l) -> c, l |> Array.averageBy (fun (_, _, v, n, _) -> v + n)) |> Map.ofArray
let corriges = mesures |> Array.map (fun (i, c, _, n, t) -> i, (cibles[c] - n, n - t)) |> Map.ofArray
let resultat =
    [| yield! lignes[.. debuts[0] - 1]
       for i in 0 .. blocs.Length - 1 do
           let b, _, _ = blocs[i]
           match corriges.TryFind i with
           | None -> yield! b
           | Some(volume, trille) ->
               yield b[0]
               yield sprintf "volume=%s" (volume.ToString("0.0", inv))
               yield sprintf "volume_oncc102=%s" (trille.ToString("0.0", inv))
               yield! b[1..] |> Array.filter (fun l -> not (l.Trim().StartsWith "volume=" || l.Trim().StartsWith "volume_oncc102=")) |]
File.WriteAllLines(sortie, resultat)
let ecarts = mesures |> Array.map (fun (i, _, v, _, _) -> fst corriges[i] - v)
printfn "%s: %d regions on '%s', %+.1f to %+.1f dB" (Path.GetFileName sortie) mesures.Length label (Array.min ecarts) (Array.max ecarts)
