// Phrasé d'un mouvement : contre l'effet machine (« mitraillette ») d'un MIDI de partition.
//
//   dotnet fsi bank/phrase.fsx <entrée.mid> <sortie.mid>
//
// À passer après tempo.fsx et dynamics.fsx : la vélocité de chaque note part de sa nuance, puis :
//   1. hiérarchie de la mesure : premier temps, temps mi-fort, autres temps, puis sous le temps de plus en
//      plus léger (demi-temps, quart, huitième) ;
//   2. notes d'appui (dissonance sur un temps résolue par degré conjoint, note longue, début de
//      liaison) appuyées et tenues, résolutions plus douces ;
//   3. notes répétées rapides groupées par temps, avec l'alternance des coups d'archet ;
//   4. ponctuation et sauts (règles du KTH) : micro-respiration en fin de groupe, note détachée avant un
//      grand intervalle ;
//   5. longueurs : détaché, notes rapides, legato sous liaison, fin de liaison, staccato ;
//   6. notes répétées alternées entre le canal de la piste et un canal jumeau (tiré / poussé) ;
//   7. une variation lente et continue (vélocité, attaque), reproductible, bornée.
// Réglages : [phrase] et [appui] dans interpretation.toml.
module Phrase

open System
open System.IO
open Interpretation

/// L'étape entière : mêmes arguments que le script (dotnet fsi bank/phrase.fsx …).
let run (args: string[]) =
    let entree, sortie = Path.GetFullPath args[0], Path.GetFullPath args[1]
    let option nom = args |> Array.tryFindIndex ((=) nom) |> Option.map (fun i -> args[i + 1])
    let evenementsChemin = option "--events" |> Option.defaultValue (cheminEvenements entree)

    let racine = racineBanque (Path.GetDirectoryName(Path.GetFullPath evenementsChemin))
    let table = lireTable racine
    let ph, ap = section table "phrase", section table "appoggiatura"
    let r nom = nombre ph nom
    let f = Midi.lire entree
    let div = f.Division
    let sigs = Midi.signatures f
    let carte = Midi.carteTempo f
    /// Durée en millisecondes de `ticks` à partir de l'instant t, au tempo qui y règne.
    let ms t ticks =
        let us = carte |> List.filter (fun (t0, _) -> t0 <= t) |> List.last |> snd
        float ticks * float us / float div / 1000.0
    let evs = lireEvenements evenementsChemin |> List.filter (fun e -> not e.Grace)

    // ── Données de la partition par portée ──────────────────────────────────────────────────────────

    let ticksDe portee typ valeur =
        evs |> List.filter (fun e -> e.Portee = portee && e.Type = typ && (valeur = "" || e.Valeurs = [ valeur ]))
        |> List.map (fun e -> tick div e.Rondes) |> Set.ofList

    /// Liaisons d'une portée : (début, fin) en ticks.
    let liaisons portee =
        let l = evs |> List.filter (fun e -> e.Portee = portee && e.Type = "slur")
                |> List.map (fun e -> tick div e.Rondes, e.Valeurs = [ "-1" ]) |> List.sortBy fst
        let rec go acc ouvert = function
            | (t, true) :: r -> go acc (Some t) r
            | (t, false) :: r -> (match ouvert with Some t0 -> go ((t0, t) :: acc) None r | None -> go acc None r)
            | [] -> List.rev acc
        go [] None l

    // ── Harmonie : la basse qui sonne à un instant ──────────────────────────────────────────────────

    let toutes = f.Pistes |> List.collect (fun p -> fst (Midi.notes p))
    let basseA t =
        toutes |> List.filter (fun n -> n.Debut <= t && n.Fin > t) |> List.map (fun n -> n.Hauteur)
        |> function [] -> None | l -> Some(List.min l)
    let consonant (h: int) (b: int) = [ 0; 3; 4; 7; 8; 9 ] |> List.contains (((h - b) % 12 + 12) % 12)

    // ── Variation lente : bruit lissé, reproductible ────────────────────────────────────────────────

    /// Courbe dans [-1, 1], continue, une valeur aléatoire par période interpolée en cosinus.
    let courbe (graineTexte: string) =
        let g = graine graineTexte
        let valeur k = let rnd = Random(g ^^^ (k * 7919)) in rnd.NextDouble() * 2.0 - 1.0
        fun (x: float) ->
            let k = int (floor x)
            let u = x - float k
            let w = (1.0 - cos (u * Math.PI)) / 2.0
            valeur k * (1.0 - w) + valeur (k + 1) * w

    // ── Traitement d'une piste ──────────────────────────────────────────────────────────────────────

    // Respirations (repères « breath » posés par tempo.fsx au début de chaque silence) : toute note encore
    // tenue y est relâchée, sinon elle sonne pendant le silence et la suite semble enchaîner aussitôt.
    let respirations =
        f.Pistes |> List.collect (fun p -> p.Evenements |> List.choose (fun h ->
            match h.Ev with Midi.Meta(0x01, d) when Text.Encoding.ASCII.GetString d = "breath" -> Some h.Tick | _ -> None))
    let relacher (n: Midi.Note) =
        match respirations |> List.tryFind (fun w -> n.Debut < w && n.Fin > w - div / 64) with
        | Some w -> { n with Fin = max (n.Debut + 1) (w - div / 64) }
        | None -> n

    // Canal jumeau de chaque canal : un canal libre (11 à 16 d'abord, jamais 10, les percussions en GM).
    let canauxUtilises = f.Pistes |> List.collect (fun p -> fst (Midi.notes p) |> List.map (fun n -> n.Canal)) |> List.distinct |> List.sort
    let jumeauDe =
        let libres = [ 10 .. 15 ] @ [ 0 .. 8 ] |> List.filter (fun c -> not (List.contains c canauxUtilises))
        canauxUtilises |> List.mapi (fun i c -> c, List.tryItem i libres) |> Map.ofList

    let traiter (p: Midi.Piste) =
        let ns, autres = Midi.notes p
        if ns.IsEmpty then p
        else
        let portee = Midi.portee p
        let staccatos = ticksDe portee "script" "staccato"
        let trilles = ticksDe portee "script" "trill"
        let lz = liaisons portee
        let debutsLiaison = lz |> List.map fst |> Set.ofList
        let finsLiaison = lz |> List.map snd |> Set.ofList
        let sousLiaison t = lz |> List.exists (fun (a, b) -> t >= a && t < b)
        let varVel = courbe (p.Nom + "/velocite")
        let varAtt = courbe (p.Nom + "/attaque")
        let arr = ns |> Array.ofList
        // attaques distinctes (un accord = une attaque) et l'attaque suivante de chacune
        let attaques = arr |> Array.map (fun n -> n.Debut) |> Array.distinct |> Array.sort
        let suivante t = attaques |> Array.tryFind (fun a -> a > t)
        let precedente t = attaques |> Array.tryFindBack (fun a -> a < t)
        let noteA t = arr |> Array.filter (fun n -> n.Debut = t) |> Array.maxBy (fun n -> n.Hauteur)   // voix haute
        let duree t = (noteA t).Fin - t
        // liaison de deux notes (aucune attaque entre elles) : la seconde, « en l'air », est nettement plus légère
        let finsDePaire = lz |> List.filter (fun (a, b) -> suivante a = Some b) |> List.map snd |> Set.ofList

        // 1. hiérarchie de la mesure
        let metrique t =
            let (_, temps, (num, _), _) = Midi.position div sigs t
            let surTemps = abs (temps - round temps) < 1e-6
            if not surTemps then
                // sous le temps, la hiérarchie continue : demi-temps (ou tiers), quart, huitième… — chaque niveau plus
                // fin perd subbeat_step (log2 de la division : croche 1, double 2, triple 3 en 4/4 ; en 3/8 battu à la
                // mesure, la croche est au tiers, 1,58)
                let frac = temps - floor temps
                let division = [ 2; 3; 4; 6; 8; 12; 16; 24; 32; 48; 64 ] |> List.tryFind (fun d -> abs (frac * float d - round (frac * float d)) < 1e-3) |> Option.defaultValue 64
                r "offbeat" - r "subbeat_step" * (log (float division) / log 2.0 - 1.0)
            elif round temps = 0.0 then r "downbeat_accent"
            elif num = 4 && round temps = 2.0 then r "midbar_accent"
            else r "beat_accent"
        let surTemps t = let (_, temps, _, _) = Midi.position div sigs t in abs (temps - round temps) < 1e-6
        let tickTemps t = let (_, _, _, tt) = Midi.position div sigs t in tt

        // 2. notes d'appui
        let appui = Collections.Generic.HashSet<int>()
        let resolution = Collections.Generic.HashSet<int>()
        for t in attaques do
            match suivante t with
            | Some t2 ->
                let n, n2 = noteA t, noteA t2
                let pas = abs (n.Hauteur - n2.Hauteur)
                match basseA t, basseA t2 with
                // une note rapide (fast_note_ms) n'est qu'une note de passage ou une broderie : l'appuyer la fait ressortir du trait
                | Some b, Some b2 when ms t (n.Fin - t) > r "fast_note_ms" && surTemps t && not (surTemps t2 && metrique t2 >= metrique t)
                                       && pas >= 1 && pas <= 2 && not (consonant n.Hauteur b) && consonant n2.Hauteur b2 ->
                    appui.Add t |> ignore
                    resolution.Add t2 |> ignore
                | _ -> ()
            | None -> ()
        let longue t = match suivante t with Some t2 -> duree t >= 2 * duree t2 && surTemps t | None -> false

        // 3. notes répétées rapides : rang dans le groupe de même hauteur, au sein du temps
        // rapide : d'après la durée réelle, pas la valeur écrite (en Adagio, une double croche n'est pas rapide)
        let rapide t = ms t (duree t) <= r "fast_note_ms"
        let rangRepetee t =
            let n = noteA t
            let rec remonter k t =
                match precedente t with
                | Some t0 when (noteA t0).Hauteur = n.Hauteur && rapide t0 && not (surTemps t) -> remonter (k + 1) t0
                | _ -> k
            if rapide t then remonter 0 t else 0
        // série entière de notes répétées rapides (même hauteur, par-delà les temps) : rang et longueur, pour
        // `repeated_swell` (la forme court sur toute la série au lieu de recommencer à chaque temps)
        // une série de notes répétées a son propre seuil (repeated_note_ms) : en Allegro, des croches répétées
        // ne sont pas « rapides » mais martèlent quand même si chacune reprend l'accent de la mesure
        let repetable t = ms t (duree t) <= r "repeated_note_ms"
        let serie =
            let d = Collections.Generic.Dictionary<int, int * int>()
            let mutable courant = ResizeArray<int>()
            let clore () =
                if courant.Count >= 3 then courant |> Seq.iteri (fun i t -> d[t] <- (i, courant.Count))
                courant <- ResizeArray<int>()
            for t in attaques do
                if courant.Count > 0 && (noteA t).Hauteur = (noteA courant[courant.Count - 1]).Hauteur && repetable t && repetable courant[courant.Count - 1] then courant.Add t
                else
                    clore ()
                    if repetable t then courant.Add t
            clore ()
            d
        // 4b. figuration (notes plus courtes qu'un temps) : la nuance suit la ligne (« high loud » du KTH) —
        //     écart de hauteur à la moyenne des notes du même temps, en vélocité par demi-ton, borné
        let figuration t = duree t < tickTemps t
        let cleTemps t = let (m, temps, _, _) = Midi.position div sigs t in m, floor temps
        let moyenneTemps =
            attaques |> Array.filter figuration |> Array.groupBy cleTemps
            |> Array.map (fun (k, ts) -> k, ts |> Array.averageBy (fun t -> float (noteA t).Hauteur)) |> Map.ofArray

        // 4. ponctuation et sauts (règles du KTH, simplifiées), sur la voix haute
        //    – saut : une note suivie d'un grand intervalle est détachée (pas une note rapide : en passage
        //      de corde, le saut ne se détache pas) ;
        //    – ponctuation : la mélodie se découpe en groupes, la dernière note d'un groupe se relâche
        //      un peu plus tôt (micro-respiration). Fin de groupe : note longue après des notes plus courtes et
        //      avant une plus courte (pas une note répétée), ou
        //      saut plus grand que les intervalles voisins ; un groupe a au moins `punctuation_min_notes`
        //      notes ; un silence commence un nouveau groupe.
        let ecart t = suivante t |> Option.map (fun t2 -> t2 - t)
        let intervalle t = suivante t |> Option.map (fun t2 -> abs ((noteA t2).Hauteur - (noteA t).Hauteur))
        let saut t = not (rapide t) && (match intervalle t with Some i -> i >= int (r "leap_min") | None -> false)
        let ponctuation = Collections.Generic.HashSet<int>()
        let mutable depuis = 0
        for t in attaques do
            depuis <- depuis + 1
            let t0, t2 = precedente t, suivante t
            // note longue : deux fois les trois écarts précédents et le suivant (un rythme pointé n'en est pas une)
            let avant = attaques |> Array.filter (fun a -> a < t) |> Array.rev |> Array.truncate 4 |> Array.pairwise |> Array.map (fun (b, a) -> b - a)
            let repetee = match t2 with Some t2 -> (noteA t2).Hauteur = (noteA t).Hauteur | None -> false
            let longueEntre =
                match ecart t, t2 |> Option.bind ecart with
                | Some e, Some e2 when avant.Length > 0 && not repetee -> e >= 2 * Array.max avant && e >= 2 * e2
                | _ -> false
            let grandSaut =
                match intervalle t, t0 |> Option.bind intervalle, t2 |> Option.bind intervalle with
                | Some i, Some i0, Some i2 -> i >= int (r "punctuation_leap") && i > i0 && i > i2
                | _ -> false
            let silence = match t2 with Some t2 -> (noteA t).Fin < t2 - div / 16 | None -> true
            if silence then depuis <- 0
            elif (longueEntre || grandSaut) && depuis >= int (r "punctuation_min_notes") && not (sousLiaison t) then
                ponctuation.Add t |> ignore
                depuis <- 0

        let amplVel = r "velocity_variation"
        let amplMs = r "onset_variation_ms"
        let periode = r "variation_period"
        let ns2 =
            arr |> Array.map (fun n ->
                let t = n.Debut
                let enTemps = float t / float (tickTemps t)
                // vélocité : nuance + mesure + appui + répétition + variation lente bornée
                // sous une liaison (hors première note), l'archet ne change pas : la hiérarchie de la mesure
                // s'atténue (slur_metric), sinon le trait lié s'efface entre deux coups d'archet ; dans un trait
                // de notes rapides aussi (fast_metric) : un violoniste ne frappe pas chaque temps d'une gamme
                let dansLiaison = sousLiaison t && not (debutsLiaison.Contains t)
                let mesure =
                    metrique t * (if dansLiaison || finsLiaison.Contains t then r "slur_metric"
                                  elif rapide t then r "fast_metric"
                                  else 1.0)
                let mutable v = float n.Velocite + mesure
                if appui.Contains t then v <- v + nombre ap "velocity"
                // une note trillée est un ornement : pas d'appui de note longue en plus (le trille porte le sien)
                elif longue t && not (trilles.Contains t) then v <- v + nombre ap "long_note_velocity"
                if resolution.Contains t then v <- v + nombre ap "resolution_velocity"
                if debutsLiaison.Contains t then v <- v + r "slur_start"
                if finsDePaire.Contains t then v <- v + r "slur_pair_end"
                let gonfle = r "repeated_swell"
                match serie.TryGetValue t with
                | true, (i, l) when gonfle > 0.0 ->
                    // tiré / poussé tout au long de la série, et une montée vers sa fin (la note qui change) ;
                    // les accents de mesure réduits à repeated_metric : sinon chaque temps répète la même forme
                    v <- v - (1.0 - r "repeated_metric") * mesure + gonfle * (float i / float (l - 1) - 0.5) + (if i % 2 = 1 then -1.0 else 1.0) * r "repeated_bowing"
                | _ ->
                    let k = rangRepetee t
                    if k > 0 then
                        v <- v - r "repeated_decay" * float (min k 3) + (if k % 2 = 1 then -1.0 else 1.0) * r "repeated_bowing"
                let contour = r "fast_contour"
                if contour > 0.0 && figuration t && not (serie.ContainsKey t) then
                    match moyenneTemps.TryFind (cleTemps t) with
                    | Some moy -> v <- v + max -6.0 (min 6.0 (contour * (float n.Hauteur - moy)))
                    | None -> ()
                // la variation ne dépasse pas la moitié du plus petit écart voulu : elle n'inverse rien
                let borne = min amplVel (abs (r "offbeat") / 2.0)
                v <- v + borne * varVel (enTemps / periode)
                // longueur
                // valeur écrite : jusqu'à l'attaque suivante. LilyPond 2.24 raccourcit déjà une note
                // piquée dans le MIDI : pour elle on repart de l'écart, sinon elle serait raccourcie deux fois.
                let valeur =
                    match suivante t with
                    | Some t2 when staccatos.Contains t -> t2 - t
                    | Some t2 -> min (n.Fin - t) (t2 - t)
                    | None -> n.Fin - t
                let facteur =
                    if staccatos.Contains t then r "staccato_length"
                    elif appui.Contains t then 1.0
                    elif finsLiaison.Contains t then r "slur_end_length"
                    elif sousLiaison t then r "legato_length"
                    elif resolution.Contains t then nombre ap "resolution_length"
                    elif rapide t then r "fast_notes_length"
                    else r "length"
                let libre = not (staccatos.Contains t || appui.Contains t || sousLiaison t || finsLiaison.Contains t)
                let facteur = if libre && saut t then facteur * r "leap_length" else facteur
                let us = carte |> List.filter (fun (t0, _) -> t0 <= t) |> List.last |> snd
                let ticksParMs = float div / (float us / 1000.0)
                let mutable fin = t + max (div / 32) (int (float valeur * facteur))
                // fin de groupe : micro-respiration, une part du temps (au moins punctuation_ms), jamais plus de la moitié de la note
                if ponctuation.Contains t then
                    let pauseMs = max (r "punctuation_ms") (r "punctuation_beat" * ms t (tickTemps t))
                    fin <- min fin (t + max (valeur / 2) (valeur - int (pauseMs * ticksParMs)))
                // attaque : décalage lent en millisecondes, converti au tempo local ; moitié sur un temps
                let ms = amplMs * varAtt (enTemps / periode) * (if surTemps t then 0.5 else 1.0)
                let decalage = int (round (ms * ticksParMs))
                let debut = max 0 (t + decalage)
                { n with Debut = debut; Fin = max (debut + 1) (fin + decalage); Velocite = int (round (max 1.0 (min 127.0 v))) })
        // alternance : une note répétée sur deux (même hauteur que la note qui la précède immédiatement dans la
        // voix haute, attaquée moins d'une croche après sa fin) part sur le canal jumeau, comme tiré / poussé. Le synthé ne relance plus le même échantillon
        // sur le même canal : la fin de l'une chevauche le début de l'autre.
        let ecartMax = div / 2
        let mutable alternees = 0
        let ns2 =
            match (if r "repeated_twin" > 0.0 then jumeauDe.TryFind arr[0].Canal |> Option.flatten else None) with
            | None -> ns2
            | Some jumeau ->
                // une suite de notes répétées : chaque attaque de la voix haute (instants d'origine, arr) dont la
                // note est celle de l'attaque précédente ; un arpège (do sol do mib) n'en est pas une
                let haute = attaques |> Array.map noteA
                let rang = Array.zeroCreate haute.Length
                for i in 1 .. haute.Length - 1 do
                    if haute[i].Hauteur = haute[i - 1].Hauteur && haute[i].Debut - haute[i - 1].Fin <= ecartMax then
                        rang[i] <- rang[i - 1] + 1
                let rangDe = Array.zip attaques rang |> Map.ofArray
                Array.zip arr ns2 |> Array.map (fun (o, n) ->
                    let k = rangDe.TryFind o.Debut |> Option.defaultValue 0
                    if k % 2 = 1 && n.Hauteur = (noteA o.Debut).Hauteur then alternees <- alternees + 1; { n with Canal = jumeau } else n)
        // les contrôleurs et programmes de la piste valent aussi pour son jumeau
        let autres =
            if alternees = 0 then autres
            else
                match jumeauDe.TryFind arr[0].Canal |> Option.flatten with
                | None -> autres
                | Some jumeau ->
                    autres @ (autres |> List.choose (fun h ->
                        match h.Ev with
                        | Midi.Canal(s, d) when s &&& 0x0F = arr[0].Canal -> Some { h with Ev = Midi.Canal((s &&& 0xF0) ||| jumeau, d) }
                        | _ -> None))
                    |> List.sortBy (fun h -> h.Tick)
        // garde : une note finit avant la suivante de même hauteur sur le même canal (sinon le synthé coupe la répétée)
        let ns3 =
            ns2 |> Array.groupBy (fun n -> n.Canal, n.Hauteur)
            |> Array.collect (fun (_, g) ->
                let g = g |> Array.sortBy (fun n -> n.Debut)
                g |> Array.mapi (fun i n ->
                    if i + 1 < g.Length && n.Fin >= g[i + 1].Debut then { n with Fin = max (n.Debut + 1) (g[i + 1].Debut - 1) } else n))
            |> Array.map relacher
            |> Array.sortBy (fun n -> n.Debut)
        printfn "  %-10s %4d notes, %3d appoggiaturas, %3d slur starts, %3d group ends, %3d leaps, %3d on twin channel, %3d repeated in series" portee arr.Length appui.Count debutsLiaison.Count ponctuation.Count (attaques |> Array.filter saut |> Array.length) alternees serie.Count
        Midi.piste p.Nom (List.ofArray ns3) autres

    printfn "%s: phrasing" (Path.GetFileName entree)
    let pistes = f.Pistes |> List.map traiter
    Midi.ecrire sortie { f with Pistes = pistes }
    ()
