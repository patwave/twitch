/// !annule : ce que le bot a compris de chacun, pour pouvoir l'annuler, le plus récent d'abord. En mémoire seulement, oublié après une demi-heure.
module TwitchOsc.Undo

open System

/// Ce qu'une annulation a donné.
type Outcome =
    | Nothing                      // rien à annuler de cette personne
    | Cancelled of string          // ce qui est annulé
    | Shared of string             // sa demande est retirée, mais d'autres en parlent aussi
    | TooLate of string            // le morceau joue déjà

type private Entry = { Who: string; What: string; Key: string; At: DateTime; Undo: unit -> (string -> Outcome) }

let private memoire = TimeSpan.FromMinutes 30.0
let private parPersonne = 10

type Journal(maintenant: unit -> DateTime) =
    let verrou = obj ()
    let mutable entrees: Entry list = []   // la plus récente en tête
    let pareil (a: string) (b: string) = String.Equals(a, b, StringComparison.OrdinalIgnoreCase)

    /// `key` : la même chose redite remplace la précédente, une annulation suffit.
    member _.Add(who: string, what: string, key: string, undo: unit -> (string -> Outcome)) =
        lock verrou (fun () ->
            let limite = maintenant () - memoire
            let reste = entrees |> List.filter (fun e -> e.At > limite && not (pareil e.Who who && e.Key = key))
            let siennes, autres = reste |> List.partition (fun e -> pareil e.Who who)
            let siennes = List.truncate (parPersonne - 1) siennes
            entrees <- { Who = who; What = what; Key = key; At = maintenant (); Undo = undo } :: (siennes @ autres |> List.sortByDescending (fun e -> e.At)))

    /// Annule la dernière demande de cette personne ; encore une fois : celle d'avant.
    member _.Cancel(who: string) =
        let prise =
            lock verrou (fun () ->
                match entrees |> List.tryFind (fun e -> pareil e.Who who && e.At > maintenant () - memoire) with
                | Some e ->
                    entrees <- entrees |> List.filter (fun x -> not (obj.ReferenceEquals(x, e)))
                    Some e
                | None -> None)
        match prise with
        | Some e -> e.Undo () e.What
        | None -> Nothing
