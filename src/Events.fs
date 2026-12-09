/// Normalisation des événements EventSub et correspondance vers les adresses OSC.
/// Le patch Pd dépend de ce format exact : voir le tableau « Adresses OSC » du README.
module TwitchOsc.Events

open System.Text.Json
open TwitchOsc.Osc

type TwitchEvent =
    | Follow of userId: string * userName: string
    | Sub of userName: string * tier: string
    | Cheer of userName: string * bits: int
    | Raid of fromBroadcaster: string * viewers: int
    | Other of subscriptionType: string * rawJson: string

let private str (e: JsonElement) (name: string) =
    match e.TryGetProperty name with
    | true, v when v.ValueKind = JsonValueKind.String -> v.GetString()
    | true, v when v.ValueKind = JsonValueKind.Number -> v.GetRawText()
    | _ -> null

let private int (e: JsonElement) (name: string) =
    match e.TryGetProperty name with
    | true, v when v.ValueKind = JsonValueKind.Number ->
        match v.TryGetInt32() with
        | true, i -> i
        | _ -> 0
    | true, v when v.ValueKind = JsonValueKind.String ->
        match System.Int32.TryParse(v.GetString()) with
        | true, i -> i
        | _ -> 0
    | _ -> 0

let private orElse (fallback: string) (s: string) =
    if System.String.IsNullOrEmpty s then fallback else s

let private userName e =
    str e "user_name" |> orElse (str e "user_login") |> orElse ""

/// Transforme le payload EventSub (subscription.type + event) en événement typé.
let parse (subscriptionType: string) (event: JsonElement) : TwitchEvent =
    match subscriptionType with
    | "channel.follow" -> Follow(str event "user_id" |> orElse "", userName event)
    | "channel.subscribe"
    | "channel.subscription.message" -> Sub(userName event, str event "tier" |> orElse "1000")
    | "channel.cheer" -> Cheer(userName event, int event "bits")
    | "channel.raid" -> Raid(str event "from_broadcaster_user_name" |> orElse "", int event "viewers")
    | other -> Other(other, event.GetRawText())

/// Adresse et arguments OSC envoyés à Pd pour un événement.
let toOsc (event: TwitchEvent) : string * OscArg list =
    match event with
    | Follow(_, name) -> "/twitch/follow", [ S name ]
    | Sub(name, tier) -> "/twitch/sub", [ S name; S tier ]
    | Cheer(name, bits) -> "/twitch/bits", [ S name; I bits ]
    | Raid(from, viewers) -> "/twitch/raid", [ S from; I viewers ]
    | Other(t, json) -> "/twitch/event", [ S t; S json ]
