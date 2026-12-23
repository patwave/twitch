// Fait suivre l'articulation de la partition à l'archet tenu d'un instrument SFZ à deux couches (violon solo VSCO).
//
//   dotnet fsi bank/sfzbow.fsx <instrument.sfz> <label>
//
// Pourquoi : dans VSCO 2 CE, la couche forte a le coup d'archet et parle tout de suite ; la couche piano est douce mais
// lente. Mesuré dans les échantillons le 2026-12-23 : −3 dB de leur niveau en 0 à 125 ms (forte), 55 à 760 ms (piano).
// Une double croche en piano n'y sonne pas, et la vélocité (accents de la mesure) fait sauter d'une couche à l'autre.
//
// Dans les groupes dont le sw_label contient <label>, la couche n'est plus choisie par la vélocité, qui ne règle plus
// que le volume, mais par le contrôleur 20, que bank play tire des liaisons (`slurs = true` dans le catalogue) :
//   0-31   coup d'archet (note détachée, début de liaison) : couche forte entière ;
//   32-95  sous une liaison, nuance douce : couche piano, départ lent sauté ;
//   96-127 sous une liaison, nuance forte : couche forte, coup d'archet sauté.
// À vélocité égale, toutes les notes sortent au même niveau, dans les deux couches : les échantillons forts de VSCO diffèrent
// entre eux de 11 dB (niveau établi, 0,4 à 1,4 s), des notes disparaissaient. Le volume de chaque région est refait pour
// que ni la touche ni le contrôleur ne changent les rapports de vélocité ; la moyenne de l'instrument reste la même.
// Le départ sauté est mesuré échantillon par échantillon (20 ms avant d'arriver à −3 dB du niveau établi ; au moins
// 120 ms pour la couche forte, l'attaque sautée des trilles). Écrit <instrument>-bow.sfz à côté de l'original.
// Trilles et mordants (contrôleur 102, attaque sautée) : 6 dB de moins. Sans l'attaque, chaque note part à plein niveau, alors
// qu'une note courte détachée (130 ms) s'arrête avant de l'atteindre. Mesuré sur le Printemps I, m. 19-26 : trilles 4,2 dB
// au-dessus des notes courtes voisines (en temps réel : en rendu accéléré, sfz~ n'a pas le temps de lire ses fichiers) ;
// à 3 dB de moins elles sont à égalité, et encore trop fortes à l'écoute : une trille s'entend plus qu'une note tenue.
// À lancer après sfzxfade.fsx, dont il garde les contrôleurs des trilles et l'étendue.

open System
open System.IO

let args = fsi.CommandLineArgs |> Array.skip 1
if args.Length <> 2 then
    eprintfn "usage: dotnet fsi bank/sfzbow.fsx <instrument.sfz> <label>"
    exit 1
let source, label = Path.GetFullPath args[0], args[1]
let dossier = Path.GetDirectoryName source
let sortie = Path.Combine(dossier, Path.GetFileNameWithoutExtension(source).Replace("-xfade", "") + "-bow.sfz")

/// Deux premières secondes d'un WAV 16 ou 24 bits, premier canal, et sa fréquence.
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
    let trame = canaux * bits / 8
    let valeur k =
        match bits with
        | 16 -> float (BitConverter.ToInt16(b, k)) / 32768.0
        | 24 -> float (((int b[k] <<< 8) ||| (int b[k + 1] <<< 16) ||| (int b[k + 2] <<< 24)) >>> 8) / 8388608.0
        | _ -> failwithf "%s: %d-bit samples are not supported" (Path.GetFileName chemin) bits
    freq, Array.init (min (taille / trame) (freq * 2)) (fun t -> valeur (debut + t * trame))

let niveauDe (freq: int) (x: float[]) t duree =
    let i = int (t * float freq)
    20.0 * log10 (1e-6 + sqrt (x[i .. min (x.Length - 1) (i + int (duree * float freq) - 1)] |> Array.averageBy (fun v -> v * v)))

/// Niveau établi d'un échantillon (dB, de 0,4 à 1,4 s).
let etabli chemin = let freq, x = lireWav chemin in niveauDe freq x 0.4 1.0

/// Échantillons à sauter pour partir 20 ms avant −3 dB du niveau établi (0,4 à 1,4 s).
let depart (minimum: float) (chemin: string) =
    let freq, x = lireWav chemin
    let niveau = niveauDe freq x
    let etabli = niveau 0.4 1.0
    let t = seq { 0.0 .. 0.005 .. 1.4 } |> Seq.tryFind (fun t -> niveau t 0.02 >= etabli - 3.0) |> Option.defaultValue 0.0
    int (max minimum (t - 0.02) * float freq)

/// Découpe en blocs : chaque en-tête (<group>, <region>, <control>) ouvre un bloc.
let blocs =
    let res = ResizeArray<ResizeArray<string>>()
    res.Add(ResizeArray())
    for l in File.ReadAllLines source do
        if l.TrimStart().StartsWith "<" then res.Add(ResizeArray())
        res[res.Count - 1].Add l
    res |> Seq.map List.ofSeq |> List.ofSeq

let commence (prefixe: string) (l: string) = l.Trim().StartsWith prefixe
let estBloc entete (b: string list) = match b with l :: _ -> commence entete l | [] -> false
let texte cle (b: string list) = b |> List.tryPick (fun l -> if commence (cle + "=") l then Some(l.Trim().Substring(cle.Length + 1)) else None)
let entier cle defaut b = texte cle b |> Option.map (fun s -> int (s.Split(' ')[0])) |> Option.defaultValue defaut

/// Niveau rendu de chaque région forte visée (échantillon + volume de la région), par touche de l'échantillon.
let niveauxForts = Collections.Generic.Dictionary<string, float>()
let inv = Globalization.CultureInfo.InvariantCulture
let volume b = texte "volume" b |> Option.map (fun s -> Double.Parse(s.Split(' ')[0], inv)) |> Option.defaultValue 0.0
let touche b = texte "pitch_keycenter" b |> Option.defaultWith (fun () -> failwith "region without pitch_keycenter")

let mutable vise = false
let mutable prefixe = ""
let cheminDe b =
    match texte "sample" b with
    | Some s -> Path.Combine(dossier, (prefixe + s).Replace('\\', '/'))
    | None -> failwith "region without a sample"
// premier passage : le niveau des régions fortes
for b in blocs do
    texte "default_path" b |> Option.iter (fun p -> prefixe <- p)
    if estBloc "<group>" b then vise <- b |> List.exists (fun l -> commence "sw_label=" l && l.Contains label)
    elif vise && estBloc "<region>" b && entier "lovel" 0 b > 0 then niveauxForts[touche b] <- etabli (cheminDe b) + volume b

/// Niveau commun à toutes les notes : la moyenne des régions fortes, pour ne pas changer le volume de l'instrument.
let cible = niveauxForts.Values |> Seq.average
let mutable douces = 0
let mutable fortes = 0
let resultat =
    blocs |> List.collect (fun b ->
        texte "default_path" b |> Option.iter (fun p -> prefixe <- p)
        if estBloc "<group>" b then
            vise <- b |> List.exists (fun l -> commence "sw_label=" l && l.Contains label)
            b
        elif not (vise && estBloc "<region>" b) then b
        else
            let echantillon = cheminDe b
            let gain = sprintf "volume=%s" ((cible - etabli echantillon).ToString("0.0", inv))
            let corps = gain :: (b.Tail |> List.filter (fun l -> not (commence "lovel=" l || commence "hivel=" l || commence "xf" l || commence "volume=" l)))
            // le contrôleur 102 (trilles) n'ajoute rien au départ déjà sauté ; ailleurs il baisse la note (voir en tête)
            let region bas haut saut =
                "<region>" :: sprintf "locc20=%d" bas :: sprintf "hicc20=%d" haut
                :: (match saut with
                    | Some n -> [ sprintf "offset=%d" n; "offset_oncc102=0"; "ampeg_attack=0.015"; "ampeg_attack_oncc102=0"; "ampeg_attack_oncc23=1"; "offset_oncc23=150000" ]   // 23 : entrée fondue, l'archet déjà installé (respirerArchet, Player.fs)
                    | None -> [ "volume_oncc102=-6" ])
                @ corps
            if entier "hivel" 127 b < 127 then
                douces <- douces + 1
                region 32 95 (Some(depart 0.0 echantillon))
            elif entier "lovel" 0 b > 0 then
                fortes <- fortes + 1
                region 0 31 None @ region 96 127 (Some(depart 0.12 echantillon))
            else failwithf "%s: region without a velocity layer on '%s'" (Path.GetFileName echantillon) label)
if douces = 0 || fortes = 0 then
    eprintfn "%s: no quiet and loud layers on '%s'" (Path.GetFileName source) label
    exit 1
File.WriteAllLines(sortie, resultat)
printfn "%s: '%s' follows controller 20 (%d quiet, %d loud regions)" (Path.GetFileName sortie) label douces fortes
