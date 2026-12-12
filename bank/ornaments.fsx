// Ornements d'un mouvement : les trilles et mordants écrits dans la partition, joués en notes.
//
//   dotnet fsi bank/ornaments.fsx <entrée.mid> <sortie.mid>
//
// À passer en dernier (après tempo, nuances, phrasé) : la vitesse d'un trille se compte en temps réel
// (notes par seconde, carte de tempo du fichier), et ses notes partent de la vélocité de la note
// ornée. Trille baroque : départ appuyé sur la note supérieure de la gamme, accélération, puis
// terminaison par la note inférieure et la note écrite (sauf avant un silence : fin sur la note écrite).
// Pas de grille fixe : pas de mitraillette. Un trille est marqué legato (contrôleur 68 et méta « trill
// <note> ») : bank play le rend selon le son de la voix (pitch bend, legato ou notes).
// Réglages : [ornements.trille] et [ornements.mordant] dans interpretation.toml.
#load "Interpretation.fsx"
open System
open System.IO
open Interpretation

let args = fsi.CommandLineArgs |> Array.skip 1
let entree, sortie = Path.GetFullPath args[0], Path.GetFullPath args[1]
let option nom = args |> Array.tryFindIndex ((=) nom) |> Option.map (fun i -> args[i + 1])
let evenementsChemin = option "--events" |> Option.defaultValue (cheminEvenements entree)

let racine = racineBanque (Path.GetDirectoryName(Path.GetFullPath evenementsChemin))
let table = lireTable racine
let tr, mo = section table "ornaments.trill", section table "ornaments.mordent"
let f = Midi.lire entree
let div = f.Division
let sigs = Midi.signatures f
let carte = Midi.carteTempo f
let evs = lireEvenements evenementsChemin |> List.filter (fun e -> not e.Grace)

// ── Gamme : armure du fichier (méta 0x59), mineur avec la sensible ──────────────────────────────

let armures =
    f.Pistes |> List.collect (fun p -> p.Evenements |> List.choose (fun h ->
        match h.Ev with Midi.Meta(0x59, d) -> Some(h.Tick, int (sbyte d[0]), int d[1]) | _ -> None))
    |> List.distinctBy (fun (t, _, _) -> t) |> List.sortBy (fun (t, _, _) -> t)
let gammeA t =
    let _, sf, mineur = armures |> List.filter (fun (t0, _, _) -> t0 <= t) |> List.tryLast |> Option.defaultValue (0, 0, 0)
    let tonique = ((sf * 7) % 12 + 12) % 12 + (if mineur = 1 then 9 else 0)
    let degres = if mineur = 1 then [ 0; 2; 3; 5; 7; 8; 10; 11 ] else [ 0; 2; 4; 5; 7; 9; 11 ]
    degres |> List.map (fun d -> (tonique + d) % 12) |> Set.ofList
let voisin (h: int) t direction =
    let g = gammeA t
    [ 1; 2 ] |> List.tryFind (fun k -> g.Contains(((h + direction * k) % 12 + 12) % 12))
    |> Option.map (fun k -> h + direction * k) |> Option.defaultValue (h + direction * 2)

// ── Temps réel ↔ ticks ──────────────────────────────────────────────────────────────────────────

let sec t = Midi.secondes div carte t
let tickDeSec (s: float) =
    // recherche dichotomique : la carte est croissante
    let rec go a b = if b - a <= 1 then b else (let m = (a + b) / 2 in if sec m < s then go m b else go a m)
    go 0 (Int32.MaxValue / 4)

let vitesses = match plage tr "notes_per_second" with Some p -> p | None -> 8.0, 14.0
let acceleration = nombre tr "acceleration"
let courtMs = nombre tr "short_ms"
let velTr = nombre tr "velocity"
let decroissance = nombre tr "velocity_decay"
let appuiMs = nombre tr "lean_ms"
let tour = (tr["ending"] :?> string) = "turn"

/// Notes d'un trille sur la note n : (début, fin, hauteur, vélocité). Suivi d'un silence, le trille finit
/// sur la note écrite sans terminaison (le tour sert à enchaîner sur la note suivante).
let trille (n: Midi.Note) (avantSilence: bool) =
    let tour = tour && not avantSilence
    let haut = voisin n.Hauteur n.Debut 1
    let bas = voisin n.Hauteur n.Debut -1
    let s0, s1 = sec n.Debut, sec n.Fin
    let duree = s1 - s0
    if duree * 1000.0 < courtMs then
        // trille court : note supérieure brève, puis la note écrite
        let tm = tickDeSec (s0 + min 0.06 (duree / 3.0))
        [ n.Debut, tm, haut, n.Velocite; tm, n.Fin, n.Hauteur, n.Velocite + int velTr ]
    else
        let vDebut, vFin = vitesses
        let fin = if tour then s1 - 2.0 / vFin else s1
        let notes = Collections.Generic.List<float * int>()   // (début en s, hauteur)
        notes.Add((s0, haut))
        let mutable s = s0 + appuiMs / 1000.0
        let mutable enHaut = false
        while s < fin - 0.5 / vFin do
            notes.Add((s, (if enHaut then haut else n.Hauteur)))
            enHaut <- not enHaut
            let x = min 1.0 ((s - s0) / (duree * acceleration))
            s <- s + 1.0 / (vDebut + (vFin - vDebut) * x)
        // terminaison : finir sur la note écrite, par la note inférieure si tour
        if not tour && notes.Count > 2 && snd notes[notes.Count - 1] <> n.Hauteur then notes.RemoveAt(notes.Count - 1)
        if tour then
            // le tour part de la note supérieure, au rythme du trille : si la dernière note est la
            // note écrite, le tour prend sa place ; sinon il suit la dernière supérieure. La note
            // d'arrivée tient jusqu'au bout.
            let debutTour =
                if notes.Count > 2 && snd notes[notes.Count - 1] = n.Hauteur then
                    let d = fst notes[notes.Count - 1]
                    notes.RemoveAt(notes.Count - 1)
                    d
                else s
            notes.Add((debutTour, bas))
            notes.Add((debutTour + 1.0 / vFin, n.Hauteur))
        let l = List.ofSeq notes
        l |> List.mapi (fun i (d, h) ->
            let f = if i + 1 < l.Length then fst l[i + 1] else s1
            let v = if i = 0 then float n.Velocite else (float n.Velocite + velTr) * pown decroissance i
            tickDeSec d, max (tickDeSec d + 1) (tickDeSec f - 1), h, int (round v))

let mordant (n: Midi.Note) =
    let bas = voisin n.Hauteur n.Debut -1
    let s0 = sec n.Debut
    let d = nombre mo "duration_ms" / 1000.0 / 3.0
    let t1, t2 = tickDeSec (s0 + d), tickDeSec (s0 + 2.0 * d)
    let v2 = n.Velocite + int (nombre mo "velocity")
    [ n.Debut, t1 - 1, n.Hauteur, n.Velocite; t1, t2 - 1, bas, v2; t2, n.Fin, n.Hauteur, v2 ]

// ── Application ─────────────────────────────────────────────────────────────────────────────────

let tolerance = div / 16   // le phrasé a pu décaler l'attaque de quelques ticks
printfn "%s: ornaments" (Path.GetFileName entree)
let pistes =
    f.Pistes |> List.map (fun p ->
        let ns, autres = Midi.notes p
        let portee = Midi.portee p
        let ornes =
            evs |> List.filter (fun e -> e.Portee = portee && e.Type = "script" && (e.Valeurs = [ "trill" ] || e.Valeurs = [ "mordent" ]))
            |> List.map (fun e -> tick div e.Rondes, e.Valeurs.Head) |> List.distinct
        if ornes.IsEmpty || ns.IsEmpty then p
        else
            // à chaque ornement, la note la plus haute qui commence là (la voix ornée)
            let cibles =
                ornes |> List.choose (fun (t, typ) ->
                    ns |> List.filter (fun n -> abs (n.Debut - t) <= tolerance)
                    |> function [] -> None | l -> Some(List.maxBy (fun (n: Midi.Note) -> n.Hauteur) l, typ))
            let remplacees = cibles |> List.map fst |> Set.ofList
            // silence après la note : la note suivante de la piste attaque plus d'une croche après sa fin
            let avantSilence (n: Midi.Note) =
                match ns |> List.filter (fun m -> m.Debut > n.Debut) |> List.sortBy (fun m -> m.Debut) with
                | m :: _ -> m.Debut - n.Fin > div / 2
                | [] -> true
            let ornees =
                cibles |> List.map (fun (n, typ) ->
                    n, typ,
                    (if typ = "trill" then trille n (avantSilence n) else mordant n)
                    |> List.map (fun (d, fi, h, v) -> { n with Debut = d; Fin = fi; Hauteur = h; Velocite = max 1 (min 127 v) }))
            let nouvelles = ornees |> List.collect (fun (_, _, l) -> l)
            // un trille est un legato : contrôleur 68 (legato footswitch, GM2) pendant ses notes, et une méta
            // « trill <note écrite> » pour que bank play le rende selon le son (pitch bend, legato, notes)
            let marques =
                ornees |> List.collect (fun (n, typ, l) ->
                    if typ <> "trill" || l.IsEmpty then []
                    else
                        let d, fi = (List.head l).Debut, (List.last l).Fin
                        [ { Midi.Tick = d; Midi.Ev = Midi.Meta(0x01, Text.Encoding.ASCII.GetBytes(sprintf "trill %d" n.Hauteur)) }
                          { Midi.Tick = d; Midi.Ev = Midi.Canal(0xB0 ||| n.Canal, [| 68uy; 127uy |]) }
                          { Midi.Tick = fi; Midi.Ev = Midi.Canal(0xB0 ||| n.Canal, [| 68uy; 0uy |]) } ])
            let nbT = cibles |> List.filter (fun (_, t) -> t = "trill") |> List.length
            printfn "  %-10s %3d trills, %3d mordents" portee nbT (cibles.Length - nbT)
            Midi.piste p.Nom ((ns |> List.filter (fun n -> not (remplacees.Contains n))) @ nouvelles) (autres @ marques |> List.sortBy (fun h -> h.Tick)))
Midi.ecrire sortie { f with Pistes = pistes }
