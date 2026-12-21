// Variation aléatoire légère, à chaque note, dans les groupes d'un instrument SFZ qui n'alternent pas leurs
// échantillons.
//
//   dotnet fsi bank/sfzvary.fsx <instrument.sfz>… [--pitch 4] [--amp 1]
//
// VSCO 2 CE n'a qu'un échantillon par note pour l'archet tenu des cordes, quand le spiccato et le pizzicato en
// alternent deux (seq_length, lorand/hirand) : une note répétée rejoue exactement le même son, comme une
// mitraillette. Ici, chaque groupe sans alternance reçoit pitch_random (cents, au hasard de 0 à n) et amp_random
// (dB, de 0 à n), que sfizz applique à chaque note : deux attaques consécutives ne sont plus identiques. Les
// groupes qui alternent déjà ne changent pas. Modifie le fichier en place ; relancer ne fait rien de plus (un
// groupe qui a déjà pitch_random ou amp_random est laissé tel quel). À relancer après sfzxfade.fsx, qui réécrit
// le fichier -xfade.

open System
open System.IO

let args = fsi.CommandLineArgs |> Array.skip 1
let option nom defaut =
    match args |> Array.tryFindIndex ((=) nom) with
    | Some i -> args[i + 1]
    | None -> defaut
let pitch = option "--pitch" "4"
let amp = option "--amp" "1"
let fichiers =
    let valeurs = set [ for nom in [ "--pitch"; "--amp" ] do match args |> Array.tryFindIndex ((=) nom) with Some i -> yield i; yield i + 1 | None -> () ]
    args |> Array.indexed |> Array.filter (fun (i, _) -> not (valeurs.Contains i)) |> Array.map snd

let estGroupe (l: string) = l.TrimStart().StartsWith "<group>"
let alterne (lignes: string list) =
    lignes |> List.exists (fun l -> l.Contains "seq_length" || l.Contains "lorand" || l.Contains "hirand")
let dejaFait (lignes: string list) =
    lignes |> List.exists (fun l -> l.Contains "pitch_random" || l.Contains "amp_random")

for f in fichiers do
    let lignes = File.ReadAllLines f |> List.ofArray
    // découpe : en-tête avant le premier <group>, puis un bloc par groupe (sa ligne <group> en tête)
    let rec blocs acc courant = function
        | [] -> List.rev (List.rev courant :: acc)
        | l :: r when estGroupe l -> blocs (List.rev courant :: acc) [ l ] r
        | l :: r -> blocs acc (l :: courant) r
    let tete, groupes = match blocs [] [] lignes with t :: g -> t, g | [] -> [], []
    let mutable changes = 0
    let sortie =
        [ yield! tete
          for g in groupes do
              match g with
              | entete :: reste when not (alterne g) && not (dejaFait g) ->
                  changes <- changes + 1
                  yield entete
                  yield sprintf "pitch_random=%s amp_random=%s   // no sample alternation (bank/sfzvary.fsx)" pitch amp
                  yield! reste
              | _ -> yield! g ]
    if changes > 0 then File.WriteAllLines(f, sortie)
    printfn "%s: %d group(s) varied, %d left as they are" (Path.GetFileName f) changes (groupes.Length - changes)
