// Lecture et écriture complète d'un fichier MIDI (format 0 ou 1), pour les outils d'interprétation.
// Chaque événement porte son temps absolu en ticks ; l'écriture reconstruit les deltas.
// Une note est appariée (attaque + relâchement) pour être modifiée d'un bloc : vélocité, début, durée.
module Midi

open System
open System.IO

type Evenement =
    | NoteOn of canal: int * hauteur: int * velocite: int
    | NoteOff of canal: int * hauteur: int
    | Canal of statut: int * donnees: byte[]        // contrôleurs, programmes, pitch bend…
    | Meta of typ: int * donnees: byte[]
    | Sysex of statut: int * donnees: byte[]

type Horodate = { Tick: int; Ev: Evenement }

type Piste = { Nom: string; Evenements: Horodate list }

type Fichier = { Format: int; Division: int; Pistes: Piste list }

let private be16 (b: byte[]) i = (int b[i] <<< 8) ||| int b[i + 1]
let private be32 (b: byte[]) i = (int b[i] <<< 24) ||| (int b[i + 1] <<< 16) ||| (int b[i + 2] <<< 8) ||| int b[i + 3]
let rec private vlq (b: byte[]) i acc =
    let v = acc * 128 + int (b[i] &&& 0x7Fuy)
    if b[i] &&& 0x80uy = 0uy then v, i + 1 else vlq b (i + 1) v

let private nomPiste evs =
    evs |> List.tryPick (fun h -> match h.Ev with Meta(0x03, d) -> Some(Text.Encoding.Latin1.GetString d) | _ -> None)
    |> Option.defaultValue ""

let lire (chemin: string) : Fichier =
    let b = File.ReadAllBytes chemin
    if Text.Encoding.ASCII.GetString(b, 0, 4) <> "MThd" then failwithf "%s: not a MIDI file" chemin
    let format, n, division = be16 b 8, be16 b 10, be16 b 12
    let mutable p = 8 + be32 b 4
    let pistes =
        [ for _ in 1 .. n do
            let fin = p + 8 + be32 b (p + 4)
            let mutable i = p + 8
            let mutable t = 0
            let mutable statut = 0
            let evs = Collections.Generic.List<Horodate>()
            while i < fin do
                let d, j = vlq b i 0
                t <- t + d
                i <- j
                let s = int b[i]
                if s = 0xFF then
                    let l, k = vlq b (i + 2) 0
                    evs.Add { Tick = t; Ev = Meta(int b[i + 1], b[k .. k + l - 1]) }
                    i <- k + l
                elif s = 0xF0 || s = 0xF7 then
                    let l, k = vlq b (i + 1) 0
                    evs.Add { Tick = t; Ev = Sysex(s, b[k .. k + l - 1]) }
                    i <- k + l
                else
                    let st, k = if s >= 0x80 then s, i + 1 else statut, i
                    statut <- st
                    let ty, c = st &&& 0xF0, st &&& 0x0F
                    let nb = if ty = 0xC0 || ty = 0xD0 then 1 else 2
                    let d = b[k .. k + nb - 1]
                    let ev =
                        match ty with
                        | 0x90 when d[1] > 0uy -> NoteOn(c, int d[0], int d[1])
                        | 0x90 | 0x80 -> NoteOff(c, int d[0])
                        | _ -> Canal(st, d)
                    evs.Add { Tick = t; Ev = ev }
                    i <- k + nb
            p <- fin
            let l = List.ofSeq evs
            yield { Nom = nomPiste l; Evenements = l } ]
    { Format = format; Division = division; Pistes = pistes }

let private ecrireVlq (o: Collections.Generic.List<byte>) (v: int) =
    let mutable pile = [ byte (v &&& 0x7F) ]
    let mutable r = v >>> 7
    while r > 0 do
        pile <- byte ((r &&& 0x7F) ||| 0x80) :: pile
        r <- r >>> 7
    o.AddRange pile

/// Ordre à tick égal : relâchements avant attaques (une note répétée n'est pas coupée par sa
/// propre fin), méta (tempo, mesure) en tête.
let private rang h =
    match h.Ev with
    | Meta _ -> 0
    | NoteOff _ -> 1
    | Canal _ | Sysex _ -> 2
    | NoteOn _ -> 3

let ecrire (chemin: string) (f: Fichier) =
    let o = Collections.Generic.List<byte>()
    let ajouter (s: string) = o.AddRange(Text.Encoding.ASCII.GetBytes s)
    let be32o (v: int) = o.AddRange [| byte (v >>> 24); byte (v >>> 16); byte (v >>> 8); byte v |]
    ajouter "MThd"; be32o 6
    o.AddRange [| 0uy; byte f.Format; byte (f.Pistes.Length >>> 8); byte f.Pistes.Length; byte (f.Division >>> 8); byte f.Division |]
    for piste in f.Pistes do
        let corps = Collections.Generic.List<byte>()
        let evs =
            piste.Evenements
            |> List.filter (fun h -> match h.Ev with Meta(0x2F, _) -> false | _ -> true)
            |> List.mapi (fun i h -> i, h)
            |> List.sortBy (fun (i, h) -> h.Tick, rang h, i)
            |> List.map snd
        let finTick = evs |> List.fold (fun m h -> max m h.Tick) 0
        let mutable t = 0
        for h in evs @ [ { Tick = finTick; Ev = Meta(0x2F, [||]) } ] do
            ecrireVlq corps (h.Tick - t)
            t <- h.Tick
            match h.Ev with
            | NoteOn(c, n, v) -> corps.AddRange [| byte (0x90 ||| c); byte n; byte (max 1 (min 127 v)) |]
            | NoteOff(c, n) -> corps.AddRange [| byte (0x80 ||| c); byte n; 64uy |]
            | Canal(s, d) -> corps.Add(byte s); corps.AddRange d
            | Meta(ty, d) -> corps.AddRange [| 0xFFuy; byte ty |]; ecrireVlq corps d.Length; corps.AddRange d
            | Sysex(s, d) -> corps.Add(byte s); ecrireVlq corps d.Length; corps.AddRange d
        ajouter "MTrk"; be32o corps.Count; o.AddRange corps
    File.WriteAllBytes(chemin, o.ToArray())

// ── Notes appariées ──────────────────────────────────────────────────────────────────────────────

type Note = { Debut: int; Fin: int; Canal: int; Hauteur: int; Velocite: int }

/// Sépare une piste en notes appariées et autres événements.
let notes (p: Piste) : Note list * Horodate list =
    let ouvertes = Collections.Generic.Dictionary<int * int, Collections.Generic.Queue<int * int>>()
    let res = Collections.Generic.List<Note>()
    let autres = Collections.Generic.List<Horodate>()
    for h in p.Evenements do
        match h.Ev with
        | NoteOn(c, n, v) ->
            match ouvertes.TryGetValue((c, n)) with
            | true, q -> q.Enqueue((h.Tick, v))
            | _ -> let q = Collections.Generic.Queue() in q.Enqueue((h.Tick, v)); ouvertes[(c, n)] <- q
        | NoteOff(c, n) ->
            match ouvertes.TryGetValue((c, n)) with
            | true, q when q.Count > 0 ->
                let t0, v = q.Dequeue()
                res.Add { Debut = t0; Fin = h.Tick; Canal = c; Hauteur = n; Velocite = v }
            | _ -> ()
        | _ -> autres.Add h
    (res |> Seq.sortBy (fun n -> n.Debut, n.Hauteur) |> List.ofSeq), List.ofSeq autres

/// Reconstruit une piste à partir de notes et des autres événements.
let piste nom (ns: Note list) (autres: Horodate list) : Piste =
    let evs =
        [ yield! autres
          for n in ns do
              yield { Tick = n.Debut; Ev = NoteOn(n.Canal, n.Hauteur, n.Velocite) }
              yield { Tick = max (n.Debut + 1) n.Fin; Ev = NoteOff(n.Canal, n.Hauteur) } ]
    { Nom = nom; Evenements = evs |> List.sortBy (fun h -> h.Tick) }

/// Nom de portée d'une piste LilyPond : « violinone:» → « violinone ».
let portee (p: Piste) = p.Nom.Split(':')[0]

// ── Tempo et mesure ──────────────────────────────────────────────────────────────────────────────

let tempoMeta (noireParMinute: float) =
    let us = int (round (60_000_000.0 / noireParMinute))
    Meta(0x51, [| byte (us >>> 16); byte (us >>> 8); byte us |])

/// Carte de tempo (tick, µs par noire), triée, avec 120 par défaut au début.
let carteTempo (f: Fichier) =
    let c =
        f.Pistes
        |> List.collect (fun p -> p.Evenements |> List.choose (fun h ->
            match h.Ev with Meta(0x51, d) -> Some(h.Tick, (int d[0] <<< 16) ||| (int d[1] <<< 8) ||| int d[2]) | _ -> None))
        |> List.sortBy fst
    if c |> List.exists (fun (t, _) -> t = 0) then c else (0, 500_000) :: c

/// Secondes écoulées au tick donné, selon la carte de tempo.
let secondes (division: int) (carte: (int * int) list) (tick: int) =
    let rec go acc (prec: int * int) reste =
        let t0, us = prec
        match reste with
        | (t1, us1) :: suite when t1 <= tick -> go (acc + float (t1 - t0) * float us / 1e6 / float division) (t1, us1) suite
        | _ -> acc + float (tick - t0) * float us / 1e6 / float division
    match carte with
    | premier :: suite -> go 0.0 premier suite
    | [] -> float tick * 0.5 / float division

/// Inverse de `secondes` : tick (fractionnaire) atteint après `s` secondes, selon la carte de tempo.
let tickA (division: int) (carte: (int * int) list) (s: float) =
    let rec go acc (prec: int * int) reste =
        let t0, us = prec
        match reste with
        | (t1, us1) :: suite ->
            let fin = acc + float (t1 - t0) * float us / 1e6 / float division
            if fin <= s then go fin (t1, us1) suite else float t0 + (s - acc) * 1e6 * float division / float us
        | [] -> float t0 + (s - acc) * 1e6 * float division / float us
    match carte with
    | premier :: suite -> go 0.0 premier suite
    | [] -> s * float division / 0.5

/// Méta texte de la levée (\partial), posé au tick 0 par tempo.fsx dans la version jouée : « pickup <ticks> ».
let metaLevee (ticks: int) = Meta(0x01, Text.Encoding.ASCII.GetBytes(sprintf "pickup %d" ticks))

/// Durée de la levée en ticks (0 sans levée), d'après le méta « pickup ».
let levee (f: Fichier) =
    f.Pistes |> List.tryPick (fun p -> p.Evenements |> List.tryPick (fun h ->
        match h.Ev with
        | Meta(0x01, d) when h.Tick = 0 ->
            let s = Text.Encoding.ASCII.GetString d
            if s.StartsWith "pickup " then Some(int (s.Substring 7)) else None
        | _ -> None))
    |> Option.defaultValue 0

/// Mesures avec une levée : la première mesure commence `ticks` avant sa fin réelle, à un tick négatif
/// (la levée est la mesure 0, la mesure 1 commence après elle, comme LilyPond la numérote).
let avecLevee (division: int) (ticks: int) (sigs: (int * int * int) list) =
    match sigs with
    | (0, num, den) :: reste when ticks > 0 -> (ticks - division * 4 * num / den, num, den) :: reste
    | _ -> sigs

/// Mesures (tick de début, numérateur, dénominateur), d'après les signatures du fichier et sa levée.
let signatures (f: Fichier) =
    f.Pistes
    |> List.collect (fun p -> p.Evenements |> List.choose (fun h ->
        match h.Ev with Meta(0x58, d) -> Some(h.Tick, int d[0], pown 2 (int d[1])) | _ -> None))
    |> List.distinctBy (fun (t, _, _) -> t)
    |> List.sortBy (fun (t, _, _) -> t)
    |> function [] -> [ (0, 4, 4) ] | l -> l
    |> avecLevee f.Division (levee f)

/// Position métrique d'un tick : (numéro de mesure à partir de 1, 0 pour une levée, temps dans la mesure à partir de 0
/// en fraction de temps, signature). Le temps est la noire, ou la noire pointée en x/8 composé.
let position (division: int) (sigs: (int * int * int) list) (tick: int) =
    let rec go mesure (t0, num, den) reste =
        let tickTemps = if den = 8 && num % 3 = 0 && num > 3 then division * 3 / 2 else division * 4 / den
        let tickMesure = division * 4 * num / den
        let finSegment = match reste with (t1, _, _) :: _ -> t1 | [] -> Int32.MaxValue
        if tick < finSegment then
            let k = (tick - t0) / tickMesure
            let dans = tick - t0 - k * tickMesure
            mesure + k, float dans / float tickTemps, (num, den), tickTemps
        else
            let nb = (finSegment - t0 + tickMesure - 1) / tickMesure
            go (mesure + nb) (List.head reste) (List.tail reste)
    // avec une levée, le premier segment commence avant 0 : la levée est la mesure 0
    let premiere = match sigs with (t0, _, _) :: _ when t0 < 0 -> 0 | _ -> 1
    go premiere (List.head sigs) (List.tail sigs)

/// Une seule note à la fois ? Deux notes liées se recouvrent un peu : une note n'est en accord que si une autre sonne avec elle plus
/// de la moitié de la plus courte des deux. Quelques doubles cordes ne font pas une voix d'accords : 5 % des notes au plus.
let monophonique (ns: Note list) =
    let ns = ns |> List.filter (fun n -> n.Fin > n.Debut) |> List.sortBy (fun n -> n.Debut) |> Array.ofList
    let enAccord i a =
        Seq.initInfinite (fun j -> i + 1 + j) |> Seq.takeWhile (fun j -> j < ns.Length && ns[j].Debut < a.Fin)
        |> Seq.exists (fun j -> let b = ns[j] in b.Hauteur <> a.Hauteur && 2 * (min a.Fin b.Fin - b.Debut) > min (a.Fin - a.Debut) (b.Fin - b.Debut))
    let accords = ns |> Array.mapi enAccord |> Array.filter id |> Array.length
    20 * accords <= ns.Length
