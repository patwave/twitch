// Donne plusieurs départs aux notes liées d'un violon, pour qu'une même note liée répétée n'ait pas chaque fois la même attaque.
//
//   dotnet fsi bank/sfzslurs.fsx <instrument.sfz> <sortie.sfz>
//
// Pourquoi : une note détachée alterne entre plusieurs prises, une note liée n'a qu'un échantillon et part toujours du même endroit. Le mi
// lié une double croche sur deux du Printemps I (m. 73) s'y entend comme une machine (écoute du 2026-12-25). Chaque région liée
// (contrôleur 20) hors notes rapides (25) devient quatre régions en alternance : le même échantillon, pris à quatre endroits espacés d'au moins
// 0,12 s, choisis là où le son est le plus égal (ni bosse ni creux dans les 50 premières millisecondes) et remis au niveau de l'original
// sur 0,25 s. Aucune prise transposée : elles faisaient des accidents dans les traits. À lancer après sfzflat.fsx.
open System
open System.IO

let source, sortie =
    match fsi.CommandLineArgs |> List.ofArray |> List.tail with
    | [ a; b ] when Path.GetFullPath a <> Path.GetFullPath b -> Path.GetFullPath a, Path.GetFullPath b
    | _ -> eprintfn "usage: dotnet fsi bank/sfzslurs.fsx <instrument.sfz> <output.sfz>"; exit 1
let inv = Globalization.CultureInfo.InvariantCulture
let dossier = Path.GetDirectoryName source
let nombre (s: string) = Double.Parse(s, inv)

/// Énergie de chaque échantillon d'un WAV 16 ou 24 bits (canaux ensemble, après le panoramique `pan` de la région), et sa fréquence.
let lireWav (chemin: string) (pan: float) =
    let angle = Math.PI / 4.0 * (1.0 + pan / 100.0)
    let gains = [| sqrt 2.0 * cos angle; sqrt 2.0 * sin angle |]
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
    freq, Array.init (min (taille / trame) (freq * 5)) (fun t -> Seq.sum (seq { for c in 0 .. canaux - 1 -> let v = valeur (debut + t * trame + c * bits / 8) * (if canaux = 2 then gains[c] else 1.0) in v * v }))
let wav = let cache = Collections.Generic.Dictionary<string * float, int * float[]>() in fun c p -> (if not (cache.ContainsKey((c, p))) then cache[(c, p)] <- lireWav c p); cache[(c, p)]

let lignes = File.ReadAllLines source
/// Valeur d'un réglage : la dernière écrite, plusieurs pouvant partager une ligne.
let texte nom (b: string[]) =
    b |> Array.tryPick (fun l ->
        let l = (match l.IndexOf "//" with -1 -> l | i -> l.Substring(0, i)).Trim()
        if nom = "sample" || nom = "default_path" then (if l.StartsWith(nom + "=") then Some(l.Substring(nom.Length + 1)) else None)
        else l.Split(' ', StringSplitOptions.RemoveEmptyEntries) |> Array.tryFindBack (fun m -> m.StartsWith(nom + "=")) |> Option.map (fun m -> m.Substring(nom.Length + 1)))
let debuts = [| for i in 0 .. lignes.Length - 1 do if lignes[i].TrimStart().StartsWith "<" then yield i |]
let mutable prefixe, groupe, variees = "", [||], 0
let resultat =
    [| yield! lignes[.. debuts[0] - 1]
       for k in 0 .. debuts.Length - 1 do
           let b = lignes[debuts[k] .. (if k + 1 < debuts.Length then debuts[k + 1] else lignes.Length) - 1]
           texte "default_path" b |> Option.iter (fun p -> prefixe <- p)
           if b[0].Trim().StartsWith "<group>" then groupe <- b
           let lu nom = texte nom b |> Option.orElse (texte nom groupe)
           let liee = match lu "locc20" with Some v -> nombre v >= 32.0 | None -> false
           match b[0].Trim().StartsWith "<region>", texte "sample" b, texte "offset" b with
           | true, Some s, Some o when liee && lu "sw_last" = Some "c2" && lu "hicc25" = Some "63" && lu "seq_length" = None ->
               let freq, e = wav (Path.Combine(dossier, (prefixe + s).Replace('\\', '/'))) (lu "pan" |> Option.map nombre |> Option.defaultValue 0.0)
               let ici = int o
               let niveau (d: int) a l = let x = d + int (a * float freq) in 10.0 * log10 (1e-12 + Array.average e[x .. x + int (l * float freq) - 1])
               let reference = niveau ici 0.0 0.25
               let egal d = abs (niveau d 0.0 0.05 - niveau d 0.05 0.2)
               let candidats =
                   [ for t in 0.12 .. 0.02 .. 1.5 do
                       let d = ici + int (t * float freq)
                       if d + freq / 2 < e.Length && abs (niveau d 0.0 0.25 - reference) <= 4.0 then yield d, egal d ]
                   |> List.sortBy snd
               let choisis =
                   ([ ici ], candidats) ||> List.fold (fun pris (d, _) ->
                       if pris.Length < 4 && pris |> List.forall (fun p -> abs (p - d) >= int (0.12 * float freq)) then d :: pris else pris) |> List.rev
               variees <- variees + 1
               let v = lu "volume" |> Option.map nombre |> Option.defaultValue 0.0
               printfn "keys %s-%s cc20 from %s: starts at %s ms" (defaultArg (texte "lokey" b) "?") (defaultArg (texte "hikey" b) "?") (defaultArg (lu "locc20") "-") (choisis |> List.map (fun d -> string (d * 1000 / freq)) |> String.concat ", ")
               for i, d in List.indexed choisis do
                   yield b[0]
                   yield sprintf "volume=%s" ((v + reference - niveau d 0.0 0.25).ToString("0.0", inv))
                   yield sprintf "seq_length=%d" choisis.Length
                   yield sprintf "seq_position=%d" (i + 1)
                   yield sprintf "offset=%d" d
                   yield! b[1..] |> Array.filter (fun l -> let t = l.Trim() in not (t.StartsWith "volume=" || t.StartsWith "offset="))
           | _ -> yield! b |]
if variees = 0 then eprintfn "%s: no slurred region" (Path.GetFileName source); exit 1
File.WriteAllLines(sortie, resultat)
