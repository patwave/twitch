/// Trame d'un stream : suite de moments fixes (un mouvement ou un passage) et de moments ouverts au vote du
/// chat (une contrainte : tags, humeur, durée), dans <banque>/programs/<nom>.toml. Format : programs/README.md
/// de la banque. bank program <trame> la vérifie sans rien jouer : moments fixes résolus, candidats de chaque
/// moment ouvert, durée estimée. Le cerveau du stream (osc/) jouera la même trame.
module Banque.Trame

open System
open System.IO
open Tomlyn.Model
open Banque.Lieux
open Banque.Doctor

type Apres =
    | Attacca
    | Pause of float   // secondes

type Contrainte =
    { Tags: string list                  // au moins un en commun (normalisés) ; vide : pas de contrainte
      Energie: (float * float) option    // bornes sur le mood du mouvement
      Valence: (float * float) option
      Minutes: float * float             // durée d'un candidat
      Passages: bool                     // les passages sont candidats, pas seulement les mouvements entiers
      Candidats: int                     // proposés au vote
      Vote: int }                        // secondes de vote

type Genre =
    | Fixe of Mouvement * mesures: string option * libelle: string
    | Ouvert of Contrainte

type Moment = { Rang: int; Genre: Genre; Apres: Apres; Note: string }

type Trame = { Titre: string; Description: string; Cible: float option; Moments: Moment list; Chemin: string }

type Candidat =
    { Mouvement: Mouvement
      Mesures: string option   // None : le mouvement entier
      Libelle: string
      Duree: float
      Accord: int }            // tags demandés qu'il porte

let private norme (s: string) = (normaliser s).Trim()

/// Les trames de la banque (programs/*.toml).
let dossier racine = Path.Combine(racine, "programs")

let trouver racine (nom: string) =
    if File.Exists nom then Path.GetFullPath nom
    else
        let p = Path.Combine(dossier racine, (if nom.EndsWith ".toml" then nom else nom + ".toml"))
        if File.Exists p then p
        else failwithf "no program %s (programs: %s)" nom (String.Join(", ", (if Directory.Exists(dossier racine) then Directory.GetFiles(dossier racine, "*.toml") |> Array.map Path.GetFileNameWithoutExtension |> Array.sort else [||])))

// ── durées ──────────────────────────────────────────────────────────────────────────────────────

let private fichiers = Collections.Generic.Dictionary<string, Midi.Fichier>()

/// Durée d'un mouvement, ou de ses mesures « a-b » (version jouée si elle existe), en secondes.
let dureeDe (m: Mouvement) (mesures: string option) =
    match mesures with
    | None -> m.Duree
    | Some spec ->
        let chemin = if File.Exists(joue m.Mid) then joue m.Mid else m.Mid
        let f =
            match fichiers.TryGetValue chemin with
            | true, f -> f
            | _ -> let f = Midi.lire chemin in fichiers[chemin] <- f; f
        let debut, fin, _, _ = Excerpt.barsSpan chemin f spec
        let dernier = f.Pistes |> List.collect (fun p -> p.Evenements) |> List.fold (fun acc h -> max acc h.Tick) 0
        let carte = Midi.carteTempo f
        Midi.secondes f.Division carte (min fin dernier) - Midi.secondes f.Division carte debut

// ── lecture ─────────────────────────────────────────────────────────────────────────────────────

let private intervalle (t: TomlTable) cle =
    match t.TryGetValue cle with
    | true, (:? TomlArray as a) when a.Count = 2 ->
        let n (x: obj) = match x with :? float as f -> f | :? int64 as i -> float i | _ -> failwithf "%s: numbers expected" cle
        Some(n a[0], n a[1])
    | true, _ -> failwithf "%s: expected [min, max]" cle
    | _ -> None

let lire racine (chemin: string) =
    let t = Tomlyn.Toml.ToModel(File.ReadAllText chemin)
    let tous = mouvementsDe racine
    let defaut cle d = nombreDe t cle |> Option.defaultValue d
    let candidatsDefaut, voteDefaut, pauseDefaut = defaut "candidates" 3.0, defaut "vote_seconds" 90.0, defaut "pause_seconds" 5.0
    let moments =
        tablesDe t "moments"
        |> List.mapi (fun i mt ->
            let rang = i + 1
            let ou = sprintf "moment %d" rang
            let apres =
                match texteDe mt "after" with
                | "attacca" -> Attacca
                | "" | "pause" -> Pause(nombreDe mt "pause_seconds" |> Option.defaultValue pauseDefaut)
                | x -> failwithf "%s: after = \"%s\", expected attacca or pause" ou x
            let genre =
                match texteDe mt "play", mt.TryGetValue "open" with
                | "", (true, (:? bool as b)) when b ->
                    Ouvert { Tags = motsDe mt "tags" |> List.map norme
                             Energie = intervalle mt "energy"
                             Valence = intervalle mt "valence"
                             Minutes = intervalle mt "minutes" |> Option.defaultValue (1.0, 10.0)
                             Passages = (match mt.TryGetValue "passages" with | true, (:? bool as b) -> b | _ -> true)
                             Candidats = int (nombreDe mt "candidates" |> Option.defaultValue candidatsDefaut)
                             Vote = int (nombreDe mt "vote_seconds" |> Option.defaultValue voteDefaut) }
                | "", _ -> failwithf "%s: needs play = \"<movement>\" or open = true" ou
                | nom, (true, _) -> failwithf "%s: play = \"%s\" and open together" ou nom
                | nom, _ ->
                    let m =
                        match tous |> List.tryFind (fun m -> String.Equals(Path.GetFileNameWithoutExtension m.Mid, nom, StringComparison.OrdinalIgnoreCase)) with
                        | Some m -> m
                        | None ->
                            let proches = chercher [ nom ] tous |> List.map (fun m -> Path.GetFileNameWithoutExtension m.Mid)
                            failwithf "%s: no movement %s (the file name without .mid%s)" ou nom
                                (if proches.IsEmpty then ", as in summer-3-presto" else ": " + String.Join(", ", List.truncate 5 proches))
                    let passage = match mt.TryGetValue "passage" with | true, (:? string as s) -> Some s | true, (:? int64 as n) -> Some(string n) | _ -> None
                    match passage, texteDe mt "bars" with
                    | Some _, b when b <> "" -> failwithf "%s: passage and bars together" ou
                    | Some p, _ -> let mesures, libelle = passageEnMesures m p in Fixe(m, Some mesures, libelle)
                    | None, "" -> Fixe(m, None, "")
                    | None, b -> Fixe(m, Some b, "bars " + b)
            { Rang = rang; Genre = genre; Apres = apres; Note = texteDe mt "note" })
    if moments.IsEmpty then failwith "no [[moments]] in the program"
    { Titre = texteDe t "title"; Description = texteDe t "description"; Cible = nombreDe t "target_minutes"
      Moments = moments; Chemin = chemin }, tous

// ── candidats ───────────────────────────────────────────────────────────────────────────────────

let private humeur (m: Mouvement) cle =
    m.Descriptif |> Option.bind (fun t -> tableDe t "mood") |> Option.bind (fun h -> nombreDe h cle)

let private dans (borne: (float * float) option) (v: float option) =
    match borne, v with
    | None, _ -> true
    | Some(a, b), Some x -> x >= a && x <= b
    | Some _, None -> false   // humeur inconnue : pas candidat sous contrainte d'humeur

/// Candidats d'un moment ouvert : mouvements entiers et passages (version jouée seulement), hors mouvements
/// exclus (ceux des moments fixes), qui portent au moins un tag demandé et tiennent dans la durée et l'humeur.
/// Un passage est jugé sur ses propres tags ; l'humeur est celle du mouvement.
let candidats (tous: Mouvement list) (exclus: Set<string>) (c: Contrainte) =
    let accord (tags: string list) = c.Tags |> List.filter (fun w -> tags |> List.exists (fun x -> norme x = w)) |> List.length
    let dmin, dmax = fst c.Minutes * 60.0, snd c.Minutes * 60.0
    [ for m in tous do
        if not (exclus.Contains m.Mid) && File.Exists(joue m.Mid) && m.Descriptif.IsSome
           && dans c.Energie (humeur m "energy") && dans c.Valence (humeur m "valence") then
            let t = m.Descriptif.Value
            yield { Mouvement = m; Mesures = None; Libelle = ""; Duree = m.Duree; Accord = accord (motsDe t "tags") }
            if c.Passages then
                for p in passagesDe m do
                    match p.Debut, p.Fin with
                    | Some d, Some f ->
                        let mesures = sprintf "%d-%d" d f
                        let duree = try dureeDe m (Some mesures) with _ -> 0.0
                        // un passage qui fait presque tout le mouvement le doublerait : seul le mouvement entier reste
                        if duree < 0.9 * m.Duree then
                            yield { Mouvement = m; Mesures = Some mesures; Libelle = p.Intention; Duree = duree; Accord = accord p.Tags }
                    | _ -> () ]
    |> List.filter (fun k -> (c.Tags.IsEmpty || k.Accord > 0) && k.Duree >= dmin && k.Duree <= dmax)
    |> List.sortBy (fun k -> -k.Accord, k.Mouvement.Numero, k.Mesures)

// ── vérification ────────────────────────────────────────────────────────────────────────────────

let private fmt (s: float) = Etapes.formatDuree s

/// Titre sans le nom de l'œuvre (« Les Quatre Saisons — L'Été, III. Presto » → « L'Été, III. Presto »), comme bank list.
let private court (t: string) = match t.LastIndexOf " — " with i when i > 0 -> t.Substring(i + 3) | _ -> t

let private coupe n (s: string) = if s.Length > n then s.Substring(0, n - 1) + "…" else s

let private mediane (xs: float list) =
    match List.sort xs with
    | [] -> 0.0
    | l -> l[l.Length / 2]

/// bank program <trame> : la trame lisiblement, chaque moment résolu, et ce qui cloche (rend le nombre d'erreurs).
let verifier racine (nom: string) =
    let trame, tous = lire racine (trouver racine nom)
    printfn "%s%s" (if trame.Titre = "" then Path.GetFileNameWithoutExtension trame.Chemin else trame.Titre)
        (match trame.Cible with Some c -> sprintf " — target %g min" c | None -> "")
    if trame.Description <> "" then printfn "  %s" trame.Description
    printfn ""
    let exclus =
        trame.Moments |> List.choose (fun mo -> match mo.Genre with Fixe(m, _, _) -> Some m.Mid | _ -> None) |> Set.ofList
    let mutable total, pauses, problemes = 0.0, 0.0, 0
    let avertir (s: string) = printfn "       ! %s" s
    for mo in trame.Moments do
        match mo.Genre with
        | Fixe(m, mesures, libelle) ->
            let duree = dureeDe m mesures
            total <- total + duree
            let quoi = match mesures with None -> court m.Titre | Some b -> sprintf "%s, bars %s" (court m.Titre) b
            printfn "  %2d  fixed  %-62s %12s" mo.Rang (coupe 62 quoi) (fmt duree)
            if libelle <> "" && mesures.IsSome && not (libelle.StartsWith "bars ") then printfn "             %s" libelle
            if not (File.Exists(joue m.Mid)) then avertir "no played version: the score would be played as written"
            if m.Statut <> "validated" then printfn "             (%s)" m.Statut
        | Ouvert c ->
            let ks = candidats tous exclus c
            let typique = mediane (ks |> List.map (fun k -> k.Duree))
            total <- total + typique
            let borne nom = function Some(a: float, b: float) -> [ sprintf "%s %g-%g" nom a b ] | None -> []
            let contrainte =
                String.Join(", ", [ if not c.Tags.IsEmpty then yield "tags " + String.Join("|", c.Tags)
                                    yield! borne "energy" c.Energie
                                    yield! borne "valence" c.Valence
                                    yield sprintf "%g-%g min" (fst c.Minutes) (snd c.Minutes)
                                    if not c.Passages then yield "whole movements" ])
            printfn "  %2d  open   %-62s %12s" mo.Rang contrainte (if ks.IsEmpty then "-" else "~" + fmt typique)
            printfn "             %d candidate(s), %d put to the vote (%d s)" ks.Length c.Candidats c.Vote
            for k in List.truncate 6 ks do
                let ou = match k.Mesures with None -> "whole" | Some b -> "bars " + b
                printfn "             · %-46s %-11s %12s  %d tag(s)" (coupe 46 (court k.Mouvement.Titre)) ou (fmt k.Duree) k.Accord
            if ks.Length < c.Candidats then
                avertir (sprintf "fewer candidates than the %d to put to the vote" c.Candidats)
                problemes <- problemes + 1
            if mo.Rang = 1 then avertir "an open first moment is voted before anything plays"
        if mo.Note <> "" then printfn "             note: %s" mo.Note
        match mo.Apres with
        | Pause s when mo.Rang < trame.Moments.Length -> pauses <- pauses + s
        | _ -> ()
    let doublons =
        trame.Moments |> List.choose (fun mo -> match mo.Genre with Fixe(m, None, _) -> Some m.Titre | _ -> None)
        |> List.countBy id |> List.filter (fun (_, n) -> n > 1)
    for (t, n) in doublons do
        printfn "  ! %s played whole %d times" t n
    printfn "\n%d moment(s), about %s (open moments counted at their median candidate, pauses %s)"
        trame.Moments.Length (fmt (total + pauses)) (fmt pauses)
    match trame.Cible with
    | Some c when abs (total + pauses - c * 60.0) > c * 6.0 -> printfn "  ! target %g min: %+.0f min" c ((total + pauses) / 60.0 - c)
    | _ -> ()
    problemes
