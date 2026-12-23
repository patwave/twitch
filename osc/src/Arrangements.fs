/// Arrangements : un mouvement de la banque dont on a changé les sons, signé par ceux qui y ont touché (jeu avec le
/// chat, PLAN.md « Les arrangements comme un jeu »). Le registre est un fichier de ce serveur (state/arrangements.json) :
/// ni la banque ni ses descriptifs ne changent.
///
/// Règle : modifier crée l'arrangement et l'ajoute à la playlist. Tant qu'il n'a pas été joué, on le fabrique encore :
/// les changements vont dans le même, et chaque nom s'ajoute. Une fois joué il est terminé : le modifier en crée un
/// autre, qui garde son origine. Rien n'est effacé : un arrangement retiré ne se montre plus et ne se joue plus, mais ceux
/// qui en descendent citent toujours ses auteurs.
module TwitchOsc.Arrangements

open System
open System.IO
open System.Text.Json

type Change = { Author: string; Voice: string; Sound: string; At: DateTime }   // Sound "" : retour au son du descriptif

type Arrangement =
    { Id: int
      Movement: string              // fichier de partition, sans dossier (une validation change le dossier)
      Sounds: Map<string, string>   // voix → son, à la place du descriptif ; origine comprise
      Authors: string list          // dans l'ordre d'arrivée, chacun une fois
      From: int                     // arrangement d'origine ; 0 : le morceau de la banque
      Changes: Change list
      Created: DateTime
      Plays: int
      LastPlayed: DateTime
      Removed: bool }

/// Queue : les numéros en attente dans la playlist, le premier joué d'abord.
type Fichier = { Next: int; Items: Arrangement list; Queue: int list }

/// Un nom tel qu'on le signe : espaces resserrés, 40 caractères au plus.
let nettoyer (nom: string) =
    let n = String.Join(" ", (if isNull nom then "" else nom).Split((null: char[]), StringSplitOptions.RemoveEmptyEntries)) |> String.filter (Char.IsControl >> not)
    if n.Length > 40 then n.Substring(0, 40) else n

let private meme (a: string) (b: string) = String.Equals(a, b, StringComparison.OrdinalIgnoreCase)
let private uniques (noms: string list) = noms |> List.fold (fun acc n -> if List.exists (meme n) acc then acc else acc @ [ n ]) []

type Registre(chemin: string) =
    let verrou = obj ()
    let mutable f =
        let vide = { Next = 1; Items = []; Queue = [] }
        if not (File.Exists chemin) then vide
        else
            try JsonSerializer.Deserialize<Fichier>(File.ReadAllText chemin)
            with e ->
                // illisible : mis de côté, jamais écrasé
                let cote = chemin + ".broken-" + DateTime.Now.ToString "yyyyMMdd-HHmmss-fff"
                File.Move(chemin, cote)
                eprintfn "arrangements: %s is unreadable (%s), kept as %s; starting empty" chemin e.Message (Path.GetFileName cote)
                vide
    let ecrire (n: Fichier) =
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath chemin)) |> ignore
        File.WriteAllText(chemin + ".tmp", JsonSerializer.Serialize(n, JsonSerializerOptions(WriteIndented = true, Encoder = Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping)))
        File.Move(chemin + ".tmp", chemin, true)
        f <- n
    let trouver id = f.Items |> List.tryFind (fun a -> a.Id = id)
    let remplacer (a: Arrangement) = f.Items |> List.map (fun x -> if x.Id = a.Id then a else x)
    let visible id =
        match trouver id with
        | Some a when not a.Removed -> a
        | _ -> failwithf "no arrangement A%d" id

    /// Tous ceux qu'on peut jouer, le plus récent d'abord.
    member _.All() = f.Items |> List.filter (fun a -> not a.Removed) |> List.sortByDescending (fun a -> a.Id)
    member _.Find id = trouver id |> Option.filter (fun a -> not a.Removed)
    member _.Queue = f.Queue

    /// Tous les auteurs, du plus récent au plus ancien de la descendance, chacun une fois.
    member _.Credits(a: Arrangement) =
        // une origine a toujours un numéro plus petit : la remontée finit
        let rec remonter (a: Arrangement) = List.rev a.Authors @ (match trouver a.From with Some o when o.Id < a.Id -> remonter o | _ -> [])
        uniques (remonter a)

    /// Signature courte, de taille à peu près fixe : ses auteurs (deux au plus), l'auteur de l'origine, et combien d'autres.
    member this.Signature(a: Arrangement) =
        let ici = List.rev a.Authors |> List.truncate 2 |> List.rev
        let origine =
            trouver a.From |> Option.bind (fun o -> List.tryLast o.Authors)
            |> Option.filter (fun n -> not (List.exists (meme n) ici)) |> Option.toList
        let autres = (this.Credits a).Length - ici.Length - origine.Length
        "arranged by " + String.Join(" & ", ici)
        + (match origine with [ o ] -> ", after " + o | _ -> "")
        + (if autres > 0 then sprintf " · and %d other%s" autres (if autres > 1 then "s" else "") else "")

    /// Change le son d'une voix, en partant de `base'` (0 : le morceau de la banque) ; "" : le son du descriptif. Rend
    /// l'arrangement qui en résulte ; None s'il ne reste rien de changé, ou s'il n'y avait rien à changer.
    member _.Modify(movement: string, base': int, voice: string, sound: string, author: string) =
        lock verrou (fun () ->
            let auteur = nettoyer author
            if auteur = "" then failwith "sign the arrangement first (author missing)"
            let origine = if base' = 0 then None else Some(visible base')
            origine |> Option.iter (fun o -> if o.Movement <> movement then failwithf "A%d is an arrangement of %s" o.Id o.Movement)
            let avant = origine |> Option.map (fun o -> o.Sounds) |> Option.defaultValue Map.empty
            let apres = if sound = "" then avant.Remove voice else avant.Add(voice, sound)
            let changement = { Author = auteur; Voice = voice; Sound = sound; At = DateTime.UtcNow }
            if apres = avant then origine
            else
                match origine with
                | Some o when o.Plays = 0 ->
                    // revenu au point de départ avant d'avoir été joué : ce n'est plus un arrangement
                    let depart = trouver o.From |> Option.map (fun p -> p.Sounds) |> Option.defaultValue Map.empty
                    let vide = apres = depart
                    let a = { o with Sounds = apres; Authors = uniques (o.Authors @ [ auteur ]); Changes = o.Changes @ [ changement ]; Removed = vide }
                    let file = f.Queue |> List.filter ((<>) o.Id)
                    ecrire { f with Items = remplacer a; Queue = (if vide then file elif List.contains o.Id f.Queue then f.Queue else file @ [ o.Id ]) }
                    if vide then trouver o.From |> Option.filter (fun p -> not p.Removed) else Some a
                | _ ->
                    let a =
                        { Id = f.Next; Movement = movement; Sounds = apres; Authors = [ auteur ]; From = base'; Changes = [ changement ]
                          Created = DateTime.UtcNow; Plays = 0; LastPlayed = DateTime.MinValue; Removed = false }
                    ecrire { Next = f.Next + 1; Items = f.Items @ [ a ]; Queue = f.Queue @ [ a.Id ] }
                    Some a)

    /// Dans la playlist : à la fin, ou en tête (`tete`) pour passer tout de suite après.
    member _.Enqueue(id: int, tete: bool) =
        lock verrou (fun () ->
            let a = visible id
            let reste = f.Queue |> List.filter ((<>) a.Id)
            if tete then ecrire { f with Queue = a.Id :: reste }
            elif not (List.contains a.Id f.Queue) then ecrire { f with Queue = reste @ [ a.Id ] })

    member _.Dequeue(id: int) = lock verrou (fun () -> if List.contains id f.Queue then ecrire { f with Queue = f.Queue |> List.filter ((<>) id) })

    /// Le prochain de la playlist, retiré de la file pour être joué. Dès lors il est terminé (compté comme joué avant même la
    /// première note : un changement fait pendant le chargement ne s'entendrait pas) ; le modifier en fera un autre.
    member _.Take() =
        lock verrou (fun () ->
            match f.Queue with
            | [] -> None
            | id :: reste ->
                match trouver id |> Option.filter (fun a -> not a.Removed) with
                | None -> ecrire { f with Queue = reste }; None
                | Some a ->
                    let a = { a with Plays = a.Plays + 1; LastPlayed = DateTime.UtcNow }
                    ecrire { f with Items = remplacer a; Queue = reste }
                    Some a)

    /// Il a pris le relais en plein morceau : même effet que Take, pour celui-là.
    member _.Started(id: int) =
        lock verrou (fun () ->
            trouver id |> Option.iter (fun a ->
                ecrire { f with Items = remplacer { a with Plays = a.Plays + 1; LastPlayed = DateTime.UtcNow }; Queue = f.Queue |> List.filter ((<>) id) }))

    /// Ne se montre plus et ne se joue plus ; ses auteurs restent cités par ceux qui en descendent.
    member _.Remove(id: int) =
        lock verrou (fun () ->
            let a = visible id
            ecrire { f with Items = remplacer { a with Removed = true }; Queue = f.Queue |> List.filter ((<>) id) })
