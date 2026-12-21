/// Validation des morceaux depuis le dock. Elle s'écrit dans la banque de ce poste, celle qui est un dépôt git
/// (la copie du serveur n'en est pas un), comme bank validate ; puis l'œuvre est recopiée chez le cerveau, par
/// SSH, pour que le chat et la musique de fond la voient. Le commit dans la banque reste à faire à la main.
module TwitchOsc.Bank

open System
open System.IO
open Banque
open TwitchOsc.Config

/// Le commun des chemins : le nom d'une œuvre sans son dossier de statut (Satie/Gnossiennes/1).
let private sansStatut (oeuvre: string) =
    match oeuvre.IndexOf '/' with
    | i when i > 0 && (oeuvre.StartsWith "validated/" || oeuvre.StartsWith "to-validate/") -> oeuvre.Substring(i + 1)
    | _ -> oeuvre

/// Même titre que dans la liste du dock (Music.Bank) : sans l'œuvre qui le précède.
let private titreCourt (m: Doctor.Mouvement) =
    match m.Titre.LastIndexOf " — " with
    | i when i > 0 -> m.Titre.Substring(i + 3)
    | _ -> m.Titre

let private citer (s: string) = "'" + s.Replace("'", "'\\''") + "'"

type Service(config: Config, racine: string) =
    let verrou = obj ()

    /// Recopie une œuvre chez le cerveau, à la place que lui donne son statut. Peut être refaite sans risque.
    let copier (oeuvre: string) =
        let haut, reste = oeuvre.Split('/').[0], sansStatut oeuvre
        let autre = if haut = "validated" then "to-validate" else "validated"
        let parent (d: string) = d.Substring(0, d.LastIndexOf '/')
        let nouveau, ancien = haut + "/" + reste, autre + "/" + reste
        let deplacer =
            sprintf "cd %s && if [ -d %s ]; then if [ -e %s ]; then echo 'the work is in both folders' >&2; exit 1; fi; mkdir -p %s && mv %s %s && { rmdir -p %s 2>/dev/null; mkdir -p %s; }; else mkdir -p %s; fi"
                (citer config.Music.BrainBank) (citer ancien) (citer nouveau) (citer (parent nouveau))
                (citer ancien) (citer nouveau) (citer (parent ancien)) (citer autre) (citer nouveau)
        let verifier = function
            | 0, _, _ -> ()
            | _, _, erreurs -> failwithf "saved here, but not copied to the server (%s): click again to retry" (Relay.erreurDe erreurs)
        verifier (Relay.ssh config deplacer)
        // les mêmes fichiers que la copie de la banque (server/README.md) : jamais d'audio ni de git
        let exclus = [ ".git*"; ".DS_Store"; "*.wav"; "*.flac"; "*.sf2"; "*.ogg"; "*.doc" ] |> List.map (sprintf "--exclude=%s")
        verifier (
            Relay.executer "rsync"
                ([ "-rltc"; "--bwlimit=500"; "-e"; "ssh -x -o BatchMode=yes -o ConnectTimeout=10" ] @ exclus
                 @ [ Path.Combine(racine, oeuvre) + "/"; sprintf "%s:%s/%s/" config.RelaySsh config.Music.BrainBank nouveau ]))

    /// Valide (ou remet à valider) un mouvement désigné par son œuvre et son titre, tels que la liste les donne.
    /// Pas par son numéro : il pourrait différer entre ce poste et le cerveau.
    member _.Set(oeuvre: string, titre: string, valide: bool) =
        lock verrou (fun () ->
            let trouver () =
                Doctor.mouvementsDe racine
                |> List.filter (fun m -> sansStatut m.Oeuvre.Nom = sansStatut oeuvre && titreCourt m = titre)
            match trouver () with
            | [ m ] ->
                if valide && m.Statut <> "validated" then
                    match Validation.problemes racine [ m ] with
                    | [] -> ()
                    | graves -> failwithf "not validated: %s" (String.Join("; ", graves |> List.map (fun c -> c.Quoi)))
                Validation.appliquer racine (if valide then "validated" else "to-validate") [ m ] |> ignore
                if config.Music.Brain <> "" then
                    if config.RelaySsh = "" then failwith "saved here, but not copied to the server: RELAY_SSH is not set (osc/.env)"
                    copier (trouver ()).Head.Oeuvre.Nom
            | [] -> failwithf "%s is not in the bank of this machine" titre
            | _ -> failwithf "%s: several movements have this title, use bank validate" titre)

/// Le service, si la banque de ce poste est celle où l'on valide (un dépôt git) ; sinon None.
let start (config: Config) =
    try
        let racine = Lieux.racine (if config.Music.Bank = "" then None else Some config.Music.Bank)
        if Directory.Exists(Path.Combine(racine, ".git")) then Some(Service(config, racine)) else None
    with _ -> None
