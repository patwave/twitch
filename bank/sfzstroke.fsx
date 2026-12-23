// Coups d'archet variés et attaques qui parlent, pour l'archet tenu d'un instrument SFZ à keyswitches (cordes VSCO).
//
//   dotnet fsi bank/sfzstroke.fsx <instrument.sfz> <sustain label> [--onset <spiccato label> --onset-db -3]
//                                 [--tuned <instrument-tuned.sfz>] [--rotate 0] [--trill-db 0] [--slur-db 0] [--short 0] [--tremolo <label>] [--tremolo-trim 45=-3,…] [--out <name.sfz>]
//
// Pourquoi (mesuré le 2026-12-23) : VSCO 2 CE n'a qu'une prise par note et par nuance pour l'archet tenu, toute note répétée
// rejoue le même enregistrement ; les violons d'orchestre mettent 75 à 560 ms à arriver à −3 dB de leur niveau (violoncelles 20
// à 270), une double croche n'y sonne pas et une reprise de note ne s'entend pas ; d'une touche à l'autre le niveau change de 8 dB.
//
// Dans les groupes dont le sw_label contient <sustain label> :
// - les coups d'archet alternent (seq_length) entre l'échantillon de la note et ses voisins transposés (au plus 5 demi-tons),
//   de vraies prises différentes ; sous le contrôleur 102 (trilles) ou une liaison (contrôleur 20), la note garde sa prise ;
// - chaque prise part au plus 50 ms avant −3 dB de son niveau établi (0,4 à 1,4 s) ;
// - toutes les notes d'une couche sortent au même niveau, la moyenne de la couche ;
// - --onset ajoute sous chaque coup d'archet le spiccato du même pupitre (deux prises), à --onset-db du son tenu.
// Liaisons (contrôleur 20 à 32 et plus, `slurs = true` dans le catalogue) : la note garde sa prise, part 20 ms avant −3 dB de son
//   niveau, sans coup d'archet ni spiccato. Les couches de nuance restent à la vélocité. Sauf si sfzbow.fsx les a déjà écrites.
// --tuned : justesse mesurée par sfztune.fsx ; une prise voisine garde l'écart de justesse de la note qu'elle remplace.
// --trill-db : niveau des trilles (contrôleur 102) par rapport aux autres notes. Elles sont égalisées sur ce qu'une trille fait
//   entendre de l'échantillon, 120 à 250 ms : sur le son établi, celles dont la prise part fort ressortaient (les graves).
// --slur-db : niveau des notes liées. Sans coup d'archet, une double croche liée sort 1 dB sous la précédente et se perd dans l'ensemble.
// --short : part (0 à 1) des 150 premières millisecondes dans l'égalisation des coups d'archet, le reste au son établi. À 0, une note
//   courte répétée changeait de 5 dB d'une prise à l'autre (violon solo), selon la force de l'attaque.
// --tremolo : les régions du trémolo sortent au niveau de l'archet tenu, couche par couche, partent elles aussi 50 ms avant −3 dB,
//   et se jouent avec la touche du son tenu quand le contrôleur 21 est à 64 ou plus (tremolo_below_ms du catalogue), au lieu de lui.
//   Niveau : de 0,15 à 1 s après le départ, la partie qu'on entend. L'accent enregistré au départ (jusqu'à 9 dB au violon solo) est adouci
//   par une enveloppe qui part plus bas (ampeg_start) et remonte en 0,3 s ; il se mesure sur ses 40 ms les plus fortes.
//   Le contrôleur 26 fait partir le trémolo jusqu'à 0,5 s plus loin, après l'accent (tremolo_skip_ms d'une voix du descriptif).
// --tremolo-trim : gain (dB) d'une touche du trémolo, réglé à l'oreille ; la région est coupée autour d'elle, ses voisines ne changent pas.
//   Le contrôleur 22 (rebow_s du catalogue) fait un relais d'archets : entrée en 1 s sans attaque, ancienne note qui s'efface d'autant.
// --rotate décale l'alternance : deux pupitres à l'unisson (violons I et II) ne jouent pas la même prise.
// Écrit <instrument>-stroke.sfz à côté de l'original. À lancer après sfzxfade.fsx, et sfzbow.fsx s'il sert.
open System
open System.IO

let args = fsi.CommandLineArgs |> Array.skip 1
let option nom = args |> Array.tryFindIndex ((=) nom) |> Option.map (fun i -> args[i + 1])
if args.Length < 2 || args[0].StartsWith "--" || args[1].StartsWith "--" then
    eprintfn "usage: dotnet fsi bank/sfzstroke.fsx <instrument.sfz> <sustain label> [--onset <label> --onset-db -3] [--tuned <file>] [--rotate 0] [--trill-db 0] [--slur-db 0] [--short 0] [--tremolo <label>] [--tremolo-trim 45=-3,...] [--out <name.sfz>]"
    exit 1
let source, label = Path.GetFullPath args[0], args[1]
let dossier = Path.GetDirectoryName source
let sortie = Path.Combine(dossier, option "--out" |> Option.defaultValue (Path.GetFileNameWithoutExtension(source).Replace("-xfade", "") + "-stroke.sfz"))
let inv = Globalization.CultureInfo.InvariantCulture
let nombre (s: string) = Double.Parse(s, inv)
let attaqueDb = option "--onset-db" |> Option.map nombre |> Option.defaultValue -3.0
let trilleDb = option "--trill-db" |> Option.map nombre |> Option.defaultValue 0.0
let liaisonDb = option "--slur-db" |> Option.map nombre |> Option.defaultValue 0.0
let partCourte = option "--short" |> Option.map nombre |> Option.defaultValue 0.0
let rotation = option "--rotate" |> Option.map int |> Option.defaultValue 0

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
let sans (cles: string list) (b: string list) = b |> List.filter (fun l -> not (cles |> List.exists (fun c -> commence (c + "=") l)))

type Region = { Bloc: string list; Prefixe: string; Groupe: string list }
/// Régions avec le chemin et le groupe en vigueur, dans l'ordre du fichier, pour un sw_label donné.
let regions (nom: string) (bs: string list list) =
    let mutable prefixe, groupe = "", []
    [ for b in bs do
        texte "default_path" b |> Option.iter (fun p -> prefixe <- p)
        if estBloc "<group>" b then groupe <- b
        elif estBloc "<region>" b && groupe |> List.exists (fun l -> commence "sw_label=" l && l.Contains(nom: string)) then
            { Bloc = b; Prefixe = prefixe; Groupe = groupe } ]
let chemin r = Path.Combine(dossier, (r.Prefixe + (texte "sample" r.Bloc).Value).Replace('\\', '/'))
let touche r = entier "pitch_keycenter" -1 r.Bloc
/// Couche de nuance : 0 douce, 1 forte (celle que sfzbow.fsx laisse au coup d'archet n'a plus de vélocité : forte).
let couche r = if entier "hivel" 127 r.Bloc < 127 then 0 else 1
/// Région du coup d'archet : pas celles que sfzbow.fsx réserve aux liaisons.
let archet r = entier "locc20" 0 r.Bloc = 0

let mesures = Collections.Generic.Dictionary<string, float * float>()
/// Niveau établi (dB) et temps (s) pour arriver à −3 dB de ce niveau.
let mesure c =
    match mesures.TryGetValue c with
    | true, m -> m
    | _ ->
        let freq, x = lireWav c
        let etabli = niveauDe freq x 0.4 1.0
        let t = seq { 0.0 .. 0.005 .. 1.4 } |> Seq.tryFind (fun t -> niveauDe freq x t 0.02 >= etabli - 3.0) |> Option.defaultValue 0.0
        mesures[c] <- (etabli, t)
        etabli, t
let frequence c = fst (lireWav c)
let volume r = texte "volume" r.Bloc |> Option.map (fun s -> nombre (s.Split(' ')[0])) |> Option.defaultValue 0.0

let tenues = regions label blocs |> List.filter archet
if tenues.IsEmpty then
    eprintfn "%s: no region on '%s'" (Path.GetFileName source) label
    exit 1
let cibles = tenues |> List.groupBy couche |> List.map (fun (c, l) -> c, l |> List.averageBy (fun r -> fst (mesure (chemin r)) + volume r)) |> Map.ofList
/// Correction de justesse de chaque échantillon (cents), d'après l'instrument accordé.
let justesse =
    match option "--tuned" with
    | None -> Map.empty
    | Some f ->
        File.ReadAllText(Path.GetFullPath f).Split "<region>"
        |> Array.choose (fun r ->
            let l = r.Split '\n' |> List.ofArray
            match texte "sample" l, texte "tune" l with Some s, Some t -> Some(s, nombre (t.Split(' ')[0])) | _ -> None)
        |> Map.ofArray
let tune r = justesse |> Map.tryFind (texte "sample" r.Bloc).Value |> Option.defaultValue 0.0

/// Liaisons à écrire ici : aucune région réservée au contrôleur 20 dans l'instrument.
let ajouterLiaisons = regions label blocs |> List.forall archet
/// Volume de la région des trilles : même niveau de 120 à 250 ms pour toutes les notes d'une couche, moyenne de la couche inchangée.
let debutDe r = let freq, x = lireWav (chemin r) in niveauDe freq x 0.12 0.13
let retards = tenues |> List.groupBy couche |> List.map (fun (c, l) -> c, l |> List.averageBy (fun r -> fst (mesure (chemin r)) - debutDe r)) |> Map.ofList
let volumeTrille r = cibles[couche r] - retards[couche r] - debutDe r + trilleDb
/// Départ d'un coup d'archet (s), et son niveau : son établi et 150 premières millisecondes, selon --short.
let departDe r = max 0.0 (snd (mesure (chemin r)) - 0.05)
let attaqueDe r = let freq, x = lireWav (chemin r) in niveauDe freq x (departDe r) 0.15
let retardAttaque = if partCourte = 0.0 then Map.empty else tenues |> List.groupBy couche |> List.map (fun (c, l) -> c, l |> List.averageBy (fun r -> fst (mesure (chemin r)) - attaqueDe r)) |> Map.ofList
let niveauCoup r =
    let etabli = fst (mesure (chemin r))
    if partCourte = 0.0 then etabli else (1.0 - partCourte) * etabli + partCourte * (attaqueDe r + retardAttaque[couche r])
let mutable prises = 0
/// Régions qui remplacent une région de coup d'archet.
let varier (r: Region) =
    let bas, haut = entier "lokey" 0 r.Bloc, entier "hikey" 127 r.Bloc
    let voisines =
        tenues |> List.filter (fun v -> couche v = couche r && touche v <> touche r && max (abs (touche v - bas)) (abs (touche v - haut)) <= 5)
        |> List.distinctBy touche |> List.sortBy (fun v -> abs (touche v - touche r)) |> List.truncate 2
    let choix = r :: voisines
    let n = choix.Length
    prises <- prises + n
    ("<region>" :: "locc102=64" :: sprintf "volume=%s" ((volumeTrille r).ToString("0.0", inv)) :: sans [ "volume" ] r.Bloc.Tail)
    @ (if not ajouterLiaisons then [] else
        let etabli, t = mesure (chemin r)
        let depart = max (if couche r = 1 then 0.12 else 0.0) (t - 0.02)
        [ ""; "<region>"; "hicc102=63"; "locc20=32"
          sprintf "volume=%s" ((cibles[couche r] - etabli + liaisonDb).ToString("0.0", inv))
          sprintf "offset=%d" (int (depart * float (frequence (chemin r)))); "ampeg_attack=0.04"; "ampeg_attack_oncc23=1" ]   // 23 : entrée fondue (respirerArchet, Player.fs)
        @ (r.Bloc.Tail |> sans [ "volume"; "offset" ] |> List.filter (fun l -> l.Trim() <> "")) @ [ "" ])
    @ (choix |> List.mapi (fun i v ->
        let c = chemin v
        let part = int (departDe v * float (frequence c))
        [ "<region>"; "hicc102=63"
          if ajouterLiaisons then "hicc20=31"
          sprintf "seq_length=%d" n; sprintf "seq_position=%d" ((i + rotation) % n + 1)
          sprintf "sample=%s" (texte "sample" v.Bloc).Value; sprintf "pitch_keycenter=%d" (touche v)
          sprintf "volume=%s" ((cibles[couche r] - niveauCoup v).ToString("0.0", inv))
          sprintf "offset=%d" part ]
        @ (if part > 0 then [ "ampeg_attack=0.02" ] else [])
        @ (if v = r || justesse.IsEmpty then [] else [ sprintf "tune=%.0f" (tune v - tune r) ])
        @ (r.Bloc.Tail |> sans [ "sample"; "pitch_keycenter"; "volume"; "offset"; "tune"; "volume_oncc102" ] |> List.filter (fun l -> l.Trim() <> ""))
        @ [ "" ])
       |> List.concat)

let retouches =
    match option "--tremolo-trim" with
    | None -> []
    | Some s -> s.Split ',' |> Array.map (fun x -> let q = x.Split '=' in int q[0], nombre q[1]) |> Array.sortBy fst |> List.ofArray
/// Tranches de touches d'une région : (première, dernière, gain), une par touche retouchée et le reste entre elles.
let tranches bas haut =
    let l, suite =
        (([], bas), retouches |> List.filter (fun (k, _) -> k >= bas && k <= haut))
        ||> List.fold (fun (acc, d) (k, g) -> ((k, k, g) :: (if d < k then (d, k - 1, 0.0) :: acc else acc)), k + 1)
    List.rev (if suite <= haut then (suite, haut, 0.0) :: l else l)
let tremolos = match option "--tremolo" with Some nom -> (match regions nom blocs with [] -> failwithf "no region on '%s'" nom | l -> l) | None -> []
let resultat =
    let mutable vise = false
    blocs |> List.collect (fun b ->
        if estBloc "<group>" b then vise <- b |> List.exists (fun l -> commence "sw_label=" l && l.Contains label)
        if not tremolos.IsEmpty && estBloc "<group>" b && tenues |> List.exists (fun r -> r.Groupe = b) then b.Head :: "hicc21=63" :: "ampeg_attack_oncc22=1" :: "ampeg_release_oncc22=14" :: b.Tail
        elif not tremolos.IsEmpty && estBloc "<group>" b && tremolos |> List.exists (fun r -> r.Groupe = b) then
            b.Head :: "locc21=64" :: "offset_oncc26=22050" :: sprintf "sw_last=%s" (texte "sw_last" tenues.Head.Groupe).Value :: sans [ "sw_last"; "sw_label" ] b.Tail
        elif vise && estBloc "<region>" b then
            match tenues |> List.tryFind (fun r -> r.Bloc = b) with
            | Some r -> varier r
            | None -> b
        elif estBloc "<region>" b then
            match tremolos |> List.tryFind (fun r -> r.Bloc = b) with
            | Some r ->
                let freq, x = lireWav (chemin r)
                let depart = departDe r
                let corps = niveauDe freq x (depart + 0.15) 0.85
                let accent = (seq { 0.0 .. 0.01 .. 0.15 } |> Seq.map (fun t -> niveauDe freq x (depart + t) 0.04) |> Seq.max) - corps - 1.0
                let cible = cibles |> Map.tryFind (couche r) |> Option.defaultValue (Map.maxKeyValue cibles |> snd)
                tranches (entier "lokey" 0 r.Bloc) (entier "hikey" 127 r.Bloc) |> List.collect (fun (premiere, derniere, gain) ->
                [ "<region>"; sprintf "lokey=%d" premiere; sprintf "hikey=%d" derniere
                  sprintf "volume=%s" ((cible - corps + gain).ToString("0.0", inv)); sprintf "offset=%d" (int (depart * float freq))
                  if accent > 0.0 then
                      sprintf "ampeg_start=%.0f" (100.0 * 10.0 ** (-accent / 20.0))
                      "ampeg_attack=0.3"
                  elif depart > 0.0 then "ampeg_attack=0.02" ]
                @ (b.Tail |> sans [ "volume"; "offset"; "lokey"; "hikey" ]))
            | None -> b
        else b)

/// Le spiccato sous chaque coup d'archet : mêmes prises alternées, déclenchées par la touche du son tenu.
let attaques =
    match option "--onset" with
    | None -> []
    | Some nom ->
        let courts = regions nom blocs
        if courts.IsEmpty then failwithf "no region on '%s'" nom
        let commut = texte "sw_last" tenues.Head.Groupe |> Option.get
        courts |> List.groupBy (fun r -> r.Prefixe, r.Groupe)
        |> List.collect (fun ((prefixe, groupe), l) ->
            let n, p = entier "seq_length" 1 groupe, entier "seq_position" 1 groupe
            [ "<control>"; sprintf "default_path=%s" prefixe; ""; "<group>"
              yield! groupe |> List.filter (fun l -> commence "sw_lokey=" l || commence "sw_hikey=" l || commence "sw_default=" l)
              sprintf "sw_last=%s" commut
              sprintf "seq_length=%d" n; sprintf "seq_position=%d" ((p - 1 + rotation) % n + 1)
              if not tremolos.IsEmpty then "hicc21=63"
              "hicc102=63"; "hicc20=31"; "pitch_random=4"; "amp_random=1"; "ampeg_release=0.25"; "ampeg_release_oncc68=-0.2"; ""
              for r in l do
                  let freq, x = lireWav (chemin r)
                  let crete = [ 0.0 .. 0.01 .. 0.4 ] |> List.map (fun t -> niveauDe freq x t 0.05) |> List.max
                  "<region>"
                  sprintf "volume=%s" ((cibles[couche r] + attaqueDb - crete).ToString("0.0", inv))
                  yield! r.Bloc.Tail |> sans [ "volume" ] |> List.filter (fun l -> l.Trim() <> "")
                  "" ])
File.WriteAllLines(sortie, resultat @ attaques)
printfn "%s: %d strokes for %d regions on '%s'%s" (Path.GetFileName sortie) prises tenues.Length label (if attaques.IsEmpty then "" else sprintf ", with the '%s' onset at %g dB" (option "--onset").Value attaqueDb)
