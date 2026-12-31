// Ornements d'un mouvement : les trilles et mordants écrits dans la partition, joués en notes.
//
//   dotnet fsi bank/ornaments.fsx <entrée.mid> <sortie.mid> [--description <mouvement.toml>]
//
// À passer en dernier (après tempo, nuances, phrasé) : la vitesse d'un trille se compte en temps réel
// (notes par seconde, carte de tempo du fichier), et ses notes partent de la vélocité de la note
// ornée. Trille baroque : départ appuyé sur la note supérieure de la gamme, accélération, puis
// terminaison par la note inférieure et la note écrite (sauf avant un silence : fin sur la note écrite).
// Pas de grille fixe : pas de mitraillette. Un trille est marqué legato (contrôleur 68 et méta « trill
// <note> ») : bank play le rend selon le son de la voix (pitch bend, legato ou notes).
// Mordant supérieur (\prall, le signe ondulé sans barre) : note écrite, note supérieure, note écrite, avec les
// réglages du mordant.
// Réglages : [ornements.trille] et [ornements.mordant] dans interpretation.toml. Départ du trille (`start`) :
// "upper", note supérieure appuyée (baroque, classique) ; "main", note écrite (XIXe siècle : Hummel 1828,
// Spohr 1832), un trille court devient note écrite, note supérieure, note écrite. Le descriptif d'un
// mouvement peut le choisir pour son œuvre : trill_start = "main".
// Arpège (\arpeggio) : l'accord est égrené du grave à l'aigu, la première note sur le temps ; les notes gardent
// leur fin. Pas une grille : les écarts ([ornaments.arpeggio] note_ms en moyenne) se resserrent vers l'aigu
// (acceleration), chacun varie un peu (jitter), et la largeur change d'un accord à l'autre (spread_jitter),
// d'un tirage stable (le même fichier donne toujours le même rendu). Marqué au même instant sur plusieurs portées (les
// deux mains d'un piano), il les traverse toutes d'un seul geste.
module Ornaments

open System
open System.IO
open Interpretation

/// L'étape entière : mêmes arguments que le script (dotnet fsi bank/ornaments.fsx …).
let run (args: string[]) =
    let entree, sortie = Path.GetFullPath args[0], Path.GetFullPath args[1]
    let option nom = args |> Array.tryFindIndex ((=) nom) |> Option.map (fun i -> args[i + 1])
    let evenementsChemin = option "--events" |> Option.defaultValue (cheminEvenements entree)

    let racine = racineBanque (Path.GetDirectoryName(Path.GetFullPath evenementsChemin))
    let table = lireTable racine
    let tr, mo = section table "ornaments.trill", section table "ornaments.mordent"
    let ar = section table "ornaments.arpeggio"
    let arpegeMs, arpegeAccel, arpegeAlea, arpegeLargeur =
        nombre ar "note_ms", nombre ar "acceleration", nombre ar "jitter", nombre ar "spread_jitter"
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
    let depart =
        let parDefaut = match tr.TryGetValue "start" with | true, (:? string as s) -> s | _ -> "upper"
        let choisi =
            match option "--description" with
            | Some d when File.Exists d ->
                match (Tomlyn.Toml.ToModel(File.ReadAllText d)).TryGetValue "trill_start" with
                | true, (:? string as s) -> s
                | _ -> parDefaut
            | _ -> parDefaut
        if choisi <> "upper" && choisi <> "main" then failwithf "trill start \"%s\": expected upper or main" choisi
        choisi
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
            if depart = "main" then
                // trille court, départ sur la note : note écrite, note supérieure, note écrite (Schneller)
                let pas = min 0.05 (duree / 4.0)
                let t1, t2 = tickDeSec (s0 + pas), tickDeSec (s0 + 2.0 * pas)
                [ n.Debut, t1, n.Hauteur, n.Velocite; t1, t2, haut, n.Velocite + int velTr; t2, n.Fin, n.Hauteur, n.Velocite + int velTr ]
            else
            // trille court : note supérieure brève, puis la note écrite
            let tm = tickDeSec (s0 + min 0.06 (duree / 3.0))
            [ n.Debut, tm, haut, n.Velocite; tm, n.Fin, n.Hauteur, n.Velocite + int velTr ]
        else
            let vDebut, vFin = vitesses
            let fin = if tour then s1 - 2.0 / vFin else s1
            let notes = Collections.Generic.List<float * int>()   // (début en s, hauteur)
            // départ appuyé : sur la note supérieure (upper) ou sur la note écrite (main)
            notes.Add((s0, (if depart = "main" then n.Hauteur else haut)))
            let mutable s = s0 + appuiMs / 1000.0
            let mutable enHaut = (depart = "main")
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

    /// direction : -1, note inférieure (\mordent) ; 1, note supérieure (\prall, au plus la moitié de la note).
    let mordant direction (n: Midi.Note) =
        let voisine = voisin n.Hauteur n.Debut direction
        let s0 = sec n.Debut
        let d =
            let d = nombre mo "duration_ms" / 1000.0 / 3.0
            if direction > 0 then min d ((sec n.Fin - s0) / 4.0) else d
        let t1, t2 = tickDeSec (s0 + d), tickDeSec (s0 + 2.0 * d)
        let v2 = n.Velocite + int (nombre mo "velocity")
        [ n.Debut, t1 - 1, n.Hauteur, n.Velocite; t1, t2 - 1, voisine, v2; t2, n.Fin, n.Hauteur, v2 ]

    // ── Application ─────────────────────────────────────────────────────────────────────────────────

    let tolerance = div / 16   // le phrasé a pu décaler l'attaque de quelques ticks
    printfn "%s: ornaments" (Path.GetFileName entree)

    // Arpèges : nouvelle attaque de chaque note égrenée, par (piste, attaque, hauteur, canal).
    let arpeges =
        let marques =
            evs |> List.filter (fun e -> e.Type = "arpeggio") |> List.map (fun e -> tick div e.Rondes, e.Portee) |> List.distinct
        let instants = marques |> List.map fst |> List.distinct |> List.sort
        // instants proches (une voix décalée de quelques ticks) : un seul accord
        let groupes = instants |> List.fold (fun acc t -> match acc with (t0 :: _) :: _ when t - t0 <= tolerance -> acc | _ -> [ t ] :: acc) [] |> List.map List.head
        [ for t in groupes do
            let portees = marques |> List.filter (fun (tm, _) -> abs (tm - t) <= tolerance) |> List.map snd |> Set.ofList
            let notes =
                f.Pistes |> List.indexed
                |> List.filter (fun (_, p) -> portees.Contains(Midi.portee p))
                |> List.collect (fun (i, p) -> fst (Midi.notes p) |> List.filter (fun n -> abs (n.Debut - t) <= tolerance) |> List.map (fun n -> i, n))
                |> List.sortBy (fun (_, n) -> n.Hauteur)
            let s0 = sec (notes |> List.map (fun (_, n) -> n.Debut) |> function [] -> t | l -> List.min l)
            let alea = Random(graine (sprintf "arpeggio %d" t))
            let tirage () = 2.0 * alea.NextDouble() - 1.0   // de -1 à 1
            let largeur = 1.0 + arpegeLargeur * tirage ()
            let ecarts =
                // écart k (entre la note k et k+1) : plus large au grave, plus serré à l'aigu, autour de note_ms
                let nb = max 1 (notes.Length - 1)
                [ for k in 0 .. nb - 1 ->
                    let forme = if nb = 1 then 1.0 else 1.0 + arpegeAccel * (0.5 - float k / float (nb - 1))
                    arpegeMs / 1000.0 * largeur * forme * (1.0 + arpegeAlea * tirage ()) ]
            let instantsNotes = 0.0 :: (ecarts |> List.scan (+) 0.0 |> List.tail)
            for (k, (i, n)) in List.indexed notes do
                let d = tickDeSec (s0 + instantsNotes[k])
                yield (i, n.Debut, n.Hauteur, n.Canal), min d (n.Fin - 1) ]
        |> Map.ofList
    if not arpeges.IsEmpty then printfn "  %-10s %3d arpeggiated notes, %g ms apart on average" "arpeggios" arpeges.Count arpegeMs
    let pistesArpegees =
        f.Pistes |> List.mapi (fun i p ->
            let ns, autres = Midi.notes p
            if ns |> List.exists (fun n -> arpeges.ContainsKey((i, n.Debut, n.Hauteur, n.Canal))) |> not then p
            else
                let ns2 = ns |> List.map (fun n -> match arpeges.TryFind((i, n.Debut, n.Hauteur, n.Canal)) with Some d -> { n with Debut = max n.Debut d } | None -> n)
                Midi.piste p.Nom ns2 autres)

    let pistes =
        pistesArpegees |> List.map (fun p ->
            let ns, autres = Midi.notes p
            let portee = Midi.portee p
            let ornes =
                evs |> List.filter (fun e -> e.Portee = portee && e.Type = "script" && List.contains e.Valeurs [ [ "trill" ]; [ "mordent" ]; [ "prall" ] ])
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
                        (if typ = "trill" then trille n (avantSilence n) else mordant (if typ = "prall" then 1 else -1) n)
                        |> List.map (fun (d, fi, h, v) -> { n with Debut = d; Fin = fi; Hauteur = h; Velocite = max 1 (min 127 v) }))
                let nouvelles = ornees |> List.collect (fun (_, _, l) -> l)
                // un trille est un legato : contrôleur 68 (legato footswitch, GM2) pendant ses notes, et une méta
                // « trill <note écrite> » pour que bank play le rende selon le son (pitch bend, legato, notes) ;
                // contrôleur 102 à partir de la deuxième note : sans nouveau coup d'archet (les sons SFZ préparés
                // par bank/sfzxfade.fsx sautent alors l'attaque de l'échantillon)
                let marques =
                    ornees |> List.collect (fun (n, typ, l) ->
                        if typ <> "trill" || l.IsEmpty then []
                        else
                            let d, fi = (List.head l).Debut, (List.last l).Fin
                            // sfizz lit le relâchement à l'arrêt de la note : le 68 tient pendant les arrêts des
                            // notes intérieures (relâchement court) et se lève juste avant celui de la dernière,
                            // qui garde son extinction naturelle
                            let finLegato = max ((List.last l).Debut + 1) (fi - 1)
                            [ { Midi.Tick = d; Midi.Ev = Midi.Meta(0x01, Text.Encoding.ASCII.GetBytes(sprintf "trill %d" n.Hauteur)) }
                              { Midi.Tick = d; Midi.Ev = Midi.Canal(0xB0 ||| n.Canal, [| 68uy; 127uy |]) }
                              { Midi.Tick = d + 1; Midi.Ev = Midi.Canal(0xB0 ||| n.Canal, [| 102uy; 127uy |]) }
                              { Midi.Tick = fi; Midi.Ev = Midi.Canal(0xB0 ||| n.Canal, [| 102uy; 0uy |]) }
                              { Midi.Tick = finLegato; Midi.Ev = Midi.Canal(0xB0 ||| n.Canal, [| 68uy; 0uy |]) } ])
                let nbT = cibles |> List.filter (fun (_, t) -> t = "trill") |> List.length
                printfn "  %-10s %3d trills, %3d mordents" portee nbT (cibles.Length - nbT)
                Midi.piste p.Nom ((ns |> List.filter (fun n -> not (remplacees.Contains n))) @ nouvelles) (autres @ marques |> List.sortBy (fun h -> h.Tick)))
    Midi.ecrire sortie { f with Pistes = pistes }
    ()
