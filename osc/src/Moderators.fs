/// Qui modère le chat, d'après le badge de ses messages : la page de l'heure qui vient s'en sert pour laisser les modérateurs toucher à tout.
/// Twitch n'en donne la liste qu'avec un droit de plus sur la chaîne ; ici, un modérateur est reconnu dès son premier message, pour trente jours.
/// Un message sans le badge l'oublie.
module TwitchOsc.Moderators

open System
open System.Collections.Concurrent
open System.IO
open System.Text.Json

let private memory = TimeSpan.FromDays 30.0
let private seen = ConcurrentDictionary<string, DateTime>()
let mutable private file = ""

let load (stateDir: string) =
    file <- Path.Combine(stateDir, "moderators.json")
    try
        for e in JsonSerializer.Deserialize<Map<string, DateTime>>(File.ReadAllText file) do seen[e.Key] <- e.Value
    with _ -> ()

/// Un message de ce compte ; écrit au plus une fois par jour et par personne.
let hear (userId: string) (moderator: bool) =
    if userId <> "" then
        let known, at = seen.TryGetValue userId
        let changed =
            if moderator then
                let fresh = known && DateTime.UtcNow - at < TimeSpan.FromDays 1.0
                if not fresh then seen[userId] <- DateTime.UtcNow
                not fresh
            else fst (seen.TryRemove userId)
        if changed && file <> "" then Rotation.writeJson file (seen |> Seq.map (fun e -> e.Key, e.Value) |> Map.ofSeq)

let isOne (userId: string) =
    match seen.TryGetValue userId with
    | true, at -> DateTime.UtcNow - at < memory
    | _ -> false
