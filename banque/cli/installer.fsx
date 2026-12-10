// Installe (ou met à jour) la commande « banque » depuis ce dépôt, comme outil dotnet global.
//
//   dotnet fsi banque/cli/installer.fsx
//
// Construit le paquet dans banque/cli/bin/paquet, puis dotnet tool install -g (ou update). La
// commande garde l'emplacement de ce dépôt (scripts voisins) : relancer après un changement du CLI.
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
let code =
    match lancer [ "tool"; "update"; "-g"; "--add-source"; paquet; "banque" ] with
    | 0 -> 0
    | _ -> lancer [ "tool"; "install"; "-g"; "--add-source"; paquet; "banque" ]
if code = 0 then printfn "banque installée : banque aide" else exit code
