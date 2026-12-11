// Extrait d'un MIDI entre deux repères (méta MARKER, les \mark de la partition), pour écouter une
// partie seule : `bank play 1 --marker A` joue du repère A jusqu'au repère suivant.
//
// L'extrait commence à 0 avec l'état du fichier à cet instant (tempo, mesure, armure, programmes,
// contrôleurs), garde les événements de la partie décalés d'autant, et relâche à la fin de la partie
// les notes encore tenues. Une note attaquée avant le repère n'est pas reprise. Quand le premier temps
// d'un repère résout un trille de la partie précédente, la partie commence après cette résolution.
module Excerpt
open System
open Midi

/// Repères d'un fichier : (tick, nom), triés.
let marks (f: Fichier) =
    f.Pistes
    |> List.collect (fun p ->
        p.Evenements |> List.choose (fun h ->
            match h.Ev with
            | Meta(0x06, d) -> Some(h.Tick, Text.Encoding.Latin1.GetString(d).Trim())
            | _ -> None))
    |> List.distinct
    |> List.sortBy fst

/// Trilles de la partition, lus dans <mouvement>.events.tsv : (portée, tick de la note trillée).
let trills (division: int) (tsv: string) =
    if not (IO.File.Exists tsv) then Set.empty
    else
        IO.File.ReadLines tsv
        |> Seq.choose (fun l ->
            let c = l.Split('\t')
            // « 0.5-0.0625 » : note de grâce, jamais trillée ici
            if c.Length >= 5 && c[3] = "script" && c[4] = "trill" && c[0].IndexOf('-', 1) < 0 then
                Some(c[1], int (Math.Round(float c[0] * 4.0 * float division)))
            else None)
        |> Set.ofSeq

/// Repères dont le premier temps résout un trille de la partie précédente (trille sur la note qui
/// finit au repère, résolution par degré conjoint sur le repère) : cette résolution termine la phrase
/// d'avant, la partie commence quand elle s'achève (la plus courte, si plusieurs voix résolvent).
/// Sinon on entendrait, en tête de partie, la dernière note de la précédente. Analyse faite sur la
/// partition (`score`), sans décalages.
let adjust (score: Fichier) (trilles: Set<string * int>) (ms: (int * string) list) =
    let pistes = score.Pistes |> List.map (fun p -> portee p, fst (notes p))
    ms |> List.map (fun (t, nom) ->
        let finsDeResolution =
            if t = 0 then []
            else
                [ for (por, ns) in pistes do
                    for a in ns do
                        if a.Fin = t && a.Debut < t && trilles.Contains(por, a.Debut) then
                            for b in ns do
                                let d = abs (b.Hauteur - a.Hauteur)
                                if b.Debut = t && d >= 1 && d <= 2 then yield b.Fin ]
        match finsDeResolution with
        | [] -> t, nom
        | fs -> List.min fs, nom)

/// Partie désignée par `spec` parmi les repères `ms` : un nom de repère (A), son rang (1 = le
/// premier), ou une suite de parties (A-C, 2-3). Rend le tick de début, celui de fin (repère
/// suivant, ou fin du fichier) et les noms du premier et du dernier repère.
let spanIn (ms: (int * string) list) (spec: string) =
    if ms.IsEmpty then failwith "no marks in this file"
    let names = String.Join(", ", ms |> List.map snd)
    let find (s: string) =
        match ms |> List.tryFindIndex (fun (_, n) -> String.Equals(n, s, StringComparison.OrdinalIgnoreCase)) with
        | Some i -> i
        | None ->
            match Int32.TryParse s with
            | true, k when k >= 1 && k <= ms.Length -> k - 1
            | _ -> failwithf "no mark %s (marks: %s)" s names
    let first, last =
        match spec.Split('-') with
        | [| a; b |] -> find a, find b
        | _ -> let i = find spec in i, i
    if last < first then failwithf "empty range %s (marks: %s)" spec names
    let finish = if last + 1 < ms.Length then fst ms[last + 1] else Int32.MaxValue
    fst ms[first], finish, snd ms[first], snd ms[last]

/// Repères d'un MIDI de la banque, ajustés d'après sa partition (<mouvement>.mid) et ses trilles
/// (<mouvement>.events.tsv) quand ils existent ; sinon tels qu'écrits dans le fichier.
let marksFor (chemin: string) (f: Fichier) =
    let partition = if chemin.EndsWith ".played.mid" then chemin.Substring(0, chemin.Length - ".played.mid".Length) + ".mid" else chemin
    let tsv = IO.Path.ChangeExtension(partition, ".events.tsv")
    if IO.File.Exists partition && IO.File.Exists tsv then
        let score = if partition = chemin then f else lire partition
        adjust score (trills score.Division tsv) (marks f)
    else marks f

/// Partie `spec` d'un MIDI de la banque (voir spanIn et marksFor).
let span (chemin: string) (f: Fichier) (spec: string) = spanIn (marksFor chemin f) spec

/// Le fichier réduit à [start, finish), ramené à 0.
let cut (f: Fichier) (start: int) (finish: int) =
    // La version jouée décale les attaques de quelques millisecondes (phrase.fsx) : une attaque juste
    // avant un repère appartient à la partie qui commence. Tolérance : 1/16 de noire.
    let tol = f.Division / 16
    let debut, fin = start - tol, (if finish = Int32.MaxValue then finish else finish - tol)
    let cutTrack (p: Piste) =
        // état au repère : dernières valeurs connues, posées à 0 dans l'ordre d'origine
        let state =
            p.Evenements |> List.filter (fun h -> h.Tick < start) |> List.choose (fun h ->
                match h.Ev with
                | Meta(0x2F, _) | Meta(0x06, _) -> None
                | Meta _ | Canal _ -> Some { h with Tick = 0 }
                | _ -> None)
            // un seul tempo au départ, celui en vigueur au repère (else/midi, devant plusieurs tempos au
            // même instant, garde le premier : la partie B de l'Été I partait à 53 au lieu de 128)
            |> fun l ->
                let tempos = l |> List.filter (fun h -> match h.Ev with Meta(0x51, _) -> true | _ -> false)
                let aRepere = p.Evenements |> List.exists (fun h -> h.Tick = start && (match h.Ev with Meta(0x51, _) -> true | _ -> false))
                let garde = if aRepere then None else List.tryLast tempos
                l |> List.filter (fun h -> match h.Ev with Meta(0x51, _) -> Some h = garde | _ -> true)
        let held = Collections.Generic.Dictionary<int * int, int>()
        let count k = match held.TryGetValue k with | true, n -> n | _ -> 0
        let inside =
            [ for h in p.Evenements do
                match h.Ev with
                | NoteOn(c, n, _) when h.Tick >= debut && h.Tick < fin ->
                    held[(c, n)] <- count (c, n) + 1
                    yield { h with Tick = max 0 (h.Tick - start) }
                | NoteOff(c, n) when h.Tick >= start && h.Tick <= finish && count (c, n) > 0 ->
                    held[(c, n)] <- count (c, n) - 1
                    yield { h with Tick = h.Tick - start }
                | NoteOn _ | NoteOff _ | Meta(0x2F, _) -> ()
                | _ when h.Tick >= start && h.Tick < finish -> yield { h with Tick = h.Tick - start }
                | _ -> () ]
        let lastTick = inside |> List.fold (fun m h -> max m h.Tick) 0
        let closeAt = if finish = Int32.MaxValue then lastTick else finish - start
        let released =
            [ for KeyValue((c, n), k) in held do
                for _ in 1 .. k -> { Tick = closeAt; Ev = NoteOff(c, n) } ]
        { p with Evenements = state @ inside @ released }
    { f with Pistes = f.Pistes |> List.map cutTrack }
