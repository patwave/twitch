// Extrait d'un MIDI entre deux repères (méta MARKER, les \mark de la partition), pour écouter une
// partie seule : `bank play 1 --marker A` joue du repère A jusqu'au repère suivant.
//
// L'extrait commence à 0 avec l'état du fichier à cet instant (tempo, mesure, armure, programmes,
// contrôleurs), garde les événements de la partie décalés d'autant. La musique n'est pas tronquée :
// une note qui sonne déjà au début est rejouée pour ce qu'il lui reste, une note commencée dans la
// partie va jusqu'à sa fin (au plus une ronde après), la pédale est relevée après la dernière note.
// Quand le premier temps d'un repère résout un trille de la partie précédente, la partie commence
// après cette résolution.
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

/// Début de chaque mesure (numéro → tick). Les numéros sont ceux de la partition gravée (bank score) et
/// des passages des descriptifs, lus dans les lignes « measure » de <mouvement>.events.tsv : ils
/// suivent la partition là où le MIDI compte autrement (cadences libres non comptées, levée = mesure 0).
/// Sans ces lignes (events.tsv anciens), d'après les signatures et la levée du fichier.
let barStarts (chemin: string) (f: Fichier) : Map<int, int> =
    let partition = if chemin.EndsWith ".played.mid" then chemin.Substring(0, chemin.Length - ".played.mid".Length) + ".mid" else chemin
    let tsv = IO.Path.ChangeExtension(partition, ".events.tsv")
    // « 33.875-0.0625 » : instant principal, puis décalage d'une note d'ornement ; on garde le principal
    let rondes (s: string) =
        let i = s.IndexOf('-', 1)
        Double.Parse((if i > 0 then s.Substring(0, i) else s), Globalization.CultureInfo.InvariantCulture)
    let depuisTsv =
        if IO.File.Exists tsv then
            IO.File.ReadLines tsv
            |> Seq.choose (fun l ->
                let c = l.Split('\t')
                if c.Length >= 5 && c[3] = "measure" then Some(int c[4], int (Math.Round(rondes c[0] * 4.0 * float f.Division)))
                else None)
            |> Seq.distinctBy fst |> Map.ofSeq
        else Map.empty
    if not depuisTsv.IsEmpty then depuisTsv
    else
        let dernier = f.Pistes |> List.collect (fun p -> p.Evenements) |> List.fold (fun m h -> max m h.Tick) 0
        let sigs = signatures f
        // avec une levée, le premier segment commence avant 0 : la levée est la mesure 0
        let premiere = match sigs with (t0, _, _) :: _ when t0 < 0 -> 0 | _ -> 1
        let rec go mesure acc = function
            | [] -> acc
            | (t0, num, den) :: reste ->
                let longueur = f.Division * 4 * num / den
                let fin = match reste with (t1, _, _) :: _ -> t1 | [] -> dernier
                let debuts = [ for k in 0 .. max 0 ((fin - t0 + longueur - 1) / longueur - 1) -> mesure + k, max 0 (t0 + k * longueur) ]
                go (mesure + debuts.Length) (acc @ debuts) reste
        go premiere [] sigs |> Map.ofList

/// Mesures `spec` d'un MIDI de la banque : « a-b », « a » (une mesure) ou « a- » (jusqu'à la fin).
/// Rend le tick de début, celui de fin (début de la mesure b+1, ou fin du fichier) et les mesures.
let barsSpan (chemin: string) (f: Fichier) (spec: string) =
    let debuts = barStarts chemin f
    if debuts.IsEmpty then failwith "no bars found in this file"
    let premiere, derniere = (Seq.head debuts).Key, (Seq.last debuts).Key
    let mesure (s: string) =
        match Int32.TryParse(s.Trim()) with
        | true, n when debuts.ContainsKey n -> n
        | true, n -> failwithf "no bar %d (bars %d-%d)" n premiere derniere
        | _ -> failwithf "--bars %s: expected a-b, a or a-" spec
    let a, b =
        match spec.Split('-') with
        | [| x |] -> let n = mesure x in n, n
        | [| x; "" |] -> mesure x, derniere
        // la dernière mesure de la partition n'est pas toujours dans le MIDI (l'Été I : 175 et 174) : on va alors jusqu'à la fin
        | [| x; y |] -> mesure x, (match Int32.TryParse(y.Trim()) with | true, n when n > derniere -> derniere | _ -> mesure y)
        | _ -> failwithf "--bars %s: expected a-b, a or a-" spec
    if b < a then failwithf "empty range %s" spec
    let finish = match debuts.TryFind(b + 1) with Some t -> t | None -> Int32.MaxValue
    debuts[a], finish, a, b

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
            // une seule valeur par contrôleur, programme et pitch bend, la dernière : au même instant, else/midi ne garde
            // pas l'ordre du fichier (Printemps I depuis la m. 58 : violoncelles bloqués en trémolo, basse tenue éteinte en route)
            |> fun l ->
                let cle h = match h.Ev with Canal(s, d) -> Some(s, (if s &&& 0xF0 = 0xB0 then d[0] else 0uy)) | _ -> None
                let auRepere = p.Evenements |> List.filter (fun h -> h.Tick = start) |> List.choose cle |> Set.ofList
                let _, gardes =
                    List.foldBack (fun h (vus, gardes) ->
                        match cle h with
                        | Some k when Set.contains k vus -> vus, gardes
                        | Some k -> Set.add k vus, h :: gardes
                        | None -> vus, h :: gardes) l (auRepere, [])
                gardes
        let held = Collections.Generic.Dictionary<int * int, int>()
        let count k = match held.TryGetValue k with | true, n -> n | _ -> 0
        // Notes qui sonnent déjà au début (liées depuis la mesure d'avant, basse tenue…) : rejouées à 0,
        // avec leur vélocité, pour ce qu'il leur reste. Garde-fou : pas s'il ne reste qu'un souffle (tol).
        let reprises =
            let enCours = Collections.Generic.Dictionary<int * int, int list>()   // vélocités, la plus récente en tête
            for h in p.Evenements do
                if h.Tick < debut then
                    match h.Ev with
                    | NoteOn(c, n, v) -> enCours[(c, n)] <- v :: (match enCours.TryGetValue((c, n)) with | true, l -> l | _ -> [])
                    | NoteOff(c, n) ->
                        match enCours.TryGetValue((c, n)) with
                        | true, _ :: reste -> enCours[(c, n)] <- reste
                        | _ -> ()
                    | _ -> ()
            [ for KeyValue((c, n), vs) in enCours do
                if not vs.IsEmpty then
                    let finReelle =
                        p.Evenements |> List.tryPick (fun h ->
                            match h.Ev with NoteOff(c2, n2) when c2 = c && n2 = n && h.Tick >= debut -> Some h.Tick | _ -> None)
                    match finReelle with
                    | Some t when t > start + tol ->
                        held[(c, n)] <- count (c, n) + vs.Length
                        for v in List.rev vs -> { Tick = 0; Ev = NoteOn(c, n, v) }
                    | _ -> () ]
        // Fin : une note commencée dans la partie va jusqu'à sa fin réelle, au lieu d'être coupée net.
        // Garde-fou : au plus une ronde après la fin de la partie (une note liée sur plusieurs mesures
        // ne s'éternise pas seule).
        let horizon = if finish = Int32.MaxValue then finish else finish + 4 * f.Division
        let inside =
            [ for h in p.Evenements do
                match h.Ev with
                | NoteOn(c, n, _) when h.Tick >= debut && h.Tick < fin ->
                    held[(c, n)] <- count (c, n) + 1
                    yield { h with Tick = max 0 (h.Tick - start) }
                | NoteOff(c, n) when h.Tick >= start && h.Tick <= horizon && count (c, n) > 0 ->
                    held[(c, n)] <- count (c, n) - 1
                    yield { h with Tick = h.Tick - start }
                | NoteOn _ | NoteOff _ | Meta(0x2F, _) -> ()
                | _ when h.Tick >= start && h.Tick < finish -> yield { h with Tick = h.Tick - start }
                | _ -> () ]
        let lastTick = inside |> List.fold (fun m h -> max m h.Tick) 0
        let closeAt = if finish = Int32.MaxValue then lastTick else max lastTick (finish - start)
        let released =
            [ for KeyValue((c, n), k) in held do
                for _ in 1 .. k -> { Tick = (if finish = Int32.MaxValue then closeAt else horizon - start); Ev = NoteOff(c, n) } ]
        // Pédale : les événements d'après la fin sont écartés ; une pédale restée enfoncée est relevée
        // après la dernière note, pour que rien ne résonne indéfiniment.
        let notesEtat = state @ reprises @ inside @ released
        let finNotes = notesEtat |> List.fold (fun m h -> max m h.Tick) 0
        let pedales =
            notesEtat
            |> List.choose (fun h -> match h.Ev with Canal(s, d) when s &&& 0xF0 = 0xB0 && d.Length = 2 && d[0] = 64uy -> Some(s, d[1]) | _ -> None)
            |> List.groupBy fst |> List.choose (fun (s, l) -> if snd (List.last l) >= 64uy then Some s else None)
            |> List.map (fun s -> { Tick = finNotes; Ev = Canal(s, [| 64uy; 0uy |]) })
        // tri stable par tick : l'écriture suit l'ordre de la liste, et des fins de notes dépassent la partie
        { p with Evenements = notesEtat @ pedales |> List.sortBy (fun h -> h.Tick) }
    { f with Pistes = f.Pistes |> List.map cutTrack }
