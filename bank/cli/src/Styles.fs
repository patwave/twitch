/// Les styles de musique (styles.toml, à la racine de la banque). Un morceau en porte plusieurs, et un style a zéro, un ou plusieurs
/// parents : l'amapiano vient de la house et du kwaito. Chercher un style trouve aussi ceux qui en viennent.
module Banque.Styles

open System
open System.IO
open Tomlyn.Model

type Style =
    { Id: string
      Name: string
      Aliases: string list
      Parents: string list
      Region: string list      // du plus précis au plus large
      Since: int option }

let private lire (fichier: string) : Map<string, Style> =
    let table = Tomlyn.Toml.ToModel(File.ReadAllText fichier)
    [ for kv in table do
        match kv.Value with
        | :? TomlTable as t ->
            let mots (cle: string) = match t.TryGetValue cle with | true, (:? TomlArray as a) -> [ for x in a do match x with :? string as s -> yield s | _ -> () ] | _ -> []
            yield kv.Key,
                  { Id = kv.Key
                    Name = (match t.TryGetValue "name" with | true, (:? string as s) -> s | _ -> kv.Key)
                    Aliases = mots "aliases"; Parents = mots "parents"; Region = mots "region"
                    Since = (match t.TryGetValue "since" with | true, (:? int64 as n) -> Some(int n) | _ -> None) }
        | _ -> () ]
    |> Map.ofList

let mutable private lu: (string * DateTime * Map<string, Style>) option = None

/// Tous les styles connus, relus quand le fichier change ; vide sans styles.toml.
let catalogue (racine: string) =
    let fichier = Path.Combine(racine, "styles.toml")
    if not (File.Exists fichier) then Map.empty
    else
        let quand = File.GetLastWriteTimeUtc fichier
        match lu with
        | Some(f, q, c) when f = fichier && q = quand -> c
        | _ ->
            let c = lire fichier
            lu <- Some(fichier, quand, c)
            c

/// Ces styles et tous ceux dont ils viennent, chacun une fois ; un nom inconnu est sauté (bank doctor le signale).
let lignee (catalogue: Map<string, Style>) (ids: string list) : Style list =
    let rec suivre (vus: Style list) = function
        | [] -> List.rev vus
        | id :: reste ->
            match catalogue.TryFind id with
            | Some s when not (vus |> List.exists (fun v -> v.Id = id)) -> suivre (s :: vus) (reste @ s.Parents)
            | _ -> suivre vus reste
    suivre [] ids

/// Les façons de nommer un style.
let noms (s: Style) = s.Name :: s.Aliases
