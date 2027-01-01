/// Mettre un morceau de côté, ou le reprendre, depuis le dock. Cela s'écrit dans la banque de ce poste, celle qui est un dépôt git
/// (la copie du serveur n'en est pas un), comme bank hold ; puis l'œuvre est recopiée chez le cerveau, par SSH, pour que le chat et la
/// musique de fond le voient. Le commit dans la banque reste à faire à la main.
module TwitchOsc.Bank

open System
open System.IO
open Banque
open TwitchOsc.Config

/// Même titre que dans la liste du dock (Music.Bank) : sans l'œuvre qui le précède.
let private titreCourt (m: Doctor.Mouvement) =
    match m.Titre.LastIndexOf " — " with
    | i when i > 0 -> m.Titre.Substring(i + 3)
    | _ -> m.Titre

let private citer (s: string) = "'" + s.Replace("'", "'\\''") + "'"

type Service(config: Config, racine: string) =
    let verrou = obj ()

    /// Recopie une œuvre chez le cerveau. Peut être refaite sans risque.
    let copier (oeuvre: string) =
        let verifier = function
            | 0, _, _ -> ()
            | _, _, erreurs -> failwithf "saved here, but not copied to the server (%s): click again to retry" (Relay.erreurDe erreurs)
        verifier (Relay.ssh config (sprintf "cd %s && mkdir -p %s" (citer config.Music.BrainBank) (citer oeuvre)))
        // les mêmes fichiers que la copie de la banque (server/README.md) : jamais d'audio ni de git
        let exclus = [ ".git*"; ".DS_Store"; "*.wav"; "*.flac"; "*.sf2"; "*.ogg"; "*.doc" ] |> List.map (sprintf "--exclude=%s")
        verifier (
            Relay.executer "rsync"
                ([ "-rltc"; "--bwlimit=500"; "-e"; "ssh -x -o BatchMode=yes -o ConnectTimeout=10" ] @ exclus
                 @ [ Path.Combine(racine, oeuvre) + "/"; sprintf "%s:%s/%s/" config.RelaySsh config.Music.BrainBank oeuvre ]))

    /// Met de côté (ou reprend) un mouvement désigné par son œuvre et son titre, tels que la liste les donne.
    /// Pas par son numéro : il pourrait différer entre ce poste et le cerveau.
    member _.Hold(oeuvre: string, titre: string, deCote: bool) =
        lock verrou (fun () ->
            let trouves =
                Doctor.mouvementsDe racine
                |> List.filter (fun m -> Lieux.sansHaut m.Oeuvre.Nom = Lieux.sansHaut oeuvre && titreCourt m = titre)
            match trouves with
            | [ m ] ->
                Hold.appliquer deCote [ m ] |> ignore
                if config.Music.Brain <> "" then
                    if config.RelaySsh = "" then failwith "saved here, but not copied to the server: RELAY_SSH is not set (osc/.env)"
                    copier m.Oeuvre.Nom
            | [] -> failwithf "%s is not in the bank of this machine" titre
            | _ -> failwithf "%s: several movements have this title, use bank hold" titre)

/// Le service, si la banque de ce poste est celle où l'on travaille (un dépôt git) ; sinon None.
let start (config: Config) =
    try
        let racine = Lieux.racine (if config.Music.Bank = "" then None else Some config.Music.Bank)
        if Directory.Exists(Path.Combine(racine, ".git")) then Some(Service(config, racine)) else None
    with _ -> None
