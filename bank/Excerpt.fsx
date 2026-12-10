// Extrait d'un MIDI entre deux repères (méta MARKER, les \mark de la partition), pour écouter une
// partie seule : `bank play 1 --marker A` joue du repère A jusqu'au repère suivant.
//
// L'extrait commence à 0 avec l'état du fichier à cet instant (tempo, mesure, armure, programmes,
// contrôleurs), garde les événements de la partie décalés d'autant, et relâche à la fin de la partie
// les notes encore tenues. Une note attaquée avant le repère n'est pas reprise.
#load "Midi.fsx"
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

/// Partie désignée par `spec` : un nom de repère (A), son rang (1 = le premier), ou une suite de
/// parties (A-C, 2-3). Rend le tick de début, celui de fin (repère suivant, ou fin du fichier) et
/// les noms du premier et du dernier repère.
let span (f: Fichier) (spec: string) =
    let ms = marks f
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
