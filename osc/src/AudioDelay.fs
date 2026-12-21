/// Tampon audio du Pd de ce poste (« Delay » de ses réglages audio), réglé dans le dock. Un seul réglage pour
/// deux usages : le script OBS (obs/scripts/music-server.lua) ouvre Pd avec (-audiobuf), et la partition est
/// retardée d'autant que le son. Il tient dans un fichier (state/audio-delay-ms, un nombre), que le script lit.
/// Pd ne le prend qu'à son ouverture : la partition suit la valeur du Pd qui tourne, pas celle demandée.
module TwitchOsc.AudioDelay

open System
open System.Diagnostics
open System.IO
open System.Text.RegularExpressions
open System.Threading

let private fichier = Path.Combine("state", "audio-delay-ms")

/// Valeur demandée ; None : jamais réglée (Pd garde ses propres réglages).
let demande () =
    try
        match Int32.TryParse((File.ReadAllText fichier).Trim()) with
        | true, ms -> Some ms
        | _ -> None
    with _ -> None

/// Valeur avec laquelle Pd a été ouvert, lue sur sa ligne de commande ; None : pas de Pd, ou ouvert sans elle.
let applique () =
    try
        let psi = ProcessStartInfo("ps", RedirectStandardOutput = true, UseShellExecute = false)
        for a in [ "-axww"; "-o"; "args=" ] do psi.ArgumentList.Add a
        use p = Process.Start psi
        let lignes = p.StandardOutput.ReadToEnd().Split '\n'
        p.WaitForExit()
        lignes
        |> Array.tryPick (fun l ->
            // le moteur (…/bin/pd), pas son interface, et pas un Pd de test sans son
            let m = Regex.Match(l, @"/pd .*-audiobuf (\d+)")
            if m.Success && not (l.Contains "-noaudio") then Some(int m.Groups[1].Value) else None)
    with _ -> None

let mutable private courant: int option = None

let etat () = {| ms = Option.toNullable (demande ()); applied = Option.toNullable courant |}

let regler (ms: int) =
    if ms < 10 || ms > 2000 then failwith "audio delay: 10 to 2000 ms"
    Directory.CreateDirectory "state" |> ignore
    File.WriteAllText(fichier, string ms)

/// Tient la partition au retard du son. Pd ouvert à la main : on suppose que ses réglages valent la valeur demandée.
let demarrer () =
    let t =
        Thread((fun () ->
            while true do
                courant <- applique ()
                Banque.Player.retardVue <- courant |> Option.orElse (demande ()) |> Option.defaultValue 0
                Thread.Sleep 3000), IsBackground = true, Name = "audio-delay")
    t.Start()
