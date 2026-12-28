/// Source unique des variables d'environnement (charge .env s'il existe).
module TwitchOsc.Config

open System
open System.IO

type TwitchConfig =
    { ClientId: string
      ClientSecret: string
      WebhookSecret: string
      OAuthRedirectUri: string
      /// Serveurs de Twitch (TWITCH_ID_URL, TWITCH_API_URL, TWITCH_EVENTSUB_URL) : à ne changer que pour un essai contre un faux Twitch
      IdUrl: string
      ApiUrl: string
      EventSubUrl: string }

type ChatConfig =
    { Enabled: bool
      Channel: string
      Username: string
      OAuthToken: string
      /// Tokens obtenus et renouvelés par le serveur (CHAT_TOKEN_FILE, défaut state/chat-token.json) ; voir Token.fs
      TokenFile: string
      CommandPrefix: string }

/// Musique : la banque (BANK, sinon trouvée comme par bank : dépôt voisin stream-midi), le port où Pd
/// répond, le port de la vue de partition, et si les partitions manquantes se gravent (ENGRAVE, true par défaut).
type MusicConfig =
    { Bank: string
      PdReplyPort: int
      ScorePort: int
      Engrave: bool
      /// Silence après une erreur de lecture, avant le mouvement suivant (SILENCE_SECONDS, défaut 10)
      SilenceSeconds: int
      /// Respiration entre deux morceaux, de la dernière note au départ du suivant (MUSIC_GAP_MS, défaut 5000)
      GapMs: int
      /// Musique de fond lancée au démarrage du serveur (MUSIC_AUTOSTART, true par défaut)
      Autostart: bool
      /// Séance avec un cerveau distant (MUSIC_BRAIN, ex. ws://127.0.0.1:3100/api/music/session) : ce serveur
      /// devient suiveur, il joue ce que le cerveau joue, à la même mesure, et lui renvoie les commandes du dock.
      /// Vide : ce serveur est lui-même le cerveau (et accueille des suiveurs).
      Brain: string
      /// Tunnel SSH vers le cerveau, ouvert et rouvert par le suiveur (MUSIC_TUNNEL, ex. 3100:127.0.0.1:3000,
      /// argument de ssh -L, vers l'hôte RELAY_SSH). Vide : pas de tunnel.
      Tunnel: string
      /// Dossier de la copie de la banque chez le cerveau (sur l'hôte RELAY_SSH), où le dock recopie une validation.
      BrainBank: string
      /// Cerveau : attente maximale des suiveurs avant un départ commun (MUSIC_SYNC_WAIT, secondes, défaut 5)
      SyncWait: int
      /// Observateur du serveur (MUSIC_MONITOR=true, sur Oracle) : charge du processeur et décrochages du son,
      /// pour le dock
      Monitor: bool }

/// Page des spectateurs (Page.fs), ouverte à Internet. Listen (PAGE_LISTEN) : unix:<chemin> derrière Caddy, 127.0.0.1:<port> pour un essai,
/// vide : pas de page. Host (PAGE_HOST) : son nom public ; vide pour un essai sans HTTPS.
type PageConfig = { Listen: string; Host: string }

type Config =
    { Twitch: TwitchConfig
      Page: PageConfig
      /// Où ce serveur garde les arrangements et le suivi du chat (STATE_DIR) ; sur Oracle, le dossier du programme est en lecture seule
      StateDir: string
      /// Arrangements à télécharger dans la page des spectateurs (DOWNLOADS=true, Recordings.fs) ; demande BANK_VST (plugins libres seulement, ou false)
      Downloads: bool
      /// Jeton de vérification du webhook de Ko-fi (KOFI_TOKEN), reçu par la page des spectateurs ; vide : pas d'alerte de don
      KofiToken: string
      Port: int
      OscHost: string
      OscPort: int
      Chat: ChatConfig
      Music: MusicConfig
      /// Relais du stream (relay/, sur le serveur) : hôte SSH (RELAY_SSH, ex. opc@1.2.3.4 ; vide = pas de commande)
      /// et dossier du relais sur cet hôte (RELAY_DIR, défaut relay).
      RelaySsh: string
      RelayDir: string }

/// Charge un fichier .env : KEY=VALUE, lignes # ignorées, guillemets retirés.
/// Comme dotenv, une variable déjà définie dans l'environnement n'est pas écrasée.
let loadDotEnv (path: string) =
    if File.Exists path then
        for line in File.ReadAllLines path do
            let line = line.Trim()
            if line <> "" && not (line.StartsWith "#") then
                match line.IndexOf '=' with
                | i when i > 0 ->
                    let key = line.Substring(0, i).Trim()
                    let mutable value = line.Substring(i + 1).Trim()
                    if value.Length >= 2
                       && ((value.StartsWith "\"" && value.EndsWith "\"")
                           || (value.StartsWith "'" && value.EndsWith "'")) then
                        value <- value.Substring(1, value.Length - 2)
                    if isNull (Environment.GetEnvironmentVariable key) then
                        Environment.SetEnvironmentVariable(key, value)
                | _ -> ()

let private env name fallback =
    match Environment.GetEnvironmentVariable name with
    | null
    | "" -> fallback
    | v -> v

let private envInt name fallback =
    match Int32.TryParse(env name "") with
    | true, v -> v
    | _ -> fallback

let load () : Config =
    loadDotEnv (Path.Combine(Directory.GetCurrentDirectory(), ".env"))

    { Twitch =
        { ClientId = env "TWITCH_CLIENT_ID" ""
          ClientSecret = env "TWITCH_CLIENT_SECRET" ""
          WebhookSecret = env "TWITCH_WEBHOOK_SECRET" ""
          OAuthRedirectUri = env "OAUTH_REDIRECT_URI" "http://localhost:3000/oauth/callback"
          IdUrl = env "TWITCH_ID_URL" "https://id.twitch.tv"
          ApiUrl = env "TWITCH_API_URL" "https://api.twitch.tv"
          EventSubUrl = env "TWITCH_EVENTSUB_URL" "wss://eventsub.wss.twitch.tv/ws" }
      StateDir = env "STATE_DIR" "state"
      Downloads = env "DOWNLOADS" "" = "true"
      KofiToken = env "KOFI_TOKEN" ""
      Page = { Listen = env "PAGE_LISTEN" ""; Host = env "PAGE_HOST" "" }
      Port = envInt "PORT" 3000
      OscHost = env "OSC_HOST" "127.0.0.1"
      OscPort = envInt "OSC_PORT" 9000
      Chat =
        { Enabled = env "CHAT_ENABLED" "" = "true"
          Channel = (env "CHAT_CHANNEL" "").ToLowerInvariant().TrimStart('#')
          Username = env "CHAT_USERNAME" ""
          OAuthToken = env "CHAT_OAUTH_TOKEN" ""
          TokenFile = env "CHAT_TOKEN_FILE" (Path.Combine("state", "chat-token.json"))
          CommandPrefix = env "CHAT_COMMAND_PREFIX" "!" }
      Music =
        { Bank = env "BANK" ""
          PdReplyPort = envInt "PD_REPLY_PORT" 9011
          ScorePort = envInt "SCORE_PORT" 9180
          Engrave = env "ENGRAVE" "true" <> "false"
          SilenceSeconds = envInt "SILENCE_SECONDS" 10
          GapMs = envInt "MUSIC_GAP_MS" 5000
          Autostart = env "MUSIC_AUTOSTART" "true" <> "false"
          Brain = env "MUSIC_BRAIN" ""
          Tunnel = env "MUSIC_TUNNEL" ""
          BrainBank = env "MUSIC_BRAIN_BANK" "stream-midi"
          SyncWait = envInt "MUSIC_SYNC_WAIT" 5
          Monitor = env "MUSIC_MONITOR" "" = "true" }
      RelaySsh = env "RELAY_SSH" ""
      RelayDir = env "RELAY_DIR" "relay" }
