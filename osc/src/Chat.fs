/// Chat Twitch en IRC brut (TLS, irc.chat.twitch.tv:6697), sans tmi.js.
/// - Tous les messages → /twitch/chat s username s message
/// - Commandes (préfixe !) des followers uniquement → /twitch/command s username s command s args
module TwitchOsc.Chat

open System
open System.IO
open System.Net.Security
open System.Net.Sockets
open System.Text
open System.Threading
open System.Threading.Tasks
open TwitchOsc.Config
open TwitchOsc.Osc

type IrcLine =
    { Tags: Map<string, string>
      Prefix: string
      Command: string
      Params: string list }

/// Déséchappement des valeurs de tags IRCv3 (\s espace, \: point-virgule…).
let private unescapeTag (v: string) =
    let sb = StringBuilder()
    let mutable i = 0

    while i < v.Length do
        if v[i] = '\\' && i + 1 < v.Length then
            match v[i + 1] with
            | 's' -> sb.Append ' ' |> ignore
            | ':' -> sb.Append ';' |> ignore
            | 'r' -> sb.Append '\r' |> ignore
            | 'n' -> sb.Append '\n' |> ignore
            | c -> sb.Append c |> ignore

            i <- i + 2
        else
            sb.Append v[i] |> ignore
            i <- i + 1

    sb.ToString()

/// Découpe une ligne IRC : [@tags] [:prefix] COMMAND params [:trailing]
let parseLine (line: string) : IrcLine =
    let mutable rest = line
    let mutable tags = Map.empty
    let mutable prefix = ""

    let takeWord () =
        match rest.IndexOf ' ' with
        | -1 ->
            let w = rest
            rest <- ""
            w
        | i ->
            let w = rest.Substring(0, i)
            rest <- rest.Substring(i + 1).TrimStart ' '
            w

    if rest.StartsWith "@" then
        tags <-
            takeWord().Substring(1).Split ';'
            |> Array.map (fun kv ->
                match kv.IndexOf '=' with
                | -1 -> kv, ""
                | i -> kv.Substring(0, i), unescapeTag (kv.Substring(i + 1)))
            |> Map.ofArray

    if rest.StartsWith ":" then
        prefix <- takeWord().Substring 1

    let command = takeWord ()
    let parameters = ResizeArray<string>()

    while rest <> "" do
        if rest.StartsWith ":" then
            parameters.Add(rest.Substring 1)
            rest <- ""
        else
            parameters.Add(takeWord ())

    { Tags = tags
      Prefix = prefix
      Command = command
      Params = List.ofSeq parameters }

/// Découpe "!bass 80" → Some ("bass", "80") si le message commence par le préfixe.
let parseCommand (prefix: string) (message: string) =
    if message.StartsWith prefix then
        let rest = message.Substring(prefix.Length).Trim()

        match rest.IndexOf ' ' with
        | -1 -> Some(rest, "")
        | i -> Some(rest.Substring(0, i), rest.Substring(i + 1))
    else
        None

let private handleMessage (osc: Sender) (prefix: string) (line: IrcLine) =
    let message =
        match line.Params with
        | [ _; msg ] -> msg
        | _ -> ""

    let tag k =
        line.Tags |> Map.tryFind k |> Option.defaultValue ""

    let login =
        match line.Prefix.IndexOf '!' with
        | -1 -> line.Prefix
        | i -> line.Prefix.Substring(0, i)

    let name =
        [ tag "display-name"; login; "?" ] |> List.find (fun s -> s <> "")

    osc.Send("/twitch/chat", [ S name; S message ])

    match parseCommand prefix message with
    | Some(command, args) when Followers.isAllowed (tag "user-id") ->
        osc.Send("/twitch/command", [ S name; S command; S args ])
    | _ -> ()

/// Canal rejoint, pour le dock.
let mutable connected = false

/// Twitch envoie un PING toutes les 5 minutes environ : un silence plus long est une liaison morte, que TCP
/// peut ne jamais signaler (téléphone, tunnel).
let private silenceMax = TimeSpan.FromMinutes 8.0

/// Une session : connexion, authentification, lecture jusqu'à coupure.
/// Renvoie false si l'authentification a échoué (inutile de réessayer).
let private session (chat: ChatConfig) (token: string) (osc: Sender) (ct: CancellationToken) =
    task {
        use tcp = new TcpClient()
        do! tcp.ConnectAsync("irc.chat.twitch.tv", 6697, ct)
        use ssl = new SslStream(tcp.GetStream())
        do! ssl.AuthenticateAsClientAsync "irc.chat.twitch.tv"
        use reader = new StreamReader(ssl, UTF8Encoding false)
        use writer = new StreamWriter(ssl, UTF8Encoding false, NewLine = "\r\n", AutoFlush = true)

        let login = (if chat.Username <> "" then chat.Username else chat.Channel).ToLowerInvariant()

        let prefix =
            match chat.CommandPrefix.Trim() with
            | "" -> "!"
            | p -> p

        do! writer.WriteLineAsync "CAP REQ :twitch.tv/tags twitch.tv/commands"
        do! writer.WriteLineAsync $"PASS oauth:{token}"
        do! writer.WriteLineAsync $"NICK {login}"
        do! writer.WriteLineAsync $"JOIN #{chat.Channel}"

        let mutable authOk = true
        let mutable running = true

        while running && not ct.IsCancellationRequested do
            let! raw = reader.ReadLineAsync(ct).AsTask().WaitAsync(silenceMax, ct)

            if isNull raw then
                running <- false
            else
                let line = parseLine raw

                match line.Command with
                | "PING" -> do! writer.WriteLineAsync $"PONG :{List.tryHead line.Params |> Option.defaultValue String.Empty}"
                | "PRIVMSG" -> handleMessage osc prefix line
                | "RECONNECT" -> running <- false
                | "001" -> ()
                | "JOIN" when line.Prefix.StartsWith(login + "!") ->
                    connected <- true
                    printfn "Chat connecté au canal #%s" chat.Channel
                | "NOTICE" ->
                    let text = List.tryLast line.Params |> Option.defaultValue ""
                    eprintfn "Chat Twitch : %s" text

                    if text.Contains "authentication failed" || text.Contains "Improperly formatted auth" then
                        authOk <- false
                        running <- false
                | _ -> ()

        return authOk
    }

/// Lance le client chat en tâche de fond, avec reconnexion automatique.
let start (chat: ChatConfig) (tokens: Token.Service) (osc: Sender) (ct: CancellationToken) =
    if chat.Channel = "" then
        eprintfn "Chat désactivé : CHAT_CHANNEL requis."
    else
        Task.Run(
            Func<Task>(fun () ->
                task {
                    let mutable delay = 1
                    let mutable again = true

                    // token refusé et impossible à renouveler : on attend qu'une connexion en donne un autre
                    let attendreUnAutre (refuse: string) =
                        task {
                            eprintfn "Chat en attente : connecter le chat à Twitch depuis le dock."

                            while tokens.Access = refuse do
                                do! Task.Delay(1000, ct)
                        }

                    while again && not ct.IsCancellationRequested do
                        try
                            let token = tokens.Access

                            if token = "" then
                                do! attendreUnAutre token
                            else
                                let! ok = session chat token osc ct

                                if ok then
                                    delay <- 1
                                else
                                    let! renouvele = tokens.Renew token
                                    if not renouvele then do! attendreUnAutre token
                        with
                        | :? OperationCanceledException -> again <- false
                        | ex -> eprintfn "Erreur connexion chat Twitch : %s" ex.Message

                        connected <- false

                        if again && not ct.IsCancellationRequested then
                            do! Task.Delay(TimeSpan.FromSeconds(float delay), ct)
                            delay <- min 30 (delay * 2)
                }
                :> Task),
            ct
        )
        |> ignore
