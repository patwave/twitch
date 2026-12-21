/// Liste en mémoire des viewers autorisés à envoyer des commandes (= followers).
/// Non persistée : vide au redémarrage jusqu'au prochain rafraîchissement.
module TwitchOsc.Followers

open System
open System.Collections.Concurrent
open TwitchOsc.Config

type Viewer =
    { user_id: string
      user_name: string
      added_at: string }

let private store = ConcurrentDictionary<string, Viewer>()

let add (userId: string) (userName: string) =
    if not (String.IsNullOrEmpty userId) then
        store[userId] <-
            { user_id = userId
              user_name = (if String.IsNullOrEmpty userName then "?" else userName)
              added_at = DateTime.UtcNow.ToString "o" }

let isAllowed (userId: string) =
    not (String.IsNullOrEmpty userId) && store.ContainsKey userId

let getAll () = store.Values |> Seq.toArray

/// Recharge la liste depuis Helix (token du chat, renouvelé une fois s'il est refusé). La liste reste lisible
/// pendant ce temps : on ajoute les nouveaux et on retire les partis, sans la vider.
let refreshFromHelix (config: Config) (tokens: Token.Service) =
    task {
        let clientId = config.Twitch.ClientId
        let api = config.Twitch.ApiUrl

        if clientId = "" || config.Chat.Channel = "" || tokens.Access = "" then
            return failwith "TWITCH_CLIENT_ID, CHAT_CHANNEL et un token du chat requis"
        else
            let lire (token: string) =
                task {
                    let! broadcasterId = Helix.getBroadcasterId api clientId token config.Chat.Channel
                    return! Helix.getAllFollowers api clientId token broadcasterId
                }

            let token = tokens.Access
            let mutable followers = []

            try
                let! liste = lire token
                followers <- liste
            with Helix.Unauthorized m ->
                let! renouvele = tokens.Renew token
                if not renouvele then failwithf "token refusé (%s)" m
                let! liste = lire tokens.Access
                followers <- liste

            let avant = store.Count
            let presents = followers |> List.map fst |> set

            for id in List.ofSeq store.Keys do
                if not (presents.Contains id) then store.TryRemove id |> ignore

            for (id, name) in followers do
                if not (store.ContainsKey id) then add id name

            if store.Count <> avant then
                printfn "Viewers autorisés (followers) : %d." store.Count

            return store.Count
    }
