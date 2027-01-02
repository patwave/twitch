/// !annule : ce que le bot a compris de chacun, pour pouvoir l'annuler, le plus récent d'abord. Gardé le temps d'un stream ; ce qui survit à une relance
/// du serveur (une demande, un changement prévu, un envoi) s'annule encore après elle (<état>/undo.json).
module TwitchOsc.Undo

open System
open System.IO
open System.Text.Json

/// Ce qu'une annulation a donné.
type Outcome =
    | Nothing                      // rien à annuler de cette personne
    | Cancelled of string          // ce qui est annulé
    | Shared of string             // sa demande est retirée, mais d'autres en parlent aussi
    | TooLate of string            // le morceau joue déjà

/// Ce qu'il faut pour annuler encore après une relance. Kind : « asked », « line », « sent » ; Id : son numéro ; Extra : selon le genre.
type Kept = { Kind: string; Id: int; Extra: string }

/// Une entrée du fichier.
type Saved = { Who: string; What: string; Key: string; At: DateTime; Kept: Kept }

type private Entry = { Who: string; What: string; Key: string; At: DateTime; Kept: Kept option
                       Undo: (unit -> (string -> Outcome)) option }   // None : lu dans le fichier, après une relance

/// Un stream, même long.
let private memoire = TimeSpan.FromHours 12.0
/// Passé ce temps, une demande déjà jouée ne répond plus « trop tard » : !annule cherche plus loin ce qui attend encore.
let private recent = TimeSpan.FromMinutes 30.0
let private parPersonne = 30

type Journal(fichier: string, maintenant: unit -> DateTime) =
    let verrou = obj ()
    let pareil (a: string) (b: string) = String.Equals(a, b, StringComparison.OrdinalIgnoreCase)
    // les plus récentes en tête
    let mutable entrees: Entry list =
        try
            if not (File.Exists fichier) then []
            else
                JsonSerializer.Deserialize<Saved list>(File.ReadAllText fichier)
                |> List.map (fun s -> { Who = s.Who; What = s.What; Key = s.Key; At = s.At; Kept = Some s.Kept; Undo = None })
        with e -> eprintfn "undo: %s" e.Message; []
    let ecrire () =
        let gardees: Saved list = entrees |> List.choose (fun e -> e.Kept |> Option.map (fun k -> { Saved.Who = e.Who; What = e.What; Key = e.Key; At = e.At; Kept = k }))
        Rotation.writeJson fichier gardees

    /// `key` : la même chose redite remplace la précédente, une annulation suffit. `kept` : None si une relance l'efface de toute façon.
    member _.Add(who: string, what: string, key: string, kept: Kept option, undo: unit -> (string -> Outcome)) =
        lock verrou (fun () ->
            let limite = maintenant () - memoire
            let reste = entrees |> List.filter (fun e -> e.At > limite && not (pareil e.Who who && e.Key = key))
            let siennes, autres = reste |> List.partition (fun e -> pareil e.Who who)
            let siennes = List.truncate (parPersonne - 1) siennes
            entrees <- { Who = who; What = what; Key = key; At = maintenant (); Kept = kept; Undo = Some undo } :: (siennes @ autres |> List.sortByDescending (fun e -> e.At))
            ecrire ())

    /// Annule la dernière demande de cette personne ; encore une fois : celle d'avant. Ce qui n'a plus d'effet est sauté.
    /// `refaire` : comment annuler, après une relance, ce que cette personne avait demandé.
    member _.Cancel(who: string, refaire: Kept -> (string -> Outcome)) =
        let prendre () =
            lock verrou (fun () ->
                match entrees |> List.tryFind (fun e -> pareil e.Who who && e.At > maintenant () - memoire) with
                | Some e ->
                    entrees <- entrees |> List.filter (fun x -> not (obj.ReferenceEquals(x, e)))
                    ecrire ()
                    Some e
                | None -> None)
        let rec chercher () =
            match prendre () with
            | None -> Nothing
            | Some e ->
                let annule = match e.Undo, e.Kept with Some f, _ -> f () | None, Some k -> refaire k | None, None -> fun _ -> Nothing
                match annule e.What with
                | Nothing -> chercher ()
                | TooLate _ when e.At < maintenant () - recent -> chercher ()
                | fait -> fait
        chercher ()
