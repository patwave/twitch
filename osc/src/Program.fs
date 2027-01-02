/// Serveur HTTP : webhook EventSub, API followers, OAuth, page locale.
module TwitchOsc.Program

open System
open System.IO
open System.Text.Json
open System.Threading.Tasks
open Microsoft.AspNetCore.Builder
open Microsoft.AspNetCore.Hosting
open Microsoft.AspNetCore.Http
open Microsoft.Extensions.DependencyInjection
open Microsoft.Extensions.Hosting
open Microsoft.Extensions.Logging
open TwitchOsc.Config

let private header (ctx: HttpContext) (name: string) = string ctx.Request.Headers[name]

let private html (ctx: HttpContext) (body: string) =
    ctx.Response.ContentType <- "text/html; charset=utf-8"
    ctx.Response.WriteAsync body

/// POST /webhooks/twitch : signature, handshake, notifications → OSC.
let private webhook (config: Config) (osc: Osc.Sender) (ctx: HttpContext) : Task =
    task {
        use ms = new MemoryStream()
        do! ctx.Request.Body.CopyToAsync ms
        let raw = ms.ToArray()

        let signed =
            Signature.verify
                config.Twitch.WebhookSecret
                (header ctx "Twitch-Eventsub-Message-Id")
                (header ctx "Twitch-Eventsub-Message-Timestamp")
                raw
                (header ctx "Twitch-Eventsub-Message-Signature")

        if not signed then
            ctx.Response.StatusCode <- 403
            do! ctx.Response.WriteAsync "Invalid signature"
        else
            use doc = JsonDocument.Parse raw
            let root = doc.RootElement

            match header ctx "Twitch-Eventsub-Message-Type" with
            | "webhook_callback_verification" ->
                ctx.Response.ContentType <- "text/plain"
                do! ctx.Response.WriteAsync(root.GetProperty("challenge").GetString())
            | "notification" ->
                let subType = root.GetProperty("subscription").GetProperty("type").GetString()
                let event = Events.parse subType (root.GetProperty "event")
                osc.Send(Events.toOsc event)

                match event with
                | Events.Follow(id, name) -> Followers.add id name
                | _ -> ()

                ctx.Response.StatusCode <- 204
            | "revocation" ->
                let sub = root.GetProperty "subscription"
                eprintfn "Abonnement EventSub révoqué : %s (%s)" (sub.GetProperty("type").GetString()) (sub.GetProperty("status").GetString())
                ctx.Response.StatusCode <- 204
            | _ -> ctx.Response.StatusCode <- 204
    }

let private refreshFollowers (config: Config) (tokens: Token.Service) (ctx: HttpContext) : Task =
    task {
        try
            let! count = Followers.refreshFromHelix config tokens
            do! ctx.Response.WriteAsJsonAsync {| count = count |}
        with ex ->
            eprintfn "Rafraîchissement followers : %s" ex.Message
            ctx.Response.StatusCode <- 500
            do! ctx.Response.WriteAsJsonAsync {| error = ex.Message |}
    }

let private oauthStart (config: Config) (ctx: HttpContext) : Task =
    if config.Twitch.ClientId = "" || config.Twitch.OAuthRedirectUri = "" then
        ctx.Response.StatusCode <- 500
        ctx.Response.WriteAsync "TWITCH_CLIENT_ID et OAUTH_REDIRECT_URI requis dans .env"
    else
        ctx.Response.Redirect(OAuth.authorizeUrl config.Twitch)
        Task.CompletedTask

let private oauthCallback (config: Config) (ctx: HttpContext) : Task =
    task {
        let q (k: string) = string ctx.Request.Query[k]

        let! page =
            match q "error", q "code" with
            | err, _ when err <> "" ->
                Task.FromResult(OAuth.errorPage (if q "error_description" <> "" then q "error_description" else err))
            | _, "" -> Task.FromResult(OAuth.errorPage "Paramètre code manquant.")
            | _, code -> OAuth.exchangeCode config.Twitch code

        do! html ctx page
    }

[<EntryPoint>]
let main args =
    let config = Config.load ()
    let osc = Osc.Sender(config.OscHost, config.OscPort)
    let tokens = Token.Service config
    // suiveur sans chat : c'est le cerveau qui le tient ; ce serveur lui relaie la page des followers et le dock
    let chatDistant = config.Music.Brain <> "" && not config.Chat.Enabled

    let builder = WebApplication.CreateBuilder args
    builder.WebHost.UseUrls($"http://0.0.0.0:{config.Port}") |> ignore
    builder.Logging.AddFilter("Microsoft", LogLevel.Warning) |> ignore
    // à l'arrêt, une connexion encore ouverte n'est pas attendue plus longtemps (30 s par défaut)
    builder.Services.Configure<HostOptions>(fun (o: HostOptions) -> o.ShutdownTimeout <- TimeSpan.FromSeconds 3.0) |> ignore
    let app = builder.Build()

    let route (handler: HttpContext -> Task) = RequestDelegate handler

    // l'état en continu (dock) et la séance (suiveurs) ne finissent jamais d'eux-mêmes : l'arrêt du serveur les coupe, sinon
    // Ctrl-C attendait que la page du dock se ferme. Le dock et les suiveurs se reconnectent seuls.
    app.Use(fun (ctx: HttpContext) (suite: RequestDelegate) ->
        task {
            let chemin = ctx.Request.Path.Value
            if chemin = "/api/music/events" || chemin = "/api/music/alerts" || chemin = "/api/music/session" then
                use _arret = app.Lifetime.ApplicationStopping.Register(fun () -> ctx.Abort())
                do! suite.Invoke ctx
            else do! suite.Invoke ctx
        } :> Task) |> ignore
    // par un tunnel (ngrok), seul Twitch a quelque chose à faire ici : le dock n'a pas de mot de passe, il ne répond que sur ce poste et
    // son réseau. Un nom étranger qui pointe vers ce poste (DNS rebinding) est refusé de même.
    app.Use(fun (ctx: HttpContext) (suite: RequestDelegate) ->
        task {
            let hote = ctx.Request.Host.Host
            let local = hote = "localhost" || hote.EndsWith ".local" || fst (Net.IPAddress.TryParse(hote.Trim('[', ']'))) || not (hote.Contains '.')
            let chemin = ctx.Request.Path
            if (local && not (ctx.Request.Headers.ContainsKey "X-Forwarded-For")) || chemin.StartsWithSegments(PathString "/webhooks") || chemin.StartsWithSegments(PathString "/oauth") then
                do! suite.Invoke ctx
            else ctx.Response.StatusCode <- 404
        } :> Task) |> ignore
    app.UseDefaultFiles().UseStaticFiles() |> ignore
    app.MapGet("/health", route (fun ctx -> ctx.Response.WriteAsJsonAsync {| ok = true |})) |> ignore
    if not chatDistant then
        app.MapGet("/api/followers", route (fun ctx -> ctx.Response.WriteAsJsonAsync(Followers.getAll ()))) |> ignore
        app.MapPost("/api/refresh-followers", route (refreshFollowers config tokens)) |> ignore
        // état du chat et connexion à Twitch par code (Token.fs), pour le dock
        let etatChat () =
            {| enabled = config.Chat.Enabled
               connected = Chat.connected
               channel = config.Chat.Channel
               canWrite = tokens.CanWrite
               canReadSubscriptions = tokens.CanReadSubscriptions
               code = (match tokens.Pending with Some p -> p.Code | None -> "")
               url = (match tokens.Pending with Some p -> p.Url | None -> "")
               error = tokens.Error |}
        app.MapGet("/api/chat/state", route (fun ctx -> ctx.Response.WriteAsJsonAsync(etatChat ()))) |> ignore
        app.MapPost("/api/chat/login", route (fun ctx ->
            task {
                try
                    if not config.Chat.Enabled then failwith "the chat is off (CHAT_ENABLED)"
                    let! _ = tokens.Login()
                    do! ctx.Response.WriteAsJsonAsync(etatChat ())
                with e ->
                    ctx.Response.StatusCode <- 400
                    do! ctx.Response.WriteAsJsonAsync {| error = e.GetBaseException().Message |}
            })) |> ignore
    app.MapGet("/oauth/start", route (oauthStart config)) |> ignore
    app.MapGet("/oauth/callback", route (oauthCallback config)) |> ignore
    app.MapPost("/webhooks/twitch", route (webhook config osc)) |> ignore

    // la présentation (wwwroot/stage.html) affiche la partition de ce poste
    // l'arborescence des morceaux et le bouton rotatif, communs aux pages
    for nom, genre in [ "tree.js", "text/javascript"; "tree.css", "text/css"; "knob.js", "text/javascript"; "knob.css", "text/css"; "knob.svg", "image/svg+xml" ] do
        app.MapGet("/" + nom, route (fun ctx -> ctx.Response.ContentType <- genre + "; charset=utf-8"; ctx.Response.WriteAsync(View.fichierArbre nom))) |> ignore
    // bouton Score du dock : dans la page de lecture déjà ouverte sur ce poste, s'il y en a une
    app.MapPost("/api/score/open", route (fun ctx -> ctx.Response.WriteAsJsonAsync {| reused = View.ouvrirDansLecteur (string ctx.Request.Query["file"]) |})) |> ignore
    app.MapGet("/api/stage", route (fun ctx -> ctx.Response.WriteAsJsonAsync {| scorePort = config.Music.ScorePort |})) |> ignore

    // tampon audio du Pd de ce poste, jamais relayé au cerveau
    AudioDelay.demarrer ()
    app.MapGet("/api/audio-delay", route (fun ctx -> ctx.Response.WriteAsJsonAsync(AudioDelay.etat ()))) |> ignore
    app.MapPost("/api/audio-delay", route (fun ctx ->
        task {
            try
                AudioDelay.regler (match Int32.TryParse(string ctx.Request.Query["ms"]) with | true, v -> v | _ -> failwith "ms is required")
                do! ctx.Response.WriteAsJsonAsync(AudioDelay.etat ())
            with ex ->
                ctx.Response.StatusCode <- 400
                do! ctx.Response.WriteAsJsonAsync {| error = ex.Message |}
        })) |> ignore

    // charge du calcul du son du Pd de ce poste, jamais relayée au cerveau
    DspLoad.demarrer ()
    app.MapGet("/api/dsp-load", route (fun ctx -> ctx.Response.WriteAsJsonAsync(DspLoad.etat ()))) |> ignore

    // limiteur de sortie du Pd de ce poste, jamais relayé au cerveau non plus
    Limiter.demarrer ()
    app.MapGet("/api/limiter", route (fun ctx -> ctx.Response.WriteAsJsonAsync(Limiter.etat ()))) |> ignore
    app.MapPost("/api/limiter", route (fun ctx ->
        task {
            try
                Limiter.regler osc (match string ctx.Request.Query["on"] with "true" -> true | "false" -> false | _ -> failwith "on is required: true or false")
                do! ctx.Response.WriteAsJsonAsync(Limiter.etat ())
            with ex ->
                ctx.Response.StatusCode <- 400
                do! ctx.Response.WriteAsJsonAsync {| error = ex.Message |}
        })) |> ignore

    // applaudissements : c'est le cerveau qui décide ; un suiveur les joue quand il le lui dit, et son dock règle ceux du cerveau
    let applause = Applause.Service(config, osc)
    let applauseState () = {| applause.State with here = (config.Music.Brain = "") |}
    let number (ctx: HttpContext) (name: string) =
        match string ctx.Request.Query[name] with
        | "" -> None
        | s -> (match Int32.TryParse s with | true, v -> Some v | _ -> failwithf "%s is a number" name)
    let applauseAction (action: HttpContext -> unit) =
        route (fun ctx ->
            task {
                try
                    action ctx
                    do! ctx.Response.WriteAsJsonAsync(applauseState ())
                with ex ->
                    ctx.Response.StatusCode <- 400
                    do! ctx.Response.WriteAsJsonAsync {| error = ex.Message |}
            })
    if config.Music.Brain = "" then
      app.MapGet("/api/applause", route (fun ctx -> ctx.Response.WriteAsJsonAsync(applauseState ()))) |> ignore
      app.MapPost("/api/applause", applauseAction (fun ctx ->
          applause.Set((match string ctx.Request.Query["on"] with "true" -> Some true | "false" -> Some false | _ -> None), number ctx "volume"))) |> ignore
      app.MapPost("/api/applause/test", applauseAction (fun ctx -> applause.Test(number ctx "people" |> Option.defaultValue 1 |> max 1))) |> ignore

    // la radio : une voix entre deux œuvres, comme les applaudissements
    let radio = Radio.Service(config, osc)
    let radioState () = {| radio.State with here = (config.Music.Brain = "") |}
    let radioAction (action: HttpContext -> unit) =
        route (fun ctx ->
            task {
                try
                    action ctx
                    do! ctx.Response.WriteAsJsonAsync(radioState ())
                with ex ->
                    ctx.Response.StatusCode <- 400
                    do! ctx.Response.WriteAsJsonAsync {| error = ex.Message |}
            })
    if config.Music.Brain = "" then
      app.MapGet("/api/radio", route (fun ctx -> ctx.Response.WriteAsJsonAsync(radioState ()))) |> ignore
      app.MapPost("/api/radio", radioAction (fun ctx ->
          radio.Set((match string ctx.Request.Query["on"] with "true" -> Some true | "false" -> Some false | _ -> None), number ctx "volume"))) |> ignore
      app.MapPost("/api/radio/test", radioAction (fun ctx -> radio.Test(string ctx.Request.Query["kind"]))) |> ignore

    // les pièces audio, jouées par la page de présentation ; un suiveur n'en joue pas (c'est le cerveau qui fait la pause)
    let pieces = Pieces.Service config
    let mutable musicPlaying = fun () -> false
    let piecesState () = {| pieces.State with here = (config.Music.Brain = ""); musicPlaying = musicPlaying () |}
    let piecesAction (action: HttpContext -> unit) =
        route (fun ctx ->
            task {
                try
                    action ctx
                    do! ctx.Response.WriteAsJsonAsync(piecesState ())
                with ex ->
                    ctx.Response.StatusCode <- 400
                    do! ctx.Response.WriteAsJsonAsync {| error = ex.Message |}
            })
    app.MapGet("/api/pieces", piecesAction ignore) |> ignore
    app.MapPost("/api/pieces", piecesAction (fun ctx -> number ctx "volume" |> Option.iter pieces.SetVolume)) |> ignore
    app.MapPost("/api/pieces/play", piecesAction (fun ctx -> pieces.Ask(string ctx.Request.Query["id"], not (musicPlaying ())))) |> ignore
    app.MapPost("/api/pieces/stop", piecesAction (fun _ -> pieces.Stop())) |> ignore
    app.MapPost("/api/pieces/page", route (fun ctx ->
        let q name = string ctx.Request.Query[name]
        let position = match Double.TryParse(q "position", Globalization.NumberStyles.Float, Globalization.CultureInfo.InvariantCulture) with | true, v -> v | _ -> 0.0
        let play = match Int32.TryParse(q "play") with | true, v -> v | _ -> 0
        let order = pieces.Report(q "page", (q "obs" = "true"), play, q "status", position, q "message")
        ctx.Response.WriteAsJsonAsync {| order = Option.toObj (Option.map box order) |})) |> ignore
    app.MapGet("/api/pieces/media/{id}", route (fun ctx ->
        match pieces.Media(string ctx.Request.RouteValues["id"]) with
        | Some file -> Results.File(file, Pieces.mediaType file, enableRangeProcessing = true).ExecuteAsync ctx
        | None ->
            ctx.Response.StatusCode <- 404
            Task.CompletedTask)) |> ignore

    // relais du stream sur le serveur : diffuse en continu ; le dock peut l'arrêter et le relancer (par SSH)
    let relais = Relay.Service config
    let relaisJson (ctx: HttpContext) (e: Relay.State) =
        ctx.Response.WriteAsJsonAsync {| configured = e.Configured; broadcasting = Option.toNullable e.Broadcasting; musicDelayMs = Option.toNullable e.MusicDelayMs; error = e.Error |}
    app.MapGet("/api/relay/state", route (fun ctx -> task { let e = relais.Refresh() in do! relaisJson ctx e })) |> ignore
    for chemin, diffuser in [ "/api/relay/start", true; "/api/relay/stop", false ] do
        app.MapPost(chemin, route (fun ctx ->
            task {
                try
                    let e = relais.Set diffuser
                    do! relaisJson ctx e
                with ex ->
                    ctx.Response.StatusCode <- 400
                    do! ctx.Response.WriteAsJsonAsync {| error = ex.Message |}
            })) |> ignore
    // part fixe du retard du son de Pd du serveur à la coupure (relay/ : MUSIC_DELAY_MS), en ms : ?ms=2250
    app.MapPost("/api/relay/music-delay", route (fun ctx ->
        task {
            try
                let ms = match Int32.TryParse(string ctx.Request.Query["ms"]) with | true, v -> v | _ -> failwith "ms is required"
                let e = relais.SetMusicDelay ms
                do! relaisJson ctx e
            with ex ->
                ctx.Response.StatusCode <- 400
                do! ctx.Response.WriteAsJsonAsync {| error = ex.Message |}
        })) |> ignore

    // mettre un morceau de côté ou le reprendre, dans la banque de ce poste : /api/bank, à part de /api/music qui peut aller au cerveau
    let banque = Bank.start config
    app.MapGet("/api/bank/state", route (fun ctx -> ctx.Response.WriteAsJsonAsync {| canHold = banque.IsSome |})) |> ignore
    app.MapPost("/api/bank/hold", route (fun ctx ->
        task {
            try
                use! doc = JsonDocument.ParseAsync ctx.Request.Body
                let r = doc.RootElement
                let oeuvre, titre, deCote = r.GetProperty("work").GetString(), r.GetProperty("title").GetString(), r.GetProperty("held").GetBoolean()
                match banque with
                | None -> failwith "no bank to write in on this machine (it must be a git repository)"
                | Some b -> do! Task.Run(fun () -> b.Hold(oeuvre, titre, deCote))
                do! ctx.Response.WriteAsJsonAsync {| ok = true |}
            with ex ->
                ctx.Response.StatusCode <- 400
                do! ctx.Response.WriteAsJsonAsync {| error = ex.Message |}
        })) |> ignore

    // réponses aux commandes du chat ; sans musique sur ce serveur, aucune
    let mutable commandes: Commands.Service option = None
    let alertes = Alerts.Hub()
    let mutable ecouter: string -> string -> unit = fun _ _ -> ()
    let mutable echanger: JsonElement -> unit = ignore   // points de chaîne : le thème de la présentation
    // musique : la banque jouée par Pd, pilotée par le dock d'OBS (wwwroot/music.html)
    if config.Music.Brain <> "" then
        Banque.Player.prechauffer (Banque.Lieux.racine (if config.Music.Bank = "" then None else Some config.Music.Bank)) config.OscHost config.OscPort
        // suiveur : le Pd de ce poste joue ce que joue le cerveau ; le dock parle au cerveau, par ce serveur
        Session.suivre config applause radio
        let cerveau =
            let u = Uri config.Music.Brain
            Uri(sprintf "%s://%s:%d/" (if u.Scheme = "wss" then "https" else "http") u.Host u.Port)
        let client = new Net.Http.HttpClient(BaseAddress = cerveau, Timeout = Threading.Timeout.InfiniteTimeSpan)
        let relayer (ctx: HttpContext) : Task =
            task {
                try
                    use requete = new Net.Http.HttpRequestMessage(Net.Http.HttpMethod(ctx.Request.Method), ctx.Request.Path.Value.TrimStart('/') + ctx.Request.QueryString.Value)
                    if HttpMethods.IsPost ctx.Request.Method then
                        use lecteur = new StreamReader(ctx.Request.Body)
                        let! texte = lecteur.ReadToEndAsync()
                        requete.Content <- new Net.Http.StringContent(texte, Text.Encoding.UTF8, "application/json")
                    use! reponse = client.SendAsync(requete, Net.Http.HttpCompletionOption.ResponseHeadersRead, ctx.RequestAborted)
                    ctx.Response.StatusCode <- int reponse.StatusCode
                    match reponse.Content.Headers.ContentType with
                    | null -> ()
                    | t -> ctx.Response.ContentType <- string t
                    if ctx.Request.Path.Value.EndsWith "/events" then ctx.Response.Headers.CacheControl <- "no-cache"
                    use! flux = reponse.Content.ReadAsStreamAsync(ctx.RequestAborted)
                    // copie au fil de l'eau : les événements SSE passent dès qu'ils arrivent
                    let tampon = Array.zeroCreate<byte> 8192
                    let mutable n = 1
                    while n > 0 do
                        let! lu = flux.ReadAsync(tampon, 0, tampon.Length, ctx.RequestAborted)
                        n <- lu
                        if n > 0 then
                            do! ctx.Response.Body.WriteAsync(tampon, 0, n, ctx.RequestAborted)
                            do! ctx.Response.Body.FlushAsync(ctx.RequestAborted)
                with
                | :? OperationCanceledException -> ()
                | e when not ctx.Response.HasStarted ->
                    ctx.Response.StatusCode <- 502
                    do! ctx.Response.WriteAsJsonAsync {| error = sprintf "music brain unreachable (%s)" (e.GetBaseException().Message) |}
                | _ -> ()
            }
        // écrit dans la banque de ce poste avant de passer au cerveau : la route exacte l'emporte sur celles qui relaient tout
        app.MapPost("/api/music/arrangements/make-default", route (fun ctx ->
            task {
                try
                    use! doc = JsonDocument.ParseAsync ctx.Request.Body
                    let id = doc.RootElement.GetProperty("id").GetInt32()
                    match banque with
                    | None -> failwith "no bank to write in on this machine (it must be a git repository)"
                    | Some b ->
                        let! reponse = Task.Run(fun () -> b.MakeDefault(client, id))
                        ctx.Response.ContentType <- "application/json; charset=utf-8"
                        do! ctx.Response.WriteAsync reponse
                with ex ->
                    ctx.Response.StatusCode <- 400
                    do! ctx.Response.WriteAsJsonAsync {| error = ex.Message |}
            })) |> ignore
        for chemin in [ "/api/music/{**rest}"; "/api/applause/{**rest}"; "/api/radio/{**rest}" ] do app.Map(chemin, route relayer) |> ignore
        if chatDistant then
            for chemin in [ "/api/chat/{**rest}"; "/api/followers"; "/api/refresh-followers" ] do
                app.Map(chemin, route relayer) |> ignore
    else
        app.UseWebSockets(WebSocketOptions(KeepAliveInterval = TimeSpan.FromSeconds 5.0, KeepAliveTimeout = TimeSpan.FromSeconds 10.0)) |> ignore
        match Music.start config applause radio pieces with
        | None -> ()
        | Some music ->
            musicPlaying <- fun () -> (fst (music.Snapshot())).Playing
            // une relance voulue (server/restart.sh) : le chat est prévenu quand la musique se tait, et quand elle est revenue
            let relance = Path.Combine(config.StateDir, "restarting")
            music.OnRestart <- fun stopping ->
              if not stopping then
                File.Delete relance
                Chat.say "La musique est revenue."
              else
                try File.WriteAllText(relance, "") with e -> eprintfn "restart: %s" e.Message
                Chat.say "Petite maintenance : le serveur de musique redémarre, retour dans une vingtaine de secondes. Vos demandes sont gardées."
            if File.Exists relance then
                let recente = DateTime.UtcNow - File.GetLastWriteTimeUtc relance < TimeSpan.FromMinutes 10.0
                File.Delete relance
                if recente then
                    Threading.Thread((fun () ->
                        let limite = DateTime.UtcNow.AddMinutes 2.0
                        let revenue () = (fst (music.Snapshot())).Bar >= 1 && (Chat.joined || not config.Chat.Enabled)
                        while not (revenue ()) && DateTime.UtcNow < limite do Threading.Thread.Sleep 200
                        if revenue () then Chat.say "La musique est revenue."), IsBackground = true, Name = "restart").Start()
            // le bot répond tout de suite au premier qui parle de quelque chose, sans commenter toute la discussion
            let derniereReponse = ref DateTime.MinValue
            // le retard du stream, mesuré par le jeu du « top »
            let latence = Latency.Service(config, fun texte -> Chat.say texte)
            radio.PlayTop((fun () -> latence.Due), latence.Begin)
            ecouter <- fun nom message ->
                let reponse = if latence.Hear(nom, message) then "" else music.Listen(nom, message)
                if reponse <> "" && DateTime.UtcNow - derniereReponse.Value > TimeSpan.FromSeconds 8.0 then
                    derniereReponse.Value <- DateTime.UtcNow
                    Chat.say $"@{nom} {reponse} Pas ça ? !annule"
            echanger <- fun e -> Alerts.themeDemande (fst (music.Snapshot())).Theme e |> Option.iter music.SetTheme
            // un envoi qui prend la place du précédent ne s'annonce pas une seconde fois
            let annoncer (qui: Page.User) (id: int) (titre: string) (remplace: bool) =
                music.Sent(id, titre, qui.Login, qui.Id)
                if not remplace then Chat.say $"{qui.Login} a préparé un arrangement : {titre}. On l'entend bientôt !"
            // la page où les spectateurs préparent leurs arrangements : un serveur web à part, qui n'a que ces actions
            let voixLues = Collections.Concurrent.ConcurrentDictionary<string * int, DateTime * obj>()
            let estLaChaine (u: Page.User) = config.Chat.Channel <> "" && String.Equals(u.Login, config.Chat.Channel, StringComparison.OrdinalIgnoreCase)
            let estChef (u: Page.User) = estLaChaine u || Moderators.isOne u.Id
            // « trop tard … » : une phrase du chat, que la page montre seule
            let refuserLigne (pourquoi: string) : unit = raise (Arrangements.Spectateur(pourquoi.Substring(0, 1).ToUpperInvariant() + pourquoi.Substring 1))
            let refuserSi pourquoi = if pourquoi <> "" then refuserLigne pourquoi
            let tropTard = "trop tard : c'est déjà joué, ou retiré."
            Moderators.load config.StateDir
            Chat.hear <- Moderators.hear
            let pagePublique =
                Page.start config
                    { Works = fun () -> box (music.PageWorks())
                      Restarting = fun () -> music.RestartState.asked
                      Expert = music.Expert
                      Voices = fun mouvement version ->
                        match voixLues.TryGetValue((mouvement, version)) with
                        | true, (quand, v) when DateTime.UtcNow - quand < TimeSpan.FromMinutes 1.0 -> v
                        | _ ->
                            let v = box (music.PageVoices(mouvement, version))
                            if voixLues.Count > 300 then voixLues.Clear()
                            voixLues[(mouvement, version)] <- (DateTime.UtcNow, v)
                            v
                      Now = fun () -> box (music.PageNow())
                      Schedule = fun () -> box (music.Schedule())
                      Delay = fun login -> latence.Of login |> Option.map _.Seconds
                      Chief = estChef
                      Choices = fun mouvement ->
                        music.SwapChoices mouvement
                        |> List.map (fun (i, l) -> {| id = i.Id; name = i.Name; choices = l |> List.map (fun c -> {| sound = c.Sound; name = c.Name |}) |}) |> box
                      AddPiece = fun mouvement version qui ->
                        match commandes with
                        | Some c ->
                            match c.AjouterMorceau({ Name = qui.Login; Follower = true; Moderator = estChef qui; Broadcaster = estLaChaine qui }, mouvement, version) with
                            | Ok _ -> ()
                            | Error pourquoi -> refuserLigne pourquoi
                        | None -> refuserLigne "la musique n'est pas prête."
                      AddLine = fun mouvement mesure quoi qui ->
                        match Music.plannedRead quoi with
                        | None -> refuserLigne "ce changement n'existe pas."
                        | Some voulu -> Commands.pourquoiPas mesure (music.AddLine(mouvement, mesure, voulu, qui.Login, estChef qui)) |> refuserSi
                      MoveLine = fun id mesure qui -> Commands.pourquoiPas mesure (music.MoveLine(id, mesure, qui.Login, estChef qui)) |> refuserSi
                      RemoveLine = fun id qui -> if not (music.RemoveLine(id, qui.Login, estChef qui)) then refuserLigne tropTard
                      MovePiece = fun id plusTot qui ->
                        if not (music.MoveAsked(id, plusTot, qui.Login, estChef qui)) then refuserLigne "ce morceau ne peut pas aller plus loin dans ce sens."
                      RemovePiece = fun id version mouvement qui ->
                        if not (estChef qui) then refuserLigne "seuls les modérateurs et la chaîne enlèvent un morceau."
                        let fait =
                            if id > 0 then music.RemoveAsked(id, qui.Login, estChef qui)
                            elif version > 0 then music.RemoveQueued(version, qui.Login, qui.Id, estLaChaine qui, estChef qui)
                            else music.RemoveComing mouvement
                        if not fait then refuserLigne tropTard
                      Mine = fun qui -> box (music.PageMine(qui.Id, estLaChaine qui))
                      Downloads = fun () -> box (music.PageDownloads())
                      Download = music.PageDownload
                      Submit = fun mouvement version remplace envoie sons mix tempo courbes qui mots ->
                        let r = music.Submit(mouvement, version, remplace, envoie, estLaChaine qui, sons, mix, tempo, courbes, qui.Login, qui.Id, mots)
                        if envoie then annoncer qui r.id r.title r.replaced
                        box r
                      Send = fun id qui ->
                        let r = music.SendMine(id, qui.Id, estLaChaine qui)
                        annoncer qui r.id r.title r.replaced
                        box r
                      Live = fun qui -> music.LiveMine(qui.Id, estLaChaine qui)
                      LiveMix = fun id mix tempo qui -> music.LiveMix(id, mix, tempo, qui.Login, qui.Id, estLaChaine qui)
                      LiveEnd = fun id garder qui ->
                        music.LiveEnd(id, garder, qui.Login, qui.Id, estLaChaine qui)
                        if garder then voixLues.Clear()   // les réglages de départ de cette version ont changé
                      Keywords = fun id qui mots -> music.KeywordsMine(id, qui.Id, estLaChaine qui, mots)
                      Remove = fun id qui -> music.RemoveMine(id, qui.Id, estLaChaine qui) }
                    (fun u -> Followers.isAllowed u.Id || estLaChaine u)
                    (fun nom -> alertes.Add("tip", nom, 0))
            music.Announce <- fun texte -> Chat.say texte
            // !help donne l'adresse de la page, si elle est ouverte au public
            commandes <- Some(Commands.creer music (if pagePublique.IsSome && config.Page.Host <> "" then $"https://{config.Page.Host}" else "") config.StateDir)
            pagePublique |> Option.iter (fun p -> app.Lifetime.ApplicationStopping.Register(fun () -> p.StopAsync(TimeSpan.FromSeconds 2.0).Wait()) |> ignore)
            // charge du serveur et décrochages du son (MUSIC_MONITOR=true, sur Oracle), pour le dock
            let moniteur = Monitor.start config.Music.Monitor
            app.MapGet("/api/music/server", route (fun ctx -> ctx.Response.WriteAsJsonAsync(Monitor.snapshot moniteur))) |> ignore
            // séance : les suiveurs (le serveur de musique du Mac) s'y connectent
            app.Map("/api/music/session", route (fun ctx ->
                task {
                    if not ctx.WebSockets.IsWebSocketRequest then
                        ctx.Response.StatusCode <- 400
                    else
                        use! ws = ctx.WebSockets.AcceptWebSocketAsync()
                        let nom = string ctx.Connection.RemoteIpAddress + ":" + string ctx.Connection.RemotePort
                        do! music.Hub.Accueillir(ws, nom, ctx.RequestAborted)
                })) |> ignore
            let corps (ctx: HttpContext) =
                task {
                    use lecteur = new StreamReader(ctx.Request.Body)
                    let! texte = lecteur.ReadToEndAsync()
                    return if String.IsNullOrWhiteSpace texte then JsonDocument.Parse "{}" else JsonDocument.Parse texte
                }
            let essayer (ctx: HttpContext) (action: unit -> unit) : Task =
                try
                    action ()
                    ctx.Response.WriteAsJsonAsync(fst (music.Snapshot()))
                with e ->
                    ctx.Response.StatusCode <- 400
                    ctx.Response.WriteAsJsonAsync {| error = e.Message |}
            // alertes de la présentation, une par une ; ?after= : la dernière que la page a vue, avant une coupure
            app.MapGet("/api/music/alerts", route (fun ctx ->
                task {
                    ctx.Response.ContentType <- "text/event-stream"
                    ctx.Response.Headers.CacheControl <- "no-cache"
                    let options = JsonSerializerOptions(JsonSerializerDefaults.Web)
                    let mutable vu = match Int64.TryParse(string ctx.Request.Query["after"]) with | true, n when n > 0L -> n | _ -> alertes.Last
                    let mutable tours = 0
                    while not ctx.RequestAborted.IsCancellationRequested do
                        for a in alertes.Since vu do
                            vu <- a.Id
                            do! ctx.Response.WriteAsync("data: " + JsonSerializer.Serialize(a, options) + "\n\n")
                        // un signe de vie toutes les 10 s : la page voit ainsi une connexion morte
                        if tours % 50 = 0 then do! ctx.Response.WriteAsync "event: alive\ndata:\n\n"
                        tours <- tours + 1
                        do! ctx.Response.Body.FlushAsync()
                        try do! Task.Delay(200, ctx.RequestAborted) with _ -> ()
                })) |> ignore
            app.MapPost("/api/music/alerts/test", route (fun ctx ->
                task {
                    use! doc = corps ctx
                    do! essayer ctx (fun () -> alertes.Test(match doc.RootElement.TryGetProperty "kind" with | true, v -> v.GetString() | _ -> ""))
                })) |> ignore
            app.MapGet("/api/music/bank", route (fun ctx -> ctx.Response.WriteAsJsonAsync(music.Bank()))) |> ignore
            // heure commune : écart d'horloge de chaque suiveur avec le cerveau
            // l'état de lecture partagé (synchro maître / esclave)
            app.MapGet("/api/music/playback", route (fun ctx ->
                match music.Hub.Partage with
                | Some e -> ctx.Response.WriteAsJsonAsync e
                | None -> ctx.Response.WriteAsJsonAsync {| movement = "" |})) |> ignore
            app.MapGet("/api/music/clock", route (fun ctx -> ctx.Response.WriteAsJsonAsync(music.Hub.Horloges()))) |> ignore
            // position dans la partition, comme /state de la vue, qui n'écoute que sur sa propre machine : le relais la lit ici (SCORE_URL)
            app.MapGet("/api/music/score/state", route (fun ctx ->
                let id, bar, fraction = View.currentPlace ()
                ctx.Response.WriteAsJsonAsync {| id = id; bar = bar; fraction = fraction |})) |> ignore
            app.MapGet("/api/music/state", route (fun ctx -> ctx.Response.WriteAsJsonAsync(fst (music.Snapshot())))) |> ignore
            app.MapPost("/api/music/play", route (fun ctx ->
                task {
                    use! doc = corps ctx
                    let quoi = match doc.RootElement.TryGetProperty "what" with | true, v -> v.GetString() | _ -> ""
                    let boucle = match doc.RootElement.TryGetProperty "loop" with | true, v -> v.ValueKind = JsonValueKind.True | _ -> false
                    do! essayer ctx (fun () -> music.Play(quoi, boucle))
                })) |> ignore
            // en boucle, tous les mouvements dont la partition est déjà gravée
            app.MapPost("/api/music/play-engraved", route (fun ctx -> essayer ctx music.PlayEngraved)) |> ignore
            app.MapPost("/api/music/pause", route (fun ctx -> essayer ctx music.Pause)) |> ignore
            app.MapGet("/api/music/restart", route (fun ctx -> ctx.Response.WriteAsJsonAsync music.RestartState)) |> ignore
            app.MapPost("/api/music/restart", route (fun ctx ->
                task {
                    use! doc = corps ctx
                    music.AskRestart(match doc.RootElement.TryGetProperty "wanted" with | true, v -> v.ValueKind = JsonValueKind.True | _ -> true)
                    do! ctx.Response.WriteAsJsonAsync music.RestartState
                })) |> ignore
            app.MapPost("/api/music/next", route (fun ctx -> essayer ctx music.Next)) |> ignore
            app.MapPost("/api/music/stop", route (fun ctx -> essayer ctx music.Stop)) |> ignore
            app.MapPost("/api/music/volume", route (fun ctx ->
                task {
                    use! doc = corps ctx
                    let v = match doc.RootElement.TryGetProperty "value" with | true, v -> v.GetInt32() | _ -> 85
                    do! essayer ctx (fun () -> music.SetVolume v)
                })) |> ignore
            app.MapPost("/api/music/speed", route (fun ctx ->
                task {
                    use! doc = corps ctx
                    let v = match doc.RootElement.TryGetProperty "value" with | true, v -> v.GetInt32() | _ -> 100
                    do! essayer ctx (fun () -> music.SetSpeed v)
                })) |> ignore
            app.MapPost("/api/music/live-tuning", route (fun ctx ->
                task {
                    use! doc = corps ctx
                    do! essayer ctx (fun () -> music.SetLiveTuning(match doc.RootElement.TryGetProperty "on" with | true, v -> v.ValueKind = JsonValueKind.True | _ -> false))
                })) |> ignore
            app.MapPost("/api/music/theme", route (fun ctx ->
                task {
                    use! doc = corps ctx
                    do! essayer ctx (fun () -> music.SetTheme(match doc.RootElement.TryGetProperty "name" with | true, v -> v.GetString() | _ -> ""))
                })) |> ignore
            // voix d'un mouvement dans une version, et arrangements signés (Arrangements.fs) avec leur playlist
            let voix (ctx: HttpContext) (lire: unit -> obj) : Task =
                try ctx.Response.WriteAsJsonAsync(lire ())
                with e ->
                    ctx.Response.StatusCode <- 400
                    ctx.Response.WriteAsJsonAsync {| error = e.Message |}
            app.MapGet("/api/music/voices", route (fun ctx ->
                let version = match Int32.TryParse(string ctx.Request.Query["arrangement"]) with | true, n -> n | _ -> -1
                voix ctx (fun () -> box (music.Voices(string ctx.Request.Query["movement"], version))))) |> ignore
            let texte (doc: JsonDocument) (nom: string) = match doc.RootElement.TryGetProperty nom with | true, v when v.ValueKind = JsonValueKind.String -> v.GetString() | _ -> ""
            let entier (doc: JsonDocument) (nom: string) defaut = match doc.RootElement.TryGetProperty nom with | true, v when v.ValueKind = JsonValueKind.Number -> v.GetInt32() | _ -> defaut
            let facultatif (doc: JsonDocument) (nom: string) = match doc.RootElement.TryGetProperty nom with | true, v when v.ValueKind = JsonValueKind.Number -> Some(v.GetInt32()) | _ -> None
            app.MapPost("/api/music/sound", route (fun ctx ->
                task {
                    use! doc = corps ctx
                    do! voix ctx (fun () -> box (music.ChooseSound(texte doc "movement", entier doc "arrangement" -1, texte doc "voice", texte doc "sound", texte doc "author")))
                })) |> ignore
            app.MapPost("/api/music/voice-passage", route (fun ctx ->
                task {
                    use! doc = corps ctx
                    do! voix ctx (fun () -> box (music.AddPassage(texte doc "movement", entier doc "arrangement" 0, texte doc "voice", texte doc "bars", texte doc "author")))
                })) |> ignore
            app.MapPost("/api/music/solo", route (fun ctx ->
                task {
                    use! doc = corps ctx
                    do! voix ctx (fun () -> music.Solo(texte doc "movement", texte doc "voice"); box {| ok = true |})
                })) |> ignore
            app.MapGet("/api/music/tempos", route (fun ctx -> voix ctx (fun () -> box (music.Tempos(string ctx.Request.Query["movement"]))))) |> ignore
            app.MapPost("/api/music/tempos", route (fun ctx ->
                task {
                    use! doc = corps ctx
                    do! voix ctx (fun () ->
                        let changements =
                            [ for c in doc.RootElement.GetProperty("marks").EnumerateArray() ->
                                c.GetProperty("bar").GetInt32(), (match c.TryGetProperty "beat" with | true, b -> b.GetDouble() | _ -> 1.0),
                                (match c.TryGetProperty "bpm" with | true, b when b.ValueKind = JsonValueKind.Number -> Some(b.GetDouble()) | _ -> None) ]
                        box (music.KeepTempos(texte doc "movement", changements)))
                })) |> ignore
            app.MapPost("/api/music/voice-passage/remove", route (fun ctx ->
                task {
                    use! doc = corps ctx
                    do! voix ctx (fun () -> box (music.RemovePassage(texte doc "movement", entier doc "arrangement" 0, texte doc "voice", texte doc "author")))
                })) |> ignore
            // réglages de son d'un synthé ; un champ absent garde sa valeur neutre
            let reglagesDeSon (doc: JsonDocument) =
                match doc.RootElement.TryGetProperty "tone" with
                | true, t when t.ValueKind = JsonValueKind.Object ->
                    let n = Instrumentation.toneNeutre
                    let lire (nom: string) defaut = match t.TryGetProperty nom with | true, v when v.ValueKind = JsonValueKind.Number -> v.GetInt32() | _ -> defaut
                    Some({ Brightness = lire "brightness" n.Brightness; Attack = lire "attack" n.Attack; Length = lire "length" n.Length
                           Dynamics = lire "dynamics" n.Dynamics; Glide = lire "glide" n.Glide
                           LfoTarget = (match t.TryGetProperty "lfoTarget" with | true, v when v.ValueKind = JsonValueKind.String -> v.GetString() | _ -> n.LfoTarget)
                           LfoRate = lire "lfoRate" n.LfoRate; LfoDepth = lire "lfoDepth" n.LfoDepth; LfoRamp = lire "lfoRamp" n.LfoRamp; Movement = lire "movement" n.Movement
                           Tremolo = lire "tremolo" n.Tremolo; Speaker = lire "speaker" n.Speaker; Amp = lire "amp" n.Amp; Correction = lire "correction" n.Correction
                           Knobs =
                             (match t.TryGetProperty "knobs" with
                              | true, k when k.ValueKind = JsonValueKind.Object ->
                                  [ for x in k.EnumerateObject() do if x.Value.ValueKind = JsonValueKind.Number then x.Name, x.Value.GetInt32() ] |> Map.ofList |> SynthKnobs.propres
                              | _ -> Map.empty)
                           // le dock ne les règle pas, mais garde ceux de la version
                           Expert =
                             (match t.TryGetProperty "expert" with
                              | true, k when k.ValueKind = JsonValueKind.Object ->
                                  [ for x in k.EnumerateObject() do if x.Value.ValueKind = JsonValueKind.Number then x.Name, x.Value.GetInt32() ] |> Map.ofList |> Expert.clean
                              | _ -> Map.empty) }: Instrumentation.Tone)
                | _ -> None
            app.MapPost("/api/music/mix", route (fun ctx ->
                task {
                    use! doc = corps ctx
                    let essai = match doc.RootElement.TryGetProperty "preview" with | true, v -> v.ValueKind = JsonValueKind.True | _ -> false
                    let mouvement, version, nom = texte doc "movement", entier doc "arrangement" 0, texte doc "voice"
                    let dosage: Instrumentation.Dosage =
                        { Level = entier doc "level" 0; Reverb = entier doc "reverb" 0; Pan = entier doc "pan" 0; Echo = entier doc "echo" 0; EchoType = facultatif doc "echoType"
                          EchoTime = (match texte doc "echoTime" with "" -> None | t -> Some t); EchoFeedback = facultatif doc "echoFeedback"; EchoMix = facultatif doc "echoMix"
                          SlurOnset = facultatif doc "slurOnset"; SlurGap = facultatif doc "slurGap"; RepeatGap = facultatif doc "repeatGap"
                          Tone = reglagesDeSon doc }
                    do! voix ctx (fun () ->
                        if essai then music.PreviewMix(mouvement, version, nom, dosage); box {| preview = true |}
                        else box (music.SetMix(mouvement, version, nom, dosage, texte doc "author")))
                })) |> ignore
            app.MapPost("/api/music/reverb", route (fun ctx ->
                task {
                    use! doc = corps ctx
                    let essai = match doc.RootElement.TryGetProperty "preview" with | true, v -> v.ValueKind = JsonValueKind.True | _ -> false
                    do! voix ctx (fun () -> box (music.ShiftReverb(texte doc "movement", entier doc "arrangement" 0, entier doc "change" 0, texte doc "author", essai)))
                })) |> ignore
            app.MapPost("/api/music/echo", route (fun ctx ->
                task {
                    use! doc = corps ctx
                    do! voix ctx (fun () -> box (music.SetEcho(texte doc "movement", entier doc "arrangement" 0, facultatif doc "type", (match texte doc "time" with "" -> None | t -> Some t), facultatif doc "feedback", facultatif doc "mix", texte doc "author")))
                })) |> ignore
            app.MapPost("/api/music/orchestration/copy", route (fun ctx ->
                task {
                    use! doc = corps ctx
                    do! voix ctx (fun () -> box (music.CopyOrchestration(texte doc "movement", entier doc "arrangement" 0)))
                })) |> ignore
            app.MapPost("/api/music/orchestration/paste", route (fun ctx ->
                task {
                    use! doc = corps ctx
                    do! voix ctx (fun () -> box (music.PasteOrchestration(texte doc "movement", entier doc "arrangement" 0, texte doc "author")))
                })) |> ignore
            app.MapPost("/api/music/arrangements/keep", route (fun ctx ->
                task {
                    use! doc = corps ctx
                    do! voix ctx (fun () -> box (music.KeepArrangement(entier doc "id" 0, texte doc "author")))
                })) |> ignore
            app.MapPost("/api/music/arrangements/make-default", route (fun ctx ->
                task {
                    use! doc = corps ctx
                    let trop = match doc.RootElement.TryGetProperty "until" with | true, v -> DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() > v.GetInt64() | _ -> false
                    do! voix ctx (fun () -> if trop then failwith "this request arrived too late: try again" else box (music.MakeDefault(entier doc "id" 0, texte doc "sheet")))
                })) |> ignore
            app.MapGet("/api/music/arrangements/default-draft", route (fun ctx ->
                voix ctx (fun () -> box (music.DefaultDraft(match Int32.TryParse(string ctx.Request.Query["id"]) with | true, n -> n | _ -> 0))))) |> ignore
            app.MapGet("/api/music/arrangements/sheet", route (fun ctx -> voix ctx (fun () -> box (music.Sheet(string ctx.Request.Query["movement"]))))) |> ignore
            app.MapGet("/api/music/arrangements", route (fun ctx -> voix ctx (fun () -> box (music.Arrangements())))) |> ignore
            app.MapGet("/api/music/schedule", route (fun ctx -> voix ctx (fun () -> box (music.Schedule())))) |> ignore
            app.MapGet("/api/music/passages", route (fun ctx -> voix ctx (fun () -> box (music.Passages(string ctx.Request.Query["movement"]))))) |> ignore
            app.MapGet("/api/music/search", route (fun ctx -> voix ctx (fun () -> box (music.Search(string ctx.Request.Query["q"]))))) |> ignore
            app.MapPost("/api/music/passage/play", route (fun ctx ->
                task {
                    use! doc = corps ctx
                    let maintenant = match doc.RootElement.TryGetProperty "now" with | true, v -> v.ValueKind = JsonValueKind.True | _ -> false
                    do! essayer ctx (fun () -> music.PlayPassage(texte doc "movement", entier doc "rank" 0, maintenant, texte doc "words"))
                })) |> ignore
            app.MapPost("/api/music/passage/loop", route (fun ctx ->
                task {
                    use! doc = corps ctx
                    do! essayer ctx (fun () -> music.LoopPassage(texte doc "movement", entier doc "rank" 0, entier doc "arrangement" 0))
                })) |> ignore
            app.MapPost("/api/music/conversation", route (fun ctx ->
                task {
                    use! doc = corps ctx
                    let oui = match doc.RootElement.TryGetProperty "on" with | true, v -> v.ValueKind = JsonValueKind.True | _ -> false
                    do! essayer ctx (fun () -> music.SwitchConversation oui)
                })) |> ignore
            app.MapPost("/api/music/conversation/drop", route (fun ctx ->
                task {
                    use! doc = corps ctx
                    do! essayer ctx (fun () -> music.DropFromConversation(texte doc "movement"))
                })) |> ignore
            app.MapPost("/api/music/conversation/allow", route (fun ctx ->
                task {
                    use! doc = corps ctx
                    do! essayer ctx (fun () -> music.AllowAgain(texte doc "words"))
                })) |> ignore
            // une phrase essayée depuis le dock, comme si quelqu'un la disait dans le chat
            app.MapPost("/api/music/conversation/say", route (fun ctx ->
                task {
                    use! doc = corps ctx
                    do! essayer ctx (fun () -> printfn "conversation: %s" (music.Listen("the dock", texte doc "text")))
                })) |> ignore
            app.MapPost("/api/music/keywords", route (fun ctx ->
                task {
                    use! doc = corps ctx
                    do! essayer ctx (fun () -> music.SetKeywords(entier doc "id" 0, texte doc "keywords"))
                })) |> ignore
            app.MapPost("/api/music/unask", route (fun ctx ->
                task {
                    use! doc = corps ctx
                    do! essayer ctx (fun () -> music.Unask(entier doc "id" 0))
                })) |> ignore
            app.MapPost("/api/music/passage", route (fun ctx ->
                task {
                    use! doc = corps ctx
                    do! essayer ctx (fun () -> music.GoToPassage(entier doc "rank" 0))
                })) |> ignore
            for nom, action in [ "play", music.PlayArrangement; "switch", music.SwitchArrangement; "queue", music.QueueArrangement; "unqueue", music.UnqueueArrangement; "remove", music.RemoveArrangement ] do
                app.MapPost("/api/music/arrangements/" + nom, route (fun ctx ->
                    task {
                        use! doc = corps ctx
                        do! essayer ctx (fun () -> action (entier doc "id" 0))
                    })) |> ignore
            // SSE : l'état à chaque changement (relu toutes les 100 ms)
            app.MapGet("/api/music/events", route (fun ctx ->
                task {
                    ctx.Response.ContentType <- "text/event-stream"
                    ctx.Response.Headers.CacheControl <- "no-cache"
                    let mutable vu = -1L
                    let options = JsonSerializerOptions(JsonSerializerDefaults.Web)
                    while not ctx.RequestAborted.IsCancellationRequested do
                        let etat, version = music.Snapshot()
                        if version <> vu then
                            vu <- version
                            do! ctx.Response.WriteAsync("data: " + JsonSerializer.Serialize(etat, options) + "\n\n")
                            do! ctx.Response.Body.FlushAsync()
                        try do! Task.Delay(100, ctx.RequestAborted) with _ -> ()
                })) |> ignore

    app.StartAsync().Wait()
    if config.Music.Brain = "" then applause.Watch app.Lifetime.ApplicationStopping
    printfn "Serveur HTTP sur le port %d. Webhook : POST /webhooks/twitch. OSC → %s:%d" config.Port config.OscHost config.OscPort

    if config.Chat.Enabled then
        let fin = app.Lifetime.ApplicationStopping
        // les followers, relus toutes les 5 minutes (sans webhook, le serveur ne voit pas passer les nouveaux) et
        // dès que le token change
        task {
            let mutable derniere = ""
            while not fin.IsCancellationRequested do
                let token = tokens.Access
                if token <> "" then
                    try
                        let! _ = Followers.refreshFromHelix config tokens
                        derniere <- ""
                    with ex ->
                        let m = ex.GetBaseException().Message
                        if m <> derniere then eprintfn "Followers : %s" m
                        derniere <- m
                let suite = DateTime.UtcNow.AddMinutes 5.0
                let courant = tokens.Access
                while DateTime.UtcNow < suite && tokens.Access = courant && not fin.IsCancellationRequested do
                    do! Task.Delay 1000
        }
        |> ignore

        let commandesMusique = commandes
        let repondre (d: Chat.Request) =
            match commandesMusique with
            | None -> []
            | Some c ->
                let auteur: Commands.Author =
                    { Name = d.Name; Follower = Followers.isAllowed d.UserId; Moderator = d.Moderator; Broadcaster = d.Broadcaster }
                c.Traiter(auteur, d.Command, d.Args)

        Chat.start config.Chat tokens repondre ecouter osc fin
        // follows, abonnements et raids : à l'écran, et en OSC comme par le webhook
        Alerts.ecouter config tokens (fun genre e ->
          if genre = Alerts.recompense then echanger e
          else
            let evenement = Events.parse genre e
            osc.Send(Events.toOsc evenement)
            (match evenement with
             | Events.Follow(id, nom) -> Followers.add id nom
             | _ -> ())
            Alerts.deEvent genre e |> Option.iter alertes.Add) fin

    app.WaitForShutdown()
    0
