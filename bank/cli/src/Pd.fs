/// Lancer Pd sur pd/stream.pd, et nettoyer le cache de vstplugin~.
///
/// Pd : --pd <app ou binaire>, sinon $PD, sinon Pd-vst.app (la copie re-signée qui charge les plugins
/// protégés par PACE, comme le Ravel de UA), sinon le Pd le plus récent. Les applications se cherchent
/// dans les dossiers d'applications de macOS (système puis utilisateur), pas à un chemin fixé.
module Banque.Pd

open System
open System.Diagnostics
open System.IO

let private dossiersApplications =
    [ "/Applications"; Path.Combine(Environment.GetFolderPath Environment.SpecialFolder.UserProfile, "Applications") ]

/// Une application Pd (qui contient Contents/Resources/bin/pd), ou le chemin donné s'il désigne un
/// exécutable.
let private binaire (chemin: string) =
    let dansApp = Path.Combine(chemin, "Contents", "Resources", "bin", "pd")
    if Directory.Exists chemin && File.Exists dansApp then Some chemin
    elif File.Exists chemin then Some chemin
    else None

let trouverPd (option: string option) =
    let explicite = option |> Option.orElse (Option.ofObj (Environment.GetEnvironmentVariable "PD"))
    match explicite with
    | Some p ->
        match binaire (Path.GetFullPath p) with
        | Some b -> b
        | None -> failwithf "Pd not found: %s" p
    | None ->
        let apps =
            dossiersApplications
            |> List.filter Directory.Exists
            |> List.collect (fun d -> Directory.GetDirectories(d, "Pd*.app") |> List.ofArray)
        let vst = apps |> List.filter (fun a -> Path.GetFileName a = "Pd-vst.app")
        // Pd-0.55-1.app, Pd-0.56-0.app… : le plus récent par numéro de version
        let version (a: string) =
            Path.GetFileNameWithoutExtension(a).Split([| '-'; '.' |], StringSplitOptions.RemoveEmptyEntries)
            |> Array.choose (fun s -> match Int32.TryParse s with | true, n -> Some n | _ -> None)
        let autres = apps |> List.except vst |> List.sortByDescending (version >> List.ofArray)
        match (vst @ autres) |> List.tryPick binaire with
        | Some b -> b
        | None -> failwith "Pd not found: give --pd <Pd.app>, or $PD"

/// Lance Pd sur stream.pd ; les autres arguments passent à Pd tels quels. Une application est ouverte par
/// `open -a`, comme depuis le Finder : macOS la voit alors comme une application, et OBS peut capturer son
/// son seul (« Capture audio macOS ») ; le binaire lancé directement n'y apparaît pas. Sa console est celle
/// de la fenêtre de Pd. Un exécutable donné par --pd ou $PD est lancé au premier plan, comme avant.
let lancer (outils: string) (args: string list) =
    let rec separer pd acc = function
        | "--pd" :: p :: r -> separer (Some p) acc r
        | a :: r -> separer pd (a :: acc) r
        | [] -> pd, List.rev acc
    let pdOpt, options = separer None [] args
    let pd = trouverPd pdOpt
    let patch = Path.GetFullPath(Path.Combine(outils, "..", "pd", "stream.pd"))
    if not (File.Exists patch) then failwithf "patch not found: %s" patch
    printfn "pd: %s" pd
    printfn "patch: %s" patch
    let app = Directory.Exists pd
    let psi = ProcessStartInfo((if app then "open" else pd), UseShellExecute = false)
    let arguments =
        // L'interface de Pd ne passe au moteur que ce qui suit -pdarg (un mot chacun) ; elle prendrait un
        // argument seul pour un port. Ces options ne valent qu'au lancement, pas pour un Pd déjà ouvert.
        if app then
            [ "-a"; pd; patch ] @ (if options.IsEmpty then [] else "--args" :: List.collect (fun o -> [ "-pdarg"; o ]) options)
        else options @ [ "-open"; patch ]
    for o in arguments do psi.ArgumentList.Add o
    use p = Process.Start psi
    p.WaitForExit()
    p.ExitCode

/// Supprime les caches de recherche de vstplugin~ (cache_*.ini) : la liste des plugins trouvés et
/// celle des plugins écartés. Le lecteur ouvre ses plugins par leur fichier, sans recherche : le cache
/// ne sert qu'aux recherches lancées à la main, qu'il encombre de tous les plugins UAD.
let nettoyerVst () =
    let dossier =
        Path.Combine(Environment.GetFolderPath Environment.SpecialFolder.UserProfile,
                     "Library", "Application Support", "vstplugin")
    let caches =
        if Directory.Exists dossier then Directory.GetFiles(dossier, "cache_*.ini", SearchOption.AllDirectories)
        else [||]
    if caches.Length = 0 then printfn "vstplugin~: no cache in %s" dossier
    for c in caches do
        let taille = FileInfo(c).Length
        File.Delete c
        printfn "removed %s (%d KB)" c (taille / 1024L)
    0
