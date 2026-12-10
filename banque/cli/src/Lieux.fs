/// Où sont les choses : les scripts de banque/, la banque, les œuvres et leurs mouvements.
/// Aucun chemin en dur : les scripts sont les voisins de cette source (__SOURCE_DIRECTORY__,
/// fixé à la compilation), la banque se trouve par --banque, $BANQUE, en remontant depuis le
/// dossier courant jusqu'à banque.json, ou à côté du dépôt twitch (les dépôts vivent sous ~/repo).
module Banque.Lieux

open System
open System.IO

/// Dossier des scripts F# de la banque (twitch/banque).
let outils = Path.GetFullPath(Path.Combine(__SOURCE_DIRECTORY__, "..", ".."))

let script nom = Path.Combine(outils, nom)

let rec private remonter (d: string) =
    if String.IsNullOrEmpty d then None
    elif File.Exists(Path.Combine(d, "banque.json")) then Some d
    else remonter (Path.GetDirectoryName d)

/// Racine de la banque.
let racine (option: string option) =
    let candidats =
        [ option
          Option.ofObj (Environment.GetEnvironmentVariable "BANQUE")
          remonter (Directory.GetCurrentDirectory())
          // dépôt voisin : <repo>/twitch/banque → <repo>/stream-midi
          Some(Path.Combine(outils, "..", "..", "stream-midi")) ]
    candidats
    |> List.choose id
    |> List.map Path.GetFullPath
    |> List.tryFind (fun d -> File.Exists(Path.Combine(d, "banque.json")))
    |> function
        | Some d -> d
        | None -> failwith "banque introuvable : donner --banque <dossier>, ou $BANQUE, ou se placer dedans"

/// Une œuvre : un dossier qui a un construction.json (sa source se reconstruit).
type Oeuvre = { Nom: string; Dossier: string }

let oeuvres (racine: string) =
    Directory.GetFiles(racine, "construction.json", SearchOption.AllDirectories)
    |> Array.map Path.GetDirectoryName
    |> Array.sort
    |> Array.map (fun d -> { Nom = Path.GetRelativePath(racine, d); Dossier = d })
    |> List.ofArray

/// Œuvres désignées par un nom court (L-Hiver), un chemin relatif à la banque ou un chemin ; toutes
/// si rien n'est donné.
let choisir (racine: string) (noms: string list) =
    let toutes = oeuvres racine
    if noms.IsEmpty then toutes
    else
        noms |> List.collect (fun n ->
            let complet = Path.GetFullPath n
            match toutes |> List.filter (fun o ->
                    o.Dossier = complet || o.Nom = n || Path.GetFileName o.Dossier = n
                    || o.Nom.EndsWith("/" + n)) with
            | [] -> failwithf "œuvre inconnue : %s (banque status les liste)" n
            | l -> l)
        |> List.distinct

/// Mouvements d'une œuvre : ses MIDI de partition (pas les .joue.mid).
let mouvements (o: Oeuvre) =
    Directory.GetFiles(o.Dossier, "*.mid")
    |> Array.filter (fun f -> not (f.EndsWith ".joue.mid"))
    |> Array.sort
    |> List.ofArray

let joue (mid: string) = Path.ChangeExtension(mid, ".joue.mid")
let evenements (mid: string) = Path.ChangeExtension(mid, ".evenements.tsv")
let descriptif (mid: string) = Path.ChangeExtension(mid, ".toml")
