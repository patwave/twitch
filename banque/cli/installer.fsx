// Installe (ou met à jour) la commande « bank » depuis ce dépôt, comme outil dotnet global.
//
//   dotnet fsi banque/cli/installer.fsx
//
// Construit le paquet dans banque/cli/bin/paquet, puis dotnet tool install -g (ou update). La
// commande garde l'emplacement de ce dépôt (scripts voisins) : relancer après un changement du CLI.
// Retire l'ancienne commande « banque » (même outil, nom français) si elle est encore installée.
open System.Diagnostics
open System.IO

let ici = __SOURCE_DIRECTORY__
let paquet = Path.Combine(ici, "bin", "paquet")

let lancer (args: string list) =
    let psi = ProcessStartInfo("dotnet", WorkingDirectory = ici)
    args |> List.iter psi.ArgumentList.Add
    use p = Process.Start psi
    p.WaitForExit()
    p.ExitCode

if lancer [ "pack"; "-c"; "Release"; "-o"; paquet; "-nologo"; "-v"; "q" ] <> 0 then exit 1
let ancienne =
    let psi = ProcessStartInfo("dotnet", RedirectStandardOutput = true)
    [ "tool"; "list"; "-g" ] |> List.iter psi.ArgumentList.Add
    use p = Process.Start psi
    let sortie = p.StandardOutput.ReadToEnd()
    p.WaitForExit()
    sortie.Split('\n') |> Array.exists (fun l -> l.StartsWith "banque ")
if ancienne then lancer [ "tool"; "uninstall"; "-g"; "banque" ] |> ignore
let code =
    match lancer [ "tool"; "update"; "-g"; "--add-source"; paquet; "bank" ] with
    | 0 -> 0
    | _ -> lancer [ "tool"; "install"; "-g"; "--add-source"; paquet; "bank" ]
if code = 0 then printfn "bank installée : bank help" else exit code
