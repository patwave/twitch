/// Où sont les choses : les scripts de bank/, la banque, les œuvres et leurs mouvements.
/// Aucun chemin en dur : les scripts sont les voisins de cette source (__SOURCE_DIRECTORY__,
/// fixé à la compilation), la banque se trouve par --bank, $BANK, en remontant depuis le
/// dossier courant jusqu'à bank.json, ou à côté du dépôt twitch (les dépôts vivent sous ~/repo).
module Banque.Lieux

open System
open System.IO

/// Dossier des scripts F# de la banque (twitch/bank).
let outils = Path.GetFullPath(Path.Combine(__SOURCE_DIRECTORY__, "..", ".."))

let script nom = Path.Combine(outils, nom)

let rec private remonter (d: string) =
    if String.IsNullOrEmpty d then None
    elif File.Exists(Path.Combine(d, "bank.json")) then Some d
    else remonter (Path.GetDirectoryName d)

/// Racine de la banque.
let racine (option: string option) =
    let candidats =
        [ option
          Option.ofObj (Environment.GetEnvironmentVariable "BANK")
          remonter (Directory.GetCurrentDirectory())
          // dépôt voisin : <repo>/twitch/bank → <repo>/stream-midi
          Some(Path.Combine(outils, "..", "..", "stream-midi")) ]
    candidats
    |> List.choose id
    |> List.map Path.GetFullPath
    |> List.tryFind (fun d -> File.Exists(Path.Combine(d, "bank.json")))
    |> function
        | Some d -> d
        | None -> failwith "bank not found: give --bank <folder>, or $BANK, or run from inside it"

/// Une œuvre : un dossier qui a un build.json (sa source se reconstruit).
type Oeuvre = { Nom: string; Dossier: string }

let oeuvres (racine: string) =
    Directory.GetFiles(racine, "build.json", SearchOption.AllDirectories)
    |> Array.map Path.GetDirectoryName
    |> Array.sort
    |> Array.map (fun d -> { Nom = Path.GetRelativePath(racine, d); Dossier = d })
    |> List.ofArray

/// Œuvres désignées par un nom court (Winter), un chemin relatif à la banque ou un chemin ; toutes
/// si rien n'est donné.
let choisir (racine: string) (noms: string list) =
    let toutes = oeuvres racine
    if noms.IsEmpty then toutes
    else
        noms |> List.collect (fun n ->
            let complet = Path.GetFullPath n
            match toutes |> List.filter (fun o ->
                    o.Dossier = complet || o.Nom = n || Path.GetFileName o.Dossier = n
                    || o.Nom.EndsWith("/" + n) || o.Nom.Contains("/" + n + "/")) with
            | [] -> failwithf "unknown work: %s (bank status lists them)" n
            | l -> l)
        |> List.distinct

/// Mouvements d'une œuvre : ses MIDI de partition (pas les .played.mid).
let mouvements (o: Oeuvre) =
    Directory.GetFiles(o.Dossier, "*.mid")
    |> Array.filter (fun f -> not (f.EndsWith ".played.mid"))
    |> Array.sort
    |> List.ofArray

let joue (mid: string) = Path.ChangeExtension(mid, ".played.mid")
let evenements (mid: string) = Path.ChangeExtension(mid, ".events.tsv")
let descriptif (mid: string) = Path.ChangeExtension(mid, ".toml")

/// Le dossier des œuvres, à la racine de la banque : pieces/<compositeur>/<œuvre>/.
let dossierDesOeuvres = "pieces"

/// Un chemin de la banque sans son dossier du haut : « Vivaldi/Spring ».
let sansHaut (chemin: string) = chemin.Substring(chemin.IndexOf '/' + 1)

/// Où est maintenant un fichier d'une œuvre : une liste de lecture gardée peut dater d'avant le dossier unique. Rend le chemin tel
/// quel s'il existe ou reste introuvable.
let actuel (racine: string) (fichier: string) =
    if File.Exists fichier then fichier
    else
        let relatif = Path.GetRelativePath(racine, fichier).Replace('\\', '/')
        let c = Path.Combine(racine, dossierDesOeuvres, sansHaut relatif)
        if (relatif.StartsWith "validated/" || relatif.StartsWith "to-validate/") && File.Exists c then c else fichier
