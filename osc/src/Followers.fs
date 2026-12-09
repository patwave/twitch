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

/// Recharge la liste depuis Helix (CHAT_OAUTH_TOKEN + CHAT_CHANNEL).
let refreshFromHelix (config: Config) =
    task {
        let clientId = config.Twitch.ClientId
        let chat = config.Chat

        if clientId = "" || chat.Channel = "" || chat.OAuthToken = "" then
            eprintfn "Impossible de rafraîchir les followers : TWITCH_CLIENT_ID, CHAT_CHANNEL et CHAT_OAUTH_TOKEN requis."
            return 0
        else
            let! broadcasterId = Helix.getBroadcasterId clientId chat.OAuthToken chat.Channel
            let! followers = Helix.getAllFollowers clientId chat.OAuthToken broadcasterId
            store.Clear()

            for (id, name) in followers do
                add id name

            printfn "Viewers autorisés (followers) : %d chargés." store.Count
            return store.Count
    }
