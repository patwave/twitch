/// Appels directs à l'API Twitch Helix (sans SDK).
module TwitchOsc.Helix

open System
open System.Net.Http
open System.Text.Json

let private http = new HttpClient()

/// Token refusé (HTTP 401) : périmé ou révoqué, à renouveler.
exception Unauthorized of string

let normalizeToken (token: string) =
    if not (isNull token) && token.StartsWith "oauth:" then token.Substring 6 else token

let private appeler (methode: HttpMethod) (api: string) (clientId: string) (token: string) (path: string) (corps: string) =
    task {
        use req = new HttpRequestMessage(methode, Uri(Uri api, path))
        if corps <> "" then req.Content <- new StringContent(corps, Text.Encoding.UTF8, "application/json")
        req.Headers.Add("Client-Id", clientId)
        req.Headers.Add("Authorization", $"Bearer {normalizeToken token}")
        use! res = http.SendAsync req
        let! body = res.Content.ReadAsStringAsync()

        let doc =
            try
                Some(JsonDocument.Parse body)
            with _ ->
                None

        let message () =
            match doc with
            | Some d ->
                match d.RootElement.TryGetProperty "message" with
                | true, m -> m.GetString()
                | _ -> $"HTTP {int res.StatusCode}"
            | None -> $"HTTP {int res.StatusCode}"

        if int res.StatusCode = 401 then
            return raise (Unauthorized(message ()))
        elif not res.IsSuccessStatusCode || doc.IsNone then
            return failwith (message ())
        else
            return doc.Value.RootElement.Clone()
    }

let private getJson api clientId token path = appeler HttpMethod.Get api clientId token path ""

/// ID du broadcaster à partir de son login.
let getBroadcasterId api clientId token (login: string) =
    task {
        let! json = getJson api clientId token $"/helix/users?login={Uri.EscapeDataString login}"
        let data = json.GetProperty "data"

        if data.GetArrayLength() = 0 then
            return failwith "Broadcaster introuvable"
        else
            return data[0].GetProperty("id").GetString()
    }

/// ID du compte à qui appartient le token.
let getOwnId api clientId token =
    task {
        let! json = getJson api clientId token "/helix/users"
        let data = json.GetProperty "data"
        return if data.GetArrayLength() = 0 then failwith "Compte introuvable" else data[0].GetProperty("id").GetString()
    }

/// Abonnement EventSub livré par WebSocket, à la séance donnée.
let subscribe api clientId token (genre: string) (version: string) (condition: (string * string) list) (seance: string) =
    task {
        let corps =
            JsonSerializer.Serialize
                {| ``type`` = genre; version = version; condition = dict condition
                   transport = {| method = "websocket"; session_id = seance |} |}
        let! _ = appeler HttpMethod.Post api clientId token "/helix/eventsub/subscriptions" corps
        return ()
    }

/// Jeton d'application (client credentials) : lit ce qui est public, sans compte.
let getAppToken (idUrl: string) (clientId: string) (secret: string) =
    task {
        use form = new FormUrlEncodedContent(dict [ "client_id", clientId; "client_secret", secret; "grant_type", "client_credentials" ])
        use! res = http.PostAsync(Uri(Uri idUrl, "/oauth2/token"), form)
        let! body = res.Content.ReadAsStringAsync()
        if not res.IsSuccessStatusCode then return failwith $"application token refused (HTTP {int res.StatusCode})"
        else
            use doc = JsonDocument.Parse body
            return doc.RootElement.GetProperty("access_token").GetString()
    }

/// Viewers du stream en cours ; 0 hors direct.
let getViewers api clientId token (login: string) =
    task {
        let! json = getJson api clientId token $"/helix/streams?user_login={Uri.EscapeDataString login}"
        let data = json.GetProperty "data"
        return if data.GetArrayLength() = 0 then 0 else data[0].GetProperty("viewer_count").GetInt32()
    }

/// Tous les followers (pagination par 100). Scope requis : moderator:read:followers.
let getAllFollowers api clientId token (broadcasterId: string) =
    task {
        let list = ResizeArray<string * string>()
        let mutable cursor: string = null
        let mutable fini = false

        while not fini do
            let after =
                if isNull cursor then "" else $"&after={Uri.EscapeDataString cursor}"

            let! json =
                getJson api clientId token $"/helix/channels/followers?broadcaster_id={broadcasterId}&first=100{after}"

            for f in json.GetProperty("data").EnumerateArray() do
                let name =
                    match f.GetProperty("user_name").GetString() with
                    | null
                    | "" -> f.GetProperty("user_login").GetString()
                    | n -> n

                list.Add(f.GetProperty("user_id").GetString(), name)

            cursor <-
                match json.TryGetProperty "pagination" with
                | true, p ->
                    match p.TryGetProperty "cursor" with
                    | true, c -> c.GetString()
                    | _ -> null
                | _ -> null

            fini <- String.IsNullOrEmpty cursor

        return List.ofSeq list
    }
