/// Alertes de la page de présentation (wwwroot/stage.html) : follow, abonnement, raid, don.
/// - Twitch : EventSub par WebSocket, une connexion sortante (rien à ouvrir à Internet), avec le token du chat (Token.fs).
///   https://dev.twitch.tv/docs/eventsub/handling-websocket-events/
/// - Ko-fi : la page des spectateurs reçoit son webhook (Page.fs, /api/kofi) quand KOFI_TOKEN est donné.
/// Une alerte porte un nom et, pour un raid ou des abonnements offerts, un nombre ; jamais de montant ni de message.
module TwitchOsc.Alerts

open System
open System.Collections.Generic
open System.IO
open System.Net.WebSockets
open System.Security.Cryptography
open System.Text
open System.Text.Json
open System.Threading
open System.Threading.Tasks
open TwitchOsc.Config

/// Kind : follow, subscribe, gift, raid, tip. Name vide : personne à nommer. Count : spectateurs d'un raid, abonnements offerts ou mois.
/// Id croît toujours, même après un redémarrage du serveur (des millisecondes) : la page demande ce qui suit le dernier vu.
type Alert = { Id: int64; Kind: string; Name: string; Count: int }

let kinds = [ "follow"; "subscribe"; "gift"; "raid"; "tip" ]

/// Un nom affichable : ni caractères de contrôle ou de mise en page, ni longueur sans fin.
let private propre (nom: string) =
    if isNull nom then ""
    else
        let garde = nom |> String.filter (fun c ->
            match Char.GetUnicodeCategory c with
            | Globalization.UnicodeCategory.Control | Globalization.UnicodeCategory.Format | Globalization.UnicodeCategory.PrivateUse
            | Globalization.UnicodeCategory.LineSeparator | Globalization.UnicodeCategory.ParagraphSeparator
            | Globalization.UnicodeCategory.NonSpacingMark | Globalization.UnicodeCategory.EnclosingMark -> false
            | _ -> true)
        let n = Globalization.StringInfo(garde.Normalize(NormalizationForm.FormC).Trim())
        if n.LengthInTextElements > 40 then n.SubstringByTextElements(0, 40) + "…" else n.String

type Hub() =
    let verrou = obj ()
    let recentes = Queue<Alert>()
    let suivis = Dictionary<string, DateTime>()   // qui a suivi depuis un jour : se désabonner et recommencer ne relance pas l'alerte
    let mutable dernier = 0L

    member _.Add(genre: string, nom: string, nombre: int) =
        lock verrou (fun () ->
            let nom, t = propre nom, DateTime.UtcNow
            for e in List.ofSeq suivis do if t - e.Value > TimeSpan.FromDays 1.0 then suivis.Remove e.Key |> ignore
            if genre <> "follow" || (suivis.Count < 5000 && suivis.TryAdd(nom, t)) then
                dernier <- max (dernier + 1L) (DateTimeOffset(t).ToUnixTimeMilliseconds())
                recentes.Enqueue { Id = dernier; Kind = genre; Name = nom; Count = max 0 nombre }
                while recentes.Count > 100 do recentes.Dequeue() |> ignore)

    /// Essai depuis le dock : hors de la mémoire des follows, il se répète autant qu'on veut.
    member this.Test(genre: string) =
        if not (List.contains genre kinds) then failwithf "unknown alert: %s" genre
        if genre = "follow" then lock verrou (fun () -> suivis.Remove "Essai" |> ignore)
        this.Add(genre, "Essai", (match genre with "raid" -> 12 | "gift" -> 5 | _ -> 0))

    /// Les alertes d'après `id`, vieilles de deux minutes au plus : une page rouverte ne rejoue pas la soirée.
    member _.Since(id: int64) =
        let limite = DateTimeOffset.UtcNow.AddMinutes(-2.0).ToUnixTimeMilliseconds()
        lock verrou (fun () -> recentes |> Seq.filter (fun a -> a.Id > id && a.Id > limite) |> List.ofSeq)
    member _.Last = lock verrou (fun () -> dernier)

/// L'alerte d'un événement EventSub : genre, nom, nombre.
let deEvent (genre: string) (e: JsonElement) : (string * string * int) option =
    let texte (k: string) = match e.TryGetProperty k with | true, v when v.ValueKind = JsonValueKind.String -> v.GetString() | _ -> ""
    let nombre (k: string) = match e.TryGetProperty k with | true, v when v.ValueKind = JsonValueKind.Number -> (match v.TryGetInt32() with | true, n -> n | _ -> 0) | _ -> 0
    let vrai (k: string) = match e.TryGetProperty k with | true, v -> v.ValueKind = JsonValueKind.True | _ -> false
    match genre with
    | "channel.follow" -> Some("follow", texte "user_name", 0)
    // un abonnement offert arrive aussi un par un : l'alerte est celle de qui offre
    | "channel.subscribe" when vrai "is_gift" -> None
    | "channel.subscribe" -> Some("subscribe", texte "user_name", 0)
    | "channel.subscription.message" -> Some("subscribe", texte "user_name", nombre "cumulative_months")
    | "channel.subscription.gift" -> Some("gift", (if vrai "is_anonymous" then "" else texte "user_name"), nombre "total")
    | "channel.raid" -> Some("raid", texte "from_broadcaster_user_name", nombre "viewers")
    | _ -> None

/// Récompense des points de chaîne qui change les couleurs : la chaîne la crée sur Twitch, le mot « thème » dans son titre suffit
/// (« Thème clair » ou « Thème sombre » en choisit un, sinon il s'inverse). Rend le thème à mettre.
let themeDemande (actuel: string) (e: JsonElement) : string option =
    let titre =
        match e.TryGetProperty "reward" with
        | true, r when r.ValueKind = JsonValueKind.Object -> (match r.TryGetProperty "title" with | true, t when t.ValueKind = JsonValueKind.String -> t.GetString() | _ -> "")
        | _ -> ""
    let simple = titre.Normalize(NormalizationForm.FormD) |> String.filter (fun c -> Char.GetUnicodeCategory c <> Globalization.UnicodeCategory.NonSpacingMark)
    let dit (mot: string) = simple.Contains(mot, StringComparison.OrdinalIgnoreCase)
    if not (dit "theme") then None
    elif dit "clair" then Some "light"
    elif dit "sombre" then Some "dark"
    else Some(if actuel = "dark" then "light" else "dark")

/// Points de chaîne échangés contre une récompense.
let recompense = "channel.channel_points_custom_reward_redemption.add"

/// Webhook de Ko-fi : un formulaire dont le champ data est du JSON. Rend le nom à montrer ("" : don privé) et l'identifiant du message,
/// ou None si le jeton n'est pas le bon. Montant, message et adresse du donateur ne sont ni gardés ni écrits au journal.
let lireKofi (jeton: string) (data: string) : (string * string) option =
    use doc = JsonDocument.Parse data
    let r = doc.RootElement
    let texte (k: string) = match r.TryGetProperty k with | true, v when v.ValueKind = JsonValueKind.String -> v.GetString() | _ -> ""
    let recu, bon = Encoding.UTF8.GetBytes(texte "verification_token"), Encoding.UTF8.GetBytes jeton
    if jeton = "" || not (CryptographicOperations.FixedTimeEquals(ReadOnlySpan recu, ReadOnlySpan bon)) then None
    else
        let publique = match r.TryGetProperty "is_public" with | true, v -> v.ValueKind = JsonValueKind.True | _ -> false
        Some((if publique then texte "from_name" else ""), texte "message_id")

let private taille = 1 <<< 20

/// Un message texte entier ; None quand la connexion est fermée.
let private recevoir (ws: ClientWebSocket) (fin: CancellationToken) =
    task {
        use m = new MemoryStream()
        let tampon = Array.zeroCreate<byte> 8192
        let mutable encore, ferme = true, false
        while encore do
            let! r = ws.ReceiveAsync(ArraySegment tampon, fin)
            if r.MessageType = WebSocketMessageType.Close then
                encore <- false
                ferme <- true
            else
                m.Write(tampon, 0, r.Count)
                if m.Length > int64 taille then failwith "message trop long"
                encore <- not r.EndOfMessage
        return if ferme then None else Some(JsonDocument.Parse(m.ToArray()).RootElement.Clone())
    }

/// Écoute EventSub tant que le serveur tourne. `recu` : type d'abonnement et événement.
let ecouter (config: Config) (tokens: Token.Service) (recu: string -> JsonElement -> unit) (fin: CancellationToken) =
    let genreDe (m: JsonElement) = m.GetProperty("metadata").GetProperty("message_type").GetString()
    let vus = Queue<string>()   // un même message peut arriver deux fois
    let nouveau (id: string) =
        if vus.Contains id then false
        else
            vus.Enqueue id
            if vus.Count > 200 then vus.Dequeue() |> ignore
            true

    /// Ouvre une connexion et attend l'accueil : la connexion, la séance, et le silence permis.
    let ouvrir (url: string) =
        task {
            let ws = new ClientWebSocket()
            try
                use delai = CancellationTokenSource.CreateLinkedTokenSource fin
                delai.CancelAfter(TimeSpan.FromSeconds 20.0)
                do! ws.ConnectAsync(Uri url, delai.Token)
                match! recevoir ws delai.Token with
                | Some m when genreDe m = "session_welcome" ->
                    let s = m.GetProperty("payload").GetProperty "session"
                    let silence = match s.TryGetProperty "keepalive_timeout_seconds" with | true, v when v.ValueKind = JsonValueKind.Number -> v.GetInt32() | _ -> 10
                    return ws, s.GetProperty("id").GetString(), silence
                | _ -> return failwith "pas d'accueil"
            with e ->
                ws.Dispose()
                return raise e
        }

    let abonner (seance: string) (chaine: string) (moi: string) =
        task {
            let mutable reussis = 0
            let voulus =
                [ "channel.follow", "2", [ "broadcaster_user_id", chaine; "moderator_user_id", moi ]
                  "channel.raid", "1", [ "to_broadcaster_user_id", chaine ]
                  "channel.subscribe", "1", [ "broadcaster_user_id", chaine ]
                  "channel.subscription.message", "1", [ "broadcaster_user_id", chaine ]
                  "channel.subscription.gift", "1", [ "broadcaster_user_id", chaine ]
                  recompense, "1", [ "broadcaster_user_id", chaine ] ]
            for genre, version, condition in voulus do
                try
                    do! Helix.subscribe config.Twitch.ApiUrl config.Twitch.ClientId tokens.Access genre version condition seance
                    reussis <- reussis + 1
                with
                | Helix.Unauthorized _ as e -> raise e
                // abonnements et points de chaîne demandent un droit de plus : se reconnecter depuis le dock le donne. Les points
                // n'existent que pour une chaîne affiliée ou partenaire.
                | e -> eprintfn "Alertes : %s refusé (%s)" genre e.Message
            printfn "Alertes : %d abonnements EventSub sur %d." reussis voulus.Length
            if reussis = 0 then failwith "aucun abonnement EventSub accepté"
        }

    task {
        let mutable attente = 5
        while not fin.IsCancellationRequested do
            try
                if tokens.Access = "" || config.Chat.Channel = "" then
                    do! Task.Delay(5000, fin)
                else
                    let connexions, token = tokens.Logins, tokens.Access
                    try
                        // les comptes d'abord : dix secondes seulement séparent l'accueil du premier abonnement
                        let! chaine = Helix.getBroadcasterId config.Twitch.ApiUrl config.Twitch.ClientId token config.Chat.Channel
                        let! moi = Helix.getOwnId config.Twitch.ApiUrl config.Twitch.ClientId token
                        let! ouverte = ouvrir config.Twitch.EventSubUrl
                        let mutable ws, seance, silence = ouverte
                        try
                            do! abonner seance chaine moi
                            attente <- 5
                            let mutable encore = true
                            // une connexion refaite dans le dock apporte de nouveaux droits : on recommence avec
                            while encore && tokens.Logins = connexions do
                                use delai = CancellationTokenSource.CreateLinkedTokenSource fin
                                delai.CancelAfter(TimeSpan.FromSeconds(float silence + 10.0))
                                match! recevoir ws delai.Token with
                                | None -> encore <- false
                                | Some m ->
                                    match genreDe m with
                                    | "notification" when nouveau (m.GetProperty("metadata").GetProperty("message_id").GetString()) ->
                                        let p = m.GetProperty "payload"
                                        let genre = p.GetProperty("subscription").GetProperty("type").GetString()
                                        try recu genre (p.GetProperty "event")
                                        with e -> eprintfn "Alertes : %s illisible (%s)" genre e.Message
                                    | "session_reconnect" ->
                                        // les abonnements suivent ; l'ancienne connexion ne se ferme qu'après l'accueil de la nouvelle
                                        let! suite = ouvrir (m.GetProperty("payload").GetProperty("session").GetProperty("reconnect_url").GetString())
                                        let (w, s, d) = suite
                                        ws.Dispose()
                                        ws <- w
                                        seance <- s
                                        silence <- d
                                    | "revocation" -> eprintfn "Alertes : abonnement EventSub révoqué"
                                    | _ -> ()
                        finally ws.Dispose()
                    with Helix.Unauthorized m ->
                        let! renouvele = tokens.Renew token
                        if not renouvele then failwithf "token refusé (%s)" m
            with e ->
                if not fin.IsCancellationRequested then
                    eprintfn "Alertes : %s ; nouvel essai dans %d s" (e.GetBaseException().Message) attente
                    try do! Task.Delay(attente * 1000, fin) with _ -> ()
                    attente <- min 300 (attente * 2)
    } |> ignore
