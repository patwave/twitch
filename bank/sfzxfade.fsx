// Fond les couches de vélocité d'un instrument SFZ l'une dans l'autre.
//
//   dotnet fsi bank/sfzxfade.fsx <instrument.sfz> [--width 12] [--extend 4]
//
// VSCO 2 CE (et beaucoup d'instruments SFZ) coupe ses couches net : piano jusqu'à 62, forte dès 63.
// Une nuance qui passe la frontière change d'archet d'un coup, comme une corde qui claque au milieu
// d'un trait. Ici, chaque frontière devient un fondu enchaîné à puissance constante sur ±`width`
// vélocités (xfin_lovel / xfout_hivel du format SFZ) : entre les deux, on entend un mélange des deux
// échantillons. Écrit <instrument>-xfade.sfz à côté de l'original (les chemins des échantillons y
// restent valables). Les régions sur toute l'étendue (0-127) ne changent pas.
//
// --extend n : prolonge de n demi-tons les régions extrêmes de chaque groupe (la plus grave vers le bas,
// la plus aiguë vers le haut). Une note hors des échantillons est muette dans sfz~ : le violon de VSCO
// s'arrête au do 7, et le concerto de Beethoven monte au mi 7.
//
// Trilles (bank/ornaments.fsx) : un trille se joue d'un seul coup d'archet, seuls les doigts changent.
// Chaque groupe reçoit deux réglages pilotés par contrôleur :
// - contrôleur 68 (legato, posé sur tout le trille) : relâchement ramené à 0,05 s, pour qu'une note du
//   trille s'éteigne quand la suivante commence au lieu de résonner dessous ;
// - contrôleur 102 (posé après la première note du trille) : l'échantillon démarre --skip-attack secondes
//   plus loin (0,12 par défaut, attaque mesurée du violon solo), avec un fondu d'entrée de 15 ms : plus
//   de coup d'archet à chaque note.
open System
open System.IO

let args = fsi.CommandLineArgs |> Array.skip 1
let option nom defaut = args |> Array.tryFindIndex ((=) nom) |> Option.map (fun i -> int args[i + 1]) |> Option.defaultValue defaut
let largeur = option "--width" 12
let prolonger = option "--extend" 0
let sauterAttaque =
    args |> Array.tryFindIndex ((=) "--skip-attack") |> Option.map (fun i -> float args[i + 1]) |> Option.defaultValue 0.12
let releaseTrille = 0.05
let source = args |> Array.find (fun a -> a.EndsWith ".sfz") |> Path.GetFullPath
let sortie = Path.Combine(Path.GetDirectoryName source, Path.GetFileNameWithoutExtension source + "-xfade.sfz")

let lignes = File.ReadAllLines source
// découpe en blocs : chaque <region> va jusqu'à l'en-tête suivant
let estEntete (l: string) = l.TrimStart().StartsWith "<"
let valeur (bloc: string list) cle =
    bloc |> List.tryPick (fun l -> let l = l.Trim() in if l.StartsWith(cle + "=") then Some(int (l.Substring(cle.Length + 1).Split(' ')[0])) else None)
let mutable fondues = 0
// étendue de chaque groupe (index du groupe → touche la plus grave, la plus aiguë)
let etendues = System.Collections.Generic.Dictionary<int, int * int>()
let prolongerCles (g: int) (bloc: string list) =
    if prolonger = 0 then bloc
    else
        let lo, hi = etendues[g]
        bloc |> List.map (fun l ->
            let l2 = l.Trim()
            if l2 = sprintf "hikey=%d" hi then sprintf "hikey=%d" (min 127 (hi + prolonger))
            elif l2 = sprintf "lokey=%d" lo then sprintf "lokey=%d" (max 0 (lo - prolonger))
            else l)
let traiter (g: int, bloc: string list) =
    let bloc = match bloc with tete :: _ when tete.Trim().StartsWith "<region>" -> prolongerCles g bloc | _ -> bloc
    match bloc with
    | tete :: _ when tete.Trim().StartsWith "<group>" ->
        // relâchement du groupe (0 par défaut en SFZ) ; décalage en échantillons à 44,1 kHz (VSCO)
        let release =
            bloc |> List.tryPick (fun l -> let l = l.Trim() in if l.StartsWith "ampeg_release=" then Some(float (l.Substring 14)) else None)
            |> Option.defaultValue 0.0
        let trille =
            [ if release > releaseTrille then yield sprintf "ampeg_release_oncc68=%s" ((releaseTrille - release).ToString(Globalization.CultureInfo.InvariantCulture))
              yield sprintf "offset_oncc102=%d" (int (sauterAttaque * 44100.0))
              yield "ampeg_attack_oncc102=0.015" ]
        List.head bloc :: trille @ List.tail bloc
    | tete :: _ when tete.Trim().StartsWith "<region>" ->
        let lo = defaultArg (valeur bloc "lovel") 0
        let hi = defaultArg (valeur bloc "hivel") 127
        if lo = 0 && hi = 127 then bloc
        else
            let w = min largeur ((hi - lo + 1) / 3)
            let sans = bloc |> List.filter (fun l -> let l = l.Trim() in not (l.StartsWith "lovel=" || l.StartsWith "hivel=" || l.StartsWith "xf"))
            let ajout =
                [ if lo > 0 then
                      yield sprintf "lovel=%d" (lo - w); yield sprintf "xfin_lovel=%d" (lo - w); yield sprintf "xfin_hivel=%d" (lo + w - 1)
                  else yield "lovel=0"
                  if hi < 127 then
                      yield sprintf "hivel=%d" (hi + w); yield sprintf "xfout_lovel=%d" (hi + 1 - w); yield sprintf "xfout_hivel=%d" (hi + w)
                  else yield "hivel=127" ]
            fondues <- fondues + 1
            // les nouveaux opcodes juste après <region>
            List.head sans :: ajout @ List.tail sans
    | _ -> bloc

let blocs =
    let acc = Collections.Generic.List<string list>()
    let mutable courant = []
    for l in lignes do
        if estEntete l && not (List.isEmpty courant) then acc.Add(List.rev courant); courant <- []
        courant <- l :: courant
    if not (List.isEmpty courant) then acc.Add(List.rev courant)
    List.ofSeq acc
// numéro de groupe de chaque bloc, et étendue des régions de chaque groupe
let numerotes =
    let mutable g = 0
    blocs |> List.map (fun b -> (if (List.head b).Trim().StartsWith "<group>" then g <- g + 1); g, b)
for (g, b) in numerotes do
    if (List.head b).Trim().StartsWith "<region>" then
        match valeur b "lokey", valeur b "hikey" with
        | Some lo, Some hi ->
            let lo0, hi0 = match etendues.TryGetValue g with | true, e -> e | _ -> 127, 0
            etendues[g] <- (min lo lo0, max hi hi0)
        | _ -> ()
let resultat = numerotes |> List.collect traiter
File.WriteAllLines(sortie, "// fondu des couches de vélocité (bank/sfzxfade.fsx)" :: resultat)
printfn "%s: %d regions crossfaded (±%d velocities)" (Path.GetFileName sortie) fondues largeur
