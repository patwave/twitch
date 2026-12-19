// Interprète les mouvements d'une œuvre : enchaîne les étapes sur le MIDI de la partition et écrit
// <mouvement>.played.mid à côté, que bank play joue par défaut.
//
//   dotnet fsi bank/interpret.fsx <dossier d'œuvre | mouvement.mid> [...] [--skip tempo,dynamics,phrase,ornaments,pedal]
//
// Ordre : tempo (carte de tempo, points d'orgue) → nuances (vélocité de base) → phrase (mesure,
// appuis, notes répétées, longueurs, variation lente) → ornements (trilles en temps réel, à partir
// des vélocités finales) → pédale. Chaque étape se lance aussi seule (tempo.fsx…), pour écouter son
// effet. Le MIDI de la partition n'est jamais modifié ; tout le rendu se règle dans interpretation.toml
// et le descriptif. Les étapes tournent dans le même processus (compilées dans la CLI bank, ou chargées
// une fois par dotnet fsi) : plus un démarrage de dotnet fsi par étape.
module Interpret

open System
open System.IO

let run (args: string[]) =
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
            else failwithf "not found: %s" c)
    if mouvements.IsEmpty then
        failwith "usage: dotnet fsi bank/interpret.fsx <work folder | movement.mid> [...] [--skip tempo,dynamics,…]"
    for mid in mouvements do
        let evenements = Path.ChangeExtension(mid, ".events.tsv")
        if not (File.Exists evenements) then
            failwithf "%s: events missing; run build.fsx --write on the work" (Path.GetFileName evenements)
        let descriptif = Path.ChangeExtension(mid, ".toml")
        let sortie = Path.ChangeExtension(mid, ".played.mid")
        let tmp = Path.Combine(Path.GetTempPath(), "interpreter-" + Guid.NewGuid().ToString("N"))
        Directory.CreateDirectory tmp |> ignore
        try
            let mutable courant = mid
            let avecDescriptif = if File.Exists descriptif then [ "--description"; descriptif ] else []
            let etape nom (lancer: string[] -> unit) extra =
                if not (sans.Contains nom) then
                    let suivant = Path.Combine(tmp, nom + ".mid")
                    lancer (Array.ofList ([ courant; suivant; "--events"; evenements ] @ extra))
                    courant <- suivant
            etape "tempo" Tempo.run avecDescriptif
            etape "dynamics" Dynamics.run avecDescriptif
            etape "phrase" Phrase.run []
            etape "ornaments" Ornaments.run avecDescriptif
            etape "pedal" Pedal.run avecDescriptif
            File.Copy(courant, sortie, true)
        finally
            Directory.Delete(tmp, true)
        printfn "→ %s\n" (Path.GetFileName sortie)
