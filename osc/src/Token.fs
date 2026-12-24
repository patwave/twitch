/// Token Twitch du chat et des followers, tenu à jour par le serveur lui-même.
/// Un token d'accès dure environ 4 h : sans renouvellement, la première reconnexion au chat après ce délai est
/// refusée. La connexion par code (Device Code Grant Flow) convient à un serveur sans navigateur : il affiche un
/// code, à approuver depuis n'importe quel appareil, et reçoit un token d'accès et un token de renouvellement.
/// https://dev.twitch.tv/docs/authentication/getting-tokens-oauth/#device-code-grant-flow
/// https://dev.twitch.tv/docs/authentication/refresh-tokens/
/// Les deux tokens sont gardés dans CHAT_TOKEN_FILE (lisible par son seul propriétaire, jamais dans le dépôt).
/// Sans ce fichier, CHAT_OAUTH_TOKEN sert tel quel, sans renouvellement.
module TwitchOsc.Token

open System
open System.Collections.Generic
open System.IO
open System.Net.Http
open System.Text.Json
open System.Threading
open System.Threading.Tasks
open TwitchOsc.Config

let private scopes = "chat:read chat:edit moderator:read:followers channel:read:subscriptions channel:read:redemptions"

type private Tokens = { Access: string; Refresh: string }

/// Connexion en attente : le code à approuver, et la page où le faire.
type Pending = { Code: string; Url: string; Expires: DateTime }

type Service(config: Config) =
    let http = new HttpClient(BaseAddress = Uri config.Twitch.IdUrl, Timeout = TimeSpan.FromSeconds 15.0)
    let fichier = config.Chat.TokenFile
    // un seul renouvellement ou une seule connexion à la fois : le token de renouvellement peut changer à chaque usage
    let verrou = new SemaphoreSlim(1, 1)
    let mutable attente: Pending option = None
    let mutable erreur = ""
    let mutable connexions = 0
    let mutable peutEcrire = false
    let mutable voitAbonnements = false

    let mutable tokens =
        try
            use doc = JsonDocument.Parse(File.ReadAllText fichier)
            let lire (k: string) = doc.RootElement.GetProperty(k).GetString()
            { Access = lire "access_token"; Refresh = lire "refresh_token" }
        with
        | :? FileNotFoundException | :? DirectoryNotFoundException ->
            { Access = Helix.normalizeToken config.Chat.OAuthToken; Refresh = "" }
        | e ->
            eprintfn "Token du chat illisible (%s) : %s" fichier e.Message
            { Access = Helix.normalizeToken config.Chat.OAuthToken; Refresh = "" }

    // par un fichier voisin renommé : un arrêt en pleine écriture ne perd pas le token de renouvellement
    let garder (t: Tokens) =
        tokens <- t
        let chemin = Path.GetFullPath fichier
        Directory.CreateDirectory(Path.GetDirectoryName chemin) |> ignore
        let provisoire = chemin + ".tmp"
        File.Delete provisoire
        let options = FileStreamOptions(Mode = FileMode.CreateNew, Access = FileAccess.Write)
        if not (OperatingSystem.IsWindows()) then
            options.UnixCreateMode <- Nullable(UnixFileMode.UserRead ||| UnixFileMode.UserWrite)
        (use flux = new StreamWriter(provisoire, options)
         flux.Write(JsonSerializer.Serialize(dict [ "access_token", t.Access; "refresh_token", t.Refresh ])))
        File.Move(provisoire, chemin, true)

    /// Statut HTTP et corps JSON (Twitch répond en JSON, erreurs comprises).
    let poster (chemin: string) (champs: (string * string) list) =
        task {
            use form = new FormUrlEncodedContent([ for k, v in champs -> KeyValuePair(k, v) ])
            use! res = http.PostAsync(chemin, form)
            let! corps = res.Content.ReadAsStringAsync()
            let json = try JsonDocument.Parse(corps).RootElement with _ -> JsonDocument.Parse("{}").RootElement
            return int res.StatusCode, json
        }

    let texte (json: JsonElement) (cle: string) =
        match json.TryGetProperty cle with
        | true, v when v.ValueKind = JsonValueKind.String -> v.GetString()
        | _ -> ""

    let message statut json =
        match texte json "message" with
        | "" -> $"HTTP {statut}"
        | m -> m

    /// Compte à qui appartient un token, et s'il permet d'écrire dans le chat et de voir les abonnements (alertes) et les points de chaîne (thème).
    let compte (acces: string) =
        task {
            use req = new HttpRequestMessage(HttpMethod.Get, "/oauth2/validate")
            req.Headers.Add("Authorization", $"OAuth {acces}")
            use! res = http.SendAsync req
            let! corps = res.Content.ReadAsStringAsync()
            res.EnsureSuccessStatusCode() |> ignore
            let json = JsonDocument.Parse(corps).RootElement
            let droit (nom: string) =
                match json.TryGetProperty "scopes" with
                | true, s when s.ValueKind = JsonValueKind.Array ->
                    s.EnumerateArray() |> Seq.exists (fun x -> x.GetString() = nom)
                | _ -> false
            return texte json "login", droit "chat:edit", (droit "channel:read:subscriptions" && droit "channel:read:redemptions")
        }

    let attendu =
        (if config.Chat.Username <> "" then config.Chat.Username else config.Chat.Channel).ToLowerInvariant()

    /// Demande le token jusqu'à ce que le code soit approuvé, refusé ou périmé.
    let suivre (codeAppareil: string) (intervalle: int) (p: Pending) =
        task {
            let mutable encours = true
            while encours do
                do! Task.Delay(TimeSpan.FromSeconds(float intervalle))
                if DateTime.UtcNow > p.Expires then
                    erreur <- "the code expired, ask for a new one"
                    encours <- false
                else
                    try
                        let! statut, json =
                            poster "/oauth2/token"
                                [ "client_id", config.Twitch.ClientId
                                  "scopes", scopes
                                  "device_code", codeAppareil
                                  "grant_type", "urn:ietf:params:oauth:grant-type:device_code" ]
                        if statut = 200 then
                            encours <- false
                            let nouveau = { Access = texte json "access_token"; Refresh = texte json "refresh_token" }
                            // n'importe qui peut approuver un code : seul le compte du chat est accepté
                            let! qui, _, _ = compte nouveau.Access
                            if qui <> attendu then
                                erreur <- $"approved with the account {qui}, expected {attendu}"
                            else
                                do! verrou.WaitAsync()
                                try garder nouveau finally verrou.Release() |> ignore
                                erreur <- ""
                                connexions <- connexions + 1
                                printfn "Token du chat obtenu pour %s." qui
                        elif statut < 500 && texte json "message" <> "authorization_pending" then
                            encours <- false
                            erreur <- message statut json
                    with e ->
                        // coupure réseau : on redemande au prochain tour ; après l'approbation, il faut recommencer
                        if not encours then erreur <- (e.GetBaseException()).Message
            attente <- None
            if erreur <> "" then eprintfn "Connexion du chat à Twitch : %s" erreur
        }

    /// Token d'accès courant ("" : aucun).
    member _.Access = tokens.Access
    member _.Pending = attente
    member _.Error = erreur
    /// Nombre de connexions faites à la main : le chat se rouvre avec le nouveau token quand il change.
    member _.Logins = connexions
    /// Le token permet d'écrire dans le chat (chat:edit) ; vérifié par CheckRights.
    member _.CanWrite = peutEcrire
    /// Le token donne les alertes d'abonnement ; vérifié par CheckRights.
    member _.CanReadSubscriptions = voitAbonnements

    member _.CheckRights() =
        task {
            try
                let! _, ecrire, abonnements = compte tokens.Access
                peutEcrire <- ecrire
                voitAbonnements <- abonnements
            with _ -> ()   // token refusé ou panne : la connexion au chat le dira
        }

    /// Après un refus de Twitch : remplace le token refusé. false : il faut se connecter à la main (Login).
    /// Une panne réseau lève une exception, à réessayer plus tard.
    member _.Renew(refuse: string) =
        task {
            do! verrou.WaitAsync()
            try
                if tokens.Access <> refuse then
                    return tokens.Access <> ""   // déjà remplacé entre-temps
                elif tokens.Refresh = "" then
                    return false
                else
                    let! statut, json =
                        poster "/oauth2/token"
                            [ "client_id", config.Twitch.ClientId
                              "client_secret", config.Twitch.ClientSecret
                              "grant_type", "refresh_token"
                              "refresh_token", tokens.Refresh ]
                    if statut = 200 then
                        let suivant = texte json "refresh_token"
                        garder { Access = texte json "access_token"
                                 Refresh = (if suivant <> "" then suivant else tokens.Refresh) }
                        erreur <- ""
                        printfn "Token du chat renouvelé."
                        return true
                    elif statut >= 500 || statut = 429 then
                        return failwithf "renouvellement du token : %s" (message statut json)
                    else
                        erreur <- message statut json
                        return false
            finally
                verrou.Release() |> ignore
        }

    /// Commence une connexion et rend le code à approuver (le même tant qu'il attend).
    member _.Login() =
        task {
            do! verrou.WaitAsync()
            try
                match attente with
                | Some p -> return p
                | None ->
                    if config.Twitch.ClientId = "" then failwith "TWITCH_CLIENT_ID is missing"
                    let! statut, json = poster "/oauth2/device" [ "client_id", config.Twitch.ClientId; "scopes", scopes ]
                    if statut <> 200 then failwith (message statut json)
                    let p =
                        { Code = texte json "user_code"
                          Url = texte json "verification_uri"
                          Expires = DateTime.UtcNow.AddSeconds(json.GetProperty("expires_in").GetDouble()) }
                    erreur <- ""
                    attente <- Some p
                    suivre (texte json "device_code") (max 1 (json.GetProperty("interval").GetInt32())) p |> ignore
                    return p
            finally
                verrou.Release() |> ignore
        }
