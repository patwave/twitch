/// Les sons d'un nouveau morceau, avant que quelqu'un les règle au dock : orchestration.toml, à la racine de la banque, dit lesquels
/// d'après l'instrument écrit dans la partition, sinon d'après le style du morceau et le rôle de la voix.
/// Un son déjà écrit dans un descriptif n'est jamais remplacé.
module Banque.Orchestration

open System
open System.IO
open System.Text.RegularExpressions
open Tomlyn.Model
open Banque.Lieux

type Instrument = { Words: string list; Sounds: string list; Shared: bool; Unpitched: bool; First: bool }

/// Roles : melody, countermelody, harmony, bass → leurs sons, du préféré au dernier recours.
type StyleRow = { Styles: string list; Default: bool; Roles: Map<string, string list> }

/// Le kit d'une batterie, selon le style seul.
type KitRow = { Styles: string list; Default: bool; Sounds: string list }

type Rules = { Instruments: Instrument list; Rows: StyleRow list; Kits: KitRow list }

/// Une voix du descriptif, avec ce que son jeu demande.
type Voice =
    { Rank: int              // sa place parmi les [[voices]]
      Track: string
      Instrument: string
      Role: string           // "" : pas écrit ; "drums" : la batterie, qui ne prend qu'un kit
      Sound: string          // "" : à choisir
      Single: bool           // une seule note à la fois
      Notes: int list }

/// Sound = "" : rien ne convient, Why dit pourquoi.
type Choice = { Voice: Voice; Sound: string; Why: string }

let roles = [ "melody"; "countermelody"; "bass"; "harmony" ]   // dans l'ordre où les voix se servent

let private word (t: TomlTable) key = match t.TryGetValue key with | true, (:? string as s) -> s | _ -> ""
let private words (t: TomlTable) key =
    match t.TryGetValue key with
    | true, (:? TomlArray as a) -> [ for x in a do match x with :? string as s -> yield s | _ -> () ]
    | _ -> []
let private flag (t: TomlTable) key = match t.TryGetValue key with | true, (:? bool as b) -> b | _ -> false
let private tables (t: TomlTable) key = match t.TryGetValue key with | true, (:? TomlTableArray as a) -> List.ofSeq a | _ -> []

/// Les règles de la banque. Un son inconnu du catalogue est une erreur : elle se voit ici, pas à l'écoute.
let load (root: string) (known: string -> bool) : Rules =
    let file = Path.Combine(root, "orchestration.toml")
    if not (File.Exists file) then failwith "orchestration.toml is missing at the root of the bank"
    let model = Tomlyn.Toml.ToModel(File.ReadAllText file)
    let rules =
        { Instruments =
            [ for t in tables model "instruments" ->
                { Words = words t "words" |> List.map Doctor.normaliser; Sounds = words t "sounds"; Shared = flag t "shared"; Unpitched = flag t "unpitched"; First = flag t "first" } ]
          Rows =
            [ for t in tables model "styles" ->
                { Styles = words t "styles"; Default = flag t "default"; Roles = Map.ofList [ for r in roles -> r, words t r ] } ]
          Kits = [ for t in tables model "kits" -> { Styles = words t "styles"; Default = flag t "default"; Sounds = words t "sounds" } ] }
    let unknown =
        (rules.Instruments |> List.collect (fun i -> i.Sounds)) @ (rules.Rows |> List.collect (fun r -> r.Roles |> Map.toList |> List.collect snd)) @ (rules.Kits |> List.collect (fun k -> k.Sounds))
        |> List.filter (known >> not) |> List.distinct
    if not unknown.IsEmpty then failwithf "orchestration.toml: not in instrumentation.toml: %s" (String.Join(", ", unknown))
    for r in rules.Rows do
        for role in roles do
            if r.Roles[role].IsEmpty then failwithf "orchestration.toml: %s: no sound for %s" (String.Join(", ", r.Styles)) role
    if (rules.Rows |> List.filter (fun r -> r.Default)).Length <> 1 then failwith "orchestration.toml: exactly one [[styles]] needs default = true"
    if (rules.Kits |> List.filter (fun k -> k.Default && not k.Sounds.IsEmpty)).Length <> 1 then failwith "orchestration.toml: exactly one [[kits]] needs default = true, and its sounds"
    rules

/// L'instrument nommé par la partition : le premier mot trouvé dans le texte, le plus long s'ils commencent ensemble ; une façon de jouer
/// (`first`, les pizzicati) passe avant l'instrument. Ce qui est entre
/// parenthèses dit par quoi il est joué, pas ce qu'il est.
let instrumentOf (rules: Rules) (name: string) =
    let text = Doctor.normaliser (Regex.Replace(name, @"\([^)]*\)", " "))
    [ for i in rules.Instruments do
        for w in i.Words do
            let at = text.IndexOf(w, StringComparison.Ordinal)
            if at >= 0 then yield (not i.First, at, -w.Length), i ]
    |> List.sortBy fst |> List.tryHead |> Option.map snd

/// La ligne du style : la sienne, sinon celle de son plus proche parent, sinon la ligne par défaut. Le texte dit laquelle.
let rowOf (rules: Rules) (lineage: Styles.Style list) =
    lineage
    |> List.tryPick (fun s -> rules.Rows |> List.tryFind (fun r -> List.contains s.Id r.Styles) |> Option.map (fun r -> r, s.Id))
    |> Option.defaultWith (fun () ->
        let asked = match lineage with [] -> "no style" | s :: _ -> sprintf "nothing for %s" s.Id
        rules.Rows |> List.find (fun r -> r.Default), sprintf "default, %s" asked)

/// Le kit d'une batterie : celui du style, sinon de son plus proche parent, sinon celui par défaut.
let private kitOf (rules: Rules) (lineage: Styles.Style list) =
    lineage |> List.tryPick (fun s -> rules.Kits |> List.tryFind (fun k -> List.contains s.Id k.Styles && not k.Sounds.IsEmpty) |> Option.map (fun k -> k.Sounds.Head, s.Id))
    |> Option.defaultWith (fun () -> (rules.Kits |> List.find (fun k -> k.Default)).Sounds.Head, "default")

/// Les rôles que le descriptif n'écrit pas : la voix la plus haute est la mélodie, la plus grave la basse, le reste accompagne.
let withRoles (voices: Voice list) =
    let height (v: Voice) = if v.Notes.IsEmpty then 60.0 else v.Notes |> List.averageBy float
    let missing = voices |> List.filter (fun v -> v.Role = "")
    let has role = voices |> List.exists (fun v -> v.Role = role)
    let melody = if has "melody" || missing.IsEmpty then None else Some (List.maxBy height missing).Rank
    let others = missing |> List.filter (fun v -> Some v.Rank <> melody)
    let bass = if has "bass" || others.IsEmpty then None else Some (List.minBy height others).Rank
    voices |> List.map (fun v ->
        if v.Role <> "" then v
        elif Some v.Rank = melody then { v with Role = "melody" }
        elif Some v.Rank = bass then { v with Role = "bass" }
        else { v with Role = "harmony" })

/// Les deux mains d'un clavier (« clavecin, main droite » et « clavecin, main gauche ») ont le même son.
let private keyboard (v: Voice) =
    let m = Regex.Match(v.Instrument, @"^(.*?),\s*main (droite|gauche)")
    if m.Success then "hands:" + m.Groups[1].Value else sprintf "voice:%d" v.Rank

/// Choisit un son pour chaque voix qui n'en a pas. `single` : ce son ne joue qu'une note à la fois ; `range` : les notes qu'il couvre, si on le sait.
let choose (rules: Rules) (lineage: Styles.Style list) (single: string -> bool) (range: string -> (int * int) option) (voices: Voice list) : Choice list =
    let row, rowName = rowOf rules lineage
    let drums, voices = voices |> List.partition (fun v -> v.Role = "drums")
    let kit, kitName = kitOf rules lineage
    let kits = drums |> List.filter (fun v -> v.Sound = "") |> List.map (fun v -> { Voice = v; Sound = kit; Why = kitName + ", drums" })
    let taken = Collections.Generic.HashSet(voices |> List.map (fun v -> v.Sound) |> List.filter ((<>) ""))
    withRoles voices
    |> List.filter (fun v -> v.Sound = "")
    |> List.groupBy keyboard
    |> List.sortBy (fun (_, hands) -> hands |> List.map (fun v -> List.findIndex ((=) v.Role) roles) |> List.min)
    |> List.collect (fun (_, hands) ->
        let first = hands |> List.minBy (fun v -> List.findIndex ((=) v.Role) roles)
        let one = hands |> List.forall (fun v -> v.Single)
        let notes = hands |> List.collect (fun v -> v.Notes)
        let covers sound = match range sound with Some(low, high) when not notes.IsEmpty -> low <= List.min notes && List.max notes <= high | _ -> true
        let refused shared sound =
            if not one && single sound then Some(sprintf "%s plays one note at a time" sound)
            elif not (covers sound) then Some(sprintf "%s does not cover its notes" sound)
            elif not shared && taken.Contains sound then Some(sprintf "%s is taken" sound)
            else None
        let named = instrumentOf rules first.Instrument
        match named with
        | Some i when i.Unpitched -> hands |> List.map (fun v -> { Voice = v; Sound = ""; Why = "drums: choose by hand" })
        | _ ->
            let own, shared, why =
                match named with
                | Some i -> i.Sounds, i.Shared, "named in the score"
                | None -> row.Roles[first.Role], false, sprintf "%s, %s" rowName first.Role
            let list = own @ row.Roles["harmony"] |> List.distinct
            let refusals = list |> List.map (fun s -> s, refused shared s)
            let sound, note =
                match refusals |> List.tryFind (fun (_, r) -> r.IsNone) with
                | Some(s, _) ->
                    s, (refusals |> List.takeWhile (fun (x, _) -> x <> s) |> List.choose snd)
                | None ->
                    // tout est pris : mieux vaut deux voix du même son qu'une voix muette
                    match list |> List.tryFind (fun s -> (refused true s).IsNone) with
                    | Some s -> s, [ "same sound as another voice: the list is used up" ]
                    | None -> "", [ "no sound fits" ]
            if sound <> "" then taken.Add sound |> ignore
            hands |> List.map (fun v -> { Voice = v; Sound = sound; Why = String.Join("; ", why :: note) }))
    |> List.append kits
    |> List.sortBy (fun c -> c.Voice.Rank)

/// Les voix d'un mouvement, avec les notes de son MIDI.
let voicesOf (m: Doctor.Mouvement) : Voice list =
    let model = match m.Descriptif with Some t -> t | None -> failwithf "%s has no description yet" m.Titre
    let tracks = (Midi.lire m.Mid).Pistes |> List.ofSeq |> List.map (fun p -> p.Nom, fst (Midi.notes p))
    tables model "voices"
    |> List.mapi (fun i v ->
        let track = word v "track"
        // une voix qui se tait tout le mouvement a sa piste, sans notes
        if not (tracks |> List.exists (fun (name, _) -> name = track)) then failwithf "%s: voice %s: no such track" m.Titre track
        let notes = tracks |> List.filter (fun (name, _) -> name = track) |> List.collect snd
        let role = word v "role"
        if role <> "" && role <> "drums" && not (List.contains role roles) then failwithf "%s: voice %s: unknown role %s" m.Titre track role
        { Rank = i; Track = track; Instrument = word v "instrument"; Role = role; Sound = word v "sound"
          Single = Midi.monophonique notes; Notes = notes |> List.map (fun n -> n.Hauteur) })

/// Ce que `bank orchestrate` écrirait pour ce mouvement.
let plan (root: string) (rules: Rules) (catalogue: Map<string, Instrumentation.RenduSfont>) (m: Doctor.Mouvement) =
    choose rules m.Styles (fun s -> SynthTone.monophonique catalogue[s]) (fun s -> Instrumentation.etendue root catalogue[s]) (voicesOf m)

/// Écrit `sound = …` dans les voix choisies, sous leur `instrument` ; le reste du fichier ne change pas.
let fill (text: string) (sounds: Map<int, string>) =
    let eol = if text.Contains "\r\n" then "\r\n" else "\n"
    let lines = text.Split eol |> List.ofArray
    let isKey key (l: string) = Regex.IsMatch(l, sprintf @"^\s*%s\s*=" key)
    let rec blocks (acc: string list list) (current: string list) = function
        | [] -> List.rev (List.rev current :: acc)
        | (l: string) :: rest when not current.IsEmpty && Regex.IsMatch(l, @"^\s*\[\[?[\w.-]+\]") -> blocks (List.rev current :: acc) [ l ] rest
        | l :: rest -> blocks acc (l :: current) rest
    let mutable rank = -1
    blocks [] [] lines
    |> List.collect (fun block ->
        if Regex.IsMatch(List.head block, @"^\s*\[\[voices\]\]") then
            rank <- rank + 1
            match sounds.TryFind rank with
            | None -> block
            | Some sound ->
                let block = block |> List.filter (isKey "sound" >> not)
                let after = match block |> List.tryFindIndex (isKey "instrument") with Some i -> i | None -> block |> List.findIndex (isKey "track")
                List.take (after + 1) block @ [ sprintf "sound = \"%s\"" sound ] @ List.skip (after + 1) block
        else block)
    |> fun ls -> String.Join(eol, ls)

/// Écrit ces choix dans le descriptif. Les notes ne changent pas : une version jouée à jour le reste.
let write (root: string) (m: Doctor.Mouvement) (choices: Choice list) =
    let sounds = Map.ofList [ for c in choices do if c.Sound <> "" then yield c.Voice.Rank, c.Sound ]
    if not sounds.IsEmpty then
        let file = descriptif m.Mid
        let text = fill (File.ReadAllText file) sounds
        // relu avant d'écrire : chaque voix a bien reçu le sien
        let voices = tables (Tomlyn.Toml.ToModel text) "voices"
        for KeyValue(rank, sound) in sounds do
            if word voices[rank] "sound" <> sound then failwithf "%s: voice %s: could not write its sound, nothing changed" m.Titre (word voices[rank] "track")
        Hold.sansRejouer root m (fun () -> File.WriteAllText(file, text))
