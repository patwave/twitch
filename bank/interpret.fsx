// Interprète les mouvements d'une œuvre : enchaîne les quatre outils sur le MIDI de la partition et
// écrit <mouvement>.played.mid à côté, que bank play joue par défaut.
//
//   dotnet fsi bank/interpret.fsx <dossier d'œuvre | mouvement.mid> [...] [--skip tempo,dynamics,phrase,ornaments,pedal]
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
    match args |> Array.tryFindIndex ((=) "--skip") with
    | Some i -> args[i + 1].Split(',') |> Set.ofArray
    | None -> Set.empty
let chemins = args |> Array.filter (fun a -> not (a.StartsWith "--")) |> Array.filter (fun a -> not (sans.Contains a) && not (a.Contains ","))

let mouvements =
    chemins |> Array.toList |> List.collect (fun c ->
        let c = Path.GetFullPath c
        if Directory.Exists c then
            Directory.GetFiles(c, "*.mid") |> Array.filter (fun f -> not (f.EndsWith ".played.mid")) |> Array.sort |> List.ofArray
        elif File.Exists c then [ c ]
        else (eprintfn "not found: %s" c; exit 1))
if mouvements.IsEmpty then
    eprintfn "usage: dotnet fsi bank/interpret.fsx <work folder | movement.mid> [...] [--skip tempo,dynamics,…]"
    exit 1

let lancer (outil: string) (arguments: string list) =
    let psi = ProcessStartInfo("dotnet", RedirectStandardOutput = false, RedirectStandardError = false)
    [ "fsi"; Path.Combine(outils, outil) ] @ arguments |> List.iter psi.ArgumentList.Add
    use p = Process.Start psi
    p.WaitForExit()
    if p.ExitCode <> 0 then (eprintfn "FAILED: %s" outil; exit 1)

for mid in mouvements do
    let evenements = Path.ChangeExtension(mid, ".events.tsv")
    if not (File.Exists evenements) then
        eprintfn "%s: events missing; run build.fsx --write on the work" (Path.GetFileName evenements)
        exit 1
    let descriptif = Path.ChangeExtension(mid, ".toml")
    let sortie = Path.ChangeExtension(mid, ".played.mid")
    let tmp = Path.Combine(Path.GetTempPath(), "interpreter-" + Guid.NewGuid().ToString("N"))
    Directory.CreateDirectory tmp |> ignore
    let mutable courant = mid
    let etape nom extra =
        if not (sans.Contains nom) then
            let suivant = Path.Combine(tmp, nom + ".mid")
            lancer (nom + ".fsx") ([ courant; suivant; "--events"; evenements ] @ extra)
            courant <- suivant
    etape "tempo" (if File.Exists descriptif then [ "--description"; descriptif ] else [])
    etape "dynamics" (if File.Exists descriptif then [ "--description"; descriptif ] else [])
    etape "phrase" []
    etape "ornaments" (if File.Exists descriptif then [ "--description"; descriptif ] else [])
    etape "pedal" (if File.Exists descriptif then [ "--description"; descriptif ] else [])
    File.Copy(courant, sortie, true)
    Directory.Delete(tmp, true)
    printfn "→ %s\n" (Path.GetFileName sortie)
