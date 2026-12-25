// Met au même niveau toutes les notes de l'archet tenu, dans chaque façon de les jouer, pour un violon aux coups d'archet variés.
//
//   dotnet fsi bank/sfzflat.fsx <instrument.sfz> <sortie.sfz> [--trill-db 0]
//
// Pourquoi : sfzlevel.fsx et sfzeven.fsx mesurent chaque échantillon au même endroit, mais une note liée ou rapide part plus loin dans
// le sien. Mesuré le 2026-12-25 sur le violon solo de VSCO 2 CE, à la sortie de sfizz : presque 10 dB entre la plus forte et la plus
// faible des notes liées, la zone do5-fa5 environ 5 dB au-dessus de ce qui dépasse do6.
//
// Chaque région est mesurée à partir de son propre départ (`offset`) : 0,1 à 0,8 s ; 0 à 0,25 s pour les
// notes liées (contrôleur 20), souvent courtes : on n'en entend que le début ; 0 à 0,15 s pour les notes rapides (25) et les trilles (102).
// Celles qui servent au même cas (mêmes contrôleurs 20 et 25, même couche de vélocité, même groupe de prises) sortent au niveau moyen
// de ce cas : les nuances et l'équilibre entre les cas ne changent pas. La correction du contrôleur 24 (sfzeven.fsx) n'a plus d'objet
// et disparaît.
// Une note liée dont l'échantillon part au moins 3 dB plus fort (50 premières millisecondes) que la suite (jusqu'à 0,25 s) ressort quand
// elle est courte : elle part plus loin, là où cette bosse est retombée de 3 dB, et se mesure de là (la4, 2026-12-25, Printemps I, m. 71 ;
// allonger l'attaque n'ôtait que le début d'une bosse de 80 ms).
// --trill-db : gain ajouté aux trilles. Celles du violon solo cumulent deux baisses (sfzbow.fsx, -6 ; sfzstroke.fsx --trill-db -3.5) :
// mesurées le 2026-12-25 sur le Printemps I, m. 64-65, elles sortaient 6 à 11 dB sous les notes voisines. Trémolo, spiccato et pizzicato demandés par la partition restent tels quels.
open System
open System.IO

let source, sortie, trilleDb =
    match fsi.CommandLineArgs |> List.ofArray |> List.tail with
    | a :: b :: reste when Path.GetFullPath a <> Path.GetFullPath b && (match reste with [] | [ "--trill-db"; _ ] -> true | _ -> false) ->
        Path.GetFullPath a, Path.GetFullPath b, (match reste with [ _; d ] -> Double.Parse(d, Globalization.CultureInfo.InvariantCulture) | _ -> 0.0)
    | _ -> eprintfn "usage: dotnet fsi bank/sfzflat.fsx <instrument.sfz> <output.sfz> [--trill-db 0]"; exit 1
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
let blocs =
    let mutable prefixe, groupe = "", [||]
    [| for k in 0 .. debuts.Length - 1 do
        let b = lignes[debuts[k] .. (if k + 1 < debuts.Length then debuts[k + 1] else lignes.Length) - 1]
        texte "default_path" b |> Option.iter (fun p -> prefixe <- p)
        if b[0].Trim().StartsWith "<group>" then groupe <- b
        yield b, prefixe, groupe |]
let doublee (b: string[], groupe: string[]) =
    let lu nom = texte nom b |> Option.orElse (texte nom groupe)
    let autre (b2: string[], _, _) = texte "lovel" b2 <> None && texte "locc20" b2 = Some "0" && texte "locc25" b2 = None && texte "lokey" b2 = texte "lokey" b
    b[0].Trim().StartsWith "<region>" && lu "sw_last" = Some "c2" && lu "locc21" = None && texte "seq_length" b = Some "1" && texte "locc25" b = None && texte "locc20" b = Some "0" && texte "hicc102" b = Some "63"
    && blocs |> Array.exists autre
/// Notes liées au départ trop vif, et leur nouveau départ (`offset`)
let vives = Collections.Generic.Dictionary<int, int>()
/// Leur niveau au départ d'origine : le niveau moyen du cas n'en dépend pas, les autres notes ne bougent pas
let origine = Collections.Generic.Dictionary<int, float>()
/// (bloc, cas, volume, niveau mesuré) de chaque région de l'archet tenu
let mesures =
    blocs |> Array.mapi (fun i (b, prefixe, groupe) ->
        let lu nom = texte nom b |> Option.orElse (texte nom groupe)
        // la note qui n'a qu'une prise n'était pas réservée aux notes rapides : lente, elle doublait la prise d'origine (sfznatural.fsx)
        let double = doublee (b, groupe)
        match b[0].Trim().StartsWith "<region>", texte "sample" b with
        | true, Some s when lu "sw_last" = Some "c2" && lu "locc21" = None ->
            let freq, e = wav (Path.Combine(dossier, (prefixe + s).Replace('\\', '/'))) (lu "pan" |> Option.map nombre |> Option.defaultValue 0.0)
            let rapide = double || lu "locc25" = Some "64"
            let trille = lu "locc102" = Some "64"
            let depart = lu (if trille then "offset_oncc102" else "offset") |> Option.map nombre |> Option.defaultValue 0.0
            let a, d = if rapide || trille then 0.0, 0.15 elif lu "locc20" <> Some "0" then 0.0, 0.25 else 0.1, 0.7
            let moyenne a d = let x = min (int (depart + a * float freq)) (e.Length - 2) in 10.0 * log10 (1e-12 + Array.average e[x .. min (e.Length - 1) (x + int (d * float freq))])
            if not rapide && not trille && lu "locc20" <> Some "0" && moyenne 0.0 0.05 - moyenne 0.05 0.2 >= 3.0 then
                let tranches = [ for k in 0 .. 9 -> moyenne (float k * 0.02) 0.02 ]
                let sommet = tranches |> List.max
                let k = tranches |> List.indexed |> List.skipWhile (fun (_, n) -> n < sommet) |> List.tryFind (fun (_, n) -> n <= sommet - 3.0) |> Option.map fst |> Option.defaultValue 0
                origine[i] <- moyenne a d
                vives[i] <- int (depart + float k * 0.02 * float freq)
            let depart = match vives.TryGetValue i with | true, d -> float d | _ -> depart
            let de = min (int (depart + a * float freq)) (e.Length - 2)
            let niveau = 10.0 * log10 (1e-12 + Array.average e[de .. min (e.Length - 1) (de + int (d * float freq))])
            // les prises qui alternent forment un seul cas ; le spiccato superposé, dans ses propres groupes, en est un autre
            let cas = (rapide, trille), lu "locc20", lu "lovel", lu "hivel", (texte "sw_label" groupe).IsSome
            Some(i, cas, lu "volume" |> Option.map nombre |> Option.defaultValue 0.0, niveau)
        | _ -> None)
    |> Array.choose id
if mesures.Length = 0 then eprintfn "%s: no sustained region" (Path.GetFileName source); exit 1
let cibles = mesures |> Array.groupBy (fun (_, c, _, _) -> c) |> Array.map (fun (c, l) -> c, l |> Array.averageBy (fun (i, _, v, n) -> v + (match origine.TryGetValue i with | true, o -> o | _ -> n))) |> Map.ofArray
let volumes = mesures |> Array.map (fun (i, c, _, n) -> i, cibles[c] - n + (let (_, trille), _, _, _, _ = c in if trille then trilleDb else 0.0)) |> Map.ofArray
let resultat =
    [| yield! lignes[.. debuts[0] - 1]
       for i in 0 .. blocs.Length - 1 do
           let b, _, groupe = blocs[i]
           match volumes.TryFind i with
           | None -> yield! b
           | Some v ->
               yield b[0]
               yield sprintf "volume=%s" (v.ToString("0.0", inv))
               if doublee (b, groupe) then yield "locc25=64"
               yield! b[1..] |> Array.filter (fun l -> not (l.Trim().StartsWith "volume=" || l.Trim().StartsWith "volume_oncc24="))
                      |> Array.map (fun l -> if vives.ContainsKey i && l.Trim().StartsWith "offset=" then sprintf "offset=%d" vives[i] else l) |]
for KeyValue(i, d) in vives do
    let b, _, _ = blocs[i]
    printfn "later start: keys %s-%s, cc20 from %s, offset %s > %d" (defaultArg (texte "lokey" b) "?") (defaultArg (texte "hikey" b) "?") (defaultArg (texte "locc20" b) "-") (defaultArg (texte "offset" b) "0") d
File.WriteAllLines(sortie, resultat)
for c, l in mesures |> Array.groupBy (fun (_, c, _, _) -> c) do
    let e = l |> Array.map (fun (i, _, v, _) -> volumes[i] - v)
    let (rapide, trille), l20, lv, _, tenu = c
    printfn "%-8s %-8s cc20 from %-4s vel from %-4s %2d regions, %+.1f to %+.1f dB" (if trille then "trill" elif rapide then "fast" else "held") (if tenu then "bow" else "spiccato") (defaultArg l20 "-") (defaultArg lv "-") l.Length (Array.min e) (Array.max e)
