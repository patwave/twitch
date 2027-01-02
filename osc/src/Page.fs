/// La page des spectateurs : chacun y prépare un arrangement dans son coin, puis l'envoie dans la playlist. C'est la seule partie du
/// serveur ouverte à Internet, donc un serveur web à part : il n'a que les routes ci-dessous, aucune du dock. Sur Oracle il écoute sur un
/// fichier socket que seul Caddy (HTTPS, server/page/) peut ouvrir ; il n'y a pas de port.
///
/// Sécurité :
/// - connexion par code chez Twitch (device code), sans demander aucun droit ; le token est révoqué dès qu'on connaît le compte ;
/// - séance : 256 bits au hasard dans un cookie HttpOnly, SameSite=Strict, Secure ; le serveur n'en garde que l'empreinte,
///   dans state/sessions.json aussi, pour qu'un redémarrage ne déconnecte personne ;
/// - une action exige du JSON venu de la page elle-même (Sec-Fetch-Site) : un autre site ne peut pas agir à la place de quelqu'un ;
/// - le spectateur choisit des voix et des sons connus, vérifiés par Music.Submit ; il n'écrit que des mots clés, réduits à des mots simples
///   (Arrangements.motsSurs), affichés seulement pour lui et au dock ; la recherche de la page s'en sert ;
/// - tout est compté et borné : requêtes, connexions, envois, téléchargements, taille des corps, séances en mémoire ;
/// - un seul genre de fichier sort d'ici, le MP3 d'un arrangement (Recordings.fs), demandé par son numéro, une fois connecté ;
/// - le webhook de Ko-fi (/api/kofi) n'existe que si KOFI_TOKEN est donné ; sans ce jeton, comparé en temps constant, rien n'est lu ;
/// - une erreur imprévue ne dit rien de plus que « ça n'a pas marché ».
module TwitchOsc.Page

open System
open System.Collections.Concurrent
open System.Collections.Generic
open System.IO
open System.Net
open System.Net.Http
open System.Security.Cryptography
open System.Text
open System.Text.Json
open System.Threading.Tasks
open Microsoft.AspNetCore.Builder
open Microsoft.AspNetCore.Hosting
open Microsoft.AspNetCore.Http
open Microsoft.AspNetCore.Server.Kestrel.Core
open Microsoft.Extensions.Hosting
open Microsoft.Extensions.Logging
open TwitchOsc.Config

/// Au plus `max` fois par `fenetre` pour une même clé. Trop de clés à la fois : on refuse, la mémoire reste bornée.
type Compteur(max: int, fenetre: TimeSpan, maintenant: unit -> DateTime) =
    let passages = Dictionary<string, Queue<DateTime>>()
    member _.Passe(cle: string) =
        lock passages (fun () ->
            let limite = maintenant () - fenetre
            let vider (q: Queue<DateTime>) = while q.Count > 0 && q.Peek() <= limite do q.Dequeue() |> ignore
            if passages.Count >= 5000 && not (passages.ContainsKey cle) then
                for e in List.ofSeq passages do
                    vider e.Value
                    if e.Value.Count = 0 then passages.Remove e.Key |> ignore
            match passages.TryGetValue cle with
            | true, q ->
                vider q
                if q.Count >= max then false else (q.Enqueue(maintenant ()); true)
            | _ when passages.Count >= 5000 -> false
            | _ ->
                passages[cle] <- Queue [ maintenant () ]
                true)

type User = { Id: string; Login: string }

type private Attente = { Code: string; Url: string; Fin: DateTime; mutable Qui: User option; mutable Erreur: string }

type Seance = { Qui: User; Expire: DateTime }

let private empreinte (jeton: string) = Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes jeton))
let private nouveauJeton () = Convert.ToHexString(RandomNumberGenerator.GetBytes 32)

/// Connexions en cours, en mémoire, et séances, gardées dans `fichier` par l'empreinte de leur jeton : elles survivent à un redémarrage.
type Comptes(twitch: TwitchConfig, maintenant: unit -> DateTime, fichier: string) =
    let http = new HttpClient(BaseAddress = Uri twitch.IdUrl, Timeout = TimeSpan.FromSeconds 10.0, MaxResponseContentBufferSize = 65536L)
    let attentes = ConcurrentDictionary<string, Attente>()
    let seances =
        try
            let lues = JsonSerializer.Deserialize<Dictionary<string, Seance>>(File.ReadAllText fichier)
            ConcurrentDictionary(lues |> Seq.filter (fun e -> not (isNull (box e.Value)) && not (isNull (box e.Value.Qui)) && maintenant () < e.Value.Expire))
        with
        | :? FileNotFoundException | :? DirectoryNotFoundException -> ConcurrentDictionary()
        | e -> eprintfn "page: sessions not read, everyone signs in again: %s" e.Message; ConcurrentDictionary()
    let garder () =
        lock seances (fun () ->
            Rotation.writeJson fichier (Dictionary seances)
            try File.SetUnixFileMode(fichier, UnixFileMode.UserRead ||| UnixFileMode.UserWrite) with _ -> ())
    let duree = TimeSpan.FromHours 12.0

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
    let entier (json: JsonElement) (cle: string) defaut =
        match json.TryGetProperty cle with
        | true, v when v.ValueKind = JsonValueKind.Number -> v.GetInt32()
        | _ -> defaut

    /// À qui est ce token ; il est révoqué ensuite, on n'en a plus besoin.
    let identifier (acces: string) =
        task {
            use req = new HttpRequestMessage(HttpMethod.Get, "/oauth2/validate")
            req.Headers.Add("Authorization", $"OAuth {acces}")
            use! res = http.SendAsync req
            res.EnsureSuccessStatusCode() |> ignore
            let! corps = res.Content.ReadAsStringAsync()
            let json = JsonDocument.Parse(corps).RootElement
            try
                let! _ = poster "/oauth2/revoke" [ "client_id", twitch.ClientId; "token", acces ]
                ()
            with _ -> ()
            let u = { Id = texte json "user_id"; Login = texte json "login" }
            let sain = u.Id <> "" && u.Id |> Seq.forall Char.IsAsciiDigit && u.Login <> "" && u.Login.Length <= 40 && u.Login |> Seq.forall (fun c -> Char.IsAsciiLetterOrDigit c || c = '_')
            // le token doit avoir été donné à cette application
            return if sain && texte json "client_id" = twitch.ClientId then Some u else None
        }

    let suivre (codeAppareil: string) (intervalle: int) (a: Attente) =
        task {
            let mutable encours = true
            let mutable pas = max 1 intervalle
            while encours do
                do! Task.Delay(TimeSpan.FromSeconds(float pas))
                if maintenant () > a.Fin then
                    a.Erreur <- "Le code a expiré, recommencez."
                    encours <- false
                else
                    try
                        let! statut, json =
                            poster "/oauth2/token" [ "client_id", twitch.ClientId; "scopes", ""; "device_code", codeAppareil; "grant_type", "urn:ietf:params:oauth:grant-type:device_code" ]
                        if statut = 200 then
                            encours <- false
                            match! identifier (texte json "access_token") with
                            | Some u -> a.Qui <- Some u
                            | None -> a.Erreur <- "Twitch n'a pas confirmé le compte, recommencez."
                        elif statut = 429 || texte json "message" = "slow_down" then pas <- min 60 (pas * 2)
                        elif statut < 500 && texte json "message" <> "authorization_pending" then
                            encours <- false
                            a.Erreur <- "La connexion a été refusée, recommencez."
                    with _ -> if not encours then a.Erreur <- "Twitch ne répond pas, recommencez."
        }

    let nettoyer () =
        for e in attentes do if maintenant () > e.Value.Fin.AddMinutes 1.0 then attentes.TryRemove e.Key |> ignore
        for e in seances do if maintenant () > e.Value.Expire then seances.TryRemove e.Key |> ignore

    member _.Qui(jeton: string) =
        match seances.TryGetValue(empreinte jeton) with
        | true, s when maintenant () < s.Expire -> Some s.Qui
        | _ -> None

    /// Commence une connexion : le jeton à mettre dans le cookie, et le code à montrer.
    member _.Commencer() =
        task {
            nettoyer ()
            if twitch.ClientId = "" then return raise (Arrangements.Spectateur "La connexion n'est pas encore configurée.")
            elif attentes.Count >= 50 || seances.Count >= 2000 then return raise (Arrangements.Spectateur "Trop de connexions en même temps, réessayez dans quelques minutes.")
            else
                let! statut, json = poster "/oauth2/device" [ "client_id", twitch.ClientId; "scopes", "" ]
                let url = texte json "verification_uri"
                if statut <> 200 || not (url.StartsWith("https://www.twitch.tv/", StringComparison.Ordinal)) then
                    return raise (Arrangements.Spectateur "Twitch ne répond pas, réessayez dans un moment.")
                else
                    let a =
                        { Code = texte json "user_code"; Url = url; Qui = None; Erreur = ""
                          Fin = maintenant().AddSeconds(float (min 1800 (entier json "expires_in" 600))) }
                    let jeton = nouveauJeton ()
                    attentes[empreinte jeton] <- a
                    suivre (texte json "device_code") (entier json "interval" 5) a |> ignore
                    return jeton, a.Code, a.Url
        }

    /// Où en est la connexion de ce jeton. Approuvée : une séance, avec un autre jeton.
    member _.Avancer(jeton: string) =
        let k = empreinte jeton
        match attentes.TryGetValue k with
        | true, a when a.Qui.IsSome ->
            if fst (attentes.TryRemove k) then
                let neuf = nouveauJeton ()
                seances[empreinte neuf] <- { Qui = a.Qui.Value; Expire = maintenant () + duree }
                garder ()
                Choice1Of3(neuf, a.Qui.Value)
            else Choice3Of3 ""
        | true, a when a.Erreur = "" -> Choice2Of3(a.Code, a.Url)
        | true, a ->
            attentes.TryRemove k |> ignore
            Choice3Of3 a.Erreur
        | _ -> Choice3Of3 ""

    member _.Quitter(jeton: string) =
        let k = empreinte jeton
        if fst (seances.TryRemove k) then garder ()
        attentes.TryRemove k |> ignore

/// Ce que la page peut faire du serveur de musique.
type Musique =
    { Works: unit -> obj
      Voices: string -> int -> obj
      /// Mode expert : tous les réglages du synthé de ce son
      Expert: string -> obj
      Now: unit -> obj
      /// Un redémarrage prévu attend la fin du morceau (server/restart.sh)
      Restarting: unit -> bool
      /// L'heure qui vient (Schedule.fs)
      Schedule: unit -> obj
      /// Le retard du stream chez ce compte (s), sinon celui de tous ; None : jamais mesuré (Latency.fs)
      Delay: string -> float option
      /// Modère-t-il le chat, ou est-ce la chaîne ?
      Chief: User -> bool
      /// Le script : par quoi remplacer les instruments d'un morceau ; puis ses actions, qui refusent en français (Arrangements.Spectateur)
      Choices: string -> obj
      AddPiece: string -> int -> User -> unit
      /// Le morceau ("" : celui qu'on entend), la mesure, le changement (Music.plannedText)
      AddLine: string -> int -> string -> User -> unit
      MoveLine: int -> int -> User -> unit
      RemoveLine: int -> User -> unit
      MovePiece: int -> bool -> User -> unit
      /// La demande, l'arrangement en attente, ou sinon le morceau qui vient tout seul
      RemovePiece: int -> int -> string -> User -> unit
      Mine: User -> obj
      Downloads: unit -> obj
      /// Le fichier d'un arrangement (son chemin) et le nom à lui donner
      Download: int -> string * string
      /// Le morceau, la version de départ, si celle-ci la remplace, et si elle entre dans la file (sinon : seulement enregistrée)
      Submit: string -> int -> bool -> bool -> Map<string, string> -> Map<string, Instrumentation.Dosage> -> int -> Curves.Automation -> User -> string -> obj
      /// Met dans la file un arrangement déjà enregistré
      Send: int -> User -> obj
      /// Son arrangement qui passe, ou dont les réglages en direct attendent sa réponse ; null : aucun
      Live: User -> obj
      LiveMix: int -> Map<string, Instrumentation.Dosage> -> int -> User -> unit
      /// Garder ces réglages (true) ou revenir à l'arrangement comme il était
      LiveEnd: int -> bool -> User -> unit
      Keywords: int -> User -> string -> unit
      Remove: int -> User -> unit }

/// Démarre le serveur de la page. `suiveur` : ce compte suit-il la chaîne (ou est-ce elle) ?
/// `don` : un don Ko-fi vient d'arriver, avec le nom à montrer (vide : don privé).
let start (config: Config) (musique: Musique) (suiveur: User -> bool) (don: string -> unit) : IHost option =
    let page = config.Page
    if page.Listen = "" then None
    elif page.Listen.StartsWith "unix:" && page.Host = "" then
        eprintfn "page: not started: PAGE_HOST is missing (the public name of the page)"
        None
    else
        let socket = if page.Listen.StartsWith "unix:" then page.Listen.Substring 5 else ""
        let https = page.Host <> ""
        let maintenant () = DateTime.UtcNow
        let comptes = Comptes(config.Twitch, maintenant, Path.Combine(config.StateDir, "sessions.json"))
        let builder = WebApplication.CreateSlimBuilder()
        builder.Logging.AddFilter("Microsoft", LogLevel.Warning) |> ignore
        builder.WebHost.ConfigureKestrel(fun (o: KestrelServerOptions) ->
            o.AddServerHeader <- false
            o.Limits.MaxRequestBodySize <- Nullable 65536L
            o.Limits.MaxRequestHeadersTotalSize <- 16384
            o.Limits.MaxConcurrentConnections <- Nullable 200L
            o.Limits.RequestHeadersTimeout <- TimeSpan.FromSeconds 10.0
            if socket <> "" then
                if File.Exists socket then File.Delete socket   // laissé par un arrêt brutal
                o.ListenUnixSocket socket
            else
                match IPEndPoint.TryParse page.Listen with
                // sans Caddy devant, jamais visible d'une autre machine
                | true, e when IPAddress.IsLoopback e.Address -> o.Listen e
                | _ -> failwithf "PAGE_LISTEN must be unix:<path> or 127.0.0.1:<port>, not %s" page.Listen) |> ignore
        let app = builder.Build()

        let nomCookie = if https then "__Host-page" else "page"
        let cookie (ctx: HttpContext) (jeton: string) =
            ctx.Response.Cookies.Append(nomCookie, jeton, CookieOptions(HttpOnly = true, Secure = https, SameSite = SameSiteMode.Strict, Path = "/", MaxAge = (if jeton = "" then TimeSpan.Zero else TimeSpan.FromHours 12.0)))
        let jeton (ctx: HttpContext) =
            match ctx.Request.Cookies.TryGetValue nomCookie with
            | true, j when j.Length = 64 && j |> Seq.forall Char.IsAsciiHexDigit -> j
            | _ -> ""
        /// Qui demande : l'adresse que Caddy a vue (il réécrit cet en-tête) ; une adresse IPv6 compte pour tout son réseau.
        let adresse (ctx: HttpContext) =
            let brute = if socket <> "" then (string ctx.Request.Headers["X-Forwarded-For"]).Split(',') |> Array.last |> _.Trim() else string ctx.Connection.RemoteIpAddress
            match IPAddress.TryParse brute with
            | true, a when a.AddressFamily = Sockets.AddressFamily.InterNetworkV6 && not a.IsIPv4MappedToIPv6 -> Convert.ToHexString(a.GetAddressBytes(), 0, 8)
            | true, a -> string (a.MapToIPv4())
            | _ -> "?"

        let requetes = Compteur(240, TimeSpan.FromMinutes 1.0, maintenant)
        let reglages = Compteur(900, TimeSpan.FromMinutes 1.0, maintenant)   // en direct, la page envoie dix fois par seconde : à part, pour ne jamais en refuser
        let connexions = Compteur(6, TimeSpan.FromMinutes 10.0, maintenant)
        let connexionsTous = Compteur(60, TimeSpan.FromMinutes 10.0, maintenant)
        let envois = Compteur(6, TimeSpan.FromMinutes 10.0, maintenant)
        let retouches = Compteur(30, TimeSpan.FromMinutes 10.0, maintenant)
        let lignes = Compteur(60, TimeSpan.FromMinutes 10.0, maintenant)
        let telechargements = Compteur(10, TimeSpan.FromMinutes 10.0, maintenant)
        let envoisFichiers = new Threading.SemaphoreSlim(6)   // à la fois : la connexion d'Oracle porte aussi le stream
        let dons = Compteur(30, TimeSpan.FromMinutes 1.0, maintenant)
        let enTrain = ConcurrentDictionary<string, bool>()           // comptes qui reçoivent un fichier

        let repondre (ctx: HttpContext) (statut: int) (valeur: obj) : Task =
            ctx.Response.StatusCode <- statut
            ctx.Response.WriteAsJsonAsync valeur
        let refuser (ctx: HttpContext) (statut: int) (message: string) = repondre ctx statut {| error = message |}

        // les fichiers de la page, lus une fois : aucun chemin ne vient du visiteur
        let dePage (nom: string) = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "page", nom))
        let arbre (nom: string) = Text.Encoding.UTF8.GetBytes(View.fichierArbre nom)
        let fichiersPage =
            [ "/", dePage "index.html", "text/html"; "/api.js", dePage "api.js", "text/javascript"; "/page.js", dePage "page.js", "text/javascript"; "/automation.js", dePage "automation.js", "text/javascript"; "/page.css", dePage "page.css", "text/css"
              "/expert.js", dePage "expert.js", "text/javascript"
              "/hour", dePage "hour.html", "text/html"; "/hour.js", dePage "hour.js", "text/javascript"
              "/tree.js", arbre "tree.js", "text/javascript"; "/tree.css", arbre "tree.css", "text/css"
              "/knob.js", arbre "knob.js", "text/javascript"; "/knob.css", arbre "knob.css", "text/css"; "/knob.svg", arbre "knob.svg", "image/svg+xml" ]
        // leur empreinte, donnée avec chaque réponse : une page restée ouverte pendant une installation voit qu'elle est périmée (page.js)
        let versionPage =
            Convert.ToHexString(Security.Cryptography.SHA256.HashData(fichiersPage |> List.map (fun (_, c, _) -> c) |> Array.concat)).Substring(0, 12).ToLowerInvariant()

        // pour toute requête : en-têtes, nom de la page, débit, origine
        app.Use(fun (ctx: HttpContext) (suite: RequestDelegate) ->
            task {
                let h = ctx.Response.Headers
                h["Content-Security-Policy"] <- "default-src 'none'; script-src 'self'; style-src 'self'; connect-src 'self'; img-src 'self'; base-uri 'none'; form-action 'none'; frame-ancestors 'none'"
                h["X-Content-Type-Options"] <- "nosniff"
                h["Referrer-Policy"] <- "no-referrer"
                h["Cross-Origin-Opener-Policy"] <- "same-origin"
                h["Cross-Origin-Resource-Policy"] <- "same-origin"
                h["Permissions-Policy"] <- "camera=(), microphone=(), geolocation=(), payment=(), usb=()"
                if https then h["Strict-Transport-Security"] <- "max-age=31536000"
                h.CacheControl <- "no-store"
                h["X-Page"] <- versionPage
                if musique.Restarting() then h["X-Restart"] <- "1"   // la page prévient (api.js)
                let hote = ctx.Request.Host.Host
                let bonHote = if https then String.Equals(hote, page.Host, StringComparison.OrdinalIgnoreCase) else hote = "localhost" || hote = "127.0.0.1"
                let site = string ctx.Request.Headers["Sec-Fetch-Site"]
                let origine = string ctx.Request.Headers.Origin
                let memeSite =
                    (site = "" || site = "same-origin")
                    && (origine = "" || (match Uri.TryCreate(origine, UriKind.Absolute) with | true, u -> String.Equals(u.Authority, ctx.Request.Host.Value, StringComparison.OrdinalIgnoreCase) | _ -> false))
                if not bonHote then ctx.Response.StatusCode <- 421
                elif not ((if ctx.Request.Path.Value = "/api/live" then reglages else requetes).Passe(adresse ctx)) then do! refuser ctx 429 "Trop de requêtes, attendez une minute."
                elif HttpMethods.IsPost ctx.Request.Method && not (config.KofiToken <> "" && ctx.Request.Path.Value = "/api/kofi") && not (memeSite && ctx.Request.HasJsonContentType()) then do! refuser ctx 403 "Requête refusée."
                else
                    try do! suite.Invoke ctx
                    with
                    | Arrangements.Spectateur m when not ctx.Response.HasStarted -> do! refuser ctx 400 m
                    | :? Microsoft.AspNetCore.Http.BadHttpRequestException | :? JsonException when not ctx.Response.HasStarted -> do! refuser ctx 400 "Requête illisible."
                    | :? OperationCanceledException -> ()
                    | e ->
                        eprintfn "page: %s %s: %s" ctx.Request.Method ctx.Request.Path.Value (e.GetBaseException().Message)
                        if not ctx.Response.HasStarted then do! refuser ctx 500 "Ça n'a pas marché, réessayez."
            } :> Task) |> ignore

        for nom in [ "moog.webp"; "wurlitzer.webp"; for s in SynthKnobs.tous do if s.Image <> "" then s.Image ] do
            let image = dePage nom
            app.MapGet("/" + nom, RequestDelegate(fun ctx ->
                ctx.Response.ContentType <- "image/webp"
                ctx.Response.Headers.CacheControl <- "max-age=86400"
                ctx.Response.Body.WriteAsync(image).AsTask())) |> ignore
        for chemin, contenu, genre in fichiersPage do
            app.MapGet(chemin, RequestDelegate(fun ctx ->
                ctx.Response.ContentType <- genre + "; charset=utf-8"
                ctx.Response.Body.WriteAsync(contenu).AsTask())) |> ignore

        let connecte (ctx: HttpContext) =
            match comptes.Qui(jeton ctx) with
            | Some u -> u
            | None -> raise (Arrangements.Spectateur "Connectez-vous d'abord avec Twitch.")
        let corps (ctx: HttpContext) =
            task {
                let! doc = JsonDocument.ParseAsync(ctx.Request.Body, JsonDocumentOptions(MaxDepth = 7), ctx.RequestAborted)   // le plus profond : un point d'une courbe de synthé
                if doc.RootElement.ValueKind <> JsonValueKind.Object then raise (JsonException())
                return doc.RootElement
            }
        let texte (e: JsonElement) (nom: string) =
            match e.TryGetProperty nom with
            | true, v when v.ValueKind = JsonValueKind.String && v.GetString().Length <= 120 -> v.GetString()
            | true, _ -> raise (JsonException())
            | _ -> ""
        let motsCles (e: JsonElement) =
            match e.TryGetProperty "keywords" with
            | true, v when v.ValueKind = JsonValueKind.String && v.GetString().Length <= 300 -> v.GetString()
            | true, _ -> raise (JsonException())
            | _ -> ""
        let entier (e: JsonElement) (nom: string) =
            match e.TryGetProperty nom with
            | true, v when v.ValueKind = JsonValueKind.Number -> (match v.TryGetInt32() with | true, n -> n | _ -> raise (JsonException()))
            | true, _ -> raise (JsonException())
            | _ -> 0
        /// Les champs d'un objet, 40 au plus.
        let champs (e: JsonElement) (nom: string) =
            match e.TryGetProperty nom with
            | true, v when v.ValueKind = JsonValueKind.Object ->
                let l = v.EnumerateObject() |> Seq.truncate 41 |> List.ofSeq
                if l.Length > 40 || l |> List.exists (fun p -> p.Name.Length > 120) then raise (JsonException())
                l |> List.map (fun p -> p.Name, p.Value)
            | true, _ -> raise (JsonException())
            | _ -> []

        /// Les réglages d'un synthé (« tone ») ; un champ absent garde la valeur neutre. Submit les ramène dans leurs bornes.
        let son (e: JsonElement) : Instrumentation.Tone option =
            match e.TryGetProperty "tone" with
            | true, t when t.ValueKind = JsonValueKind.Object ->
                let ou nom neutre = match t.TryGetProperty(nom: string) with | true, _ -> entier t nom | _ -> neutre
                let n = Instrumentation.toneNeutre
                Some { Brightness = entier t "brightness"; Attack = entier t "attack"; Length = entier t "length"; Dynamics = ou "dynamics" n.Dynamics
                       Glide = entier t "glide"; LfoTarget = texte t "lfoTarget"; LfoRate = ou "lfoRate" n.LfoRate
                       LfoDepth = entier t "lfoDepth"; LfoRamp = ou "lfoRamp" n.LfoRamp; Movement = ou "movement" n.Movement
                       Tremolo = ou "tremolo" n.Tremolo; Speaker = ou "speaker" n.Speaker; Amp = ou "amp" n.Amp; Correction = ou "correction" n.Correction
                       Knobs = champs t "knobs" |> List.map (fun (cle, _) -> cle, entier (t.GetProperty "knobs") cle) |> Map.ofList |> SynthKnobs.propres
                       Expert =
                         (match t.TryGetProperty "expert" with
                          | true, e when e.ValueKind = JsonValueKind.Object && e.EnumerateObject() |> Seq.length <= 400 ->
                              [ for p in e.EnumerateObject() -> p.Name, entier e p.Name ] |> Map.ofList |> Expert.clean
                          | true, _ -> raise (JsonException())
                          | _ -> Map.empty) }
            | true, t when t.ValueKind <> JsonValueKind.Null -> raise (JsonException())
            | _ -> None

        let facultatif (e: JsonElement) (nom: string) = match e.TryGetProperty nom with | true, t when t.ValueKind = JsonValueKind.Number -> Some(entier e nom) | _ -> None
        let dureeEcho (e: JsonElement) = match e.TryGetProperty "echoTime" with | true, t when t.ValueKind = JsonValueKind.String -> Some(t.GetString()) | _ -> None
        let mixage (e: JsonElement) =
            champs e "mix" |> List.map (fun (k, v) ->
                if v.ValueKind <> JsonValueKind.Object then raise (JsonException())
                k, ({ Level = entier v "level"; Reverb = entier v "reverb"; Pan = entier v "pan"; Echo = entier v "echo"; EchoType = facultatif v "echoType"; EchoTime = dureeEcho v; EchoFeedback = facultatif v "echoFeedback"; EchoMix = facultatif v "echoMix"; SlurOnset = None; SlurGap = None; RepeatGap = None; Tone = son v }: Instrumentation.Dosage)) |> Map.ofList
        /// Les courbes (« curves ») ; Submit vérifie les mesures, les sons et les bornes.
        let courbes (e: JsonElement) : Curves.Automation =
            let liste (e: JsonElement) (nom: string) lire =
                match e.TryGetProperty nom with
                | true, v when v.ValueKind = JsonValueKind.Array && v.GetArrayLength() <= 100 -> v.EnumerateArray() |> Seq.map (fun p -> if p.ValueKind <> JsonValueKind.Object then raise (JsonException()) else lire p) |> List.ofSeq
                | true, _ -> raise (JsonException())
                | _ -> []
            let points e nom = liste e nom (fun p -> { Curves.Point.Bar = entier p "bar"; Curves.Point.Value = entier p "value" })
            match e.TryGetProperty "curves" with
            | true, c when c.ValueKind = JsonValueKind.Object ->
                { Tempo = points c "tempo"
                  Voices =
                    champs c "voices" |> List.map (fun (voix, v) ->
                        if v.ValueKind <> JsonValueKind.Object then raise (JsonException())
                        voix, { Curves.VoiceCurves.Level = points v "level"; Curves.VoiceCurves.Reverb = points v "reverb"; Curves.VoiceCurves.Pan = points v "pan"; Curves.VoiceCurves.Echo = points v "echo"
                                Curves.VoiceCurves.Sounds = liste v "sounds" (fun p -> { Curves.SoundAt.Bar = entier p "bar"; Curves.SoundAt.Sound = texte p "sound" })
                                Curves.VoiceCurves.Tone = champs v "tone" |> List.map (fun (cle, _) -> cle, points (v.GetProperty "tone") cle) |> Map.ofList }) |> Map.ofList }
            | true, _ -> raise (JsonException())
            | _ -> Curves.none
        let tempo (e: JsonElement) = match e.TryGetProperty "speed" with | true, _ -> entier e "speed" | _ -> 100

        let get (chemin: string) (lire: HttpContext -> obj) = app.MapGet(chemin, RequestDelegate(fun ctx -> ctx.Response.WriteAsJsonAsync(lire ctx))) |> ignore
        let post (chemin: string) (agir: HttpContext -> Task) = app.MapPost(chemin, RequestDelegate agir) |> ignore
        get "/api/works" (fun _ -> musique.Works())
        get "/api/now" (fun _ -> musique.Now())
        get "/api/schedule" (fun ctx ->
            let qui = comptes.Qui(jeton ctx)
            let login = match qui with Some u -> u.Login | None -> ""
            box {| schedule = musique.Schedule(); delay = Option.toNullable (musique.Delay login); login = login
                   follower = (match qui with Some u -> suiveur u | None -> false); chief = (match qui with Some u -> musique.Chief u | None -> false) |})
        get "/api/script/choices" (fun ctx -> musique.Choices(string ctx.Request.Query["movement"]))
        // chaque action du script rend l'heure qui vient, comme elle est devenue
        let script (chemin: string) (agir: JsonElement -> User -> unit) =
            post ("/api/script/" + chemin) (fun ctx ->
                task {
                    let u = connecte ctx
                    let! e = corps ctx
                    if not (suiveur u || musique.Chief u) then do! refuser ctx 403 "Il faut suivre la chaîne pour écrire dans le script. Si vous venez de la suivre, attendez cinq minutes."
                    // la chaîne et les modérateurs préparent toute l'heure d'avance
                    elif not (musique.Chief u) && not (lignes.Passe u.Id) then do! refuser ctx 429 "Trop de changements, attendez un peu."
                    else
                        agir e u
                        do! repondre ctx 200 {| ok = true |}
                })
        let vrai (e: JsonElement) (nom: string) = match e.TryGetProperty nom with | true, v -> v.ValueKind = JsonValueKind.True | _ -> false
        script "piece" (fun e u -> musique.AddPiece (texte e "movement") (match e.TryGetProperty "version" with | true, _ -> entier e "version" | _ -> 0) u)
        script "line" (fun e u -> musique.AddLine (texte e "movement") (entier e "bar") (texte e "what") u)
        script "line/move" (fun e u -> musique.MoveLine (entier e "id") (entier e "bar") u)
        script "line/remove" (fun e u -> musique.RemoveLine (entier e "id") u)
        script "piece/move" (fun e u -> musique.MovePiece (entier e "id") (vrai e "earlier") u)
        script "piece/remove" (fun e u -> musique.RemovePiece (entier e "id") (entier e "version") (texte e "movement") u)
        get "/api/downloads" (fun _ -> musique.Downloads())
        // le seul fichier servi : son chemin vient du numéro d'un arrangement, jamais du visiteur
        app.MapGet("/api/download", RequestDelegate(fun ctx ->
            task {
                let u = connecte ctx
                let chemin, nom = musique.Download(match Int32.TryParse(string ctx.Request.Query["id"]) with | true, n -> n | _ -> 0)
                if not (enTrain.TryAdd(u.Id, true)) then do! refuser ctx 429 "Un seul téléchargement à la fois : attendez la fin du premier."
                else
                try
                 if not (telechargements.Passe u.Id) then do! refuser ctx 429 "Dix téléchargements en dix minutes, c'est le maximum. Attendez un peu."
                 elif not (envoisFichiers.Wait 0) then do! refuser ctx 503 "Trop de téléchargements en ce moment, réessayez dans une minute."
                 else
                    try
                        use f = new FileStream(chemin, FileMode.Open, FileAccess.Read, FileShare.ReadWrite ||| FileShare.Delete, 65536, true)
                        ctx.Response.ContentType <- "audio/mpeg"
                        ctx.Response.ContentLength <- Nullable f.Length
                        let joint = Microsoft.Net.Http.Headers.ContentDispositionHeaderValue "attachment"
                        joint.SetHttpFileName nom
                        ctx.Response.Headers.ContentDisposition <- string joint
                        do! f.CopyToAsync(ctx.Response.Body, ctx.RequestAborted)
                    finally envoisFichiers.Release() |> ignore
                finally enTrain.TryRemove u.Id |> ignore
            })) |> ignore
        get "/api/voices" (fun ctx ->
            let depart = match Int32.TryParse(string ctx.Request.Query["from"]) with | true, n when n > 0 -> n | _ -> 0
            musique.Voices (string ctx.Request.Query["movement"]) depart)
        get "/api/expert" (fun ctx -> musique.Expert(string ctx.Request.Query["sound"]))
        let moi (u: User) = box {| login = u.Login; follower = suiveur u; mine = musique.Mine u; live = musique.Live u |}
        get "/api/me" (fun ctx ->
            let j = jeton ctx
            if j = "" then box {| login = "" |}
            else
                match comptes.Qui j with
                | Some u -> moi u
                | None ->
                    match comptes.Avancer j with
                    | Choice1Of3(neuf, u) ->
                        cookie ctx neuf
                        moi u
                    | Choice2Of3(code, url) -> box {| login = ""; code = code; url = url |}
                    | Choice3Of3 erreur ->
                        // jeton inconnu sans erreur : un autre onglet vient peut-être de recevoir la séance, on n'efface pas son cookie
                        if erreur <> "" then cookie ctx ""
                        box {| login = ""; error = erreur |})
        post "/api/login" (fun ctx ->
            task {
                match (match jeton ctx with "" -> Choice3Of3 "" | j when (comptes.Qui j).IsSome -> Choice3Of3 "" | j -> comptes.Avancer j) with
                | Choice2Of3(code, url) -> do! repondre ctx 200 {| code = code; url = url |}
                | _ ->
                    if not (connexions.Passe(adresse ctx) && connexionsTous.Passe "") then do! refuser ctx 429 "Trop d'essais de connexion, réessayez dans dix minutes."
                    else
                        let! (neuf, code, url) = comptes.Commencer()
                        cookie ctx neuf
                        do! repondre ctx 200 {| code = code; url = url |}
            })
        post "/api/logout" (fun ctx ->
            comptes.Quitter(jeton ctx)
            cookie ctx ""
            repondre ctx 200 {| login = "" |})
        // « save » : seulement enregistré, sans entrer dans la file ni s'annoncer dans le chat
        post "/api/submit" (fun ctx ->
            task {
                let u = connecte ctx
                let! e = corps ctx
                let envoie = match e.TryGetProperty "save" with | true, v -> v.ValueKind <> JsonValueKind.True | _ -> true
                if not (suiveur u) then do! refuser ctx 403 "Il faut suivre la chaîne pour enregistrer ou envoyer un arrangement. Si vous venez de la suivre, attendez cinq minutes."
                elif not envoie && not (retouches.Passe u.Id) then do! refuser ctx 429 "Trop de changements, attendez un peu."
                elif envoie && not (envois.Passe u.Id) then do! refuser ctx 429 "Six envois en dix minutes, c'est le maximum. Attendez un peu."
                else
                    let sons = champs e "sounds" |> List.map (fun (k, v) -> k, (if v.ValueKind = JsonValueKind.String then v.GetString() else raise (JsonException()))) |> Map.ofList
                    let remplace = match e.TryGetProperty "replace" with | true, v -> v.ValueKind = JsonValueKind.True | _ -> false
                    do! repondre ctx 200 (musique.Submit (texte e "movement") (entier e "from") remplace envoie sons (mixage e) (tempo e) (courbes e) u (motsCles e))
            })
        post "/api/send" (fun ctx ->
            task {
                let u = connecte ctx
                let! e = corps ctx
                if not (suiveur u) then do! refuser ctx 403 "Il faut suivre la chaîne pour envoyer un arrangement. Si vous venez de la suivre, attendez cinq minutes."
                elif not (envois.Passe u.Id) then do! refuser ctx 429 "Six envois en dix minutes, c'est le maximum. Attendez un peu."
                else do! repondre ctx 200 (musique.Send (entier e "id") u)
            })
        post "/api/live" (fun ctx ->
            task {
                let u = connecte ctx
                let! e = corps ctx
                // un compte banni ne suit plus la chaîne : il ne règle plus rien non plus
                if not (suiveur u) then do! refuser ctx 403 "Il faut suivre la chaîne pour régler son arrangement en direct."
                else
                    musique.LiveMix (entier e "id") (mixage e) (tempo e) u
                    do! repondre ctx 200 {| live = musique.Live u |}
            })
        post "/api/live/end" (fun ctx ->
            task {
                let u = connecte ctx
                let! e = corps ctx
                let garder = match e.TryGetProperty "keep" with | true, v -> v.ValueKind = JsonValueKind.True | _ -> false
                if garder && not (suiveur u) then do! refuser ctx 403 "Il faut suivre la chaîne pour garder ces réglages."
                else
                    musique.LiveEnd (entier e "id") garder u
                    do! repondre ctx 200 (moi u)
            })
        post "/api/keywords" (fun ctx ->
            task {
                let u = connecte ctx
                let! e = corps ctx
                if not (retouches.Passe u.Id) then do! refuser ctx 429 "Trop de changements, attendez un peu."
                else
                    musique.Keywords (entier e "id") u (motsCles e)
                    do! repondre ctx 200 (moi u)
            })
        post "/api/remove" (fun ctx ->
            task {
                let u = connecte ctx
                let! e = corps ctx
                musique.Remove (entier e "id") u
                do! repondre ctx 200 (moi u)
            })
        // Ko-fi annonce un don : son serveur n'a ni cookie ni origine, seul le jeton le fait reconnaître
        if config.KofiToken <> "" then
            let recus = Queue<string>()   // Ko-fi répète un message resté sans réponse
            post "/api/kofi" (fun ctx ->
                task {
                    if not (dons.Passe "") then ctx.Response.StatusCode <- 429
                    elif not ctx.Request.HasFormContentType then ctx.Response.StatusCode <- 415
                    else
                        let! f = ctx.Request.ReadFormAsync ctx.RequestAborted
                        match Alerts.lireKofi config.KofiToken (string f["data"]) with
                        | None -> ctx.Response.StatusCode <- 403
                        | Some(nom, id) ->
                            let neuf =
                                lock recus (fun () ->
                                    if id <> "" && recus.Contains id then false
                                    else
                                        recus.Enqueue id
                                        if recus.Count > 100 then recus.Dequeue() |> ignore
                                        true)
                            if neuf then don nom
                            ctx.Response.StatusCode <- 200
                })
        try
            app.StartAsync().Wait()
            // le dossier du socket n'est partagé qu'avec Caddy, qui tourne sous un autre compte
            if socket <> "" then File.SetUnixFileMode(socket, enum<UnixFileMode> 0o666)
            printfn "page: viewers' page on %s%s" page.Listen (if https then sprintf " (https://%s)" page.Host else "")
            Some(app :> IHost)
        with e ->
            // la musique ne dépend pas de la page
            eprintfn "page: not started: %s" (e.GetBaseException().Message)
            None
