/// Commande du relais du stream (relay/, sur le serveur) depuis le dock : savoir s'il diffuse, l'arrêter, le
/// relancer. Par SSH avec la clé de l'utilisateur (rien d'ouvert sur Internet) : `docker compose` dans RELAY_DIR.
/// Le relais diffuse en continu (direct, sinon son secours) ; l'arrêter met la chaîne hors ligne.
module TwitchOsc.Relay

open System
open System.Diagnostics
open TwitchOsc.Config

type State =
    { Configured: bool
      Broadcasting: bool option   // None : état inconnu (serveur injoignable)
      MusicDelayMs: int option    // part fixe du retard du son de Pd du serveur (MUSIC_DELAY_MS, réglable)
      Error: string }

/// Lance un programme ; rend (code, sortie, erreurs). Au plus 60 s.
let executer (programme: string) (arguments: string list) =
    let psi = ProcessStartInfo(programme, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false)
    for a in arguments do psi.ArgumentList.Add a
    use p = Process.Start psi
    let sortie = p.StandardOutput.ReadToEndAsync()
    let erreurs = p.StandardError.ReadToEndAsync()
    if not (p.WaitForExit 60000) then
        (try p.Kill true with _ -> ())
        124, "", "no answer from the relay server within 60 s"
    else
        p.ExitCode, sortie.Result.Trim(), erreurs.Result.Trim()

/// Lance une commande sur l'hôte du relais.
let ssh (config: Config) (commande: string) =
    // -x : sans renvoi X11 (sinon ssh attend xauth de XQuartz et ne lance jamais la commande) ;
    // BatchMode : jamais de question interactive
    executer "ssh" [ "-x"; "-o"; "BatchMode=yes"; "-o"; "ConnectTimeout=10"; config.RelaySsh; commande ]

let private dansLeDossier (config: Config) (commande: string) =
    sprintf "cd '%s' && %s" (config.RelayDir.Replace("'", "'\\''")) commande

/// Dernière ligne d'erreur utile (ssh préfixe ses avertissements de « ** »).
let erreurDe (erreurs: string) =
    erreurs.Split('\n')
    |> Array.map (fun l -> l.Trim())
    |> Array.filter (fun l -> l <> "" && not (l.StartsWith "**"))
    |> Array.tryLast
    |> Option.defaultValue "relay command failed"

type Service(config: Config) =
    let verrou = obj ()
    let mutable etat = { Configured = config.RelaySsh <> ""; Broadcasting = None; MusicDelayMs = None; Error = "" }

    let lireEtat () =
        if config.RelaySsh = "" then
            { Configured = false; Broadcasting = None; MusicDelayMs = None; Error = "RELAY_SSH is not set (osc/.env)" }
        else
            // le retard réglé : celui du fichier que relit le relais, sinon celui de son .env
            let commande =
                "docker compose ps --status running --quiet; "
                + "echo \"delay=$(cat state/music-delay-ms 2>/dev/null || sed -n 's/^MUSIC_DELAY_MS=//p' .env)\""
            match ssh config (dansLeDossier config commande) with
            | 0, sortie, _ ->
                let lignes = sortie.Split('\n') |> Array.map (fun l -> l.Trim()) |> Array.filter ((<>) "")
                let retard =
                    lignes |> Array.tryPick (fun l ->
                        if l.StartsWith "delay=" then (match Int32.TryParse(l.Substring 6) with | true, v -> Some v | _ -> Some 0) else None)
                let conteneurs = lignes |> Array.filter (fun l -> not (l.StartsWith "delay="))
                { Configured = true; Broadcasting = Some(conteneurs.Length > 0); MusicDelayMs = retard; Error = "" }
            | _, _, erreurs -> { Configured = true; Broadcasting = None; MusicDelayMs = None; Error = erreurDe erreurs }

    /// Relit l'état sur le serveur (quelques secondes : une connexion SSH).
    member _.Refresh() =
        let e = lireEtat ()
        lock verrou (fun () -> etat <- e)
        e

    member _.Current = lock verrou (fun () -> etat)

    /// Arrête (false) ou relance (true) le relais, puis relit son état.
    member this.Set(diffuser: bool) =
        if config.RelaySsh = "" then failwith "RELAY_SSH is not set (osc/.env)"
        // up -d plutôt que start : relance aussi un relais dont le conteneur a été supprimé (sans reconstruire)
        let commande = if diffuser then "docker compose up -d --no-build" else "docker compose stop"
        match ssh config (dansLeDossier config commande) with
        | 0, _, _ -> this.Refresh()
        | _, _, erreurs -> failwith (erreurDe erreurs)

    /// Règle la part fixe du retard du son de Pd (ms) : le relais relit ce fichier chaque seconde et la pose
    /// sans redémarrer (tout de suite en direct, au prochain retour au direct pendant le secours).
    member this.SetMusicDelay(ms: int) =
        if config.RelaySsh = "" then failwith "RELAY_SSH is not set (osc/.env)"
        if ms < 0 || ms > 30000 then failwith "music delay must be between 0 and 30000 ms"
        match ssh config (dansLeDossier config (sprintf "mkdir -p state && echo %d > state/music-delay-ms" ms)) with
        | 0, _, _ -> this.Refresh()
        | _, _, erreurs -> failwith (erreurDe erreurs)
