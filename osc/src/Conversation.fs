/// Ce dont parle le chat, et les morceaux que cela prépare (PLAN.md, « Suivre la conversation »). Un sujet pèse selon sa nature (titre, puis
/// compositeur, puis mot de sens), le nombre de personnes qui en parlent, et s'efface en dix minutes sans rappel. Aucun message n'est gardé :
/// les sujets restent en mémoire ; seuls les mots qui n'ont rien donné vont dans un fichier, sans dire de qui. Sans réseau ni Pd.
module TwitchOsc.Conversation

open System
open System.Collections.Generic
open System.IO
open System.Text.Json
open Banque

/// Un morceau préparé. Rank 0 : le morceau entier ; Arrangement 0 : celui de la banque ; Words, Kind : ce qui l'a amené.
type Prepared = { Movement: string; Title: string; Rank: int; Label: string; Arrangement: int; Words: string; Kind: string; People: int }

/// Ce dont on ne veut plus pour l'instant. Minutes : ce qu'il lui reste.
type Refused = { Words: string; Minutes: int }

type private Ecarte = { Qui: string; Quand: DateTime; Refus: Listening.Refus }

/// Un morceau possible pour un sujet. Sons : ceux de l'arrangement, vide pour l'original.
type Candidat = { Mouvement: Doctor.Mouvement; Passages: Doctor.Passage list; Arrangement: int; Signature: string; Sons: Map<string, string> }

type private Theme =
    { Cle: string
      Nature: Listening.Nature
      Mots: string
      Candidats: Candidat list                  // mélangés une fois : la liste ne danse pas à chaque message
      Voix: Dictionary<string, DateTime>        // qui en a parlé, et quand la dernière fois
      Joues: HashSet<string>
      mutable Reste: float }                    // moitié moins après chaque morceau joué, jusqu'à un rappel

/// Au-delà, un sujet est oublié ; il pèse moitié moins toutes les quatre minutes.
let duree = TimeSpan.FromMinutes 10.0
/// Un refus dure ce temps, ou jusqu'à ce que tout le reste ait été joué (Music.fs).
let dureeRefus = TimeSpan.FromMinutes 30.0
let private demiVie = 4.0
let private longueur = 3
let private inconnusMax = 200

[<CLIMutable>]
type Fichier = { On: bool; Unknown: Dictionary<string, int> }

type Suivi(chemin: string, maintenant: unit -> DateTime) =
    let verrou = obj ()
    let themes = Dictionary<string, Theme>()
    let ecartes = Dictionary<string, Ecarte>()          // ce qu'on refuse, par ses mots
    let mutable actif = true
    let mutable inconnus = Dictionary<string, int>()
    do
        try
            if File.Exists chemin then
                let f = JsonSerializer.Deserialize<Fichier>(File.ReadAllText chemin)
                actif <- f.On
                if not (isNull f.Unknown) then inconnus <- f.Unknown
        with e -> eprintfn "conversation: %s: %s" chemin e.Message
    let ecrire () =
        try
            match Path.GetDirectoryName chemin with "" | null -> () | d -> Directory.CreateDirectory d |> ignore
            File.WriteAllText(chemin, JsonSerializer.Serialize { On = actif; Unknown = inconnus })
        with e -> eprintfn "conversation: %s: %s" chemin e.Message
    let cle (m: Doctor.Mouvement) = Path.GetFileName m.Mid
    let force = function Listening.Titre -> 8.0 | Listening.Version -> 6.0 | Listening.Compositeur -> 3.0 | Listening.Sens -> 1.0
    let nature = function Listening.Titre -> "title" | Listening.Version -> "arranger" | Listening.Compositeur -> "composer" | Listening.Sens -> "word"
    let derniere (t: Theme) = Seq.max t.Voix.Values
    let poids (t: Theme) = force t.Nature * t.Reste * (t.Voix.Values |> Seq.sumBy (fun q -> 0.5 ** ((maintenant () - q).TotalMinutes / demiVie)))
    let nettoyer () =
        let limite = maintenant () - duree
        for t in List.ofSeq themes.Values do if derniere t < limite then themes.Remove t.Cle |> ignore
        for e in List.ofSeq ecartes do if e.Value.Quand < maintenant () - dureeRefus then ecartes.Remove e.Key |> ignore
    /// Ce morceau et ses passages, sans ce qui est refusé.
    let garder (sons: Map<string, string>) (m: Doctor.Mouvement) (passages: Doctor.Passage list) =
        (Some(m, passages), ecartes.Values) ||> Seq.fold (fun reste e -> reste |> Option.bind (fun (m, p) -> Listening.Vocabulaire.Garder(e.Refus, sons, m, p)))
    let etiquettes (m: Doctor.Mouvement) = m.Descriptif |> Option.map (fun t -> Doctor.motsDe t "tags") |> Option.defaultValue [] |> set
    /// Les morceaux à venir, avec le sujet de chacun. `actuel` : ce qu'on entend ; `recents` : les derniers joués.
    let preparer (actuel: Doctor.Mouvement option) (recents: string list) (depuis: DateTime) (nombre: int) =
        nettoyer ()
        let sujets = themes.Values |> Seq.filter (fun t -> derniere t > depuis) |> List.ofSeq
        let rec choisir n (precedent: Doctor.Mouvement option) (pris: string list) (baisse: Map<string, float>) =
            if n = 0 then []
            else
                let pese (t: Theme) = poids t * (baisse.TryFind t.Cle |> Option.defaultValue 1.0)
                let libres (t: Theme) =
                    t.Candidats
                    |> List.filter (fun c -> let k = cle c.Mouvement in not (List.contains k pris) && not (t.Joues.Contains k) && Some k <> (actuel |> Option.map cle))
                    |> List.choose (fun c -> garder c.Sons c.Mouvement c.Passages |> Option.map (fun (_, p) -> { c with Passages = p }))
                match sujets |> List.map (fun t -> t, libres t) |> List.filter (fun (_, l) -> not l.IsEmpty) with
                | [] -> []
                | l ->
                    let t, candidats = l |> List.maxBy (fun (t, _) -> Math.Round(pese t, 2), derniere t)
                    // un morceau que plusieurs sujets désignent, puis pas trop récent, puis le plus proche de celui d'avant
                    let voisins (c: Candidat) = match precedent with Some p -> Set.intersect (etiquettes p) (etiquettes c.Mouvement) |> Set.count | None -> 0
                    let autres (c: Candidat) = sujets |> List.sumBy (fun s -> if s.Cle <> t.Cle && s.Candidats |> List.exists (fun x -> cle x.Mouvement = cle c.Mouvement) then pese s else 0.0)
                    let c = candidats |> List.sortBy (fun c -> -Math.Round(autres c, 1), (if List.contains (cle c.Mouvement) recents then 1 else 0), -(voisins c)) |> List.head
                    (t, c) :: choisir (n - 1) (Some c.Mouvement) (cle c.Mouvement :: pris) (baisse.Add(t.Cle, 0.5 * (baisse.TryFind t.Cle |> Option.defaultValue 1.0)))
        choisir nombre actuel [] Map.empty
    let montrer (t: Theme, c: Candidat) =
        let p = List.tryHead c.Passages
        { Movement = cle c.Mouvement; Title = c.Mouvement.Titre; Rank = (match p with Some p -> p.Rang | None -> 0)
          Label = (if c.Signature <> "" then c.Signature else match p with Some p -> p.Intention | None -> "")
          Arrangement = c.Arrangement; Words = t.Mots; Kind = nature t.Nature; People = t.Voix.Count }

    member _.On = actif
    member _.Switch(oui: bool) =
        lock verrou (fun () ->
            actif <- oui
            if not oui then (themes.Clear(); ecartes.Clear())
            ecrire ())

    /// On en parle déjà : le bot ne répond qu'au premier.
    member _.Connu(sujet: Listening.Sujet) = lock verrou (fun () -> nettoyer (); themes.ContainsKey(nature sujet.Nature + ":" + String.Join(" ", List.sort sujet.Mots)))

    /// Quelqu'un a parlé de cela ; faux si rien ne change. `candidats` : du sujet, déjà cherchés.
    member _.Entendre(qui: string, sujet: Listening.Sujet, candidats: Candidat list) =
        lock verrou (fun () ->
            if not actif || candidats.IsEmpty then false
            else
                nettoyer ()
                let k = nature sujet.Nature + ":" + String.Join(" ", List.sort sujet.Mots)
                let t =
                    match themes.TryGetValue k with
                    | true, t -> t
                    | _ ->
                        let battus = Array.ofList candidats
                        Random.Shared.Shuffle battus
                        let melanger (c: Candidat) = { c with Passages = (let a = Array.ofList c.Passages in Random.Shared.Shuffle a; List.ofArray a) }
                        let t = { Cle = k; Nature = sujet.Nature; Mots = String.Join(" ", sujet.Mots); Candidats = battus |> List.ofArray |> List.map melanger
                                  Voix = Dictionary(); Joues = HashSet(); Reste = 1.0 }
                        themes[k] <- t
                        t
                t.Voix[qui] <- maintenant ()
                t.Reste <- 1.0
                // on change d'avis : vouloir ce qu'on avait refusé soi-même lève le refus
                if sujet.Nature <> Listening.Sens then
                    for e in List.ofSeq ecartes do
                        if e.Value.Qui = qui && candidats |> List.forall (fun c -> (Listening.Vocabulaire.Garder(e.Value.Refus, c.Sons, c.Mouvement, [])).IsNone) then ecartes.Remove e.Key |> ignore
                true)

    /// La clé d'un sujet, pour le retirer.
    member _.KeyOf(sujet: Listening.Sujet) = nature sujet.Nature + ":" + String.Join(" ", List.sort sujet.Mots)
    /// Cette personne n'en parle plus. Rend les morceaux du sujet et combien d'autres personnes en parlent ; None : il est déjà oublié.
    member _.Retirer(qui: string, cleSujet: string) =
        lock verrou (fun () ->
            match themes.TryGetValue cleSujet with
            | true, t when t.Voix.Remove qui ->
                if t.Voix.Count = 0 then themes.Remove cleSujet |> ignore
                Some(t.Candidats |> List.map (fun c -> cle c.Mouvement), t.Voix.Count)
            | _ -> None)
    /// Lève ce refus s'il est encore de cette personne.
    member _.LeverDe(qui: string, mots: string) =
        lock verrou (fun () ->
            match ecartes.TryGetValue mots with
            | true, e when e.Qui = qui -> ecartes.Remove mots
            | _ -> false)

    /// Plus de cela pendant un temps, ni par la conversation ni dans la musique de fond ; une demande expresse (!play) passe outre.
    member _.Refuser(qui: string, refus: Listening.Refus) =
        lock verrou (fun () -> ecartes[String.Join(" ", refus.Dits)] <- { Qui = qui; Quand = maintenant (); Refus = refus })
    member _.Lever(mots: string) = lock verrou (fun () -> ecartes.Remove mots |> ignore)
    /// Lève le refus le plus ancien et rend ses mots.
    member _.LeverAncien() =
        lock verrou (fun () ->
            if ecartes.Count = 0 then ""
            else
                let e = ecartes |> Seq.minBy (fun e -> e.Value.Quand)
                ecartes.Remove e.Key |> ignore
                e.Key)
    member _.Refused =
        lock verrou (fun () ->
            nettoyer ()
            ecartes |> Seq.map (fun e -> { Words = e.Key; Minutes = int (Math.Ceiling((dureeRefus - (maintenant () - e.Value.Quand)).TotalMinutes)) }) |> List.ofSeq)
    /// Depuis quand on refuse quelque chose ; None : tout est permis.
    member _.RefuseDepuis = lock verrou (fun () -> nettoyer (); if ecartes.Count = 0 then None else Some(ecartes.Values |> Seq.map (fun e -> e.Quand) |> Seq.min))
    /// `sons` : ceux d'un arrangement, vide pour l'original.
    member _.Permis(m: Doctor.Mouvement, sons: Map<string, string>) = lock verrou (fun () -> nettoyer (); (garder sons m []).IsSome)

    /// Des mots demandés que la banque ne connaît pas : comptés, sans dire de qui.
    member _.Noter(mots: string list) =
        lock verrou (fun () ->
            if actif then
                for m in mots do
                    match inconnus.TryGetValue m with
                    | true, n -> inconnus[m] <- n + 1
                    | _ -> if inconnus.Count < inconnusMax then inconnus[m] <- 1
                ecrire ())

    member _.Unknown = lock verrou (fun () -> inconnus |> Seq.sortByDescending (fun p -> p.Value) |> Seq.truncate 12 |> Seq.map (fun p -> p.Key) |> List.ofSeq)

    member _.Next(actuel, recents) = lock verrou (fun () -> if actif then preparer actuel recents DateTime.MinValue longueur |> List.map montrer else [])

    /// La même liste, limitée à ce dont on a parlé après `depuis`.
    member _.NextSince(actuel, recents, depuis: DateTime) = lock verrou (fun () -> if actif then preparer actuel recents depuis longueur |> List.map montrer else [])

    /// Le prochain morceau, retiré de la liste. `depuis` : seulement si on en a parlé après.
    member _.Take(actuel, recents, depuis: DateTime) =
        lock verrou (fun () ->
            match (if actif then preparer actuel recents depuis 1 else []) with
            | [] -> None
            | (t, c) :: _ ->
                let vu = montrer (t, c)
                for s in themes.Values do s.Joues.Add vu.Movement |> ignore
                t.Reste <- t.Reste / 2.0
                Some vu)
