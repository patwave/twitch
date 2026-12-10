// Écoute directe de MIDI de la banque avec FluidSynth et la soundfont FluidR3 (même moteur que [sfont~]).
//
//   dotnet fsi banque/ecouter.fsx <fichier.mid | dossier d'œuvre dans la banque> [...] [--gain 0.6]
//
// Un dossier joue tous ses .mid dans l'ordre des noms (mouvements), sans le sous-dossier reference/.
// Ctrl-C arrête. Pas de saut ni de solo de voix : c'est le rôle du lecteur Pd.
open System
open System.Diagnostics
open System.IO

/// Racine de la banque : premier dossier, en remontant depuis `depart`, qui contient banque.json.
/// Aucun chemin en dur : les outils et la banque vivent dans des dépôts séparés.
let rec racineBanque (depart: string) =
    if File.Exists(Path.Combine(depart, "banque.json")) then depart
    else
        match Directory.GetParent depart with
        | null -> failwithf "banque.json introuvable au-dessus de %s : donner un chemin dans la banque" depart
        | parent -> racineBanque parent.FullName
let args = fsi.CommandLineArgs |> Array.skip 1 |> List.ofArray

let rec options gain fichiers (reste: string list) =
    match reste with
    | "--gain" :: g :: suite -> options g fichiers suite
    | a :: suite -> options gain (a :: fichiers) suite
    | [] -> gain, List.rev fichiers
let gain, chemins = options "0.6" [] args
if chemins.IsEmpty then
    eprintfn "usage : dotnet fsi ecouter.fsx <fichier.mid | dossier d'œuvre> [...] [--gain 0.6]"
    exit 1
// La soundfont est celle de la banque où se trouve le premier fichier demandé
let soundfont =
    let premier = Path.GetFullPath chemins.Head
    let depart = if Directory.Exists premier then premier else Path.GetDirectoryName premier
    Path.Combine(racineBanque depart, "soundfonts", "FluidR3_GM.sf2")

if not (File.Exists soundfont) then
    eprintfn "soundfont absente : %s (voir soundfonts/LISEZMOI.md)" soundfont
    exit 1

let midis =
    chemins |> List.collect (fun c ->
        if Directory.Exists c then
            Directory.GetFiles(c, "*.mid") |> Array.sort |> List.ofArray
        elif File.Exists c then [ c ]
        else
            eprintfn "introuvable : %s" c
            exit 1)
if midis.IsEmpty then
    eprintfn "rien à écouter"
    exit 1

midis |> List.iteri (fun i m -> printfn "%2d. %s" (i + 1) (Path.GetFileName m))
printfn "lecture (Ctrl-C pour arrêter)…"
let psi = ProcessStartInfo("fluidsynth")
// -a coreaudio : sortie audio du Mac ; -n : pas d'entrée MIDI ; -i : pas de shell, quitte à la fin ; -q : silencieux
for a in [ "-a"; "coreaudio"; "-n"; "-i"; "-q"; "-g"; gain; soundfont ] @ midis do psi.ArgumentList.Add a
use p = Process.Start psi
p.WaitForExit()
exit p.ExitCode
