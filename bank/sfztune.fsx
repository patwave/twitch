// Justesse d'un instrument SFZ : mesure la hauteur réelle de chaque échantillon et écrit une copie de
// l'instrument où chaque région porte le `tune` qui la ramène juste (la = 440 Hz).
//
//   dotnet fsi bank/sfztune.fsx <instrument.sfz> [--write]
//   dotnet fsi bank/sfztune.fsx <instrument.sfz> --from <instrument-tuned.sfz>
//
// Sans --write : rapport seul (écart en cents par région). Avec --write : écrit <instrument>-tuned.sfz à
// côté de l'original, pour que les chemins des échantillons restent valables. Les échantillons de VSCO
// sont enregistrés tels quels, chacun avec son écart (violon solo : de −19 à +21 cents).
//
// --from : réécrit sur place l'instrument avec les tune d'un autre déjà accordé, échantillon par échantillon. À lancer en dernier sur
// ceux de sfzstroke.fsx, dont le --tuned ne fait qu'aligner les prises voisines sur la note qu'elles remplacent, aussi fausse soit-elle.
//
// Mesure : autocorrélation, interpolée, sur des fenêtres de 0,1 s entre 0,4 s et 2 s du début (après
// l'attaque) ; médiane des fenêtres, pour que le vibrato ne tire pas la mesure. Une région dont la
// mesure n'est pas sûre (écart de plus de 60 cents, ou fenêtres trop dispersées) garde son réglage.
open System
open System.IO
open System.Text.RegularExpressions

let args = fsi.CommandLineArgs |> Array.skip 1
let entree = Path.GetFullPath args[0]
let ecrire = args |> Array.contains "--write"
let dossier = Path.GetDirectoryName entree

/// Échantillon WAV PCM (16, 24 ou 32 bits, ou flottant), mono par moyenne des canaux.
let lireWav (chemin: string) =
    let b = File.ReadAllBytes chemin
    let mutable i = 12
    let mutable fmt, canaux, sr, bits, data, n = 1, 1, 44100, 16, 0, 0
    while i < b.Length - 8 do
        let id = Text.Encoding.ASCII.GetString(b, i, 4)
        let taille = BitConverter.ToInt32(b, i + 4)
        if id = "fmt " then
            fmt <- int (BitConverter.ToInt16(b, i + 8)); canaux <- int (BitConverter.ToInt16(b, i + 10))
            sr <- BitConverter.ToInt32(b, i + 12); bits <- int (BitConverter.ToInt16(b, i + 22))
        if id = "data" then data <- i + 8; n <- min taille (b.Length - i - 8)
        i <- i + 8 + taille + (taille &&& 1)
    let octets = bits / 8
    let echantillon o =
        match bits with
        | 16 -> float (BitConverter.ToInt16(b, o)) / 32768.0
        | 24 -> float ((int b[o] <<< 8 ||| int b[o + 1] <<< 16 ||| int b[o + 2] <<< 24) >>> 8) / 8388608.0
        | 32 when fmt = 3 -> float (BitConverter.ToSingle(b, o))
        | _ -> float (BitConverter.ToInt32(b, o)) / 2147483648.0
    let trames = n / (octets * canaux)
    sr, Array.init trames (fun k -> (Seq.sum (seq { for c in 0 .. canaux - 1 -> echantillon (data + (k * canaux + c) * octets) })) / float canaux)

/// Fréquence fondamentale d'une fenêtre, autour de la fréquence attendue (±1 demi-ton et demi).
let fondamentale (sr: int) (x: float[]) (debut: int) (longueur: int) (attendue: float) =
    let ac lag = let mutable s = 0.0 in (for k in debut .. debut + longueur - 1 do s <- s + x[k] * x[k + lag]); s
    let lagMin = int (float sr / (attendue * 1.09))
    let lagMax = int (float sr / (attendue / 1.09)) + 1
    let l = [ lagMin .. lagMax ] |> List.maxBy ac
    let y0, y1, y2 = ac (l - 1), ac l, ac (l + 1)
    let d = y0 - 2.0 * y1 + y2
    let lf = if d = 0.0 then float l else float l + 0.5 * (y0 - y2) / d
    float sr / lf

/// Écart en cents de l'échantillon par rapport à sa note (pitch_keycenter), ou None si la mesure n'est pas sûre.
let ecart (chemin: string) (note: int) =
    let sr, x = lireWav chemin
    let attendue = 440.0 * 2.0 ** (float (note - 69) / 12.0)
    let fenetre = sr / 10
    let marge = int (float sr / (attendue / 1.09)) + 2
    let debuts = [ for t in 0.4 .. 0.1 .. 1.9 -> int (t * float sr) ] |> List.filter (fun d -> d + fenetre + marge < x.Length)
    if debuts.Length < 3 then None
    else
        let cents = debuts |> List.map (fun d -> 1200.0 * Math.Log2(fondamentale sr x d fenetre attendue / attendue)) |> List.sort
        let mediane = cents[cents.Length / 2]
        let dispersion = cents[cents.Length * 3 / 4] - cents[cents.Length / 4]
        if abs mediane > 60.0 || dispersion > 40.0 then None else Some mediane

// Lecture des régions : chaque <region> avec son sample, son pitch_keycenter et son éventuel tune.
let lignes = File.ReadAllLines entree
let cheminDefaut =
    lignes |> Array.tryPick (fun l -> let m = Regex.Match(l.Trim(), "^default_path=(.*)$") in if m.Success then Some(m.Groups[1].Value.Replace('\\', '/')) else None)
    |> Option.defaultValue ""
let debuts = [ for i in 0 .. lignes.Length - 1 do if lignes[i].Trim().StartsWith "<region>" then yield i ]
let fins = (debuts |> List.tail) @ [ lignes.Length ]
let valeur (cle: string) (bloc: string[]) =
    bloc |> Array.tryPick (fun l -> let t = l.Trim() in if t.StartsWith(cle + "=") then Some(t.Substring(cle.Length + 1)) else None)
let noteDe (s: string) =
    match Int32.TryParse s with
    | true, n -> n
    | _ ->
        let m = Regex.Match(s.ToLowerInvariant(), "^([a-g])(#|b)?(-?\d)$")
        let degres = dict [ 'c', 0; 'd', 2; 'e', 4; 'f', 5; 'g', 7; 'a', 9; 'b', 11 ]
        (int m.Groups[3].Value + 1) * 12 + degres[m.Groups[1].Value[0]] + (match m.Groups[2].Value with "#" -> 1 | "b" -> -1 | _ -> 0)

match args |> Array.tryFindIndex ((=) "--from") with
| None -> ()
| Some k ->
    let accorde = Collections.Generic.Dictionary<string, string>()
    for r in (File.ReadAllText(Path.GetFullPath args[k + 1])).Split "<region>" |> Array.skip 1 do
        let l = r.Split '\n'
        match valeur "sample" l, valeur "tune" l with
        | Some s, Some t -> accorde[s] <- t
        | _ -> ()
    let mutable n = 0
    let blocs = Map.ofList (List.zip debuts fins)
    let resultat = Collections.Generic.List<string>()
    let mutable i = 0
    while i < lignes.Length do
        match blocs.TryFind i with
        | Some f when (match valeur "sample" lignes[i .. f - 1] with Some s -> accorde.ContainsKey s | None -> false) ->
            let bloc = lignes[i .. f - 1]
            resultat.Add bloc[0]
            resultat.Add(sprintf "tune=%s" accorde[(valeur "sample" bloc).Value])
            for l in bloc[1 ..] do
                if not (l.Trim().StartsWith "tune=") then resultat.Add l
            n <- n + 1
            i <- f
        | _ -> resultat.Add lignes[i]; i <- i + 1
    File.WriteAllLines(entree, resultat)
    printfn "%s: %d regions tuned" (Path.GetFileName entree) n
    exit 0

let cache = Collections.Generic.Dictionary<string, float option>()
let corrections =
    [ for (d, f) in List.zip debuts fins do
        let bloc = lignes[d .. f - 1]
        match valeur "sample" bloc, valeur "pitch_keycenter" bloc with
        | Some s, Some c ->
            let chemin = Path.Combine(dossier, cheminDefaut + s.Replace('\\', '/'))
            let note = noteDe c
            let cle = chemin + "|" + string note
            if not (cache.ContainsKey cle) then cache[cle] <- (if File.Exists chemin then ecart chemin note else None)
            yield d, f, s, cache[cle]
        | _ -> () ]

let mesurees = corrections |> List.choose (fun (_, _, s, e) -> e |> Option.map (fun c -> s, c))
printfn "%s: %d regions, %d measured" (Path.GetFileName entree) corrections.Length mesurees.Length
for (s, c) in mesurees |> List.distinctBy fst |> List.sortBy fst do
    if abs c >= 5.0 then printfn "  %+6.1f cents  %s" c s
if not mesurees.IsEmpty then
    let pires = mesurees |> List.map (snd >> abs)
    printfn "  largest deviation %.1f cents, mean %.1f" (List.max pires) (List.average pires)

if ecrire then
    let sortie = Path.Combine(dossier, Path.GetFileNameWithoutExtension entree + "-tuned.sfz")
    let parRegion = corrections |> List.map (fun (d, f, _, e) -> d, (f, e)) |> Map.ofList
    let resultat = Collections.Generic.List<string>()
    resultat.Add(sprintf "// %s accordé : tune par région d'après la hauteur mesurée de chaque échantillon (bank/sfztune.fsx)" (Path.GetFileName entree))
    let mutable i = 0
    while i < lignes.Length do
        match parRegion.TryFind i with
        | Some(f, Some cents) ->
            // le tune mesuré remplace celui de la région (et l'emporte sur celui du groupe)
            for l in lignes[i .. f - 1] do
                if not (l.Trim().StartsWith "tune=") then resultat.Add l
                if l.Trim().StartsWith "<region>" then resultat.Add(sprintf "tune=%d" (int (round -cents)))
            i <- f
        | _ -> resultat.Add lignes[i]; i <- i + 1
    File.WriteAllLines(sortie, resultat)
    printfn "→ %s" (Path.GetFileName sortie)
