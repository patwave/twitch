/// Arrangements : un mouvement de la banque dont on a changé les sons, signé par ceux qui y ont touché (jeu avec le
/// chat, PLAN.md « Les arrangements comme un jeu »). Le registre est un fichier de ce serveur (state/arrangements.json) :
/// ni la banque ni ses descriptifs ne changent.
///
/// Règle : modifier un son ou le mixage est un essai, en mémoire seulement : ni enregistré, ni dans la liste, ni dans la
/// playlist. Il n'y en a qu'un ; commencer autre chose le remplace. Le garder (`Keep`) en fait un arrangement signé, qui ne
/// change plus : le modifier commence un autre essai, qui garde son origine. Rien n'est effacé : un arrangement retiré ne se
/// montre plus et ne se joue plus, mais ceux qui en descendent citent toujours ses auteurs.
module TwitchOsc.Arrangements

open System
open System.IO
open System.Text.Json
open Instrumentation

/// Un refus à expliquer au spectateur, en français ; toute autre erreur reste dans le journal du serveur.
exception Spectateur of string

/// Sound "" : retour au son du descriptif ; Mix : le mixage de la voix, null si c'est le son qui change.
type Change = { Author: string; Voice: string; Sound: string; Mix: Dosage option; At: DateTime }

type Arrangement =
    { Id: int
      Movement: string              // fichier de partition, sans dossier (une validation change le dossier)
      Sounds: Map<string, string>   // voix → son, à la place du descriptif ; origine comprise
      Mix: Map<string, Dosage>      // voix → mixage, sans les neutres
      Speed: int                    // tempo, en % de celui du morceau
      Curves: Curves.Automation option   // réglages et sons qui changent au fil des mesures ; None : aucun, comme dans un fichier d'avant les courbes
      Authors: string list          // dans l'ordre d'arrivée, chacun une fois
      From: int                     // arrangement d'origine ; 0 : le morceau de la banque
      Changes: Change list
      Keywords: string list         // mots clés de ses auteurs, pour le retrouver
      Created: DateTime
      Plays: int
      LastPlayed: DateTime
      Removed: bool
      Owner: string                 // compte Twitch qui l'a envoyé depuis la page (Page.fs) : il passe devant les autres ; "" : fait au dock
      Before: bool }                // l'orchestration par défaut d'avant, gardée pour y revenir : au dock seulement, ni jouée d'elle-même ni proposée

/// Une version à écrire dans un morceau, telle que le cerveau la donne. Authors : ceux que citera le morceau ; Sheet : sa trace là-bas (Hold.trace).
type Draft = { Movement: string; Sounds: Map<string, string>; Mix: Map<string, Dosage>; Authors: string list; Sheet: string }

/// Ce qu'on change d'une voix.
type Quoi =
    | Son of string
    | Mixage of Dosage

/// Queue : les numéros en attente dans la playlist, le premier joué d'abord.
type Fichier = { Next: int; Items: Arrangement list; Queue: int list }

/// Un nom tel qu'on le signe : espaces resserrés, 40 caractères au plus.
let nettoyer (nom: string) =
    let n = String.Join(" ", (if isNull nom then "" else nom).Split((null: char[]), StringSplitOptions.RemoveEmptyEntries)) |> String.filter (Char.IsControl >> not)
    if n.Length > 40 then n.Substring(0, 40) else n

/// Mots clés écrits par un inconnu : des mots seulement (lettres, chiffres, trait d'union), courts, 12 au plus ; le reste est laissé.
let motsSurs (texte: string) =
    texte.Normalize().ToLowerInvariant().Split([| ','; ';'; ' '; '#'; '\n'; '\t'; '\''; '’' |], StringSplitOptions.RemoveEmptyEntries)
    |> List.ofArray |> List.map (fun m -> m.Trim '-')
    |> List.filter (fun m -> m.Length >= 2 && m.Length <= 24 && m |> Seq.forall (fun c -> Char.IsLetterOrDigit c || c = '-'))
    |> List.distinct |> List.truncate 12

let private meme (a: string) (b: string) = String.Equals(a, b, StringComparison.OrdinalIgnoreCase)
let private uniques (noms: string list) = noms |> List.fold (fun acc n -> if List.exists (meme n) acc then acc else acc @ [ n ]) []
let private etAutres n = if n > 0 then sprintf " · and %d other%s" n (if n > 1 then "s" else "") else ""
/// Signature courte d'une orchestration par défaut, d'après ses auteurs, le plus récent d'abord : deux au plus, et combien d'autres.
let signatureDe (auteurs: string list) =
    match uniques auteurs with
    | [] -> ""
    | l -> "arranged by " + String.Join(" & ", List.truncate 2 l) + etAutres (l.Length - 2)
/// Les auteurs d'une nouvelle orchestration par défaut : ceux de la version choisie, puis ceux de la précédente, dont elle part.
let auteursDuDefaut (version: string list) (avant: string list) = version @ avant |> List.filter (String.IsNullOrWhiteSpace >> not) |> uniques

/// Les essais ont des numéros à part, bien au-dessus de ceux du registre.
let premierEssai = 1_000_000
let estEssai (id: int) = id >= premierEssai

type Registre(chemin: string) =
    let verrou = obj ()
    let mutable f =
        let vide = { Next = 1; Items = []; Queue = [] }
        if not (File.Exists chemin) then vide
        else
            try
                let lu = JsonSerializer.Deserialize<Fichier>(File.ReadAllText chemin)
                // écrit avant les mots clés ou le mixage : champs absents
                let sinon (d: 'a) (x: 'a) = if isNull (box x) then d else x
                { lu with Items = lu.Items |> List.map (fun a -> { a with Keywords = sinon [] a.Keywords; Curves = a.Curves |> Option.map Curves.complete; Mix = sinon Map.empty a.Mix |> Map.map (fun _ d -> { d with Tone = d.Tone |> Option.map (fun t -> { t with Knobs = SynthKnobs.propres t.Knobs }) }); Owner = sinon "" a.Owner; Speed = (if a.Speed = 0 then 100 else a.Speed) }) }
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
    let mutable essai: Arrangement option = None
    let mutable essais = premierEssai
    let mutable essaiAttend = false   // à jouer dès que le lecteur demande la suite
    let trouver id = f.Items |> List.tryFind (fun a -> a.Id = id)
    let remplacer (a: Arrangement) = f.Items |> List.map (fun x -> if x.Id = a.Id then a else x)
    let visible id =
        match trouver id with
        | Some a when not a.Removed -> a
        | _ -> failwithf "no arrangement A%d" id
    /// La file quand ce compte y met `id` : derrière ce que les autres ont envoyé. Un seul à la fois par compte : il prend la place de celui qui y
    /// attendait, qui reste à son auteur, hors de la file. Rend aussi s'il y en avait un.
    let enFile (id: int) (owner: string) (queue: int list) =
        let de (x: int) = match trouver x with Some a -> a.Owner | None -> ""
        let queue = queue |> List.filter ((<>) id)
        match queue |> List.tryFind (fun x -> owner <> "" && de x = owner) with
        | Some ancien -> queue |> List.map (fun x -> if x = ancien then id else x), true
        | None ->
            let envoyes = queue |> List.takeWhile (fun x -> de x <> "")
            envoyes @ [ id ] @ List.skip envoyes.Length queue, false

    /// Ceux que montre le dock, orchestrations d'avant comprises, le plus récent d'abord.
    member _.Listed() = f.Items |> List.filter (fun a -> not a.Removed) |> List.sortByDescending (fun a -> a.Id)
    /// Tous ceux qu'on peut demander ou jouer de soi-même, le plus récent d'abord.
    member this.All() = this.Listed() |> List.filter (fun a -> not a.Before)
    /// Essai compris.
    member _.Find id = if estEssai id then essai |> Option.filter (fun a -> a.Id = id) else trouver id |> Option.filter (fun a -> not a.Removed)
    member _.Trial = essai
    member _.Queue = match essai with Some e when essaiAttend -> e.Id :: f.Queue | _ -> f.Queue

    /// Tous les auteurs, du plus récent au plus ancien de la descendance, chacun une fois.
    member _.Credits(a: Arrangement) =
        // une origine a toujours un numéro plus petit : la remontée finit
        let rec remonter (a: Arrangement) = List.rev a.Authors @ (match trouver a.From with Some o when o.Id < a.Id -> remonter o | _ -> [])
        uniques (remonter a)

    /// Signature courte, de taille à peu près fixe : ses auteurs (deux au plus), l'auteur de l'origine, et combien d'autres.
    /// Vide pour un essai : il n'est pas signé.
    member this.Signature(a: Arrangement) =
        if estEssai a.Id then ""
        elif a.Before then signatureDe a.Authors
        else
        let ici = List.rev a.Authors |> List.truncate 2 |> List.rev
        let origine =
            trouver a.From |> Option.bind (fun o -> List.tryLast o.Authors)
            |> Option.filter (fun n -> not (List.exists (meme n) ici)) |> Option.toList
        let autres = (this.Credits a).Length - ici.Length - origine.Length
        "arranged by " + String.Join(" & ", ici)
        + (match origine with [ o ] -> ", after " + o | _ -> "")
        + etAutres autres

    /// Change le son d'une voix (`Son`) ou son mixage (`Mixage`), en partant de `base'` (0 : le morceau de la banque) ; "" : le son du descriptif. Rend
    /// l'essai qui en résulte, le même tant qu'on part de lui ; sa version de départ (None : le morceau de la banque) s'il ne reste rien de changé.
    member this.Modify(movement: string, base': int, voice: string, quoi: Quoi, author: string) =
        lock verrou (fun () ->
            let auteur = nettoyer author
            let origine = if base' = 0 then None else Some(match this.Find base' with Some a -> a | None -> failwith "this version no longer exists")
            origine |> Option.iter (fun o -> if o.Movement <> movement then failwithf "A%d is an arrangement of %s" o.Id o.Movement)
            let reglages (a: Arrangement option) = a |> Option.map (fun a -> a.Sounds, a.Mix) |> Option.defaultValue (Map.empty, Map.empty)
            let sons, mixage = reglages origine
            let avant = sons, mixage
            let apres =
                match quoi with
                | Son "" -> sons.Remove voice, mixage
                | Son s -> sons.Add(voice, s), mixage
                | Mixage d when d = dosageNeutre -> sons, mixage.Remove voice
                | Mixage d -> sons, mixage.Add(voice, d)
            let changement =
                { Author = auteur; Voice = voice; At = DateTime.UtcNow
                  Sound = (match quoi with Son s -> s | Mixage _ -> ""); Mix = (match quoi with Son _ -> None | Mixage d -> Some d) }
            // un curseur se règle en plusieurs fois : on ne garde que son dernier état
            let ajouter (l: Change list) =
                match List.tryLast l with
                | Some d when d.Mix.IsSome && changement.Mix.IsSome && d.Voice = voice && meme d.Author auteur -> List.truncate (l.Length - 1) l @ [ changement ]
                | _ -> l @ [ changement ]
            if apres = avant then origine
            else
                match origine with
                | Some o when estEssai o.Id ->
                    if apres = reglages (trouver o.From) then
                        essai <- None
                        essaiAttend <- false
                        this.Find o.From
                    else
                        essai <- Some { o with Sounds = fst apres; Mix = snd apres; Changes = ajouter o.Changes }
                        essai
                | _ ->
                    essais <- essais + 1
                    essaiAttend <- false
                    essai <-
                        Some { Id = essais; Movement = movement; Sounds = fst apres; Mix = snd apres; Speed = (match origine with Some o -> o.Speed | None -> 100); Curves = (origine |> Option.bind (fun o -> o.Curves)); Authors = []; From = base'; Changes = [ changement ]
                               Keywords = (match origine with Some o -> o.Keywords | None -> []); Created = DateTime.UtcNow; Plays = 0; LastPlayed = DateTime.MinValue; Removed = false; Owner = ""; Before = false }
                    essai)

    /// Garde l'essai : un arrangement signé, enregistré, qui entre dans la playlist (sauf si on l'entend ou s'il se prépare déjà, `playing`).
    member _.Keep(id: int, author: string, playing: bool) =
        lock verrou (fun () ->
            match essai with
            | Some e when e.Id = id ->
                let auteur = nettoyer author
                if auteur = "" then failwith "sign the version first (author missing)"
                let changements = e.Changes |> List.map (fun c -> if c.Author = "" then { c with Author = auteur } else c)
                let a = { e with Id = f.Next; Authors = uniques ((changements |> List.map (fun c -> c.Author)) @ [ auteur ]); Changes = changements; Created = DateTime.UtcNow }
                ecrire { Next = f.Next + 1; Items = f.Items @ [ a ]; Queue = (if playing then f.Queue elif essaiAttend then a.Id :: f.Queue else f.Queue @ [ a.Id ]) }
                essai <- None
                essaiAttend <- false
                a
            | _ -> failwith "nothing to keep: this trial no longer exists")

    /// Garde l'orchestration par défaut qu'on va remplacer, avec ses auteurs. Vide pour l'instant, comme le morceau : ses sons lui viennent quand le
    /// descriptif change (Rebase).
    member _.KeepBefore(movement: string, auteurs: string list) =
        lock verrou (fun () ->
            let a =
                { Id = f.Next; Movement = movement; Sounds = Map.empty; Mix = Map.empty; Speed = 100; Curves = None; Authors = auteurs; From = 0; Changes = []; Keywords = []
                  Created = DateTime.UtcNow; Plays = 0; LastPlayed = DateTime.MinValue; Removed = false; Owner = ""; Before = true }
            ecrire { f with Next = f.Next + 1; Items = f.Items @ [ a ] }
            a.Id)

    /// L'essai est devenu le morceau lui-même (écrit dans son descriptif) : il n'y a plus rien à garder.
    member _.DropTrial(id: int) =
        lock verrou (fun () ->
            if essai |> Option.exists (fun e -> e.Id = id) then
                essai <- None
                essaiAttend <- false)

    /// Un arrangement entier, envoyé depuis la page par ce compte : ses sons et son mixage, ceux de l'origine compris. Il attend devant la playlist,
    /// après ceux qu'on a envoyés avant lui. Un seul à la fois par compte : le nouveau prend la place de celui qui attendait encore, qui reste
    /// à son auteur, hors de la file. Rend aussi s'il y en avait un. `swap` : il prend la place de sa version de départ, qui s'en va comme par Remove (à l'appelant de vérifier qu'elle est à lui).
    /// `queued` faux : seulement enregistré, à son auteur ; il n'entre pas dans la file, mais y garde la place de la version qu'il remplace.
    member _.Submit(movement: string, base': int, swap: bool, queued: bool, sounds: Map<string, string>, mix: Map<string, Dosage>, speed: int, curves: Curves.Automation option, author: string, owner: string, keywords: string list) =
        lock verrou (fun () ->
            let origine =
                if base' = 0 then None
                else
                    match trouver base' with
                    | Some o when not o.Removed && o.Movement = movement -> Some o
                    | _ -> raise (Spectateur "La version de départ n'existe plus, choisissez-en une autre.")
            let depart = origine |> Option.map (fun o -> o.Sounds, o.Mix) |> Option.defaultValue (Map.empty, Map.empty)
            let tempoDepart = origine |> Option.map (fun o -> o.Speed) |> Option.defaultValue 100
            if ((sounds, mix) = depart && speed = tempoDepart && curves = (origine |> Option.bind (fun o -> o.Curves))) || (sounds.IsEmpty && mix.IsEmpty && speed = 100 && curves.IsNone) then raise (Spectateur "Rien n'a changé : choisissez au moins un autre son ou un autre réglage.")
            let ote (avant: Map<string, 'a>) (apres: Map<string, 'a>) = Set.union (avant |> Map.toList |> List.map fst |> set) (apres |> Map.toList |> List.map fst |> set) |> Set.filter (fun v -> avant.TryFind v <> apres.TryFind v) |> Set.toList
            let changement v s m = { Author = author; Voice = v; Sound = s; Mix = m; At = DateTime.UtcNow }
            let changements =
                (ote (fst depart) sounds |> List.map (fun v -> changement v (sounds.TryFind v |> Option.defaultValue "") None))
                @ (ote (snd depart) mix |> List.map (fun v -> changement v "" (Some(mix.TryFind v |> Option.defaultValue dosageNeutre))))
            let a =
                { Id = f.Next; Movement = movement; Sounds = sounds; Mix = mix; Speed = speed; Curves = curves; Authors = [ author ]; From = base'; Changes = changements
                  Keywords = (match origine with Some o when keywords.IsEmpty -> o.Keywords | _ -> keywords); Created = DateTime.UtcNow; Plays = 0; LastPlayed = DateTime.MinValue; Removed = false; Owner = owner; Before = false }
            let file, avant =
                if queued then enFile a.Id owner (if swap && (match trouver base' with Some o -> o.Owner <> owner | None -> true) then f.Queue |> List.filter ((<>) base') else f.Queue)
                else (f.Queue |> List.map (fun x -> if swap && x = base' then a.Id else x)), false
            let part id = swap && id = base'
            let items = f.Items |> List.map (fun x -> if part x.Id then { x with Removed = true } else x)
            ecrire { Next = f.Next + 1; Items = items @ [ a ]; Queue = file |> List.filter (fun id -> id = a.Id || not (part id)) }
            a, avant)

    /// Met dans la file un arrangement déjà enregistré, à la place de celui que ce compte y avait. Rend aussi s'il y en avait un.
    member _.Send(id: int, owner: string) =
        lock verrou (fun () ->
            let a = visible id
            if List.contains id f.Queue then raise (Spectateur "Il est déjà dans la file.")
            let file, avant = enFile id owner f.Queue
            ecrire { f with Queue = file }
            a, avant)

    /// Son auteur l'a réglé pendant qu'il passait, et garde ces réglages : le même arrangement, avec un autre mixage et un autre tempo.
    member _.Adjust(id: int, mix: Map<string, Dosage>, speed: int, author: string) =
        lock verrou (fun () ->
            let a = visible id
            let voix = Seq.append (Map.toSeq a.Mix) (Map.toSeq mix) |> Seq.map fst |> Seq.distinct |> Seq.filter (fun v -> a.Mix.TryFind v <> mix.TryFind v)
            let changements = [ for v in voix -> { Author = author; Voice = v; Sound = ""; Mix = Some(mix.TryFind v |> Option.defaultValue dosageNeutre); At = DateTime.UtcNow } ]
            // comme un curseur du dock : de chaque voix, seul le dernier réglage de cet auteur reste
            let avant = a.Changes |> List.filter (fun c -> c.Mix.IsNone || not (meme c.Author author) || changements |> List.forall (fun n -> n.Voice <> c.Voice))
            let n = { a with Mix = mix; Speed = speed; Changes = avant @ changements }
            ecrire { f with Items = remplacer n }
            n)

    /// Le morceau a changé sous cette version : les mêmes sons et le même mixage, comptés depuis le nouveau morceau. Ce n'est pas un changement signé.
    member _.Rebase(id: int, sounds: Map<string, string>, mix: Map<string, Dosage>) =
        lock verrou (fun () ->
            match essai with
            | Some e when e.Id = id -> essai <- Some { e with Sounds = sounds; Mix = mix }
            | _ -> ecrire { f with Items = remplacer { visible id with Sounds = sounds; Mix = mix } })

    /// Le premier de la playlist a été envoyé depuis la page : il passe avant tout le reste.
    member _.FirstIsSubmitted = not essaiAttend && match f.Queue with id :: _ -> (match trouver id with Some a -> a.Owner <> "" && not a.Removed | None -> false) | [] -> false

    /// Ses mots clés, séparés par des virgules ou des espaces ; ils se changent même une fois l'arrangement validé.
    member _.SetKeywords(id: int, texte: string) =
        lock verrou (fun () ->
            let mots =
                (if isNull texte then "" else texte).Split([| ','; ';'; ' '; '#' |], StringSplitOptions.RemoveEmptyEntries)
                |> List.ofArray |> List.map (fun m -> (nettoyer m).ToLowerInvariant()) |> List.filter ((<>) "") |> uniques |> List.truncate 12
            ecrire { f with Items = remplacer { visible id with Keywords = mots } })

    /// Dans la playlist : à la fin, ou en tête (`tete`) pour passer tout de suite après.
    member _.Enqueue(id: int, tete: bool) =
        lock verrou (fun () ->
            if estEssai id then
                if essai |> Option.exists (fun e -> e.Id = id) |> not then failwith "this trial no longer exists"
                if not tete then failwith "keep this version first"
                essaiAttend <- true
            else
            let a = visible id
            let reste = f.Queue |> List.filter ((<>) a.Id)
            if tete then ecrire { f with Queue = a.Id :: reste }
            elif not (List.contains a.Id f.Queue) then ecrire { f with Queue = reste @ [ a.Id ] })

    member _.Dequeue(id: int) = lock verrou (fun () -> if estEssai id then (if essai |> Option.exists (fun e -> e.Id = id) then essaiAttend <- false) elif List.contains id f.Queue then ecrire { f with Queue = f.Queue |> List.filter ((<>) id) })

    /// Retire de la file celui-ci, ou la version qui a pris sa place pour ce compte ; il reste enregistré. Rend celui qui en sort.
    member _.Withdraw(id: int, owner: string) : int option =
        lock verrou (fun () ->
            let sien x = owner <> "" && (match trouver x with Some a -> a.Owner = owner | None -> false)
            let sorti = f.Queue |> List.tryFind ((=) id) |> Option.orElse (f.Queue |> List.tryFind sien)
            sorti |> Option.iter (fun x -> ecrire { f with Queue = f.Queue |> List.filter ((<>) x) })
            sorti)

    /// Le prochain de la playlist, retiré de la file pour être joué.
    member _.Take() =
        lock verrou (fun () ->
            if essaiAttend then
                essaiAttend <- false
                essai
            else
            match f.Queue with
            | [] -> None
            | id :: reste ->
                ecrire { f with Queue = reste }
                trouver id |> Option.filter (fun a -> not a.Removed))

    /// Le morceau est fini, on y entendait ces sons et ce mixage. Ce sont ceux de l'arrangement : une lecture de plus. Il a été gardé avec des
    /// changements pas encore entendus : il passe dans la playlist (sauf si `next`, celui qui suit, est encore lui). Un essai ne laisse rien.
    member _.Finished(id: int, heard: Map<string, string>, mix: Map<string, Dosage>, next: int) =
        lock verrou (fun () ->
            match trouver id with
            | Some a when not a.Removed ->
                if a.Sounds = heard && a.Mix = mix then ecrire { f with Items = remplacer { a with Plays = a.Plays + 1; LastPlayed = DateTime.UtcNow } }
                elif next <> id && not (List.contains id f.Queue) then ecrire { f with Queue = f.Queue @ [ id ] }
            | _ -> ())

    /// Ne se montre plus et ne se joue plus ; ses auteurs restent cités par ceux qui en descendent.
    member _.Remove(id: int) =
        lock verrou (fun () ->
            let a = visible id
            ecrire { f with Items = remplacer { a with Removed = true }; Queue = f.Queue |> List.filter ((<>) id) })
