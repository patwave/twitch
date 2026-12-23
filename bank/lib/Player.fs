/// Lecture par le moteur Pd (pd/stream.pd, déjà ouvert), avec l'instrumentation des descriptifs.
/// Le F# commande, Pd joue : rien ici n'émet de son.
///
/// Joue la version interprétée d'un mouvement (<mouvement>.played.mid) quand elle existe ; --score
/// joue le MIDI de la partition. --marker ne joue qu'une partie : du repère donné (nom ou rang,
/// 1 = le premier) au suivant, ou une suite de parties (A-C) ; --bars des mesures, numérotées comme la
/// partition gravée et les passages des descriptifs (a-b, a, a-) ; voir Excerpt.fs.
///
/// Au démarrage, /lecteur/ping doit recevoir /lecteur/pret : sinon stream.pd n'est pas ouvert.
/// Pour chaque MIDI : /lecteur/charger, une /lecteur/voix par voix, /lecteur/lecture 1, puis attente
/// de /lecteur/fin (renvoyé par Pd sur --reply) avant le suivant. --duration arrête chaque morceau au
/// bout de <s> secondes (essais). Clavier : espace pause, n suivant, q arrêt, 1-9 coupe/rétablit un
/// canal, + / - vitesse (2 %), * / / (10 %), v / V volume général ; flèches gauche / droite choisissent une voix, haut / bas
/// règlent son volume (/lecteur/volume, contrôleur 7), < / > changent son son, m la coupe, s enregistre
/// son et volume de chaque voix dans le descriptif.
///
/// La partition s'affiche dans le navigateur pendant la lecture (View.fs), mesure en cours surlignée ;
/// --no-view s'en passe.
///
/// Sans console : les commandes arrivent par `lire` (touches de bank play, ou commandes du serveur de musique
/// d'osc/), et l'état de la lecture part par `publier`. bank play (bank/cli/src/Play.fs) en est la console.
module Banque.Player

open System
open System.IO
open System.Net
open System.Net.Sockets
open System.Text
open Instrumentation
open TwitchOsc.Osc

/// Trilles des voix dont le son les rend au pitch bend (trill = "bend" dans le catalogue) : les notes d'un
/// vrai trille (4 notes ou plus) (entre la méta « trill <note> » et le contrôleur 68 relâché, sur le canal de la voix) deviennent
/// une note tenue, et les autres hauteurs passent au pitch bend (±2 demi-tons, la plage par défaut).
/// Rend le chemin d'un fichier temporaire, ou le fichier tel quel s'il n'y a rien à rendre.
let private rendreTrilles (voix: Voix[]) (chemin: string) =
    let canaux = voix |> Array.filter (fun v -> v.Rendu.Trille = "bend") |> Array.collect (fun v -> canauxDe v |> List.map (fun c -> c - 1) |> Array.ofList) |> Set.ofArray
    let correction = voix |> Array.collect (fun v -> canauxDe v |> List.map (fun c -> c - 1, v.Rendu.TrilleVelocite) |> Array.ofList) |> Map.ofArray
    if canaux.IsEmpty then chemin
    else
    let f = Midi.lire chemin
    let mutable rendus = 0
    let bend canal (v: int) = Midi.Canal(0xE0 ||| canal, [| byte (v &&& 0x7F); byte (v >>> 7) |])
    let pistes =
        f.Pistes |> List.map (fun p ->
            let ns, autres = Midi.notes p
            let debuts =
                autres |> List.choose (fun h ->
                    match h.Ev with
                    | Midi.Meta(0x01, d) when Encoding.ASCII.GetString(d).StartsWith "trill " -> Some(h.Tick, int (Encoding.ASCII.GetString(d).Substring 6))
                    | _ -> None)
            let legato =
                autres |> List.choose (fun h ->
                    match h.Ev with
                    | Midi.Canal(s, d) when s &&& 0xF0 = 0xB0 && d.Length = 2 && d[0] = 68uy -> Some(h.Tick, s &&& 0x0F, d[1] >= 64uy)
                    | _ -> None)
            let mutable restantes = ns
            let tenues = ResizeArray<Midi.Note>()
            let bends = ResizeArray<Midi.Horodate>()
            for (t0, h) in debuts do
                match legato |> List.tryFind (fun (t, c, on) -> t = t0 && on && canaux.Contains c) with
                | Some (_, c, _) ->
                    // fin : le premier contrôleur 68 qui suit sur ce canal, et ce doit être un relâchement
                    match legato |> List.tryFind (fun (t, c2, _) -> t > t0 && c2 = c) with
                    | Some (t1, _, false) ->
                        let dans = restantes |> List.filter (fun m -> m.Canal = c && m.Debut >= t0 && m.Debut < t1) |> List.sortBy (fun m -> m.Debut)
                        // le trille commence à sa méta : un extrait (--marker) ramène au tick 0 les métas et
                        // contrôleurs d'avant son début, qui ne correspondent à aucune note
                        // un vrai trille (4 notes ou plus) ; un trille court (note supérieure, note écrite, ex. une
                        // croche piquée trillée) reste en notes : il n'a pas l'écart d'enveloppe à compenser
                        if dans.Length >= 4 && dans.Head.Debut = t0 then
                            rendus <- rendus + 1
                            restantes <- restantes |> List.except dans
                            let fin = (List.last dans).Fin
                            // une seule attaque pour tout le trille : la moyenne de ses vélocités, pas celle de l'appui
                            let vel = dans |> List.averageBy (fun m -> float m.Velocite) |> round |> int
                            let vel = max 1 (min 127 (vel + (correction.TryFind c |> Option.defaultValue 0)))
                            tenues.Add { dans.Head with Hauteur = h; Fin = fin; Velocite = vel }
                            for m in dans do bends.Add { Tick = m.Debut; Ev = bend c (max 0 (min 16383 (8192 + (m.Hauteur - h) * 4096))) }
                            bends.Add { Tick = fin; Ev = bend c 8192 }
                    | _ -> ()
                | None -> ()
            if tenues.Count = 0 then p
            else Midi.piste p.Nom (restantes @ List.ofSeq tenues) (autres @ List.ofSeq bends |> List.sortBy (fun h -> h.Tick)))
    if rendus = 0 then chemin
    else
        let tmp = Path.Combine(Path.GetTempPath(), sprintf "bank-render-%s.mid" (Guid.NewGuid().ToString "N"))
        Midi.ecrire tmp { f with Pistes = pistes }
        printfn "   %d trill(s) as pitch bend" rendus
        tmp

/// Résonance des sons pincés ou frappés (ring dans le catalogue) : chaque note de ces voix sonne jusqu'à `ring`
/// noires après son attaque, ou jusqu'à la même hauteur rejouée sur son canal, au lieu d'être coupée à sa
/// longueur jouée. Rend le chemin d'un fichier temporaire, ou le fichier tel quel s'il n'y a rien à rendre.
let private rendreResonance (voix: Voix[]) (chemin: string) =
    let duree = voix |> Array.collect (fun v -> canauxDe v |> List.map (fun c -> c - 1, v.Rendu.Resonance) |> Array.ofList) |> Array.filter (fun (_, r) -> r > 0.0) |> Map.ofArray
    if duree.IsEmpty then chemin else
    let f = Midi.lire chemin
    let mutable rendues = 0
    let pistes =
        f.Pistes |> List.map (fun p ->
            let ns, autres = Midi.notes p
            if not (ns |> List.exists (fun n -> duree.ContainsKey n.Canal)) then p else
            let ns2 =
                ns |> List.map (fun n ->
                    match duree.TryFind n.Canal with
                    | None -> n
                    | Some r ->
                        let rejouee = ns |> List.filter (fun m -> m.Canal = n.Canal && m.Hauteur = n.Hauteur && m.Debut > n.Debut) |> List.tryHead
                        let fin = min (n.Debut + int (r * float f.Division)) (match rejouee with Some m -> m.Debut - 1 | None -> Int32.MaxValue)
                        if fin > n.Fin then rendues <- rendues + 1; { n with Fin = fin } else n)
            Midi.piste p.Nom ns2 autres)
    if rendues = 0 then chemin
    else
        let tmp = Path.Combine(Path.GetTempPath(), sprintf "bank-render-%s.mid" (Guid.NewGuid().ToString "N"))
        Midi.ecrire tmp { f with Pistes = pistes }
        printfn "   %d note(s) left ringing" rendues
        tmp

/// Courbe de vélocité des sons (velocity_curve dans le catalogue) : les vélocités du fichier, réglées sur
/// FluidR3, traduites pour le son de chaque voix (interpolation entre les points). Rend le chemin d'un fichier
/// temporaire, ou le fichier tel quel s'il n'y a rien à traduire.
let private rendreVelocites (voix: Voix[]) (chemin: string) =
    let courbes = voix |> Array.collect (fun v -> canauxDe v |> List.map (fun c -> c - 1, v.Rendu.Courbe) |> Array.ofList) |> Array.filter (fun (_, c) -> not c.IsEmpty) |> Map.ofArray
    if courbes.IsEmpty then chemin else
    let traduire (pts: (float * float) list) (v: int) =
        let x = float v
        let y =
            match pts |> List.pairwise |> List.tryFind (fun ((a, _), (b, _)) -> x >= a && x <= b) with
            | Some((a, ya), (b, yb)) -> ya + (yb - ya) * (x - a) / (b - a)
            | None -> if x < fst pts.Head then snd pts.Head else snd (List.last pts)
        max 1 (min 127 (int (round y)))
    let f = Midi.lire chemin
    let pistes =
        f.Pistes |> List.map (fun p ->
            let ns, autres = Midi.notes p
            if not (ns |> List.exists (fun n -> courbes.ContainsKey n.Canal)) then p
            else Midi.piste p.Nom (ns |> List.map (fun n -> match courbes.TryFind n.Canal with Some c -> { n with Velocite = traduire c n.Velocite } | None -> n)) autres)
    let tmp = Path.Combine(Path.GetTempPath(), sprintf "bank-render-%s.mid" (Guid.NewGuid().ToString "N"))
    Midi.ecrire tmp { f with Pistes = pistes }
    printfn "   velocities translated for %s" (String.Join(", ", voix |> Array.filter (fun v -> not v.Rendu.Courbe.IsEmpty) |> Array.map (fun v -> v.Son) |> Array.distinct))
    tmp

/// Articulations des SFZ à keyswitches (articulations dans le catalogue) : une note répétée (même hauteur que
/// l'attaque précédente ou suivante de sa piste, jumeau compris), plus courte que le seuil et détachée de la suivante
/// sur son canal (elle s'arrête avant elle ; une note liée la touche) prend la touche short (spiccato), les autres
/// la touche long (archet tenu). Seulement les notes répétées : dans une gamme, des notes sèches à côté de notes
/// liées qui ne parlent pas (l'archet tenu attaque lentement) donnent des trous (essayé le 2026-12-21). Saut
/// d'attaque : une note plus courte que skip_attack_below reçoit avant elle le contrôleur 102 à 127 (VSCO démarre
/// l'échantillon après son attaque lente), une plus longue à 0 ; envoyé seulement au changement. La touche n'est jouée qu'au changement, juste avant
/// la note, sur son canal. Rend le chemin d'un fichier temporaire, ou le fichier tel quel s'il n'y a rien à rendre.
let private rendreArticulations (voix: Voix[]) (chemin: string) =
    let touches = voix |> Array.collect (fun v -> match v.Rendu.Articulations with Some a -> canauxDe v |> List.map (fun c -> c - 1, a) |> Array.ofList | None -> [||]) |> Map.ofArray
    if touches.IsEmpty then chemin else
    let f = Midi.lire chemin
    let secondes = Midi.secondes f.Division (Midi.carteTempo f)
    let mutable courtes = 0
    let mutable sautees = 0
    let pistes =
        f.Pistes |> List.map (fun p ->
            let ns, autres = Midi.notes p
            if not (ns |> List.exists (fun n -> touches.ContainsKey n.Canal)) then p else
            let suivante = Collections.Generic.Dictionary<Midi.Note, int>(HashIdentity.Structural)
            for (_, l) in ns |> List.groupBy (fun n -> n.Canal) do
                let l = l |> List.sortBy (fun n -> n.Debut)
                for n in l do
                    match l |> List.tryFind (fun m -> m.Debut > n.Debut) with
                    | Some m -> suivante[n] <- m.Debut
                    | None -> ()
            // hauteurs jouées à chaque attaque de la piste, pour reconnaître une note répétée
            let attaques = ns |> List.groupBy (fun n -> n.Debut) |> List.map (fun (t, l) -> t, l |> List.map (fun n -> n.Hauteur) |> Set.ofList) |> List.sortBy fst |> Array.ofList
            let indice = attaques |> Array.mapi (fun i (t, _) -> t, i) |> dict
            let repetee (n: Midi.Note) =
                let i = indice[n.Debut]
                (i > 0 && (snd attaques[i - 1]).Contains n.Hauteur) || (i + 1 < attaques.Length && (snd attaques[i + 1]).Contains n.Hauteur)
            let courante = Collections.Generic.Dictionary<int, int>()
            let saut = Collections.Generic.Dictionary<int, int>()
            let controles = Collections.Generic.List<Midi.Horodate>()
            let ns2 =
                ns |> List.collect (fun n ->
                    match touches.TryFind n.Canal with
                    | None -> [ n ]
                    | Some(long, short, seuil, seuilSaut) ->
                        let duree = secondes n.Fin - secondes n.Debut
                        if seuilSaut > 0.0 then
                            let v = if duree < seuilSaut then 127 else 0
                            if v = 127 then sautees <- sautees + 1
                            if not (match saut.TryGetValue n.Canal with | true, x -> x = v | _ -> false) then
                                saut[n.Canal] <- v
                                controles.Add { Tick = n.Debut; Ev = Midi.Canal(0xB0 ||| n.Canal, [| 102uy; byte v |]) }
                        let detachee = match suivante.TryGetValue n with | true, t -> n.Fin < t | _ -> true
                        let touche = if short >= 0 && detachee && repetee n && duree < seuil then short else long
                        if touche = short then courtes <- courtes + 1
                        if (match courante.TryGetValue n.Canal with | true, t -> t = touche | _ -> false) then [ n ]
                        else
                            courante[n.Canal] <- touche
                            [ { n with Hauteur = touche; Fin = n.Debut + 1; Velocite = 64 }; n ])
            Midi.piste p.Nom ns2 (List.ofSeq controles @ autres))
    let tmp = Path.Combine(Path.GetTempPath(), sprintf "bank-render-%s.mid" (Guid.NewGuid().ToString "N"))
    Midi.ecrire tmp { f with Pistes = pistes }
    printfn "   %d short note(s) played with their short articulation, %d with the attack skipped" courtes sautees
    tmp

/// Coups d'archet des sons qui suivent les liaisons (slurs dans le catalogue, SFZ de bank/sfzbow.fsx) : le contrôleur 20
/// précède chaque note qui en change. 0 : coup d'archet (note détachée, première note d'une liaison, note répétée) ;
/// 64 ou 127 : note prise dans une liaison, nuance douce ou forte (moyenne des vélocités de la liaison, la même couche
/// d'un bout à l'autre ; 63 est la frontière des couches de VSCO). Les liaisons viennent des événements de la
/// partition : à appeler sur le fichier entier, avant d'en couper un extrait.
let private marquerLiaisons (voix: Voix[]) (midi: string) (f: Midi.Fichier) : Midi.Fichier =
    let canaux = voix |> Array.filter (fun v -> v.Rendu.Liaisons) |> Array.collect (fun v -> canauxDe v |> List.map (fun c -> c - 1) |> Array.ofList) |> Set.ofArray
    let evenements = Interpretation.cheminEvenements midi
    if canaux.IsEmpty || not (File.Exists evenements) then f else
    let evs = Interpretation.lireEvenements evenements |> List.filter (fun e -> not e.Grace && e.Type = "slur")
    let tolerance = f.Division / 32   // décalage des attaques de l'interprétation (quelques millisecondes)
    let mutable liees = 0
    let pistes =
        f.Pistes |> List.map (fun p ->
            let ns, autres = Midi.notes p
            if not (ns |> List.exists (fun n -> canaux.Contains n.Canal)) then p else
            let portee = Midi.portee p
            // à un même instant, la fin d'une liaison passe avant le début de la suivante
            let bornes =
                evs |> List.filter (fun e -> e.Portee = portee)
                |> List.map (fun e -> Interpretation.tick f.Division e.Rondes, (if e.Valeurs = [ "-1" ] then 1 else 0)) |> List.sort   // -1 ouvre, 1 ferme (LilyPond)
            let liaisons =
                ((None, []), bornes) ||> List.fold (fun (ouverte, acc) (t, debut) ->
                    match debut, ouverte with
                    | 1, _ -> Some t, acc
                    | _, Some t0 -> None, (t0, t) :: acc
                    | _ -> ouverte, acc)
                |> snd |> List.rev
                |> List.map (fun (a, b) ->
                    let dedans = ns |> List.filter (fun n -> n.Debut >= a - tolerance && n.Debut <= b + tolerance)
                    let douce = not dedans.IsEmpty && dedans |> List.averageBy (fun n -> float n.Velocite) < 63.0
                    a, b, (if douce then 64 else 127))
            let coup (precedente: Midi.Note option) (n: Midi.Note) =
                let debute = liaisons |> List.exists (fun (a, _, _) -> abs (n.Debut - a) <= tolerance)
                let repetee = match precedente with Some m -> m.Hauteur = n.Hauteur | None -> false
                if debute || repetee then 0
                else
                    match liaisons |> List.tryFind (fun (a, b, _) -> n.Debut > a && n.Debut <= b + tolerance) with
                    | Some(_, _, couche) -> couche
                    | None -> 0
            let courant = Collections.Generic.Dictionary<int, int>()
            let controles =
                (None :: (ns |> List.map Some), ns @ [ { Midi.Debut = 0; Midi.Fin = 0; Midi.Canal = -1; Midi.Hauteur = 0; Midi.Velocite = 0 } ]) ||> List.zip
                |> List.choose (fun (precedente, n) ->
                    if not (canaux.Contains n.Canal) then None else
                    let v = coup precedente n
                    if v > 0 then liees <- liees + 1
                    if (match courant.TryGetValue n.Canal with | true, x -> x = v | _ -> false) then None
                    else
                        courant[n.Canal] <- v
                        Some { Midi.Tick = max 0 (n.Debut - 1); Midi.Ev = Midi.Canal(0xB0 ||| n.Canal, [| 20uy; byte v |]) })
            Midi.piste p.Nom ns (controles @ autres))
    printfn "   %d note(s) slurred without a new bow stroke" liees
    { f with Pistes = pistes }

/// Trilles d'un canal sur une seule note tenue, l'archet posé : ses battements (sous le contrôleur 102, Ornaments.fs) deviennent des
/// inflexions de hauteur de cette note, glissées en une dizaine de millisecondes comme un doigt qui tombe. Rejoués un par un, ils
/// s'entendaient comme un archet qui rebondit. La course de l'instrument est de deux demi-tons (défaut SFZ) : une trille plus large
/// reste en notes rejouées.
let private tenirTrilles (canal: int) (niveau: float) (secondes: int -> float) (tickA: float -> int) (ns: Midi.Note list) (autres: Midi.Horodate list) =
    let c102 = autres |> List.choose (fun h -> match h.Ev with Midi.Canal(s, d) when s = (0xB0 ||| canal) && d[0] = 102uy -> Some(h.Tick, int d[1]) | _ -> None) |> List.sortBy fst
    let fenetres = c102 |> List.filter (fun (_, v) -> v >= 64) |> List.map (fun (t, _) -> t, (c102 |> List.tryFind (fun (u, v) -> u > t && v < 64) |> Option.map fst |> Option.defaultValue Int32.MaxValue))
    ((ns, autres, 0), fenetres) ||> List.fold (fun (ns, autres, faites) (a, z) ->
        let siennes = ns |> List.filter (fun n -> n.Canal = canal) |> List.sortBy (fun n -> n.Debut)
        match siennes |> List.tryFindBack (fun n -> n.Debut <= a) with
        | None -> ns, autres, faites
        | Some premiere ->
            let trille = siennes |> List.filter (fun n -> n.Debut >= premiere.Debut && n.Debut < z)
            let ecrite = (List.last trille).Hauteur
            if trille.Length < 3 || trille |> List.exists (fun n -> abs (n.Hauteur - ecrite) > 2) then ns, autres, faites
            else
                let fin = trille |> List.map (fun n -> n.Fin) |> List.max
                let force = trille |> List.map (fun n -> n.Velocite) |> List.sort |> fun l -> l[l.Length / 2]
                let force = max 1 (min 127 (int (round (float force * 10.0 ** (niveau / 40.0)))))   // le gain SFZ suit le carré de la vélocité
                let poser tick (h: float) =
                    let v = max 0 (min 16383 (8192 + int (round (h * 4096.0))))
                    { Midi.Tick = max 0 tick; Midi.Ev = Midi.Canal(0xE0 ||| canal, [| byte (v &&& 127); byte (v >>> 7) |]) }
                let inflexions =
                    poser (premiere.Debut - 1) (float (premiere.Hauteur - ecrite))
                    :: (trille |> List.pairwise |> List.collect (fun (x, y) ->
                            let depart, course = float (x.Hauteur - ecrite), float (y.Hauteur - x.Hauteur)
                            [ for k in 1 .. 4 -> tickA (secondes y.Debut + 0.003 * float (k - 1)), depart + course * float k / 4.0 ]
                            |> List.rev |> List.distinctBy fst |> List.rev   // la dernière hauteur d'un même tick
                            |> List.map (fun (t, h) -> poser t h)))
                let tenue = { premiere with Hauteur = ecrite; Velocite = force; Fin = fin }
                let gardes = autres |> List.filter (fun h -> match h.Ev with Midi.Canal(s, d) when s = (0xB0 ||| canal) && (d[0] = 102uy || d[0] = 68uy) -> h.Tick < premiere.Debut || h.Tick > z | _ -> true)
                tenue :: (ns |> List.filter (fun n -> not (List.contains n trille))), inflexions @ gardes, faites + 1)

/// Coups d'archet autour des liaisons (`bow` d'un son ou d'une voix) : une note liée entre en fondu (contrôleur 23) sous la précédente, qui se prolonge, et la note qui précède un coup
/// d'archet s'arrête un peu plus tôt, relâchée court (contrôleur 68). Silence et fondu raccourcissent avec les notes ; les notes rapides et les trilles ne changent pas. À appeler juste
/// après marquerLiaisons, dont il lit le contrôleur 20.
let private respirerArchet (voix: Voix[]) (f: Midi.Fichier) : Midi.Fichier =
    let reglages = voix |> Array.collect (fun v -> match v.Rendu.Archet with Some a -> canauxDe v |> List.map (fun c -> c - 1, a) |> Array.ofList | None -> [||]) |> Map.ofArray
    if reglages.IsEmpty then f else
    let carte = Midi.carteTempo f
    let secondes = Midi.secondes f.Division carte
    let tickA s = int (round (Midi.tickA f.Division carte s))
    let mutable respirees, fondues, tenues = 0, 0, 0
    let pistes =
        f.Pistes |> List.map (fun p ->
            let ns, autres = Midi.notes p
            let canaux = ns |> List.map (fun n -> n.Canal) |> List.distinct |> List.filter reglages.ContainsKey
            if canaux.IsEmpty then p else
            let mutable ns2, autres2 = ns, autres
            for c in canaux do
                let silence, fondu, partout, tenir, niveau, niveauLiees = reglages[c]
                if tenir then
                    let n, a, faites = tenirTrilles c niveau secondes tickA ns2 autres2
                    ns2 <- n
                    autres2 <- a
                    tenues <- tenues + faites
                let presents = autres2
                let valeurs cc = presents |> List.choose (fun h -> match h.Ev with Midi.Canal(s, d) when s = (0xB0 ||| c) && d[0] = cc -> Some(h.Tick, int d[1]) | _ -> None) |> List.sortBy fst
                let coups, trilles = valeurs 20uy, valeurs 102uy
                let a valeurs t = valeurs |> List.tryFindBack (fun (u, _) -> u <= t) |> Option.map snd |> Option.defaultValue 0
                let siennes = ns2 |> List.filter (fun n -> n.Canal = c) |> List.sortBy (fun n -> n.Debut) |> Array.ofList
                let duree (n: Midi.Note) = secondes n.Fin - secondes n.Debut
                let lente (n: Midi.Note) = duree n >= 0.3 && a trilles n.Debut < 64
                let silenceDe n = min (silence / 1000.0) (0.2 * duree n)
                let fonduDe n = min (fondu / 1000.0) (0.25 * duree n)
                let poser tick (cc: byte) (v: int) = { Midi.Tick = max 0 tick; Midi.Ev = Midi.Canal(0xB0 ||| c, [| cc; byte v |]) }
                let ajouts = ResizeArray<Midi.Horodate>()
                let mutable courant = 0
                let refaites =
                    siennes |> Array.mapi (fun i n ->
                        let v = if a coups n.Debut > 0 && lente n then fondues <- fondues + 1; min 127 (int (round (fonduDe n * 127.0))) else 0
                        if v <> courant then
                            courant <- v
                            ajouts.Add(poser (n.Debut - 1) 23uy v)
                        match (if i + 1 < siennes.Length then Some siennes[i + 1] else None) with
                        | Some m when silence > 0.0 && a coups m.Debut = 0 && (partout || a coups n.Debut > 0) && lente n && a trilles m.Debut < 64 && secondes m.Debut - secondes n.Fin < silenceDe n ->
                            let fin = max (n.Debut + 1) (tickA (secondes m.Debut - silenceDe n))
                            if fin >= n.Fin then n
                            else
                                respirees <- respirees + 1
                                ajouts.Add(poser (fin - 1) 68uy 127)
                                ajouts.Add(poser (fin + 1) 68uy 0)
                                { n with Fin = fin }
                        // sous une liaison, la note tient jusqu'au milieu du fondu de la suivante : sans creux, on n'entend pas d'attaque
                        | Some m when fondu > 0.0 && a coups m.Debut > 0 && lente m && m.Hauteur <> n.Hauteur && secondes m.Debut - secondes n.Fin < 0.05 ->
                            { n with Fin = max n.Fin (tickA (secondes m.Debut + fonduDe m / 2.0)) }
                        | _ -> n)
                // une note liée n'a pas d'attaque d'archet, donc moins de niveau (le gain SFZ suit le carré de la vélocité)
                let remontees =
                    if niveauLiees = 0.0 then refaites
                    else refaites |> Array.map (fun n -> if a coups n.Debut > 0 && a trilles n.Debut < 64 && lente n then { n with Velocite = max 1 (min 127 (int (round (float n.Velocite * 10.0 ** (niveauLiees / 40.0))))) } else n)
                ns2 <- (ns2 |> List.filter (fun n -> n.Canal <> c)) @ List.ofArray remontees
                autres2 <- autres2 @ List.ofSeq ajouts
            Midi.piste p.Nom ns2 (autres2 |> List.sortBy (fun h -> h.Tick)))
    printfn "   %d breath(s) before a new bow stroke, %d slurred note(s) faded in, %d trill(s) on a held note" respirees fondues tenues
    { f with Pistes = pistes }

/// Prises ramenées au même niveau à partir d'une mesure (`even` d'une voix) : le contrôleur 24 monte juste avant la première attaque de
/// cette mesure, et reste.
let private egaliserPrises (voix: Voix[]) (f: Midi.Fichier) : Midi.Fichier =
    let reglages = voix |> Array.collect (fun v -> match v.Rendu.Prises with Some e -> canauxDe v |> List.map (fun c -> c - 1, e) |> Array.ofList | None -> [||]) |> Map.ofArray
    if reglages.IsEmpty then f else
    let mesures = Midi.signatures f
    let pistes =
        f.Pistes |> List.map (fun p ->
            let ns, autres = Midi.notes p
            let ajouts =
                ns |> List.map (fun n -> n.Canal) |> List.distinct |> List.filter reglages.ContainsKey
                |> List.choose (fun c ->
                    let mesure, part = reglages[c]
                    ns |> List.filter (fun n -> n.Canal = c && (let (m, _, _, _) = Midi.position f.Division mesures n.Debut in m >= mesure))
                    |> List.map (fun n -> n.Debut) |> function
                        | [] -> None
                        | l -> Some { Midi.Tick = max 0 (List.min l - 1); Midi.Ev = Midi.Canal(0xB0 ||| c, [| 24uy; byte (round (127.0 * part)) |]) })
            if ajouts.IsEmpty then p else Midi.piste p.Nom ns (ajouts @ autres |> List.sortBy (fun h -> h.Tick)))
    { f with Pistes = pistes }

/// Passages « Solo » d'un pupitre : de « Solo » à « Tutti » sur sa portée (événements de la partition), ses notes passent au canal
/// de sa voix solo, un seul instrument au lieu du pupitre ; les contrôleurs du passage suivent. À appeler en premier, sur le
/// fichier entier : liaisons et jeu d'ensemble se règlent ensuite sur le son qui joue vraiment.
let private separerSolos (voix: Voix[]) (midi: string) (f: Midi.Fichier) : Midi.Fichier =
    let solos = voix |> Array.choose (fun v -> v.Solo |> Option.map (fun s -> s.Pupitre, (v, s))) |> List.ofArray
    let evenements = Interpretation.cheminEvenements midi
    if solos.IsEmpty then f else
    if not (File.Exists evenements) then failwithf "%s: solo voices need %s" (Path.GetFileName midi) (Path.GetFileName evenements)
    let textes =
        Interpretation.lireEvenements evenements
        |> List.filter (fun e -> e.Type = "text" && (e.Valeurs = [ "Solo" ] || e.Valeurs = [ "Tutti" ]))
        |> List.map (fun e -> e.Portee, Interpretation.tick f.Division e.Rondes, e.Valeurs = [ "Solo" ])
    /// « Tutti » oubliés par l'édition (`tutti_bar`) : (portée, premier tick de la mesure).
    let oublies =
        let mesures = Midi.signatures f
        voix |> Array.choose (fun v -> v.Solo |> Option.bind (fun s -> s.Tutti) |> Option.map (fun m -> v.Piste.Split(':')[0], m)) |> List.ofArray
        |> List.collect (fun (portee, mesure) ->
            f.Pistes |> List.filter (fun p -> Midi.portee p = portee)
            |> List.collect (fun p -> fst (Midi.notes p) |> List.map (fun n -> n.Debut) |> List.filter (fun t -> let (m, _, _, _) = Midi.position f.Division mesures t in m >= mesure))
            |> function [] -> [] | l -> [ portee, List.min l, false ])
    let textes = textes @ oublies
    let tolerance = f.Division / 32   // décalage des attaques de l'interprétation (quelques millisecondes)
    let mutable deplacees = 0
    let pistes =
        f.Pistes |> List.map (fun p ->
            let ns, autres = Midi.notes p
            let portee = Midi.portee p
            let siens = textes |> List.filter (fun (e, _, _) -> e = portee) |> List.sortBy (fun (_, t, _) -> t)
            /// Le dernier texte avant ce tick est-il « Solo » ?
            let enSolo t = match siens |> List.tryFindBack (fun (_, u, _) -> u - tolerance <= t) with Some(_, _, s) -> s | None -> false
            /// Vélocité ajoutée au passage « Solo » en cours : la liste suit l'ordre des passages de la portée.
            let ajout (l: int list) t =
                let rang = siens |> List.filter (fun (_, u, solo) -> solo && u - tolerance <= t) |> List.length
                l[max 0 (min rang l.Length - 1)]
            let pupitres = solos |> List.collect (fun (_, (v, s)) -> voix |> Array.tryFind (fun w -> w.Solo.IsNone && w.Canal = s.Pupitre) |> Option.map canauxDe |> Option.defaultValue [] |> List.map (fun c -> c - 1, (v.Canal - 1, s.Velocites))) |> Map.ofList
            let ns =
                ns |> List.map (fun n ->
                    match pupitres.TryFind n.Canal with
                    | Some(canal, velocites) when enSolo n.Debut ->
                        deplacees <- deplacees + 1
                        { n with Canal = canal; Velocite = max 1 (min 127 (n.Velocite + ajout velocites n.Debut)) }
                    | _ -> n)
            let autres =
                autres |> List.map (fun h ->
                    match h.Ev with
                    | Midi.Canal(s, d) when enSolo h.Tick && pupitres.ContainsKey(s &&& 0x0F) -> { h with Ev = Midi.Canal((s &&& 0xF0) ||| fst pupitres[s &&& 0x0F], d) }
                    | _ -> h)
            Midi.piste p.Nom ns autres)
    printfn "   %d note(s) in solo passages played by a single instrument" deplacees
    { f with Pistes = pistes }

/// Place des voix SFZ de gauche à droite : contrôleur 10 au début du fichier, lu par sfizz (panoramique à puissance constante).
/// Toujours écrit, même au centre : le lecteur garde les contrôleurs du morceau précédent.
let private placer (voix: Voix[]) (f: Midi.Fichier) : Midi.Fichier =
    let places = voix |> Array.filter (fun v -> v.Rendu.Sfz <> "") |> Array.collect (fun v -> canauxDe v |> List.map (fun c -> c - 1, v.Place) |> Array.ofList) |> Map.ofArray
    let pistes =
        f.Pistes |> List.map (fun p ->
            let canaux = Midi.notes p |> fst |> List.map (fun n -> n.Canal) |> List.distinct |> List.filter places.ContainsKey
            let controles = canaux |> List.map (fun c -> { Midi.Tick = 0; Midi.Ev = Midi.Canal(0xB0 ||| c, [| 10uy; byte (64.0 + round (float places[c] * 0.63)) |]) })
            { p with Evenements = controles @ p.Evenements })
    { f with Pistes = pistes }

/// Trémolos des sons qui en ont un d'enregistré (tremolo_below_ms dans le catalogue) : une série d'au moins quatre notes de même
/// hauteur, plus rapprochées que ce seuil, devient une seule note tenue à leur vélocité moyenne, et le contrôleur 21 passe à 127
/// avant elle, à 0 avant la suivante. Une dernière note longue reste à part : c'est l'arrivée. À appeler avant jouerEnsemble.
let private regrouperTremolos (voix: Voix[]) (f: Midi.Fichier) : Midi.Fichier =
    let seuils = voix |> Array.filter (fun v -> v.Rendu.Tremolo > 0.0) |> Array.collect (fun v -> canauxDe v |> List.map (fun c -> c - 1, v.Rendu.Tremolo / 1000.0) |> Array.ofList) |> Map.ofArray
    if seuils.IsEmpty then f else
    let secondes = Midi.secondes f.Division (Midi.carteTempo f)
    let mutable series, regroupees = 0, 0
    let pistes =
        f.Pistes |> List.map (fun p ->
            let ns, autres = Midi.notes p
            let canaux = ns |> List.map (fun n -> n.Canal) |> List.distinct |> List.filter seuils.ContainsKey
            if canaux.IsEmpty then p else
            let mutable ns2, controles = ns, []
            for c in canaux do
                let seuil = seuils[c]
                let siennes, reste = ns2 |> List.partition (fun n -> n.Canal = c)
                let l = siennes |> List.sortBy (fun n -> n.Debut) |> Array.ofList
                let sortie = ResizeArray<Midi.Note>()
                let mutable i, tremble = 0, false
                let passer oui (n: Midi.Note) =
                    if tremble <> oui then
                        tremble <- oui
                        controles <- { Midi.Tick = max 0 (n.Debut - 1); Midi.Ev = Midi.Canal(0xB0 ||| c, [| 21uy; (if oui then 127uy else 0uy) |]) } :: controles
                while i < l.Length do
                    let mutable j = i
                    while j + 1 < l.Length && l[j + 1].Hauteur = l[i].Hauteur && l[j + 1].Debut > l[j].Debut && secondes l[j + 1].Debut - secondes l[j].Debut < seuil do j <- j + 1
                    if j > i && secondes l[j].Fin - secondes l[j].Debut >= seuil then j <- j - 1
                    if j - i >= 3 then
                        passer true l[i]
                        sortie.Add { l[i] with Fin = l[j].Fin; Velocite = int (round (l[i .. j] |> Array.averageBy (fun n -> float n.Velocite))) }
                        series <- series + 1
                        regroupees <- regroupees + j - i + 1
                        i <- j + 1
                    else
                        passer false l[i]
                        sortie.Add l[i]
                        i <- i + 1
                ns2 <- reste @ List.ofSeq sortie
            Midi.piste p.Nom ns2 (List.rev controles @ autres))
    if series > 0 then printfn "   %d repeated note(s) played as %d recorded tremolo(s)" regroupees series
    { f with Pistes = pistes }

/// Battements écrits en toutes notes (written_trill dans le catalogue) : au moins huit notes de deux hauteurs voisines alternées, à
/// moins de 90 ms l'une de l'autre, hors trilles déjà rendus (contrôleur 102). Joués tels qu'écrits, ils sonnent comme une machine
/// (Printemps I, m. 65). Le premier et le dernier départ ne bougent pas, donc l'ensemble reste calé ; entre les deux, le battement part
/// retenu, s'anime et se détend, enfle et retombe, et la seconde note de chaque liaison est plus légère. À appeler après marquerLiaisons.
let private animerBattements (voix: Voix[]) (f: Midi.Fichier) : Midi.Fichier =
    let reglages = voix |> Array.collect (fun v -> match v.Rendu.Battement with Some b -> canauxDe v |> List.map (fun c -> c - 1, b) |> Array.ofList | None -> [||]) |> Map.ofArray
    if reglages.IsEmpty then f else
    let secondes = Midi.secondes f.Division (Midi.carteTempo f)
    let mutable animes = 0
    let pistes =
        f.Pistes |> List.map (fun p ->
            let ns, autres = Midi.notes p
            let canaux = ns |> List.map (fun n -> n.Canal) |> List.distinct |> List.filter reglages.ContainsKey
            if canaux.IsEmpty then p else
            let mutable ns2, autres2 = ns, autres
            for c in canaux do
                let rubato, enfle = reglages[c]
                let etat (cc: byte) =
                    let l = autres |> List.choose (fun h -> match h.Ev with Midi.Canal(s, d) when s = (0xB0 ||| c) && d[0] = cc -> Some(h.Tick, d[1]) | _ -> None) |> List.sortBy fst |> Array.ofList
                    fun tick -> match l |> Array.tryFindBack (fun (t, _) -> t <= tick) with Some(_, v) -> v | None -> 0uy
                let trille, liaison = etat 102uy, etat 20uy
                let siennes, reste = ns2 |> List.partition (fun n -> n.Canal = c)
                let l = siennes |> List.sortBy (fun n -> n.Debut) |> Array.ofList
                let suit i j =   // la note j + 1 prolonge le battement commencé en i
                    j + 1 < l.Length && trille l[j].Debut < 64uy && trille l[j + 1].Debut < 64uy
                    && (let d = abs (l[j + 1].Hauteur - l[j].Hauteur) in d >= 1 && d <= 2)
                    && (j = i || l[j + 1].Hauteur = l[j - 1].Hauteur)
                    && l[j + 1].Debut > l[j].Debut && secondes l[j + 1].Debut - secondes l[j].Debut < 0.09
                let mutable i = 0
                while i < l.Length do
                    let mutable j = i
                    while suit i j do j <- j + 1
                    if j - i + 1 >= 8 then
                        animes <- animes + 1
                        let a, b = l[i].Debut, l[j].Debut
                        let deplacer t =
                            if t <= a || t >= b then t else
                            let x = float (t - a) / float (b - a)
                            a + int (round (float (b - a) * (x + rubato * sin (2.0 * Math.PI * x) / (2.0 * Math.PI))))
                        autres2 <- autres2 |> List.map (fun h -> match h.Ev with Midi.Canal(s, _) when s &&& 0x0F = c -> { h with Tick = deplacer h.Tick } | _ -> h)
                        for k in i .. j do
                            let n = l[k]
                            let x = float (n.Debut - a) / float (b - a)
                            let v = float n.Velocite + enfle * (sin (Math.PI * x) - 0.6) - (if liaison n.Debut >= 32uy then enfle / 3.0 else 0.0)
                            l[k] <- { n with Debut = deplacer n.Debut; Fin = max (deplacer n.Debut + 1) (deplacer n.Fin); Velocite = max 1 (min 127 (int (round v))) }
                    i <- max (i + 1) j
                ns2 <- reste @ List.ofArray l
            Midi.piste p.Nom ns2 (autres2 |> List.sortBy (fun h -> h.Tick)))
    if animes > 0 then printfn "   %d written-out trill(s) shaped" animes
    { f with Pistes = pistes }

/// Jeu d'ensemble des sons qui le demandent (ensemble dans le catalogue). Reprises : quand la même hauteur est rejouée aussitôt, la
/// première note s'arrête repeat_gap_ms plus tôt (au plus 40 % de l'écart entre les attaques) et son relâchement est court
/// (contrôleur 68, lu par sfizz à l'arrêt de la note), sinon l'ancienne note, qui met près d'une seconde à s'éteindre, couvre la
/// nouvelle. Décalage : chaque voix dérive lentement autour de la mesure (drift_ms, un nouveau cap toutes les 2 s) et chaque attaque
/// s'en écarte encore (note_ms, réduit dans les traits rapides pour qu'ils restent nets). Toujours en retard, jamais en avance :
/// un extrait coupé à une barre de mesure garde sa première note. Le hasard dépend de la voix et de l'instant : deux lectures
/// sont identiques, et un extrait joue comme le morceau entier. À appeler sur le fichier entier, après marquerLiaisons.
let private jouerEnsemble (voix: Voix[]) (f: Midi.Fichier) : Midi.Fichier =
    let reglages = voix |> Array.collect (fun v -> match v.Rendu.Ensemble with Some e -> canauxDe v |> List.map (fun c -> c - 1, e) |> Array.ofList | None -> [||]) |> Map.ofArray
    if reglages.IsEmpty then f else
    let carte = Midi.carteTempo f
    let secondes = Midi.secondes f.Division carte
    let tickA s = int (round (Midi.tickA f.Division carte s))
    /// Tirage normal (écart type 1, borné à ±2) propre à une voix et à un instant.
    let hasard (canal: int) (instant: int) (sel: int) =
        let r = Random((canal * 7919) ^^^ (instant * 104729) ^^^ (sel * 15485863))
        max -2.0 (min 2.0 (sqrt (-2.0 * log (1.0 - r.NextDouble())) * cos (2.0 * Math.PI * r.NextDouble())))
    let mutable reprises = 0
    let pistes =
        f.Pistes |> List.map (fun p ->
            let ns, autres = Midi.notes p
            let canaux = ns |> List.map (fun n -> n.Canal) |> List.distinct |> List.filter reglages.ContainsKey
            if canaux.IsEmpty then p else
            let mutable ns2, autres2 = ns, autres
            for c in canaux do
                let silence, derive, parNote, retraitTrille, archet = reglages[c]
                let siennes, reste = ns2 |> List.partition (fun n -> n.Canal = c)
                let siennes = siennes |> List.sortBy (fun n -> n.Debut) |> Array.ofList
                // première note d'une trille : la dernière attaque avant que le contrôleur 102 monte (Ornaments.fs) ; elle a le coup
                // d'archet, les suivantes non, et sortait 9 dB au-dessus d'elles (Printemps I, m. 20)
                let trilles = autres2 |> List.choose (fun h -> match h.Ev with Midi.Canal(s, d) when s = (0xB0 ||| c) && d[0] = 102uy && d[1] >= 64uy -> Some h.Tick | _ -> None)
                let premieres = trilles |> List.choose (fun t -> siennes |> Array.tryFindIndexBack (fun n -> n.Debut <= t)) |> Set.ofList
                let siennes = siennes |> Array.mapi (fun i n -> if premieres.Contains i then { n with Velocite = max 1 (n.Velocite - int retraitTrille) } else n)
                let controles = ResizeArray<Midi.Horodate>()
                // reprises
                let separees =
                    siennes |> Array.mapi (fun i n ->
                        match siennes |> Seq.skip (i + 1) |> Seq.tryFind (fun m -> m.Debut > n.Debut) with
                        | Some m when silence > 0.0 && m.Hauteur = n.Hauteur && secondes m.Debut - secondes n.Fin < silence / 1000.0 ->
                            let ecart = secondes m.Debut - secondes n.Debut
                            let fin = max (n.Debut + 1) (tickA (secondes m.Debut - min (silence / 1000.0) (0.4 * ecart)))
                            if fin >= n.Fin then n
                            else
                                reprises <- reprises + 1
                                controles.Add { Midi.Tick = max 0 (fin - 1); Midi.Ev = Midi.Canal(0xB0 ||| c, [| 68uy; 127uy |]) }
                                controles.Add { Midi.Tick = fin + 1; Midi.Ev = Midi.Canal(0xB0 ||| c, [| 68uy; 0uy |]) }
                                { n with Fin = fin }
                        | _ -> n)
                // décalage : un retard par attaque, que suivent les fins et les contrôleurs qui la touchent
                let attaques = siennes |> Array.map (fun n -> n.Debut) |> Array.distinct
                let retards =
                    attaques |> Array.mapi (fun i t ->
                        let s = secondes t
                        let k = int (s / 2.0)
                        let u = let x = s / 2.0 - float k in x * x * (3.0 - 2.0 * x)
                        let lent = derive * ((1.0 - u) * hasard c k 1 + u * hasard c (k + 1) 1)
                        let ecart = if i + 1 < attaques.Length then secondes attaques[i + 1] - s else 1.0
                        let vif = parNote * min 1.0 (ecart / 0.25) * hasard c t 2
                        max 0.0 (2.0 * derive + lent + vif) / 1000.0)
                let retarder (t: int) =
                    let i = match Array.BinarySearch(attaques, t) with | i when i >= 0 -> i | i -> ~~~i   // première attaque à partir de t
                    let i = if i < attaques.Length && attaques[i] - t <= f.Division / 64 then i else max 0 (i - 1)
                    max 0 (tickA (secondes t + retards[i]))
                ns2 <- reste @ (separees |> Array.map (fun n -> let d = retarder n.Debut in { n with Debut = d; Fin = max (d + 1) (retarder n.Fin) }) |> List.ofArray)
                autres2 <-
                    (autres2 @ List.ofSeq controles) |> List.map (fun h ->
                        match h.Ev with
                        | Midi.Canal(s, _) when s &&& 0x0F = c -> { h with Tick = retarder h.Tick }
                        | _ -> h)
                // notes plus longues qu'un coup d'archet : parts égales, reprises en liaison (contrôleur 20) et
                // en relais lent (contrôleur 22, le temps du fondu) : dans un pupitre, chacun change d'archet à son tour et on n'entend pas la reprise
                let duree (n: Midi.Note) = secondes n.Fin - secondes n.Debut
                let poser tick (cc: byte) (v: byte) = { Midi.Tick = tick; Midi.Ev = Midi.Canal(0xB0 ||| c, [| cc; v |]) }
                let longues, courtes = ns2 |> List.partition (fun n -> archet > 0.0 && n.Canal = c && duree n > archet)
                let nouveaux =
                    longues |> List.collect (fun n ->
                        let avant = autres2 |> List.choose (fun h -> match h.Ev with Midi.Canal(s, d) when s = (0xB0 ||| c) && d[0] = 20uy && h.Tick <= n.Debut -> Some(h.Tick, d[1]) | _ -> None)
                        let coup = if avant.IsEmpty then 0uy else snd (List.last (List.sortBy fst avant))
                        let k = int (ceil (duree n / archet))
                        [ for j in 1 .. k - 1 do
                            let t = tickA (secondes n.Debut + duree n * float j / float k)
                            yield t, [ poser (t - 4) 20uy (if n.Velocite < 63 then 64uy else 127uy); poser (t - 4) 22uy 127uy; poser (t + 2) 20uy coup; poser (tickA (secondes t + 3.0)) 22uy 0uy ] ]
                        |> fun l ->
                            let bornes = n.Debut :: (l |> List.map fst) @ [ n.Fin ]
                            // la fin deux ticks avant la reprise : au même tick, [else/midi] sort la nouvelle note d'abord et la fin la coupe
                            [ List.pairwise bornes |> List.map (fun (a, b) -> { n with Debut = a; Fin = if b = n.Fin then b else b - 2 }), l |> List.collect snd ])
                ns2 <- courtes @ (nouveaux |> List.collect fst)
                autres2 <- autres2 @ (nouveaux |> List.collect snd)
            Midi.piste p.Nom ns2 (autres2 |> List.sortBy (fun h -> h.Tick)))
    printfn "   ensemble: %d repeated note(s) separated, parts slightly apart" reprises
    { f with Pistes = pistes }

/// Joue les mouvements `partitions` (leurs <mouvement>.mid) de la banque `racine`. Options : --host,
/// --port, --reply, --duration, --speed, --volume, --threshold, --ratio, --marker, --view-port (avec valeur),
/// --score, --no-view (sans).
/// Gravure des partitions pour la vue : score.fsx et les outils dont dépend la gravure (empreinte du cache).
let scoreFsx = Banque.Lieux.script "score.fsx"
let outilsGravure = [ Banque.Lieux.script "events.ly"; Banque.Lieux.script "lyscan.fsx"; Banque.Lieux.script "lilypond.sb" ]

/// Grave d'avance, en arrière-plan, la partition de ces mouvements (leur MIDI de partition).
let graverDavance (partitions: string list) = View.graverDavance scoreFsx outilsGravure partitions

/// La partition de ce mouvement (son MIDI de partition) est-elle déjà gravée ?
let estGrave (partition: string) = View.estGrave scoreFsx outilsGravure partition

/// Commande reçue pendant la lecture : une touche de bank play, ou le volume général (0-100).
type Commande =
    | Touche of ConsoleKeyInfo
    | Volume of int
    /// Un autre morceau prend la suite (nouvelle lecture sur le même Pd) : fin de celle-ci sans couper le son, que
    /// la suivante relâchera à son départ.
    | Remplacer
    /// Rattrapage : facteur de vitesse (1 = aucun) qu'un suiveur applique pour résorber sa dérive
    | Rattrapage of float
    /// Vitesse de lecture, en pourcentage
    | Vitesse of int

/// Où en est le morceau que l'on suit, à un instant donné (séance, osc/src/Session.fs).
type Place =
    /// personne à suivre : partir du début, tout de suite
    | Libre
    /// pas encore connu (départ pas annoncé, maître en pause) : attendre
    | Inconnue
    /// position dans le fichier entier (secondes) ; négative avant le départ
    | En of float
    /// ne pas partir : la lecture est annulée
    | Abandon

/// Ce qui relie une lecture à la séance. Annoncer : ce morceau se prépare ; Pret : ses sons sont chargés ;
/// Place : où il doit en être à cet instant (UTC).
type Seance =
    { Annoncer: string -> unit
      Pret: string -> unit
      Place: string -> DateTime -> Place }

/// État de la lecture, publié à chaque changement (mouvement, mesure, pause, volume, fin).
type Etat =
    { Mouvement: string   // fichier joué, sans dossier ; "" à la fin
      Rang: int           // 1 = le premier de la suite
      Total: int
      Mesure: int
      Pause: bool
      Volume: int
      Vitesse: int
      /// Le morceau est fini ou passé, le suivant se prépare sur l'autre platine
      Enchaine: bool
      /// Position dans le fichier entier (secondes), vraie à l'heure Instant (UTC) : elle avance ensuite à la
      /// vitesse Vitesse, sauf en pause. La séance s'en sert pour comparer deux lecteurs (Session.fs).
      Position: float
      Instant: DateTime
      /// Facteur de rattrapage en cours (1 = aucun) : la position avance de Vitesse / 100 × Rattrapage
      Rattrapage: float }

/// Erreur qui arrête la lecture, avec le code de sortie de bank play.
exception ErreurLecture of message: string * code: int

/// La vue suit le son qu'on entend : ses changements passent par une file, exécutés `retardVue` ms plus tard (le
/// tampon audio de Pd, « Delay » dans ses réglages audio : le son sort d'autant après avoir été calculé).
let mutable retardVue = 0
let private fileVue = Collections.Concurrent.ConcurrentQueue<DateTime * (unit -> unit)>()
let private filVue =
    lazy (Threading.Thread((fun () ->
            while true do
                match fileVue.TryPeek() with
                | true, (quand, action) when DateTime.UtcNow >= quand ->
                    fileVue.TryDequeue() |> ignore
                    (try action () with e -> eprintfn "score view: %s" e.Message)
                | _ -> Threading.Thread.Sleep 10), IsBackground = true, Name = "score-view").Start())
let private montrer (action: unit -> unit) =
    filVue.Force()
    fileVue.Enqueue(DateTime.UtcNow.AddMilliseconds(float retardVue), action)

/// Numéro du dernier départ ou arrêt : tant qu'il ne change pas, un morceau passé joue encore (l'autre platine
/// se prépare) et la vue continue de le suivre. Au niveau du module : la suite peut venir d'un autre runAvec.
let mutable private relache = 0L

let private echouer code fmt = Printf.kprintf (fun s -> raise (ErreurLecture(s, code))) fmt

/// Joue les mouvements. `interactif` : affichage pour un terminal (mesure en cours réécrite sur place, aide des
/// touches). `lire` rend la commande en attente, s'il y en a une. `seance` dit quand partir et où en être : à
/// l'heure annoncée, ou en cours de route, au début d'une mesure à venir.
let runAvec (seance: Seance) (racine: string) (partitions: string list) (opts: Map<string, string>) (interactif: bool) (lire: unit -> Commande option) (publier: Etat -> unit) =
    let opt cle defaut = opts.TryFind cle |> Option.defaultValue defaut
    let brut = opts.ContainsKey "--score"
    let midis =
        partitions |> List.map (fun mid ->
            let mid = Banque.Lieux.actuel racine mid
            let j = Path.ChangeExtension(mid, ".played.mid")
            if not brut && not (mid.EndsWith ".played.mid") && File.Exists j then j else mid)

    // --marker / --bars : vérifiés sur chaque fichier avant de parler à Pd, pour échouer tout de
    // suite et proprement.
    if [ "--marker"; "--bars" ] |> List.filter opts.ContainsKey |> List.length > 1 then
        echouer 2 "one of --marker or --bars"
    let extraitDe (midi: string) (f: Midi.Fichier) =
        match opts.TryFind "--marker", opts.TryFind "--bars" with
        | Some spec, _ ->
            let start, finish, first, last = Excerpt.span midi f spec
            Some(start, finish, (if first = last then "mark " + first else sprintf "marks %s to %s" first last))
        | None, Some spec ->
            let start, finish, a, b = Excerpt.barsSpan midi f spec
            Some(start, finish, (if a = b then sprintf "bar %d" a else sprintf "bars %d-%d" a b))
        | None, None -> None
    for m in midis do
        try extraitDe m (Midi.lire m) |> ignore
        with e ->
            echouer 2 "%s: %s" (Path.GetFileName m) e.Message

    let pd = Sender(opt "--host" "127.0.0.1", int (opt "--port" "9000"))
    let duree = opts.TryFind "--duration" |> Option.map float
    opts.TryFind "--audio-delay" |> Option.iter (fun ms -> retardVue <- max 0 (int ms))

    // Retour de Pd : /lecteur/pret et /lecteur/fin, sans argument ; on ne décode que l'adresse.
    // libéré à la fin de la lecture : le serveur en enchaîne plusieurs
    // port encore pris : on insiste une seconde. Un processus lancé au même moment (gravure) peut garder une copie du
    // socket de la lecture précédente un court instant ; un suiveur ratait alors le début du morceau (2026-12-21).
    let ouvrirRetour () =
        let port = int (opt "--reply" "9011")
        let rec essai n =
            let socket =
                try Some(new UdpClient(IPEndPoint(IPAddress.Loopback, port)))
                with :? SocketException when n < 20 -> None
                   | :? SocketException -> echouer 1 "port %d already in use: another bank play is still running (stop it with q or Ctrl-C)" port
            match socket with
            | Some s -> s
            | None -> Threading.Thread.Sleep 50; essai (n + 1)
        essai 0
    use retour = ouvrirRetour ()
    let finRecue = new Threading.AutoResetEvent(false)
    let pretRecu = new Threading.AutoResetEvent(false)
    // /lecteur/demarre : stream.pd vient de s'ouvrir (Pd relancé), il ne sait plus rien du morceau en cours
    let pdRelance = new Threading.AutoResetEvent(false)
    // Écoute par tranches de 200 ms : sur macOS, fermer le socket ne débloque pas un Receive en cours (la
    // fermeture attendait sans fin), et le serveur de musique enchaîne les lectures sur le même port.
    retour.Client.ReceiveTimeout <- 200
    let enEcoute = ref true
    let ecoute =
        Threading.Thread((fun () ->
            while enEcoute.Value do
                try
                    let mutable distant = IPEndPoint(IPAddress.Any, 0)
                    let paquet = retour.Receive(&distant)
                    let adresse = Encoding.ASCII.GetString(paquet, 0, max 0 (Array.IndexOf(paquet, 0uy)))
                    if adresse = "/lecteur/fin" then finRecue.Set() |> ignore
                    if adresse = "/lecteur/pret" then pretRecu.Set() |> ignore
                    if adresse = "/lecteur/demarre" then pdRelance.Set() |> ignore
                with _ -> ()), IsBackground = true)
    ecoute.Start()
    // en fin de lecture (ou sur erreur) : arrêter l'écoute avant de fermer le socket (use retour, plus haut)
    use _finEcoute = { new IDisposable with member _.Dispose() = enEcoute.Value <- false; ecoute.Join() }

    pd.Send("/lecteur/ping", [])
    if not (pretRecu.WaitOne 2000) then
        echouer 1 "stream.pd is not answering on port %s: open it in Pd (pd/stream.pd)" (opt "--port" "9000")
    let mutable volume = int (opt "--volume" "85")
    pd.Send("/sortie/volume", [ I volume ])
    // compression de la sortie (else/compress~, sur le mélange) : seuil en dB, ratio parmi `ratios` (1 = aucune)
    let ratios = [ 1; 2; 3; 4; 6; 8; 12; 20 ]
    let mutable seuil = int (opt "--threshold" "-3")
    let mutable ratio = int (opt "--ratio" "20")
    let envoyerCompression () = pd.Send("/sortie/compression", [ I seuil; I ratio ])
    envoyerCompression ()

    if interactif then Console.CancelKeyPress.Add(fun _ -> pd.Send("/lecteur/lecture", [ I 0 ]))
    // --no-open : la page de la partition n'est pas ouverte dans le navigateur (le serveur la sert à OBS)
    let vue = not (opts.ContainsKey "--no-view") && View.demarrer (not (opts.ContainsKey "--no-open")) (int (opt "--view-port" "9180"))
    let aideTouches () =
        printfn "space pause · n next · q quit · p panic · + / - speed 2 %% · * / / speed 10 %% · v / V main volume · c / C threshold · r / R ratio"
        printfn "← / → choose a voice · ↑ / ↓ its volume · ( / ) its sound family · < / > its sound in the family · m mute it (or 1-9) · w / W its reverb (hall send) · l / L hall · s save in the description · h these keys"
        printfn "e show the voice's plugin window · P save its plugin settings (preset)"

    let catalogue = lireCatalogue racine
    // soundfonts du catalogue, chargées une fois dans Pd : [lecteur] a deux else/sfont~, numérotées 0 et 1 ;
    // un son SFZ a son propre [else/sfz~] dans la voix (numéro 2 pour Pd)
    let soundfonts = catalogue |> Map.toList |> List.choose (fun (_, r) -> if not (instrumentPropre r) then Some r.Soundfont else None) |> List.distinct
    if soundfonts.Length > 2 then
        echouer 1 "instrumentation.toml uses %d soundfonts (%s): stream.pd plays at most 2" soundfonts.Length (String.concat ", " soundfonts)
    soundfonts |> List.iteri (fun i f -> pd.Send("/lecteur/soundfont", [ I i; S f ]))
    printfn "soundfonts: %s" (soundfonts |> List.mapi (sprintf "%d %s") |> String.concat " · ")
    let indiceSoundfont (r: RenduSfont) = if instrumentPropre r then 2 else List.findIndex ((=) r.Soundfont) soundfonts
    // sons essayables : ceux du catalogue, puis les sons bruts du disque (presets des soundfonts chargées,
    // instruments SFZ) ; rangés par famille (touches ( et )), les déclarés d'abord, puis par nom (touches < et >)
    let tous =
        (catalogue |> Map.toList |> List.map (fun (k, r) -> k, r, false))
        @ (sonsBruts racine catalogue soundfonts |> List.map (fun (k, r) -> k, r, true))
    let rangFamille f = List.tryFindIndex ((=) f) familles |> Option.defaultValue familles.Length
    // bruts : les SFZ d'abord, puis les presets par programme GM, la banque 0 avant ses variantes, une soundfont après l'autre
    let ordreBrut (k: string) (r: RenduSfont) = if r.Sfz <> "" then "0 " + k else sprintf "1 %03d %03d %s" r.Programme r.Banque k
    let sons = tous |> List.sortBy (fun (k, r, b) -> rangFamille r.Famille, b, (if b then ordreBrut k r else k)) |> List.map (fun (k, r, _) -> k, r)
    let renduDe = Map.ofList sons
    let declaresIci = Collections.Generic.HashSet<string>()
    let estBrut (son: string) = not (catalogue.ContainsKey son) && not (declaresIci.Contains son)
    printfn "sounds: %d declared, %d raw (from the soundfonts folder)" catalogue.Count (sons.Length - catalogue.Count)
    // salles (halls.toml) : la salle commune des voix SFZ, convoluée par la réponse impulsionnelle de la salle choisie
    let salles, salleParDefaut = lireSalles racine
    let envoyerSalle (s: Salle) =
        pd.Send("/lecteur/reponse", [ S s.Reponse ])
        printfn "   hall: %s (impulse response %s)" s.Nom s.Reponse

    /// Attend que Pd ait fini d'ouvrir ce qu'on vient de lui envoyer, puis le laisse rattraper le temps perdu :
    /// ouvrir un instrument le fige (mesuré : 100 à 150 ms), et le morceau en cours joue encore sur l'autre platine.
    let respirer () =
        let t = Diagnostics.Stopwatch.StartNew()
        pretRecu.Reset() |> ignore
        pd.Send("/lecteur/ping", [])
        pretRecu.WaitOne 10000 |> ignore
        if t.ElapsedMilliseconds > 15L then Threading.Thread.Sleep(int (min 400L (t.ElapsedMilliseconds * 3L / 2L)))

    /// Joue un MIDI ; rend false si l'utilisateur a demandé l'arrêt.
    // mouvements dont les réglages ont été enregistrés (s) : réinterprétés à la fin, pour que la prochaine
    // lecture entende la vitesse enregistrée
    let aReinterpreter = Collections.Generic.List<string>()
    // état publié (publier) : mouvement en cours et son rang, mesure, pause, vitesse ; le volume est celui de la séance
    let total = midis.Length
    let mutable rang = 0
    let mutable courant = ""
    let mutable mesurePubliee = -1
    let mutable pausePubliee = false
    let mutable vitessePubliee = int (opt "--speed" "100")
    let mutable enchainePubliee = false
    let mutable positionPubliee = 0.0
    let mutable instantPublie = DateTime.UtcNow
    let mutable rattrapagePublie = 1.0
    let publierEtat () =
        publier { Mouvement = courant; Rang = rang; Total = total; Mesure = mesurePubliee; Pause = pausePubliee; Volume = volume; Vitesse = vitessePubliee; Enchaine = enchainePubliee; Position = positionPubliee; Instant = instantPublie; Rattrapage = rattrapagePublie }
    let jouer (midi: string, partition: string) =
        // l'œuvre a pu changer de dossier (validée) depuis le début de la passe
        let midi, partition = Banque.Lieux.actuel racine midi, Banque.Lieux.actuel racine partition
        // la vitesse se compose avec le tempo_scale du fichier entendu, pas avec celui du descriptif, qui a pu
        // changer depuis (s répété sans bank run donnait 1,3 × 1,3 × 1,3) ; None : inconnu, on n'enregistre pas
        let echelleEntendue = if midi = partition then None else Banque.Etapes.echelleJouee racine partition
        // réglages en cours : son et volume de chaque voix, modifiables pendant la lecture
        let voix = voixPour racine midi |> Array.ofList
        let mutable choisie = 0
        let mutable modifie = false
        // salle du descriptif, sinon celle par défaut ; l / L en changent pendant la lecture
        let mutable salle =
            let cle = lireSalle midi |> Option.defaultValue salleParDefaut
            match salles |> List.tryFind (fun s -> s.Cle = cle) with
            | Some s -> s
            | None -> failwithf "%s: hall \"%s\" missing from halls.toml" (Path.GetFileName midi) cle
        let coupes = Collections.Generic.HashSet<int>()
        let ligne i =
            let v = voix[i]
            let rendu = if v.Rendu.Vst <> "" then sprintf "vst %-27s" (nomGM v.Rendu) elif v.Rendu.Sfz <> "" then sprintf "sfz %-27s" (nomGM v.Rendu) else sprintf "%d GM %3d %-22s" (indiceSoundfont v.Rendu) v.Rendu.Programme (nomGM v.Rendu)
            printfn " %s channel %2d  %-30s %-10s %-26s %s volume %3d hall %3d%s%s" (if i = choisie then "›" else " ")
                v.Canal v.Nom v.Rendu.Famille v.Son rendu v.Volume v.Rendu.Salle (if estBrut v.Son then "  raw" else "") (if coupes.Contains v.Canal then "  muted" else "")
        // une voix et son jumeau (notes répétées alternées, phrase.fsx) reçoivent les mêmes réglages
        let envoyerSon (v: Voix) =
            for c in canauxDe v do
                if v.Rendu.Sfz <> "" then pd.Send("/lecteur/sfz", [ I c; S v.Rendu.Sfz ])
                if v.Rendu.Vst <> "" then
                    pd.Send("/lecteur/vst", [ I c; S (cheminPlugin v.Rendu.Vst) ])
                    let preset = Path.Combine(racine, v.Rendu.Preset)
                    if File.Exists preset then pd.Send("/lecteur/vstpreset", [ I c; S preset ])
                pd.Send("/lecteur/voix", [ I c; I (v.Rendu.Programme - 1); I v.Rendu.Banque; S v.Nom; I (indiceSoundfont v.Rendu) ])  // Pd : programme compté à partir de 0
                pd.Send("/lecteur/salle", [ I c; I v.Rendu.Salle ])
                pd.Send("/lecteur/compression", [ I c; F (float32 v.Rendu.Seuil); F (float32 v.Rendu.Ratio); F (float32 v.Rendu.Gain) ])
        let envoyerVolume (v: Voix) = for c in canauxDe v do pd.Send("/lecteur/volume", [ I c; I v.Volume ])
        let echelleAffichee = match lireEchelleTempo midi with 1.0 -> "" | e -> sprintf " (tempo_scale %g)" e
        // --marker / --bars : Pd joue un extrait temporaire (du repère au suivant, ou les mesures demandées)
        // coups d'archet d'après les liaisons de la partition, avant toute coupe
        let f = Midi.lire midi |> separerSolos voix midi |> marquerLiaisons voix midi |> respirerArchet voix |> egaliserPrises voix |> regrouperTremolos voix |> animerBattements voix |> jouerEnsemble voix |> placer voix
        let fichier, departTick, finTick =
            match extraitDe midi f with
            | None ->
                printfn "\n▶ %s%s" (Path.GetFileName midi) echelleAffichee
                if voix |> Array.exists (fun v -> v.Rendu.Liaisons || v.Rendu.Ensemble.IsSome || v.Solo.IsSome) then
                    let marque = Path.Combine(Path.GetTempPath(), sprintf "bank-render-%s.mid" (Guid.NewGuid().ToString "N"))
                    Midi.ecrire marque f
                    marque, 0, Int32.MaxValue
                else midi, 0, Int32.MaxValue
            | Some(start, finish, quoi) ->
                let extrait = Path.Combine(Path.GetTempPath(), sprintf "bank-excerpt-%s.mid" (Guid.NewGuid().ToString "N"))
                Midi.ecrire extrait (Excerpt.cut f start finish)
                printfn "\n▶ %s, %s%s" (Path.GetFileName midi) quoi echelleAffichee
                extrait, start, finish
        // rendu selon les sons des voix (trilles au pitch bend…) : fichier temporaire, la banque ne change pas
        let fichier = rendreTrilles voix fichier |> rendreResonance voix |> rendreVelocites voix |> rendreArticulations voix
        seance.Annoncer partition
        // l'autre platine (stream.pd) : le morceau précédent joue encore pendant qu'on prépare celui-ci
        let chargement = Diagnostics.Stopwatch.StartNew()
        pd.Send("/lecteur/deck", [])
        pd.Send("/lecteur/charger", [ S fichier ])
        for i in 0 .. voix.Length - 1 do
            ligne i
            envoyerSon voix[i]
            envoyerVolume voix[i]
            for c in canauxDe voix[i] do pd.Send("/lecteur/coupe", [ I c; I 0 ])
            respirer ()
        envoyerSalle salle
        pd.Send("/lecteur/vitesse", [ I (int (opt "--speed" "100")) ])
        // Pd traite ses messages dans l'ordre : son « pret » arrive une fois les instruments chargés (les SFZ
        // prennent du temps). Sans cette attente, l'horloge de la vue partait avant la musique.
        pretRecu.Reset() |> ignore
        pd.Send("/lecteur/ping", [])
        if pretRecu.WaitOne 60000 then printfn "   sounds loaded in %.1f s" chargement.Elapsed.TotalSeconds
        else eprintfn "   Pd did not answer within 60 s after loading the sounds; starting anyway"
        // mesure en cours : débuts de mesure (secondes depuis le début du fichier entier, numéro), et
        // temps de lecture compté à part (arrêté en pause, multiplié par la vitesse)
        let fichierJoue = Midi.lire midi
        let carteJouee = Midi.carteTempo fichierJoue
        let debutsMesures =
            let f = fichierJoue
            let sigs = Midi.signatures f
            let fin = f.Pistes |> List.collect (fun p -> p.Evenements) |> List.fold (fun m h -> max m h.Tick) 0
            [ for t in 0 .. f.Division / 8 .. fin -> t, (let (m, _, _, _) = Midi.position f.Division sigs t in m) ]
            |> List.distinctBy snd
            |> Array.ofList
        let mesures = debutsMesures |> Array.map (fun (t, m) -> Midi.secondes fichierJoue.Division carteJouee t, m)

        // facteur de rattrapage (séance) ; allure : vitesse réelle de la lecture, rattrapage compris
        let departSecondes = let f = Midi.lire midi in Midi.secondes f.Division (Midi.carteTempo f) departTick
        let mutable vitesse = int (opt "--speed" "100")
        let mutable rattrapage = 1.0
        let allure () = float vitesse / 100.0 * rattrapage
        let envoyerVitesse () =
            // entière quand elle l'est : ce que Pd a toujours reçu ; sinon fraction de pourcent (else/midi la suit)
            pd.Send("/lecteur/vitesse", [ (if rattrapage = 1.0 then I vitesse else F (float32 (allure () * 100.0))) ])
        /// Rejoint le morceau en cours de route : le découpe à une mesure à venir, le charge, et le lance quand
        /// `place` y arrive. Rend la position du départ (secondes, fichier entier) et la mesure ; None : annulé, ou
        /// plus de mesure à rejoindre. Trop tard : une mesure plus loin, avec deux fois plus d'avance.
        let rejoindre (place: unit -> Place) =
            let rec essai n (avance: float) =
                match place () with
                | Inconnue -> Threading.Thread.Sleep 5; essai n avance
                | Libre | Abandon -> None
                | En _ when n > 5 -> None
                | En p ->
                    match debutsMesures |> Array.tryFind (fun (tick, _) -> Midi.secondes fichierJoue.Division carteJouee tick >= p + avance) with
                    | Some(tick, mesure) when tick < finTick ->
                        let cible = Midi.secondes fichierJoue.Division carteJouee tick
                        let extrait = Path.Combine(Path.GetTempPath(), sprintf "bank-rejoin-%s.mid" (Guid.NewGuid().ToString "N"))
                        Midi.ecrire extrait (Excerpt.cut (separerSolos voix midi fichierJoue |> marquerLiaisons voix midi |> respirerArchet voix |> egaliserPrises voix |> regrouperTremolos voix |> animerBattements voix |> jouerEnsemble voix |> placer voix) tick finTick)
                        let rendu = rendreTrilles voix extrait |> rendreResonance voix |> rendreVelocites voix |> rendreArticulations voix
                        // charger remet les voix à zéro (raz) : leur configuration repart, les sons restent ouverts
                        pd.Send("/lecteur/charger", [ S rendu ])
                        for v in voix do
                            for c in canauxDe v do
                                pd.Send("/lecteur/voix", [ I c; I (v.Rendu.Programme - 1); I v.Rendu.Banque; S v.Nom; I (indiceSoundfont v.Rendu) ])
                                pd.Send("/lecteur/coupe", [ I c; I (if coupes.Contains c then 1 else 0) ])
                        envoyerVitesse ()
                        pretRecu.Reset() |> ignore
                        pd.Send("/lecteur/ping", [])
                        let pret = pretRecu.WaitOne 10000
                        let rec attendre () =
                            match place () with
                            | En q when q >= cible -> true
                            | Libre | Abandon -> false
                            | _ -> Threading.Thread.Sleep 1; attendre ()
                        let aTemps = match place () with En q -> pret && q < cible - 0.02 | Inconnue -> pret | _ -> false
                        let parti = aTemps && attendre ()
                        if parti then
                            pd.Send("/lecteur/release", [])
                            finRecue.Reset() |> ignore
                            pd.Send("/lecteur/lecture", [ I 1 ])
                        (try File.Delete extrait with _ -> ())
                        if rendu <> extrait then (try File.Delete rendu with _ -> ())
                        if parti then Some(cible, mesure) else essai (n + 1) (avance * 2.0)
                    | _ -> None
            essai 1 0.5
        seance.Pret partition
        let place () = seance.Place partition DateTime.UtcNow
        /// Attend le départ ; rend la position d'où l'on part (secondes, fichier entier), None si annulé.
        let rec partir () =
            match place () with
            | Abandon -> None
            | Inconnue -> Threading.Thread.Sleep 2; partir ()
            | En p when p < departSecondes -> Threading.Thread.Sleep 1; partir ()
            | En p when p > departSecondes + 0.05 ->
                rejoindre place |> Option.map (fun (s, m) -> printfn "   joined at bar %d" m; s)
            | En _ | Libre ->
                // le précédent relâche ses notes et finit de résonner dans sa salle, sous le début de celui-ci
                pd.Send("/lecteur/release", [])
                finRecue.Reset() |> ignore
                pd.Send("/lecteur/lecture", [ I 1 ])
                Some departSecondes
        match partir () with
        | None ->
            if fichier <> midi then (try File.Delete fichier with _ -> ())
            relache <- relache + 1L
            pd.Send("/lecteur/release", [])
            false
        | Some origine ->
        let debut = DateTime.Now
        relache <- relache + 1L
        // partition gravée pour la vue : en cache, sinon gravée à côté pendant que la musique joue
        if vue then montrer (fun () -> View.afficherSansAttendre scoreFsx outilsGravure partition)
        positionPubliee <- origine
        rattrapagePublie <- 1.0
        instantPublie <- debut.ToUniversalTime()
        rang <- rang + 1
        courant <- Path.GetFileName midi
        mesurePubliee <- -1
        pausePubliee <- false
        enchainePubliee <- false
        vitessePubliee <- int (opt "--speed" "100")
        publierEtat ()
        // signature de chaque mesure, pour afficher la mesure en cours et le prochain changement
        let signatures =
            let f = Midi.lire midi
            let sigs = Midi.signatures f
            sigs |> List.map (fun (t, n, d) -> (let (m, _, _, _) = Midi.position f.Division sigs t in m), sprintf "%d/%d" n d)
        let signatureEn m = signatures |> List.filter (fun (m0, _) -> m0 <= m) |> List.tryLast |> Option.map snd |> Option.defaultValue "4/4"
        let prochaine m = signatures |> List.tryFind (fun (m0, _) -> m0 > m)
        // changements de tempo (repères « tempo … » posés par tempo.fsx dans la version jouée)
        let tempos =
            let f = Midi.lire midi
            let sigs = Midi.signatures f
            f.Pistes |> List.collect (fun p -> p.Evenements |> List.choose (fun h ->
                match h.Ev with
                | Midi.Meta(0x01, d) ->
                    let s = Text.Encoding.UTF8.GetString d
                    if s.StartsWith "tempo " then Some((let (m, _, _, _) = Midi.position f.Division sigs h.Tick in m), s.Substring 6) else None
                | _ -> None))
            |> List.sortBy fst
        let tempoEn m = tempos |> List.filter (fun (m0, _) -> m0 <= m) |> List.tryLast |> Option.map snd
        let tempoSuivant m = tempos |> List.tryFind (fun (m0, _) -> m0 > m)
        let mutable largeur = 0
        let mutable joue = origine - departSecondes
        // l'horloge part avec Pd (debut), pas après les calculs ci-dessus
        let mutable dernierInstant = debut
        let mutable mesureAffichee = -1
        let mutable enPause = false
        // vitesse déjà reportée dans tempo_scale (le fichier joué n'en tient compte qu'après bank run)
        let mutable vitesseEnregistree = 100
        let mutable resultat = None
        let couper canal =
            let coupe = coupes.Add canal || (coupes.Remove canal |> ignore; false)
            let jumeaux = voix |> Array.tryFind (fun v -> v.Canal = canal) |> Option.bind (fun v -> v.Jumeau) |> Option.toList
            for c in canal :: jumeaux do pd.Send("/lecteur/coupe", [ I c; I (if coupe then 1 else 0) ])
            match voix |> Array.tryFindIndex (fun v -> v.Canal = canal) with
            | Some i -> ligne i
            | None -> printfn "   channel %d %s" canal (if coupe then "muted" else "unmuted")
        // vue : mesure jouée et position dans la mesure (entre son début et celui de la suivante), comptée
        // en ticks et non en secondes : un point d'orgue ou une respiration étire un seul temps, le curseur
        // s'y arrête au lieu de s'étaler sur toute la mesure
        let suivreVue (secondes: float) (pause: bool) =
            if vue then
                match mesures |> Array.tryFindIndexBack (fun (d, _) -> d <= secondes + 0.001) with
                | Some i ->
                    let _, m = mesures[i]
                    let fraction =
                        if i + 1 < debutsMesures.Length then
                            let t0, t1 = float (fst debutsMesures[i]), float (fst debutsMesures[i + 1])
                            (Midi.tickA fichierJoue.Division carteJouee secondes - t0) / (t1 - t0)
                        else 0.0
                    montrer (fun () -> View.position m (max 0.0 (min 1.0 fraction)) pause)
                | None -> ()
        let mutable passe = false   // passé ou remplacé : il joue encore jusqu'au départ du suivant
        while resultat.IsNone do
            let maintenant = DateTime.Now
            if not enPause then joue <- joue + (maintenant - dernierInstant).TotalSeconds * allure ()
            dernierInstant <- maintenant
            positionPubliee <- departSecondes + joue
            instantPublie <- maintenant.ToUniversalTime()
            // Pd relancé en pleine lecture : il a tout oublié. On lui renvoie les réglages et les sons (le plus long à
            // charger), puis le morceau découpé deux mesures plus loin, lancé pile au début de cette mesure. En
            // pause, l'annonce attend la reprise.
            if not enPause && pdRelance.WaitOne 0 then
                printfn "\n   Pd restarted: sending the movement again"
                pd.Send("/sortie/volume", [ I volume ])
                envoyerCompression ()
                soundfonts |> List.iteri (fun i f -> pd.Send("/lecteur/soundfont", [ I i; S f ]))
                for v in voix do
                    envoyerSon v
                    envoyerVolume v
                envoyerSalle salle
                envoyerVitesse ()
                pretRecu.Reset() |> ignore
                pd.Send("/lecteur/ping", [])
                pretRecu.WaitOne 60000 |> ignore
                let ici () =
                    let m = DateTime.Now
                    joue <- joue + (m - dernierInstant).TotalSeconds * allure ()
                    dernierInstant <- m
                    En(departSecondes + joue)
                match rejoindre ici with
                | Some(_, m) -> printfn "   Pd back at bar %d" m
                | None -> ()   // plus de mesure à rejoindre : le morceau finit sans Pd
            suivreVue (departSecondes + joue) enPause
            match mesures |> Array.filter (fun (d, _) -> d <= departSecondes + joue + 0.001) |> Array.tryLast with
            | Some(_, m) when m <> mesureAffichee && interactif ->
                mesureAffichee <- m
                let annonces =
                    [ match prochaine m with Some(m1, s) -> yield sprintf "%s at bar %d" s m1 | None -> ()
                      match tempoSuivant m with Some(m1, t) -> yield sprintf "%s at bar %d" t m1 | None -> () ]
                let texte =
                    sprintf "   bar %d · %s%s%s" m (signatureEn m)
                        (match tempoEn m with Some t -> " · " + t | None -> "")
                        (if annonces.IsEmpty then "" else " · next: " + String.Join(" ; ", annonces))
                Console.Write("\r" + texte.PadRight largeur)
                largeur <- texte.Length
            | _ -> ()
            match mesures |> Array.tryFindBack (fun (d, _) -> d <= departSecondes + joue + 0.001) with
            | Some(_, m) when m <> mesurePubliee ->
                mesurePubliee <- m
                publierEtat ()
            | _ -> ()
            // une fin reçue juste au départ est celle du morceau précédent, qui s'est fini pendant le chargement
            if finRecue.WaitOne 100 then (if (DateTime.Now - debut).TotalSeconds > 0.3 then resultat <- Some true)
            elif duree |> Option.exists (fun d -> (DateTime.Now - debut).TotalSeconds >= d) then
                pd.Send("/lecteur/lecture", [ I 0 ])
                resultat <- Some true
            else
                match lire () with
                | None -> ()
                | Some Remplacer ->
                    passe <- true
                    resultat <- Some false
                | Some(Volume v) ->
                    volume <- max 0 (min 100 v)
                    pd.Send("/sortie/volume", [ I volume ])
                    printfn "   main volume %d" volume
                    publierEtat ()
                | Some(Rattrapage _ | Vitesse _ as c) ->
                    // avancer l'horloge jusqu'à maintenant avant de changer d'allure
                    let m = DateTime.Now
                    if not enPause then joue <- joue + (m - dernierInstant).TotalSeconds * allure ()
                    dernierInstant <- m
                    positionPubliee <- departSecondes + joue
                    instantPublie <- m.ToUniversalTime()
                    (match c with
                     | Rattrapage r -> rattrapage <- r
                     | Vitesse v -> vitesse <- max 10 v
                     | _ -> ())
                    envoyerVitesse ()
                    rattrapagePublie <- rattrapage
                    vitessePubliee <- vitesse
                    publierEtat ()
                | Some(Touche touche) ->
                match touche.Key with
                | ConsoleKey.LeftArrow | ConsoleKey.RightArrow when voix.Length > 0 ->
                    choisie <- (choisie + (if touche.Key = ConsoleKey.RightArrow then 1 else voix.Length - 1)) % voix.Length
                    ligne choisie
                | ConsoleKey.UpArrow | ConsoleKey.DownArrow when voix.Length > 0 ->
                    let v = voix[choisie]
                    voix[choisie] <- { v with Volume = max 0 (min 127 (v.Volume + (if touche.Key = ConsoleKey.UpArrow then 5 else -5))) }
                    envoyerVolume voix[choisie]
                    modifie <- true
                    ligne choisie
                | _ ->
                match touche.KeyChar with
                | '<' | '>' as t when voix.Length > 0 ->
                    // son suivant dans la famille de la voix
                    let v = voix[choisie]
                    let dans = sons |> List.filter (fun (_, r) -> r.Famille = v.Rendu.Famille) |> List.map fst
                    let i = dans |> List.tryFindIndex ((=) v.Son) |> Option.defaultValue 0
                    let son = dans[(i + (if t = '>' then 1 else dans.Length - 1)) % dans.Length]
                    voix[choisie] <- { v with Son = son; Rendu = renduDe[son] }
                    envoyerSon voix[choisie]
                    modifie <- true
                    ligne choisie
                | '(' | ')' as t when voix.Length > 0 ->
                    // famille suivante (parmi celles qui ont des sons) ; on y prend son premier son
                    let v = voix[choisie]
                    let presentes = familles |> List.filter (fun f -> sons |> List.exists (fun (_, r) -> r.Famille = f))
                    let i = presentes |> List.tryFindIndex ((=) v.Rendu.Famille) |> Option.defaultValue 0
                    let famille = presentes[(i + (if t = ')' then 1 else presentes.Length - 1)) % presentes.Length]
                    let son = sons |> List.find (fun (_, r) -> r.Famille = famille) |> fst
                    voix[choisie] <- { v with Son = son; Rendu = renduDe[son] }
                    envoyerSon voix[choisie]
                    modifie <- true
                    ligne choisie
                | 'w' | 'W' as t when voix.Length > 0 ->
                    // envoi de la voix vers la salle (reverb), par pas de 8
                    let v = voix[choisie]
                    let s = max 0 (min 127 (v.Rendu.Salle + (if t = 'W' then 8 else -8)))
                    voix[choisie] <- { v with Rendu = { v.Rendu with Salle = s } }
                    for c in canauxDe v do pd.Send("/lecteur/salle", [ I c; I s ])
                    ligne choisie
                | 'm' when voix.Length > 0 -> couper voix[choisie].Canal
                | 'l' | 'L' as t ->
                    let i = salles |> List.findIndex (fun s -> s.Cle = salle.Cle)
                    salle <- salles[(i + (if t = 'l' then 1 else salles.Length - 1)) % salles.Length]
                    envoyerSalle salle
                    modifie <- true
                | 'h' -> aideTouches ()
                | 'e' | 'P' as t when voix.Length > 0 ->
                    let v = voix[choisie]
                    if v.Rendu.Vst = "" then printfn "   %s: not a plugin sound" v.Son
                    elif t = 'e' then pd.Send("/lecteur/vstplugin", [ I v.Canal; S "vis"; I 1 ])
                    else
                        // réglage du plugin de cette voix, écrit dans la banque ; les autres voix du même son le
                        // reprendront au prochain chargement
                        let preset = Path.Combine(racine, v.Rendu.Preset)
                        Directory.CreateDirectory(Path.GetDirectoryName preset) |> ignore
                        pd.Send("/lecteur/vstplugin", [ I v.Canal; S "program_write"; S preset ])
                        printfn "   %s: plugin settings saved in %s" v.Son (Path.GetRelativePath(racine, preset))
                | 's' ->
                    // un son brut gardé entre au catalogue, avec des réglages neutres à affiner
                    for v in voix |> Array.distinctBy (fun v -> v.Son) do
                        if estBrut v.Son then
                            declarerSon racine v.Son v.Rendu
                            declaresIci.Add v.Son |> ignore
                            printfn "   %s: new sound in instrumentation.toml (neutral settings, to refine)" v.Son
                    let d = enregistrerReglages midi (List.ofArray voix)
                    printfn "   sounds and volumes saved in %s" (Path.GetFileName d)
                    if lireSalle midi <> Some salle.Cle then
                        enregistrerSalle midi salle.Cle |> ignore
                        printfn "   hall = \"%s\" saved" salle.Cle
                    if vitesse <> vitesseEnregistree then
                        match echelleEntendue with
                        | None ->
                            printfn "   tempo_scale not saved: %s" (if midi = partition then "playing the score, not the played version" else "unknown speed of this played version (made before bank kept it, and out of date): bank run it, then set the speed again")
                        | Some entendue ->
                            let echelle = Math.Round(entendue * float vitesse / 100.0, 3)
                            enregistrerEchelleTempo midi echelle |> ignore
                            vitesseEnregistree <- vitesse
                            printfn "   tempo_scale = %g saved: the played version is rebuilt when playing ends" echelle
                    if midi <> partition && not (aReinterpreter.Contains partition) then aReinterpreter.Add partition
                    modifie <- false
                | 'c' | 'C' as t ->
                    seuil <- max -60 (min 0 (seuil + (if t = 'C' then 1 else -1)))
                    envoyerCompression ()
                    printfn "   compression: threshold %d dB, ratio %d" seuil ratio
                | 'r' | 'R' as t ->
                    let i = ratios |> List.tryFindIndex (fun r -> r >= ratio) |> Option.defaultValue (ratios.Length - 1)
                    ratio <- ratios[max 0 (min (ratios.Length - 1) (i + (if t = 'R' then 1 else -1)))]
                    envoyerCompression ()
                    printfn "   compression: threshold %d dB, ratio %d" seuil ratio
                | 'v' | 'V' as t ->
                    volume <- max 0 (min 100 (volume + (if t = 'V' then 5 else -5)))
                    pd.Send("/sortie/volume", [ I volume ])
                    printfn "   main volume %d" volume
                    publierEtat ()
                | 'p' ->
                    pd.Send("/lecteur/panique", [])
                    printfn "   panic: all sound off (soundfonts, sfz and plugins)"
                | ' ' ->
                    // avancer l'horloge jusqu'à maintenant avant de changer d'allure (la boucle a pu attendre 100 ms)
                    let m = DateTime.Now
                    if not enPause then joue <- joue + (m - dernierInstant).TotalSeconds * allure ()
                    dernierInstant <- m
                    positionPubliee <- departSecondes + joue
                    instantPublie <- m.ToUniversalTime()
                    enPause <- not enPause
                    pd.Send("/lecteur/pause", [ I (if enPause then 1 else 0) ])
                    printfn "   %s" (if enPause then "paused" else "resumed")
                    pausePubliee <- enPause
                    publierEtat ()
                | 'n' ->
                    passe <- true   // il joue jusqu'au départ du suivant, qui le relâche
                    resultat <- Some true
                | 'q' ->
                    pd.Send("/lecteur/lecture", [ I 0 ])
                    resultat <- Some false
                | '+' | '-' | '*' | '/' as t ->
                    // + / - : pas fin (chercher le tempo), * / / : pas de 10
                    // avancer l'horloge jusqu'à maintenant avant de changer d'allure (la boucle a pu attendre 100 ms)
                    let m = DateTime.Now
                    if not enPause then joue <- joue + (m - dernierInstant).TotalSeconds * allure ()
                    dernierInstant <- m
                    positionPubliee <- departSecondes + joue
                    instantPublie <- m.ToUniversalTime()
                    vitesse <- max 10 (vitesse + (match t with '+' -> 2 | '-' -> -2 | '*' -> 10 | _ -> -10))
                    envoyerVitesse ()
                    modifie <- true
                    printfn "   speed %d %%" vitesse
                    vitessePubliee <- vitesse
                    publierEtat ()
                | c when c >= '1' && c <= '9' -> couper (int c - int '0')
                | _ -> ()
        enchainePubliee <- true
        publierEtat ()
        if passe && vue && not enPause then
            let numero, depuis, position, allure = relache, dernierInstant, departSecondes + joue, allure ()
            Threading.Thread((fun () ->
                while relache = numero do
                    suivreVue (position + (DateTime.Now - depuis).TotalSeconds * allure) false
                    Threading.Thread.Sleep 100), IsBackground = true, Name = "score-tail").Start()
        if interactif && mesureAffichee >= 0 then printfn ""
        if modifie then printfn "   settings not saved (s while playing saves them)"
        if fichier <> midi then (try File.Delete fichier with _ -> ())
        resultat.Value

    if interactif then aideTouches ()
    printfn "main volume %d · compression: threshold %d dB, ratio %d · speed %s %%" volume seuil ratio (opt "--speed" "100")
    let rec suite = function
        | m :: reste -> if jouer m then suite reste
        | [] -> ()
    // erreur : ce qui joue encore (une platine ou l'autre) doit se taire
    try suite (List.zip midis partitions)
    with _ ->
        relache <- relache + 1L
        pd.Send("/lecteur/release", [])
        pd.Send("/lecteur/lecture", [ I 0 ])
        reraise ()
    courant <- ""
    publierEtat ()
    for partition in aReinterpreter do
        printfn "\n%s: settings saved, interpreting again…" (Path.GetFileNameWithoutExtension partition)
        Banque.Etapes.interpreter racine { Banque.Lieux.Nom = ""; Banque.Lieux.Dossier = Path.GetDirectoryName partition } partition

/// Joue les mouvements sans attente au départ (bank play, serveur de musique seul).
let run racine partitions opts interactif lire publier =
    runAvec { Annoncer = ignore; Pret = ignore; Place = fun _ _ -> Libre } racine partitions opts interactif lire publier
    // n sur le dernier morceau : personne ne prend la suite
    let texte k d = opts |> Map.tryFind k |> Option.defaultValue d
    Sender(texte "--host" "127.0.0.1", int (texte "--port" "9000")).Send("/lecteur/lecture", [ I 0 ])
