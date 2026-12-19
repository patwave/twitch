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
      Error: string }

/// Lance une commande sur l'hôte du relais ; rend (code, sortie, erreurs). Au plus 60 s.
let private ssh (config: Config) (commande: string) =
    // -x : sans renvoi X11 (sinon ssh attend xauth de XQuartz et ne lance jamais la commande) ;
    // BatchMode : jamais de question interactive
    let psi = ProcessStartInfo("ssh", RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false)
    for a in [ "-x"; "-o"; "BatchMode=yes"; "-o"; "ConnectTimeout=10"; config.RelaySsh; commande ] do psi.ArgumentList.Add a
    use p = Process.Start psi
    let sortie = p.StandardOutput.ReadToEndAsync()
    let erreurs = p.StandardError.ReadToEndAsync()
    if not (p.WaitForExit 60000) then
        (try p.Kill true with _ -> ())
        124, "", "no answer from the relay server within 60 s"
    else
        p.ExitCode, sortie.Result.Trim(), erreurs.Result.Trim()

let private dansLeDossier (config: Config) (commande: string) =
    sprintf "cd '%s' && %s" (config.RelayDir.Replace("'", "'\\''")) commande

/// Dernière ligne d'erreur utile (ssh préfixe ses avertissements de « ** »).
let private erreurDe (erreurs: string) =
    erreurs.Split('\n')
    |> Array.map (fun l -> l.Trim())
    |> Array.filter (fun l -> l <> "" && not (l.StartsWith "**"))
    |> Array.tryLast
    |> Option.defaultValue "relay command failed"

type Service(config: Config) =
    let verrou = obj ()
    let mutable etat = { Configured = config.RelaySsh <> ""; Broadcasting = None; Error = "" }

    let lireEtat () =
        if config.RelaySsh = "" then
            { Configured = false; Broadcasting = None; Error = "RELAY_SSH is not set (osc/.env)" }
        else
            match ssh config (dansLeDossier config "docker compose ps --status running --quiet") with
            | 0, sortie, _ -> { Configured = true; Broadcasting = Some(sortie <> ""); Error = "" }
            | _, _, erreurs -> { Configured = true; Broadcasting = None; Error = erreurDe erreurs }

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
