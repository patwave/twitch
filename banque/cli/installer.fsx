// Installe (ou réinstalle) la commande « bank » depuis ce dépôt, comme outil dotnet global.
//
//   dotnet fsi banque/cli/installer.fsx
//
// Construit le paquet dans banque/cli/bin/paquet, puis désinstalle et réinstalle l'outil :
// `dotnet tool update` ne fait rien quand la version n'a pas changé. La commande garde
// l'emplacement de ce dépôt (scripts voisins) : relancer après un changement du CLI. Retire aussi
// l'ancienne commande « banque » (même outil, nom français) si elle est encore installée.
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

let installes () =
    let psi = ProcessStartInfo("dotnet", RedirectStandardOutput = true)
    [ "tool"; "list"; "-g" ] |> List.iter psi.ArgumentList.Add
    use p = Process.Start psi
    let sortie = p.StandardOutput.ReadToEnd()
    p.WaitForExit()
    sortie.Split('\n') |> Array.map (fun l -> l.Split(' ').[0]) |> Set.ofArray

if Directory.Exists paquet then Directory.Delete(paquet, true)
if lancer [ "pack"; "-c"; "Release"; "-o"; paquet; "-nologo"; "-v"; "q" ] <> 0 then exit 1
let deja = installes ()
for ancien in [ "banque"; "bank" ] do
    if deja.Contains ancien then lancer [ "tool"; "uninstall"; "-g"; ancien ] |> ignore
let code = lancer [ "tool"; "install"; "-g"; "--add-source"; paquet; "bank" ]
if code = 0 then printfn "bank installée : bank help" else exit code
