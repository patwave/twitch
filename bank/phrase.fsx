// Phrasé d'un mouvement : contre l'effet machine (« mitraillette ») d'un MIDI de partition.
//
//   dotnet fsi bank/phrase.fsx <entrée.mid> <sortie.mid>
//
// À passer après tempo.fsx et dynamics.fsx : la vélocité de chaque note part de sa nuance, puis :
//   1. hiérarchie de la mesure : premier temps, temps mi-fort, autres temps, notes entre les temps ;
//   2. notes d'appui (dissonance sur un temps résolue par degré conjoint, note longue, début de
//      liaison) appuyées et tenues, résolutions plus douces ;
//   3. notes répétées rapides groupées par temps, avec l'alternance des coups d'archet ;
//   4. longueurs : détaché, notes rapides, legato sous liaison, fin de liaison, staccato ;
//   5. une variation lente et continue (vélocité, attaque), reproductible, bornée.
// Réglages : [phrase] et [appui] dans interpretation.toml.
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
let ph, ap = section table "phrase", section table "appoggiatura"
let r nom = nombre ph nom
let f = Midi.lire entree
let div = f.Division
let sigs = Midi.signatures f
let carte = Midi.carteTempo f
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

let traiter (p: Midi.Piste) =
    let ns, autres = Midi.notes p
    if ns.IsEmpty then p
    else
    let portee = Midi.portee p
    let staccatos = ticksDe portee "script" "staccato"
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

    // 1. hiérarchie de la mesure
    let metrique t =
        let (_, temps, (num, _), _) = Midi.position div sigs t
        let surTemps = abs (temps - round temps) < 1e-6
        if not surTemps then r "offbeat"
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
            | Some b, Some b2 when surTemps t && not (surTemps t2 && metrique t2 >= metrique t)
                                   && pas >= 1 && pas <= 2 && not (consonant n.Hauteur b) && consonant n2.Hauteur b2 ->
                appui.Add t |> ignore
                resolution.Add t2 |> ignore
            | _ -> ()
        | None -> ()
    let longue t = match suivante t with Some t2 -> duree t >= 2 * duree t2 && surTemps t | None -> false

    // 3. notes répétées rapides : rang dans le groupe de même hauteur, au sein du temps
    let rapide t = duree t <= tickTemps t / 2
    let rangRepetee t =
        let n = noteA t
        let rec remonter k t =
            match precedente t with
            | Some t0 when (noteA t0).Hauteur = n.Hauteur && rapide t0 && not (surTemps t) -> remonter (k + 1) t0
            | _ -> k
        if rapide t then remonter 0 t else 0

    let amplVel = r "velocity_variation"
    let amplMs = r "onset_variation_ms"
    let periode = r "variation_period"
    let ns2 =
        arr |> Array.map (fun n ->
            let t = n.Debut
            let enTemps = float t / float (tickTemps t)
            // vélocité : nuance + mesure + appui + répétition + variation lente bornée
            let mutable v = float n.Velocite + metrique t
            if appui.Contains t then v <- v + nombre ap "velocity"
            elif longue t then v <- v + nombre ap "long_note_velocity"
            if resolution.Contains t then v <- v + nombre ap "resolution_velocity"
            if debutsLiaison.Contains t then v <- v + r "slur_start"
            let k = rangRepetee t
            if k > 0 then
                v <- v - r "repeated_decay" * float (min k 3) + (if k % 2 = 1 then -1.0 else 1.0) * r "repeated_bowing"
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
            let fin = t + max (div / 32) (int (float valeur * facteur))
            // attaque : décalage lent en millisecondes, converti au tempo local ; moitié sur un temps
            let us = carte |> List.filter (fun (t0, _) -> t0 <= t) |> List.last |> snd
            let ticksParMs = float div / (float us / 1000.0)
            let ms = amplMs * varAtt (enTemps / periode) * (if surTemps t then 0.5 else 1.0)
            let decalage = int (round (ms * ticksParMs))
            let debut = max 0 (t + decalage)
            { n with Debut = debut; Fin = max (debut + 1) (fin + decalage); Velocite = int (round (max 1.0 (min 127.0 v))) })
    // garde : une note finit avant la suivante de même hauteur (sinon le synthé coupe la répétée)
    let ns3 =
        ns2 |> Array.groupBy (fun n -> n.Canal, n.Hauteur)
        |> Array.collect (fun (_, g) ->
            let g = g |> Array.sortBy (fun n -> n.Debut)
            g |> Array.mapi (fun i n ->
                if i + 1 < g.Length && n.Fin >= g[i + 1].Debut then { n with Fin = max (n.Debut + 1) (g[i + 1].Debut - 1) } else n))
        |> Array.map relacher
        |> Array.sortBy (fun n -> n.Debut)
    printfn "  %-10s %4d notes, %3d appoggiaturas, %3d slur starts" portee arr.Length appui.Count debutsLiaison.Count
    Midi.piste p.Nom (List.ofArray ns3) autres

printfn "%s: phrasing" (Path.GetFileName entree)
let pistes = f.Pistes |> List.map traiter
Midi.ecrire sortie { f with Pistes = pistes }
