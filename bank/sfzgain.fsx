// Décale le volume d'une articulation dans un instrument SFZ à keyswitches : toutes les régions des groupes dont le
// sw_label contient <label> gagnent <dB>.
//
//   dotnet fsi bank/sfzgain.fsx <instrument.sfz> <label> <dB>
//
// Pourquoi : dans VSCO 2 CE, le spiccato n'est pas au niveau de l'archet tenu du même instrument (mesuré le
// 2026-12-21, sommet d'une note à vélocité 80, moyenne de trois notes : violons +3 dB, altos −8, violoncelles −7,
// contrebasse +1,5, violon solo −5). bank play passe d'une articulation à l'autre selon la durée des notes : il
// faut qu'elles soient au même niveau. Le volume d'une région remplace celui de son groupe (héritage SFZ) : on
// décale donc celui de chaque région. La correction appliquée est notée dans l'en-tête du groupe ; relancer avec
// une autre valeur remplace l'ancienne au lieu de s'y ajouter. À relancer après sfzxfade.fsx, qui réécrit le
// fichier -xfade.

open System
open System.IO
open System.Globalization

let args = fsi.CommandLineArgs |> Array.skip 1
if args.Length <> 3 then failwith "usage: dotnet fsi bank/sfzgain.fsx <instrument.sfz> <label> <dB>"
let fichier, label = args[0], args[1]
let inv = CultureInfo.InvariantCulture
let gain = Double.Parse(args[2], inv)
let marque = "// articulation gain (bank/sfzgain.fsx): "

let lignes = File.ReadAllLines fichier |> List.ofArray
let nombre (s: string) = Double.Parse(s, inv)
let texte (x: float) = (Math.Round(x, 1)).ToString(inv)

// découpe en blocs : chaque bloc commence à une ligne <group> (le premier bloc : ce qui précède)
let blocs =
    let res = Collections.Generic.List<string list>()
    let mutable cour = []
    for l in lignes do
        if l.TrimStart().StartsWith "<group>" && not cour.IsEmpty then
            res.Add(List.rev cour)
            cour <- []
        cour <- l :: cour
    res.Add(List.rev cour)
    List.ofSeq res

let mutable groupes = 0
let mutable regions = 0
let sortie =
    blocs |> List.collect (fun b ->
        let vise = b |> List.exists (fun l -> l.Trim().StartsWith "sw_label=" && l.Contains label)
        if not (b.Head.TrimStart().StartsWith "<group>") || not vise then b else
        groupes <- groupes + 1
        // correction déjà appliquée, à retirer avant d'appliquer la nouvelle
        let avant = b |> List.tryPick (fun l -> if l.Trim().StartsWith marque then Some(nombre (l.Trim().Substring(marque.Length).Split(' ')[0])) else None) |> Option.defaultValue 0.0
        let delta = gain - avant
        let b = b |> List.filter (fun l -> not (l.Trim().StartsWith marque))
        let mutable dansRegion = false
        let mutable aVolume = false
        let corps =
            [ for l in b do
                let t = l.Trim()
                if t.StartsWith "<region>" then
                    // région précédente sans volume : on le pose, avant la nouvelle région
                    if dansRegion && not aVolume then yield "volume=" + texte delta
                    dansRegion <- true
                    aVolume <- false
                    regions <- regions + 1
                    yield l
                elif dansRegion && t.StartsWith "volume=" then
                    aVolume <- true
                    yield "volume=" + texte (nombre (t.Substring 7) + delta)
                else yield l
              if dansRegion && not aVolume then yield "volume=" + texte delta ]
        corps.Head :: (marque + texte gain + " dB on '" + label + "'") :: corps.Tail)
File.WriteAllLines(fichier, sortie)
printfn "%s: %d group(s), %d region(s) set to %+g dB on '%s'" (Path.GetFileName fichier) groupes regions gain label
