/// bank play : la console du moteur de lecture (bank/lib/Player.fs). Les touches du terminal deviennent des
/// commandes du lecteur ; une erreur de lecture devient un message et un code de sortie.
module Play

open System
open Banque.Player

let run (racine: string) (partitions: string list) (opts: Map<string, string>) =
    let interactif = not Console.IsInputRedirected
    let lire () = if interactif && Console.KeyAvailable then Some(Touche(Console.ReadKey true)) else None
    try Banque.Player.run racine partitions opts interactif lire ignore
    with ErreurLecture(message, code) ->
        eprintfn "%s" message
        exit code
