// Interprète les mouvements d'une œuvre : enchaîne les quatre outils sur le MIDI de la partition et
// écrit <mouvement>.joue.mid à côté, que jouer.fsx joue par défaut.
//
//   dotnet fsi banque/interpreter.fsx <dossier d'œuvre | mouvement.mid> [...] [--sans tempo,nuances,phrase,ornements]
//
// Ordre : tempo (carte de tempo, points d'orgue) → nuances (vélocité de base) → phrase (mesure,
// appuis, notes répétées, longueurs, variation lente) → ornements (trilles en temps réel, à partir
// des vélocités finales). Chaque outil se lance aussi seul, pour écouter son effet. Le MIDI de la
// partition n'est jamais modifié ; tout le rendu se règle dans interpretation.toml et le descriptif.
open System
open System.Diagnostics
open System.IO

let outils = __SOURCE_DIRECTORY__
let args = fsi.CommandLineArgs |> Array.skip 1
let sans =
    match args |> Array.tryFindIndex ((=) "--sans") with
    | Some i -> args[i + 1].Split(',') |> Set.ofArray
    | None -> Set.empty
let chemins = args |> Array.filter (fun a -> not (a.StartsWith "--")) |> Array.filter (fun a -> not (sans.Contains a) && not (a.Contains ","))

let mouvements =
    chemins |> Array.toList |> List.collect (fun c ->
        let c = Path.GetFullPath c
        if Directory.Exists c then
            Directory.GetFiles(c, "*.mid") |> Array.filter (fun f -> not (f.EndsWith ".joue.mid")) |> Array.sort |> List.ofArray
        elif File.Exists c then [ c ]
        else (eprintfn "introuvable : %s" c; exit 1))
if mouvements.IsEmpty then
    eprintfn "usage : dotnet fsi banque/interpreter.fsx <dossier d'œuvre | mouvement.mid> [...] [--sans tempo,nuances,…]"
    exit 1

let lancer (outil: string) (arguments: string list) =
    let psi = ProcessStartInfo("dotnet", RedirectStandardOutput = false, RedirectStandardError = false)
    [ "fsi"; Path.Combine(outils, outil) ] @ arguments |> List.iter psi.ArgumentList.Add
    use p = Process.Start psi
    p.WaitForExit()
    if p.ExitCode <> 0 then (eprintfn "ÉCHEC : %s" outil; exit 1)

for mid in mouvements do
    let evenements = Path.ChangeExtension(mid, ".evenements.tsv")
    if not (File.Exists evenements) then
        eprintfn "%s : événements absents ; relancer construire.fsx --ecrire sur l'œuvre" (Path.GetFileName evenements)
        exit 1
    let descriptif = Path.ChangeExtension(mid, ".toml")
    let sortie = Path.ChangeExtension(mid, ".joue.mid")
    let tmp = Path.Combine(Path.GetTempPath(), "interpreter-" + Guid.NewGuid().ToString("N"))
    Directory.CreateDirectory tmp |> ignore
    let mutable courant = mid
    let etape nom extra =
        if not (sans.Contains nom) then
            let suivant = Path.Combine(tmp, nom + ".mid")
            lancer (nom + ".fsx") ([ courant; suivant; "--evenements"; evenements ] @ extra)
            courant <- suivant
    etape "tempo" (if File.Exists descriptif then [ "--descriptif"; descriptif ] else [])
    etape "nuances" []
    etape "phrase" []
    etape "ornements" []
    File.Copy(courant, sortie, true)
    Directory.Delete(tmp, true)
    printfn "→ %s\n" (Path.GetFileName sortie)
