// Rend aux notes longues d'un violon aux coups d'archet variés le son d'origine de l'instrument.
//
//   dotnet fsi bank/sfznatural.fsx <instrument.sfz> <label> --from <instrument-level.sfz> --out <name.sfz>
//
// Pourquoi : les prises alternées de sfzstroke.fsx (échantillons voisins transposés, tous à la couche forte) servent les notes
// répétées ; sur une note tenue, le violon sans ce traitement a été préféré à l'écoute (Été I, plainte du berger). À l'inverse, les
// traits rapides y sont mécaniques. Ici, seules changent les notes au coup d'archet qui ne sont ni rapides (contrôleur 25), ni
// liées (20), ni dans une trille (102) : chacune joue son propre échantillon, ses deux couches choisies par la vélocité, au niveau
// de sfzlevel.fsx. L'ensemble est calé sur le niveau des prises qu'il remplace ; le panoramique de chaque échantillon est gardé.
open System
open System.IO

let args = fsi.CommandLineArgs |> Array.skip 1
let option nom = args |> Array.tryFindIndex ((=) nom) |> Option.map (fun i -> args[i + 1])
let de, vers =
    match option "--from", option "--out" with
    | Some d, Some v when args.Length >= 6 -> d, v
    | _ ->
        eprintfn "usage: dotnet fsi bank/sfznatural.fsx <instrument.sfz> <label> --from <instrument-level.sfz> --out <name.sfz>"
        exit 1
let inv = Globalization.CultureInfo.InvariantCulture
let label = args[1]
/// Blocs (un en-tête et ses lignes), chacun avec le sw_label de son groupe.
let lire (f: string) =
    let l = File.ReadAllLines f
    let d = [| for i in 0 .. l.Length - 1 do if l[i].TrimStart().StartsWith "<" then yield i |]
    let mutable groupe = ""
    let texte nom (b: string[]) = b |> Array.tryFindBack (fun x -> x.Trim().StartsWith(nom + "=")) |> Option.map (fun x -> x.Trim().Substring(nom.Length + 1).Trim())
    l[.. d[0] - 1],
    [| for k in 0 .. d.Length - 1 do
        let b = l[d[k] .. (if k + 1 < d.Length then d[k + 1] else l.Length) - 1]
        if b[0].Trim().StartsWith "<group>" then groupe <- texte "sw_label" b |> Option.defaultValue ""
        yield b, groupe |]
let texte nom (b: string[]) = b |> Array.tryFindBack (fun x -> x.Trim().StartsWith(nom + "=")) |> Option.map (fun x -> x.Trim().Substring(nom.Length + 1).Trim())
let entier nom defaut b = texte nom b |> Option.map int |> Option.defaultValue defaut
let nombre (s: string) = Double.Parse(s, inv)

let source = Path.GetFullPath args[0]
let tete, blocs = lire source
let _, nature = lire (Path.GetFullPath de)
let region (b: string[], g: string) = b[0].Trim().StartsWith "<region>" && g.Contains label && (texte "sample" b).IsSome
let alternee (b, g) = region (b, g) && entier "seq_length" 1 b > 1 && entier "hicc25" 127 b = 63 && entier "locc20" 0 b = 0
let natures = nature |> Array.filter region |> Array.map fst
let alternees = blocs |> Array.filter alternee |> Array.map fst
if alternees.Length = 0 || natures.Length = 0 then
    eprintfn "%s: nothing to replace on '%s'" (Path.GetFileName source) label
    exit 1
/// Panoramique de chaque échantillon dans l'instrument source.
let pans = blocs |> Array.filter region |> Array.choose (fun (b, _) -> match texte "pan" b with Some p -> Some((texte "sample" b).Value, p) | None -> None) |> Map.ofArray
/// Écart moyen de volume, échantillon par échantillon (même départ), entre les prises remplacées et l'instrument d'origine.
let decalage =
    let deci = natures |> Array.map (fun b -> (texte "sample" b).Value, nombre (texte "volume" b).Value) |> Map.ofArray
    alternees |> Array.choose (fun b -> deci.TryFind (texte "sample" b).Value |> Option.map (fun v -> nombre (texte "volume" b).Value - v)) |> Array.average
let nouvelles =
    natures |> Array.collect (fun b ->
        let echantillon = (texte "sample" b).Value
        [| yield b[0]
           yield! [ "hicc25=63"; "locc20=0"; "hicc20=31"; "hicc102=63" ]
           yield sprintf "volume=%s" ((nombre (texte "volume" b).Value + decalage).ToString("0.0", inv))
           match pans.TryFind echantillon with Some p -> yield sprintf "pan=%s" p | None -> ()
           yield! b[1..] |> Array.filter (fun l -> let t = l.Trim() in t <> "" && not ([ "volume="; "volume_oncc102="; "pan=" ] |> List.exists t.StartsWith))
           yield "" |])
let premiere = blocs |> Array.findIndex alternee
let resultat =
    [| yield! tete
       for i in 0 .. blocs.Length - 1 do
           if i = premiere then yield! nouvelles
           if not (alternee blocs[i]) then yield! fst blocs[i] |]
File.WriteAllLines(Path.Combine(Path.GetDirectoryName source, vers), resultat)
printfn "%s: %d alternating regions replaced by %d natural ones, %+.1f dB" vers alternees.Length natures.Length decalage
