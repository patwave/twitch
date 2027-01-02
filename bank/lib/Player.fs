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
/// FluidR3, traduites pour le son de chaque voix (interpolation entre les points) ; ou son toucher (touch), qui
/// dépend aussi de la hauteur. Rend le chemin d'un fichier
/// temporaire, ou le fichier tel quel s'il n'y a rien à traduire.
let private rendreVelocites (voix: Voix[]) (chemin: string) =
    let traduit (v: Voix) = not v.Rendu.Courbe.IsEmpty || not v.Rendu.Toucher.IsEmpty
    let rendus = voix |> Array.filter traduit |> Array.collect (fun v -> canauxDe v |> List.map (fun c -> c - 1, v.Rendu) |> Array.ofList) |> Map.ofArray
    if rendus.IsEmpty then chemin else
    let entre (pts: (float * float) list) (x: float) =
        match pts |> List.pairwise |> List.tryFind (fun ((a, _), (b, _)) -> x >= a && x <= b) with
        | Some((a, ya), (b, yb)) -> ya + (yb - ya) * (x - a) / (b - a)
        | None -> if x < fst pts.Head then snd pts.Head else snd (List.last pts)
    let traduire (r: Instrumentation.RenduSfont) (n: Midi.Note) =
        let v = float n.Velocite
        let y =
            if r.Toucher.IsEmpty then entre r.Courbe v
            else entre [ for hauteur, pts in r.Toucher -> hauteur, entre pts v ] (float n.Hauteur)
        max 1 (min 127 (int (round y)))
    let f = Midi.lire chemin
    let pistes =
        f.Pistes |> List.map (fun p ->
            let ns, autres = Midi.notes p
            if not (ns |> List.exists (fun n -> rendus.ContainsKey n.Canal)) then p
            else Midi.piste p.Nom (ns |> List.map (fun n -> match rendus.TryFind n.Canal with Some r -> { n with Velocite = traduire r n } | None -> n)) autres)
    let tmp = Path.Combine(Path.GetTempPath(), sprintf "bank-render-%s.mid" (Guid.NewGuid().ToString "N"))
    Midi.ecrire tmp { f with Pistes = pistes }
    printfn "   velocities translated for %s" (String.Join(", ", voix |> Array.filter traduit |> Array.map (fun v -> v.Son) |> Array.distinct))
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
    let tous = Interpretation.lireEvenements evenements |> List.filter (fun e -> not e.Grace)
    let evs = tous |> List.filter (fun e -> e.Type = "slur")
    let tolerance = f.Division / 32   // décalage des attaques de l'interprétation (quelques millisecondes)
    // un point sous une liaison (portato) : les notes restent séparées, chacune garde son attaque
    let pointees = tous |> List.filter (fun e -> e.Type = "script" && e.Valeurs = [ "staccato" ]) |> List.map (fun e -> e.Portee, Interpretation.tick f.Division e.Rondes) |> List.groupBy fst |> List.map (fun (p, l) -> p, l |> List.map snd |> Array.ofList) |> Map.ofList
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
                // slur_bars : de la première attaque à la dernière de ces mesures, à la place des liaisons écrites qu'elles contiennent
                |> fun ecrites ->
                    let sigs = Midi.signatures f
                    let ajoutees =
                        voix |> List.ofArray |> List.collect (fun v ->
                            v.Rendu.MesuresLiees |> List.choose (fun (m0, m1) ->
                                let l =
                                    ns |> List.filter (fun n -> List.contains (n.Canal + 1) (canauxDe v))
                                    |> List.filter (fun n -> let m, _, _, _ = Midi.position f.Division sigs (n.Debut + tolerance) in m >= m0 && m <= m1)
                                    |> List.map (fun n -> n.Debut)
                                if l.Length < 2 then None else Some(List.min l, List.max l)))
                    (ecrites |> List.filter (fun (a, b) -> not (ajoutees |> List.exists (fun (c, d) -> a >= c - tolerance && b <= d + tolerance)))) @ ajoutees
                |> List.map (fun (a, b) ->
                    let dedans = ns |> List.filter (fun n -> n.Debut >= a - tolerance && n.Debut <= b + tolerance)
                    let douce = not dedans.IsEmpty && dedans |> List.averageBy (fun n -> float n.Velocite) < 63.0
                    a, b, (if douce then 64 else 127))
            let secondes = Midi.secondes f.Division (Midi.carteTempo f)
            let coup (precedente: Midi.Note option) (n: Midi.Note) =
                let debute = liaisons |> List.exists (fun (a, _, _) -> abs (n.Debut - a) <= tolerance)
                let repetee = match precedente with Some m -> m.Hauteur = n.Hauteur | None -> false
                // une respiration au milieu d'une liaison : l'archet a quitté la corde, il repart
                let reprise = match precedente with Some m -> secondes n.Debut - secondes m.Fin > 0.25 | None -> false
                let pointee = match pointees.TryFind portee with Some l -> l |> Array.exists (fun t -> abs (n.Debut - t) <= tolerance) | None -> false
                if debute || repetee || reprise || pointee then 0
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
                let silence, fondu, partout, tenir, niveau, niveauLiees, seuil, tenue, etouffe = reglages[c]
                let rapides = voix |> Array.exists (fun v -> v.Rendu.PriseFixe > 0.0 && List.contains (c + 1) (canauxDe v))
                let traitsFondus = voix |> Array.exists (fun v -> v.Rendu.Recouvrement > 0.0 && List.contains (c + 1) (canauxDe v))
                let part, plafond =
                    match voix |> Array.tryFind (fun v -> List.contains (c + 1) (canauxDe v)) with
                    | Some v when v.Rendu.Recouvrement > 0.0 -> v.Rendu.Recouvrement, 0.06
                    | _ -> 0.45, 0.045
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
                let lente (n: Midi.Note) = duree n >= seuil / 1000.0 && a trilles n.Debut < 64
                let silenceDe n = min (silence / 1000.0) (0.2 * duree n)
                let fonduDe n = min (fondu / 1000.0) (0.25 * duree n)
                let poser tick (cc: byte) (v: int) = { Midi.Tick = max 0 tick; Midi.Ev = Midi.Canal(0xB0 ||| c, [| cc; byte v |]) }
                let ajouts = ResizeArray<Midi.Horodate>()
                let mutable courant = 0
                let refaites =
                    siennes |> Array.mapi (fun i n ->
                        let v =
                            if a coups n.Debut > 0 && lente n then fondues <- fondues + 1; min 127 (int (round (fonduDe n * 127.0)))
                            // trait lié très vif : l'entrée passe de 15 à 45 ms environ, sous la note précédente qui tient encore
                            elif traitsFondus && a coups n.Debut > 0 && a trilles n.Debut < 64 && duree n < 0.2 then fondues <- fondues + 1; 4
                            else 0
                        if v <> courant then
                            courant <- v
                            ajouts.Add(poser (n.Debut - 1) 23uy v)
                        match (if i + 1 < siennes.Length then Some siennes[i + 1] else None) with
                        | Some m when silence > 0.0 && a coups m.Debut = 0 && (partout || a coups n.Debut > 0) && lente n && duree n >= 0.3 && a trilles m.Debut < 64 && secondes m.Debut - secondes n.Fin < silenceDe n ->
                            let fin = max (n.Debut + 1) (tickA (secondes m.Debut - silenceDe n))
                            if fin >= n.Fin then n
                            else
                                respirees <- respirees + 1
                                ajouts.Add(poser (fin - 1) 68uy 127)
                                ajouts.Add(poser (fin + 1) 68uy 0)
                                { n with Fin = fin }
                        // sous une liaison, la note tient jusqu'au milieu (slur_hold) du fondu de la suivante : sans creux, on n'entend pas d'attaque
                        | Some m when fondu > 0.0 && a coups m.Debut > 0 && lente m && m.Hauteur <> n.Hauteur && secondes m.Debut - secondes n.Fin < 0.05 ->
                            let fin = max n.Fin (tickA (secondes m.Debut + fonduDe m * tenue))
                            if etouffe > 0.0 then
                                ajouts.Add(poser (fin - 1) 68uy (int (round (127.0 * etouffe))))
                                ajouts.Add(poser (fin + 1) 68uy 0)
                            { n with Fin = fin }
                        // trait lié (steady_below_ms) : la note tient le temps que la suivante entre (40 ms, ampeg_attack des liaisons), sinon
                        // un creux de 6 à 8 dB les sépare et le trait sonne détaché
                        | Some m when rapides && a coups m.Debut > 0 && a trilles m.Debut < 64 && m.Hauteur <> n.Hauteur && secondes m.Debut - secondes n.Fin < 0.05 ->
                            { n with Fin = max n.Fin (tickA (secondes m.Debut + min plafond (part * duree m))) }
                        | _ -> n)
                // une note liée n'a pas d'attaque d'archet, donc moins de niveau (le gain SFZ suit le carré de la vélocité)
                let remontees =
                    if niveauLiees = 0.0 then refaites
                    else refaites |> Array.map (fun n -> if a coups n.Debut > 0 && a trilles n.Debut < 64 && lente n then { n with Velocite = max 1 (min 127 (int (round (float n.Velocite * 10.0 ** (niveauLiees / 40.0))))) } else n)
                // et sans appui sur le temps au milieu du coup d'archet : chaque vélocité devient la moyenne de ses voisines sous la liaison
                let remontees =
                    if not traitsFondus then remontees
                    else
                        let duTrait (n: Midi.Note) = a coups n.Debut > 0 && a trilles n.Debut < 64 && duree n < 0.2
                        remontees |> Array.mapi (fun i n ->
                            if not (duTrait n) then n else
                            let cote pas = Seq.initInfinite (fun k -> i + pas * (k + 1)) |> Seq.takeWhile (fun j -> j >= 0 && j < remontees.Length && duTrait remontees[j]) |> Seq.truncate 3 |> List.ofSeq
                            let gauche, droite = cote -1, cote 1
                            let k = min gauche.Length droite.Length   // fenêtre symétrique : la pente du trait est gardée
                            let v = i :: List.truncate k gauche @ List.truncate k droite |> List.averageBy (fun j -> float remontees[j].Velocite)
                            { n with Velocite = int (round v) })
                ns2 <- (ns2 |> List.filter (fun n -> n.Canal <> c)) @ List.ofArray remontees
                autres2 <- autres2 @ List.ofSeq ajouts
            Midi.piste p.Nom ns2 (autres2 |> List.sortBy (fun h -> h.Tick)))
    printfn "   %d breath(s) before a new bow stroke, %d slurred note(s) faded in, %d trill(s) on a held note" respirees fondues tenues
    { f with Pistes = pistes }

/// Intentions de jeu d'une voix (`play`), à la place de toutes les retouches : la note liée entre en fondu (contrôleur 23, 1/127 s) sous la précédente, qui
/// tient jusqu'au milieu du fondu ; la dernière note d'une liaison, et une note suivie de la même hauteur, s'arrêtent un peu avant la suivante. Chaque
/// durée est une part de la note, bornée par ce que le son enregistré permet (Jeu.Montee, Jeu.Extinction). Le relâchement est celui du son. Les battements
/// d’une trille (contrôleur 102) ne changent pas. La respiration des points d’orgue (respirerPointsOrgue) reste. À appeler après respirerPointsOrgue, et après marquerLiaisons, dont il lit le contrôleur 20.
let private jouerIntentions (voix: Voix[]) (f: Midi.Fichier) : Midi.Fichier =
    let reglages = voix |> Array.collect (fun v -> match v.Rendu.Intentions with Some j -> canauxDe v |> List.map (fun c -> c - 1, j) |> Array.ofList | None -> [||]) |> Map.ofArray
    if reglages.IsEmpty then f else
    let carte = Midi.carteTempo f
    let secondes = Midi.secondes f.Division carte
    let tickA s = int (round (Midi.tickA f.Division carte s))
    let mutable entrees, fins, repetees = 0, 0, 0
    let pistes =
        f.Pistes |> List.map (fun p ->
            let ns, autres = Midi.notes p
            let canaux = ns |> List.map (fun n -> n.Canal) |> List.distinct |> List.filter reglages.ContainsKey
            if canaux.IsEmpty then p else
            let mutable ns2, autres2 = ns, autres
            for c in canaux do
                let j = reglages[c]
                let valeurs cc = autres |> List.choose (fun h -> match h.Ev with Midi.Canal(s, d) when s = (0xB0 ||| c) && d[0] = cc -> Some(h.Tick, int d[1]) | _ -> None) |> List.sortBy fst
                let coups, trilles = valeurs 20uy, valeurs 102uy
                let a valeurs t = valeurs |> List.tryFindBack (fun (u, _) -> u <= t) |> Option.map snd |> Option.defaultValue 0
                let liee (n: Midi.Note) = a coups n.Debut > 0 && a trilles n.Debut < 64
                let siennes = ns |> List.filter (fun n -> n.Canal = c) |> List.sortBy (fun n -> n.Debut) |> Array.ofList
                let duree (n: Midi.Note) = secondes n.Fin - secondes n.Debut
                let part pct limite n = min (pct / 100.0 * duree n) (limite / 1000.0)
                let entree n = if liee n then part j.Entree j.Montee n else 0.0
                let ajouts = ResizeArray<Midi.Horodate>()
                let mutable courant = 0
                let refaites =
                    siennes |> Array.mapi (fun i n ->
                        let e = entree n
                        let v = if e <= 0.0 then 0 else max 1 (min 127 (int (round (e * 127.0))))
                        if v > 0 then entrees <- entrees + 1
                        if v <> courant then
                            courant <- v
                            ajouts.Add { Midi.Tick = max 0 (n.Debut - 1); Midi.Ev = Midi.Canal(0xB0 ||| c, [| 23uy; byte v |]) }
                        // l'attaque suivante ; dans une double corde, sa note de même hauteur s'il y en a une
                        match siennes |> Seq.skip (i + 1) |> Seq.tryFind (fun m -> m.Debut > n.Debut) with
                        | Some m when secondes m.Debut - secondes n.Fin < 0.05 && a trilles m.Debut < 64 ->
                            let repetee = siennes |> Seq.skip (i + 1) |> Seq.skipWhile (fun x -> x.Debut < m.Debut) |> Seq.takeWhile (fun x -> x.Debut = m.Debut) |> Seq.exists (fun x -> x.Hauteur = n.Hauteur)
                            // la même hauteur ne se touche jamais au même instant : son arrêt éteindrait la nouvelle
                            let couper silence = { n with Fin = max (n.Debut + 1) (min n.Fin (min (tickA (secondes m.Debut - silence)) (if repetee then m.Debut - 1 else m.Debut))) }
                            if repetee then
                                if j.Repetition > 0.0 then repetees <- repetees + 1
                                couper (part j.Repetition j.Extinction n)
                            elif liee m then
                                let e = entree m
                                if e <= 0.0 then n else { n with Fin = max n.Fin (tickA (secondes m.Debut + e / 2.0)) }
                            elif liee n && j.FinLiaison > 0.0 then
                                fins <- fins + 1
                                couper (part j.FinLiaison j.Extinction n)
                            else n
                        | _ -> n)
                ns2 <- (ns2 |> List.filter (fun n -> n.Canal <> c)) @ List.ofArray refaites
                autres2 <- autres2 @ List.ofSeq ajouts
            Midi.piste p.Nom ns2 (autres2 |> List.sortBy (fun h -> h.Tick)))
    for v in voix do
        v.Rendu.Intentions |> Option.iter (fun j -> printfn "   %s plays as recorded: slur onset %g %% (%g ms at most), slur gap %g %%, repeat gap %g %% (%g ms at most)" v.Nom j.Entree j.Montee j.FinLiaison j.Repetition j.Extinction)
    printfn "   %d slurred note(s) faded in, %d gap(s) at the end of a slur, %d before a repeated note" entrees fins repetees
    { f with Pistes = pistes }

/// Respiration à la fin d'un point d'orgue, prise sur sa durée : le dernier cinquième de la tenue (0,3 à 0,9 s) se tait à tous les pupitres,
/// la salle seule sonne, puis on reprend. Le temps du morceau ne change pas. Rien à la fin du morceau, ni quand un silence écrit suit déjà.
/// Sons à liaisons (cordes VSCO) seulement. À appeler sur le fichier entier, après respirerArchet, qui prolonge des notes.
let private respirerPointsOrgue (voix: Voix[]) (midi: string) (f: Midi.Fichier) : Midi.Fichier =
    let canaux = voix |> Array.filter (fun v -> v.Rendu.Liaisons) |> Array.collect (fun v -> canauxDe v |> List.map (fun c -> c - 1) |> Array.ofList) |> Set.ofArray
    let evenements = Interpretation.cheminEvenements midi
    if canaux.IsEmpty || not (File.Exists evenements) then f else
    let orgues =
        Interpretation.lireEvenements evenements
        |> List.filter (fun e -> not e.Grace && e.Type = "script" && e.Valeurs = [ "fermata" ])
        |> List.map (fun e -> e.Portee, Interpretation.tick f.Division e.Rondes)
    if orgues.IsEmpty then f else
    let carte = Midi.carteTempo f
    let secondes = Midi.secondes f.Division carte
    let tolerance = f.Division / 32
    let parPiste = f.Pistes |> List.map (fun p -> Midi.portee p, fst (Midi.notes p))
    let attaques = parPiste |> List.collect snd |> List.map (fun n -> secondes n.Debut) |> List.distinct |> List.sort
    // (fin de la tenue, durée du silence), en secondes
    let tenues =
        orgues |> List.choose (fun (portee, t) ->
            let tenue = parPiste |> List.filter (fun (q, _) -> q = portee) |> List.collect snd |> List.filter (fun n -> n.Debut <= t + tolerance && n.Fin > t + tolerance)
            if tenue.IsEmpty then None else
            let fin = tenue |> List.map (fun n -> secondes n.Fin) |> List.max
            match attaques |> List.tryFind (fun a -> a > fin - 0.1) with
            | Some a when a - fin < 0.25 -> Some(fin, max 0.3 (min 0.9 (0.2 * (fin - secondes t))))
            | _ -> None)
    // les pupitres qui repartent ensemble se taisent ensemble
    let tenues = tenues |> List.map (fun (fin, _) -> fin, tenues |> List.filter (fun (g, _) -> abs (g - fin) < 0.1) |> List.map snd |> List.max)
    let coupes = Collections.Generic.HashSet<int>()
    let pistes =
        f.Pistes |> List.map (fun p ->
            let ns, autres = Midi.notes p
            let ns2 =
                ns |> List.map (fun n ->
                    if not (canaux.Contains n.Canal) then n else
                    let fin = secondes n.Fin
                    match tenues |> List.tryFind (fun (g, silence) -> abs (g - fin) < 0.1 && secondes n.Debut < g - 2.0 * silence) with
                    | Some(g, silence) ->
                        coupes.Add(int (round g)) |> ignore
                        { n with Fin = max (n.Debut + 1) (int (round (Midi.tickA f.Division carte (g - silence)))) }
                    | None -> n)
            if ns2 = ns then p else Midi.piste p.Nom ns2 autres)
    if coupes.Count > 0 then printfn "   %d fermata(s) ending on a breath" coupes.Count
    { f with Pistes = pistes }

/// Trémolo abrégé dans la partition (`written_tremolo` d'une voix), que le MIDI rend en notes tenues : joué avec le trémolo enregistré
/// (contrôleur 21). Une hauteur reprise d'un accord à l'autre continue de trembler sans nouvelle attaque ; celles de hold tiennent tout le
/// passage. À appeler avant rebondir et jouerEnsemble.
let private tremblerAccords (voix: Voix[]) (f: Midi.Fichier) : Midi.Fichier =
    let reglages = voix |> Array.collect (fun v -> canauxDe v |> List.collect (fun c -> v.Rendu.TremoloEcrit |> List.map (fun t -> c - 1, t)) |> Array.ofList)
    if reglages.Length = 0 then f else
    let sigs = Midi.signatures f
    let mesure t = let m, _, _, _ = Midi.position f.Division sigs (t + f.Division / 32) in m
    let mutable accords = 0
    let pistes =
        f.Pistes |> List.map (fun p ->
            let ns, autres = Midi.notes p
            let mutable ns2, autres2 = ns, autres
            for c, (a, b, tenues) in reglages do
                let dedans, reste = ns2 |> List.partition (fun n -> n.Canal = c && mesure n.Debut >= a && mesure n.Debut <= b)
                if not dedans.IsEmpty then
                    let suite = reste |> List.filter (fun n -> n.Canal = c && mesure n.Debut > b) |> List.map (fun n -> n.Debut)
                    let fin = if suite.IsEmpty then dedans |> List.map (fun n -> n.Fin) |> List.max else List.min suite - 1
                    accords <- accords + (dedans |> List.map (fun n -> n.Debut) |> List.distinct |> List.length)
                    let fondues =
                        dedans |> List.groupBy (fun n -> n.Hauteur) |> List.collect (fun (h, l) ->
                            let l = l |> List.sortBy (fun n -> n.Debut)
                            if List.contains h tenues then [ { l.Head with Fin = fin } ] else
                            l.Tail |> List.fold (fun (acc: Midi.Note list) n -> if n.Debut - acc.Head.Fin <= f.Division / 6 then { acc.Head with Fin = n.Fin } :: acc.Tail else n :: acc) [ l.Head ])
                        |> List.map (fun n -> { n with Fin = min n.Fin fin })
                    let poser tick v = { Midi.Tick = max 0 tick; Midi.Ev = Midi.Canal(0xB0 ||| c, [| 21uy; v |]) }
                    ns2 <- reste @ fondues
                    autres2 <- autres2 @ [ poser ((dedans |> List.map (fun n -> n.Debut) |> List.min) - 1) 127uy; poser fin 0uy ]
            if ns2 = ns then p else Midi.piste p.Nom ns2 (autres2 |> List.sortBy (fun h -> h.Tick)))
    printfn "   written tremolo: %d chord(s)" accords
    { f with Pistes = pistes }

/// Rebond d'une danse à trois temps (`bounce` d'une voix), voir Instrumentation.Rebond. À appeler avant jouerEnsemble : une note déjà courte
/// n'y reçoit pas le relâchement sec des notes répétées, et la salle remplit l'espace.
let private rebondir (voix: Voix[]) (f: Midi.Fichier) : Midi.Fichier =
    let reglages = voix |> Array.collect (fun v -> match v.Rendu.Rebonds with [] -> [||] | r -> canauxDe v |> List.map (fun c -> c - 1, r) |> Array.ofList) |> Map.ofArray
    if reglages.IsEmpty then f else
    let sigs = Midi.signatures f
    let mutable legeres = 0
    let pistes =
        f.Pistes |> List.map (fun p ->
            let ns, autres = Midi.notes p
            let dans (n: Midi.Note) =
                reglages.TryFind n.Canal |> Option.bind (fun l ->
                    let mesure, temps, _, tickTemps = Midi.position f.Division sigs (n.Debut + f.Division / 96)   // une attaque un peu en avance reste sur son temps, sans prendre la dernière note d’une trille
                    l |> List.tryFind (fun r -> r.Plages |> List.exists (fun (a, b) -> mesure >= a && mesure <= b)) |> Option.map (fun r -> r, temps, float tickTemps))
            let hauteurs = ns |> List.choose (fun n -> dans n |> Option.map (fun (r, _, _) -> (n.Canal, r), float n.Hauteur)) |> List.groupBy fst |> List.map (fun (k, l) -> k, l |> List.averageBy snd) |> Map.ofList
            if hauteurs.IsEmpty then p else
            /// Poids de l'archet dans un trait détaché (`melodic_bow`) : (canal, début) -> poids (-1 à 1), élan de la mesure, force moyenne de la mesure, début suivant (0 : longueur gardée).
            let poids =
                ns |> List.filter (fun n -> match dans n with Some(r, _, _) -> r.ArchetMelodique > 0.0 || r.Detache < 1.0 | None -> false)
                |> List.groupBy (fun n -> n.Canal)
                |> List.collect (fun (c, l) ->
                    let l = l |> List.sortBy (fun n -> n.Debut) |> Array.ofList
                    let mesure (n: Midi.Note) = let m, _, _, _ = Midi.position f.Division sigs (n.Debut + f.Division / 96) in m
                    l |> Array.mapi (fun i n -> i, n) |> Array.groupBy (fun (_, n) -> mesure n) |> Array.toList
                    |> List.pairwise |> fun paires -> (match paires with [] -> [] | (a, _) :: _ -> (a, 1.0) :: [ for (_, x), (k, m) in paires do yield (k, m), (if (snd m[0]).Hauteur > (snd x[0]).Hauteur then 1.0 else 0.4) ])
                    |> List.collect (fun ((_, m), elan) ->   // la phrase monte d'une mesure à l'autre : l'archet s'engage ; elle redescend : il se relâche
                        let force = m |> Array.averageBy (fun (_, n) -> float n.Velocite)
                        let bas, haut = m |> Array.map (fun (_, n) -> float n.Hauteur) |> fun h -> Array.min h, Array.max h
                        let sommet = m |> Array.maxBy (fun (i, n) -> n.Hauteur, -i) |> fst
                        [ for (i, n) in m do
                            // le trait seul : la note suivante part à moins de trois quarts de temps, et celle-ci en est détachée
                            if i + 1 < l.Length then
                                let _, _, _, tickTemps = Midi.position f.Division sigs n.Debut
                                let suivante = l[i + 1].Debut
                                // triples : une gamme reste telle quelle ; une note répétée toute la mesure mitraillait : attaque, retrait, puis elle enfle.
                                if suivante > n.Debut && float (suivante - n.Debut) < 0.35 * float tickTemps then
                                    let place = float (i - fst m[0]) / float (max 1 (m.Length - 1))
                                    if haut - bas < 1.0 then yield (c, n.Debut), ((if i = fst m[0] then 0.6 else -1.9 + 2.5 * place), 1.0, force, 0)
                                elif suivante > n.Debut && float (suivante - n.Debut) < 0.75 * float tickTemps && (n.Fin < suivante || (match dans n with Some(r, _, _) -> r.Detache < 1.0 | None -> false)) then
                                    let p = if i = fst m[0] then elan elif i = sommet then 0.4 + 0.35 * elan elif i = fst m[m.Length - 1] then -0.6 elif n.Hauteur < l[i - 1].Hauteur && n.Hauteur < l[i + 1].Hauteur then -0.4 else 0.0
                                    yield (c, n.Debut), (p, elan, force, suivante) ]))
                |> Map.ofList
            /// Retours d'une même note posée (`pedal_strokes`) : (canal, début) -> longueur (1 : écrite ; 0 : coup sec), retrait de force.
            let retours =
                ns |> List.choose (fun n -> match dans n with Some(r, _, tickTemps) when r.CoupsPedale && float (n.Fin - n.Debut) > 0.8 * tickTemps -> Some((n.Canal, n.Hauteur, r.Plages), n.Debut) | _ -> None)
                |> List.groupBy fst |> List.filter (fun (_, l) -> l.Length >= 3)
                |> List.collect (fun ((c, _, _), l) -> l |> List.map snd |> List.sort |> List.mapi (fun i t -> (c, t), [| 1.0, 16.0; 0.0, 22.0; 0.75, 22.0; 0.0, 27.0; 1.0, 14.0 |][i % 5]))
                |> Map.ofList
            let ns2 =
                ns |> List.map (fun n ->
                    match dans n with
                    | None -> n
                    | Some(r, temps, tickTemps) ->
                        let ecart = abs (temps - System.Math.Round temps)
                        let surTemps, premier = ecart < 0.15, ecart < 0.15 && int (System.Math.Round temps) = 0
                        let duree = float (n.Fin - n.Debut) / tickTemps
                        let faible = surTemps && not premier && duree <= 1.05
                        if faible then legeres <- legeres + 1
                        let retrait = if premier || duree > 1.05 then 0.0 elif surTemps then r.RetraitFaible else r.RetraitEntre
                        let ligne = max -1.0 (min 1.0 ((float n.Hauteur - hauteurs[(n.Canal, r)]) / 7.0)) * r.Montee
                        // les notes d'un demi-temps ou moins gardent leur longueur : raccourcies, le trait serait troué
                        let fin = if faible && duree > 0.6 then n.Debut + max 1 (int (float (n.Fin - n.Debut) * r.LongueurFaible)) else n.Fin
                        let fin, force =
                            match poids.TryFind(n.Canal, n.Debut) with
                            | Some(p, elan, moyenne, suivante) ->
                                let a = r.ArchetMelodique
                                let tenue = if suivante > 0 && r.Detache < 1.0 then min (float (n.Fin - n.Debut)) (r.Detache * float (suivante - n.Debut)) else float (n.Fin - n.Debut)
                                let longueur = tenue * (1.0 + 0.55 * a * p)
                                (if suivante = 0 then n.Fin else min (suivante - 1) (n.Debut + max 1 (int longueur))), moyenne + (1.0 - 0.7 * a) * (float n.Velocite - moyenne) + a * (13.0 * p + 8.0 * elan - 6.0)
                            | None ->
                                match retours.TryFind(n.Canal, n.Debut) with
                                | Some(longueur, retrait) -> n.Debut + max (int (0.35 * tickTemps)) (int (float (n.Fin - n.Debut) * longueur)), float n.Velocite - retrait
                                | None -> fin, float n.Velocite
                        { n with Fin = fin; Velocite = max 1 (min 127 (int (round (force + r.Niveau + ligne - retrait)))) })
            Midi.piste p.Nom ns2 autres)
    printfn "   bounce: %d light note(s) on weak beats" legeres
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

/// Premier tick d'un passage, et celui où il s'arrête : une attaque juste avant la barre appartient au passage qui commence.
let private bornesPassage (midi: string) (f: Midi.Fichier) (mesures: string) =
    let tol = f.Division / 16
    let start, finish, _, _ = Excerpt.barsSpan midi f mesures
    start - tol, (if finish = Int32.MaxValue then finish else finish - tol)

/// Passages du morceau (leurs mesures) où chaque voix du descriptif a des notes, par nomVoix : la voix solo d'un pupitre ne joue que
/// dans quelques-uns.
let passagesJoues (racine: string) (midi: string) : Map<string, string list> =
    let voix = voixPour racine midi |> List.filter (fun v -> v.Partie.IsNone) |> Array.ofList
    let f = Midi.lire midi |> separerSolos voix midi
    let attaques = f.Pistes |> List.collect (fun p -> fst (Midi.notes p)) |> List.groupBy (fun n -> n.Canal + 1) |> List.map (fun (c, ns) -> c, ns |> List.map (fun n -> n.Debut)) |> Map.ofList
    let passages = passagesDe midi |> List.map (fun (mesures, _) -> mesures, bornesPassage midi f mesures)
    voix |> Array.map (fun v ->
        let siennes = canauxDe v |> List.collect (fun c -> attaques.TryFind c |> Option.defaultValue [])
        nomVoix v, passages |> List.filter (fun (_, (a, b)) -> siennes |> List.exists (fun t -> t >= a && t < b)) |> List.map fst) |> Map.ofArray

/// Passages réglés à part (Instrumentation.Partie) : les notes qui commencent dans leurs mesures passent au canal de leur voix, qui
/// a son son, son volume et ses intentions ; les contrôleurs et le pitch bend de la voix d'origine y sont recopiés tout le long, pour
/// que les deux canaux soient dans le même état. Une attaque juste avant la barre appartient au passage qui commence (comme
/// Excerpt.cut). À appeler juste après separerSolos, sur le fichier entier.
let private separerParties (voix: Voix[]) (midi: string) (f: Midi.Fichier) : Midi.Fichier =
    let parties = voix |> Array.choose (fun v -> v.Partie |> Option.map (fun p -> v, p)) |> List.ofArray
    if parties.IsEmpty then f else
    // canal d'origine (0-15) -> début, fin, canal du passage
    let plages =
        parties |> List.collect (fun (v, p) ->
            let debut, fin = bornesPassage midi f p.Mesures
            let origine = voix |> Array.find (fun w -> w.Canal = p.Voix && w.Partie.IsNone)
            canauxDe origine |> List.map (fun c -> c - 1, (debut, fin, v.Canal - 1)))
    let copies = plages |> List.map (fun (c, (_, _, d)) -> c, d) |> List.distinct
    let mutable deplacees = 0
    let pistes =
        f.Pistes |> List.map (fun p ->
            let ns, autres = Midi.notes p
            let ns2 =
                ns |> List.map (fun n ->
                    match plages |> List.tryFind (fun (c, (a, b, _)) -> c = n.Canal && n.Debut >= a && n.Debut < b) with
                    | Some(_, (_, _, d)) ->
                        deplacees <- deplacees + 1
                        { n with Canal = d }
                    | None -> n)
            let doubles =
                autres |> List.collect (fun h ->
                    match h.Ev with
                    | Midi.Canal(s, d) -> copies |> List.filter (fun (c, _) -> c = (s &&& 0x0F)) |> List.map (fun (_, k) -> { h with Ev = Midi.Canal((s &&& 0xF0) ||| k, d) })
                    | _ -> [])
            if ns2 = ns && doubles.IsEmpty then p else Midi.piste p.Nom ns2 (autres @ doubles |> List.sortBy (fun h -> h.Tick)))
    for (v, p) in parties do printfn "   bars %s of %s: %s, on channel %d" p.Mesures (voix |> Array.find (fun w -> w.Canal = p.Voix && w.Partie.IsNone)).Nom v.Son v.Canal
    printfn "   %d note(s) in passages of their own" deplacees
    { f with Pistes = pistes }

/// Place des voix de gauche à droite : contrôleur 10 au début du fichier, lu par sfizz (panoramique à puissance constante) et par les
/// soundfonts ; pour un plugin, Pd en fait une balance.
/// Toujours écrit, même au centre : le lecteur garde les contrôleurs du morceau précédent.
let private placer (voix: Voix[]) (f: Midi.Fichier) : Midi.Fichier =
    let places = voix |> Array.collect (fun v -> canauxDe v |> List.map (fun c -> c - 1, v.Place) |> Array.ofList) |> Map.ofArray
    let pistes =
        f.Pistes |> List.map (fun p ->
            let canaux = Midi.notes p |> fst |> List.map (fun n -> n.Canal) |> List.distinct |> List.filter places.ContainsKey
            let controles = canaux |> List.map (fun c -> { Midi.Tick = 0; Midi.Ev = Midi.Canal(0xB0 ||| c, [| 10uy; byte (controleurPlace places[c]) |]) })
            { p with Evenements = controles @ p.Evenements })
    { f with Pistes = pistes }

/// Notes rapides sur une prise fixe (`steady_below_ms` d'une voix) : le contrôleur 25 passe à 127 avant une note suivie de plus près que
/// ce seuil (ou la dernière, courte, d'un trait), et à 0 avant les autres : la note longue où le trait arrive garde son attaque. Entre 0,13 s et le seuil, il
/// vaut 90 : un soliste d'une seule prise par note (bank/sfzsingle.fsx) y joue l'archet tenu, le spiccato s'éteint avant. Toujours écrit à 0 au début : le lecteur garde les contrôleurs du morceau
/// précédent. Le tiré et le poussé suivent la mesure : appui sur le temps, un peu sur sa moitié, les autres doubles plus légères ; compté
/// depuis le début d'une série, l'appui tombait à côté du temps. À appeler après jouerEnsemble, qui déplace les attaques.
let private fixerPrises (voix: Voix[]) (f: Midi.Fichier) : Midi.Fichier =
    let seuils = voix |> Array.filter (fun v -> v.Rendu.Sfz <> "") |> Array.collect (fun v -> canauxDe v |> List.map (fun c -> c - 1, (if v.Rendu.PriseFixe > 0.0 then v.Rendu.PriseFixe else v.Rendu.Rapide) / 1000.0) |> Array.ofList) |> Map.ofArray
    // seuil du son (fast_below_ms) : la prise change, pas les appuis
    let sansAppui = voix |> Array.filter (fun v -> v.Rendu.PriseFixe <= 0.0) |> Array.collect (fun v -> canauxDe v |> List.map (fun c -> c - 1) |> Array.ofList) |> Set.ofArray
    if seuils.IsEmpty then f else
    let secondes = Midi.secondes f.Division (Midi.carteTempo f)
    let sigs = Midi.signatures f
    /// Coup sec d'une note posée (`pedal_strokes`) : rebondir l'a raccourcie, elle prend la prise courte.
    let sec c t (duree: float) =
        duree < 0.16 && voix |> Array.exists (fun v -> List.contains (c + 1) (canauxDe v) && v.Rendu.Rebonds |> List.exists (fun r -> r.CoupsPedale && (let m, _, _, _ = Midi.position f.Division sigs (t + f.Division / 96) in r.Plages |> List.exists (fun (a, b) -> m >= a && m <= b))))
    let mutable fixes = 0
    let pistes =
        f.Pistes |> List.map (fun p ->
            let ns, autres = Midi.notes p
            let vives = Collections.Generic.HashSet<int * int>()
            let ajouts =
                ns |> List.map (fun n -> n.Canal) |> List.distinct |> List.filter seuils.ContainsKey
                |> List.collect (fun c ->
                    let poser tick v = { Midi.Tick = max 0 tick; Midi.Ev = Midi.Canal(0xB0 ||| c, [| 25uy; v |]) }
                    let siennes = ns |> List.filter (fun n -> n.Canal = c)
                    let debuts = siennes |> List.map (fun n -> n.Debut) |> List.distinct |> List.sort |> Array.ofList
                    let durees = siennes |> List.groupBy (fun n -> n.Debut) |> List.map (fun (t, l) -> t, l |> List.map (fun n -> secondes n.Fin - secondes n.Debut) |> List.max) |> Map.ofList
                    let liaisons = autres |> List.choose (fun h -> match h.Ev with Midi.Canal(s, d) when s = (0xB0 ||| c) && d[0] = 20uy -> Some(h.Tick, d[1]) | _ -> None) |> List.sortBy fst |> Array.ofList
                    let liee t = match liaisons |> Array.tryFindBack (fun (u, _) -> u <= t) with Some(_, v) -> v > 31uy | None -> false
                    let ecart i j = if i < 0 || j >= debuts.Length then infinity else secondes debuts[j] - secondes debuts[i]
                    /// Médiane des écarts rapides autour de la note : un trait garde le même coup d'archet malgré les petits décalages.
                    let allure i = match [ for k in i - 2 .. i + 2 do if ecart k (k + 1) < seuils[c] then ecart k (k + 1) ] |> List.sort with [] -> durees[debuts[i]] | l -> l[l.Length / 2]
                    let mutable courant = 0uy
                    [ yield poser 0 0uy
                      for i in 0 .. debuts.Length - 1 do
                          let rapide = ecart i (i + 1) < seuils[c] || (ecart (i - 1) i < seuils[c] && durees[debuts[i]] < seuils[c])
                          if rapide then
                              fixes <- fixes + 1
                              if not (liee debuts[i]) && not (sansAppui.Contains c) then vives.Add((c, debuts[i])) |> ignore   // sous une liaison, pas de coup d'archet à appuyer
                          let valeur = if ecart i (i + 1) >= seuils[c] && sec c debuts[i] durees[debuts[i]] then 127uy elif not rapide then 0uy elif allure i < 0.129 then 127uy else 90uy
                          if valeur <> courant then
                              courant <- valeur
                              yield poser (max 1 (debuts[i] - 1)) valeur ])
            if vives.Count = 0 then { p with Evenements = ajouts @ p.Evenements |> List.sortBy (fun h -> h.Tick) }
            else
                /// Double croche la plus proche dans le temps (noire) : 0 sur le temps, 2 à sa moitié.
                let appui (tick: int) = match int (round (float tick * 4.0 / float f.Division)) % 4 with 0 -> 5 | 2 -> 1 | _ -> -3
                let ns = ns |> List.map (fun n -> if vives.Contains((n.Canal, n.Debut)) then { n with Velocite = max 1 (min 127 (n.Velocite + appui n.Debut)) } else n)
                Midi.piste p.Nom ns (ajouts @ autres |> List.sortBy (fun h -> h.Tick)))
    if fixes > 0 then printfn "   %d fast note(s) on a steady take" fixes
    { f with Pistes = pistes }

/// Règle de l'hélicoptère : un pupitre qui alterne deux hauteurs en triples (au moins huit notes à moins de 0,13 s) ne se joue pas note à note.
/// Collées, elles fondent en nappe ; séparées par des silences réguliers, tout l'orchestre hache le son dix fois par seconde. Les deux hauteurs
/// tremblent ensemble (`written_tremolo`). Signale les passages qui ne le font pas encore, sans rien changer : c'est un choix d'écoute.
let private signalerAlternances (voix: Voix[]) (f: Midi.Fichier) : Midi.Fichier =
    let secondes = Midi.secondes f.Division (Midi.carteTempo f)
    let sigs = Midi.signatures f
    let mesure t = let m, _, _, _ = Midi.position f.Division sigs (t + f.Division / 96) in m
    let notes = f.Pistes |> List.collect (Midi.notes >> fst)
    for v in voix |> Array.filter (fun v -> v.Rendu.Tremolo > 0.0 && v.Rendu.Battement.IsNone) do
        let mesures =
            canauxDe v |> List.collect (fun c ->
                let l = notes |> List.filter (fun n -> n.Canal = c - 1) |> List.sortBy (fun n -> n.Debut) |> Array.ofList
                let suit i = i + 1 < l.Length && l[i + 1].Debut > l[i].Debut && l[i + 1].Hauteur <> l[i].Hauteur && secondes l[i + 1].Debut - secondes l[i].Debut < 0.13
                let trouvees = ResizeArray<int>()
                let mutable i = 0
                while i < l.Length do
                    let mutable j = i
                    while suit j && (j = i || l[j + 1].Hauteur = l[j - 1].Hauteur) do j <- j + 1
                    if j - i >= 7 then trouvees.AddRange [ mesure l[i].Debut .. mesure l[j].Debut ]
                    i <- max (i + 1) j
                List.ofSeq trouvees)
            |> List.distinct |> List.sort
        if not mesures.IsEmpty then
            printfn "   %s: fast two-note alternation, bars %s: consider written_tremolo" v.Nom (mesures |> List.map string |> String.concat " ")
    f

/// Bariolage (`string_ring` d'une voix) : un trait qui alterne entre deux cordes. Coupée net à chaque note, l'alternance sonne détachée et
/// mécanique ; sur l'instrument, l'archet quitte la corde mais elle sonne encore. Dans une série d'au moins seize notes détachées,
/// régulières et rapides (moins de 0,2 s), qui alternent à une tierce majeure au moins et reviennent plus près de l'avant-dernière que
/// de la précédente, chaque note tient au-delà de la suivante, sans atteindre le retour de sa corde. À appeler après fixerPrises.
let private resonnerCordes (voix: Voix[]) (f: Midi.Fichier) : Midi.Fichier =
    let parts = voix |> Array.filter (fun v -> v.Rendu.Cordes > 0.0) |> Array.collect (fun v -> canauxDe v |> List.map (fun c -> c - 1, v.Rendu.Cordes) |> Array.ofList) |> Map.ofArray
    if parts.IsEmpty then f else
    let carte = Midi.carteTempo f
    let secondes = Midi.secondes f.Division carte
    let marge = max 1 (f.Division / 24)
    let mutable n = 0
    let pistes =
        f.Pistes |> List.map (fun p ->
            let ns, autres = Midi.notes p
            let canaux = ns |> List.map (fun n -> n.Canal) |> List.distinct |> List.filter parts.ContainsKey
            if canaux.IsEmpty then p else
            let fins = Collections.Generic.Dictionary<int * int * int, int>()
            for c in canaux do
                let l = ns |> List.filter (fun n -> n.Canal = c) |> List.sortBy (fun n -> n.Debut) |> Array.ofList
                let liaisons = autres |> List.choose (fun h -> match h.Ev with Midi.Canal(s, d) when s = (0xB0 ||| c) && d[0] = 20uy -> Some(h.Tick, d[1]) | _ -> None) |> List.sortBy fst |> Array.ofList
                let liee t = match liaisons |> Array.tryFindBack (fun (u, _) -> u <= t) with Some(_, v) -> v > 31uy | None -> false
                let alterne i =
                    i + 2 < l.Length
                    && (let a, b, d = l[i], l[i + 1], l[i + 2]
                        let saut = abs (b.Hauteur - a.Hauteur)
                        secondes b.Debut - secondes a.Debut < 0.2 && secondes d.Debut - secondes b.Debut < 0.2 && a.Debut < b.Debut && b.Debut < d.Debut
                        && saut >= 4 && abs (d.Hauteur - a.Hauteur) < saut && not (liee b.Debut) && not (liee a.Debut))
                let mutable i = 0
                while i < l.Length do
                    let mutable j = i
                    while alterne j do j <- j + 1
                    if j - i >= 14 then
                        for k in i .. j - 1 do
                            let suivante, retour = l[k + 1].Debut, l[k + 2].Debut
                            let fin = min (suivante + int (parts[c] * float (retour - suivante))) (retour - marge)
                            if fin > l[k].Fin then
                                fins[(c, l[k].Debut, l[k].Hauteur)] <- fin
                                n <- n + 1
                    i <- max (i + 1) j
            if fins.Count = 0 then p
            else Midi.piste p.Nom (ns |> List.map (fun n -> match fins.TryGetValue((n.Canal, n.Debut, n.Hauteur)) with | true, x -> { n with Fin = x } | _ -> n)) autres)
    if n > 0 then printfn "   %d note(s) ringing on their string" n
    { f with Pistes = pistes }

/// Trémolos des sons qui en ont un d'enregistré (tremolo_below_ms dans le catalogue) : une série d'au moins quatre notes de même
/// hauteur, plus rapprochées que ce seuil, devient une seule note tenue à leur vélocité moyenne, et le contrôleur 21 passe à 127
/// avant elle, à 0 avant la suivante. Une dernière note longue reste à part : c'est l'arrivée. À appeler avant jouerEnsemble.
let private regrouperTremolos (voix: Voix[]) (f: Midi.Fichier) : Midi.Fichier =
    let seuils = voix |> Array.filter (fun v -> v.Rendu.Tremolo > 0.0) |> Array.collect (fun v -> canauxDe v |> List.map (fun c -> c - 1, v.Rendu.Tremolo / 1000.0) |> Array.ofList) |> Map.ofArray
    if seuils.IsEmpty then f else
    let secondes = Midi.secondes f.Division (Midi.carteTempo f)
    let sigs = Midi.signatures f
    let mesure t = let m, _, _, _ = Midi.position f.Division sigs (t + f.Division / 96) in m
    let mutable series, regroupees, coups = 0, 0, 0
    let pistes =
        f.Pistes |> List.map (fun p ->
            let ns, autres = Midi.notes p
            let canaux = ns |> List.map (fun n -> n.Canal) |> List.distinct |> List.filter seuils.ContainsKey
            if canaux.IsEmpty then p else
            let mutable ns2, controles = ns, []
            for c in canaux do
                let seuil = seuils[c]
                let retrait = voix |> Array.tryFind (fun v -> List.contains (c + 1) (canauxDe v)) |> Option.map (fun v -> v.Rendu.RetraitTremolo) |> Option.defaultValue 0
                let retraitFin = voix |> Array.tryFind (fun v -> List.contains (c + 1) (canauxDe v)) |> Option.map (fun v -> v.Rendu.RetraitArrivee) |> Option.defaultValue 0
                let saut = voix |> Array.tryFind (fun v -> List.contains (c + 1) (canauxDe v)) |> Option.map (fun v -> v.Rendu.SautTremolo) |> Option.defaultValue 0.0
                let separes = voix |> Array.tryFind (fun v -> List.contains (c + 1) (canauxDe v)) |> Option.map (fun v -> v.Rendu.CoupsSepares) |> Option.defaultValue []
                let siennes, reste = ns2 |> List.partition (fun n -> n.Canal = c)
                let l = siennes |> List.sortBy (fun n -> n.Debut) |> Array.ofList
                let sortie = ResizeArray<Midi.Note>()
                let mutable i, tremble = 0, false
                if saut > 0.0 then controles <- { Midi.Tick = 0; Midi.Ev = Midi.Canal(0xB0 ||| c, [| 26uy; byte (round (127.0 * saut / 500.0)) |]) } :: controles   // départ après l'accent
                let passer oui (n: Midi.Note) =
                    if tremble <> oui then
                        tremble <- oui
                        controles <- { Midi.Tick = max 0 (n.Debut - 1); Midi.Ev = Midi.Canal(0xB0 ||| c, [| 21uy; (if oui then 127uy else 0uy) |]) } :: controles
                while i < l.Length do
                    let mutable j = i
                    while j + 1 < l.Length && l[j + 1].Hauteur = l[i].Hauteur && l[j + 1].Debut > l[j].Debut && secondes l[j + 1].Debut - secondes l[j].Debut < seuil do j <- j + 1
                    if j > i && secondes l[j].Fin - secondes l[j].Debut >= seuil then j <- j - 1
                    if j - i >= 3 && (let m = mesure l[i].Debut in separes |> List.exists (fun (a, b) -> m >= a && m <= b)) then
                        // stroke_bars : de vrais coups d'archet, du léger au plein (-14 à 0)
                        passer false l[i]
                        for k in i .. j do
                            sortie.Add { l[k] with Velocite = max 1 (l[k].Velocite - 14 * (j - k) / (j - i)) }
                            coups <- coups + 1
                        i <- j + 1
                    elif j - i >= 3 then
                        // la note qui lance le trémolo (tremolo_lead_drop) : son coup d'archet ne doit pas l'écraser
                        if retrait > 0 && not tremble && i > 0 && l[i - 1].Hauteur = l[i].Hauteur && secondes l[i].Debut - secondes l[i - 1].Debut < 0.3 then
                            sortie[sortie.Count - 1] <- { l[i - 1] with Velocite = max 1 (l[i - 1].Velocite - retrait) }
                        passer true l[i]
                        let m = mesure l[i].Debut
                        let baisse =
                            voix |> Array.tryFind (fun v -> List.contains (c + 1) (canauxDe v))
                            |> Option.bind (fun v -> v.Rendu.Rebonds |> List.tryFind (fun r -> r.Plages |> List.exists (fun (a, b) -> m >= a && m <= b)))
                            |> Option.map (fun r -> r.BaisseTremolo) |> Option.defaultValue 0.0
                        sortie.Add { l[i] with Fin = l[j].Fin; Velocite = max 1 (int (round ((l[i .. j] |> Array.averageBy (fun n -> float n.Velocite)) - baisse))) }
                        series <- series + 1
                        regroupees <- regroupees + j - i + 1
                        i <- j + 1
                    else
                        // la note qui termine le trémolo (tremolo_end_drop)
                        let arrivee = retraitFin > 0 && tremble && sortie.Count > 0 && l[i].Hauteur = l[i - 1].Hauteur && secondes l[i].Debut - secondes l[i - 1].Debut < seuil * 1.5
                        passer false l[i]
                        sortie.Add(if arrivee then { l[i] with Velocite = max 1 (l[i].Velocite - retraitFin) } else l[i])
                        i <- i + 1
                ns2 <- reste @ List.ofSeq sortie
            Midi.piste p.Nom ns2 (List.rev controles @ autres))
    if coups > 0 then printfn "   %d repeated note(s) kept as separate strokes" coups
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
                let rapide = voix |> Array.tryFind (fun v -> List.contains (c + 1) (canauxDe v)) |> Option.map (fun v -> v.Rendu.PriseFixe / 1000.0) |> Option.defaultValue 0.0
                let resonance = voix |> Array.tryFind (fun v -> List.contains (c + 1) (canauxDe v)) |> Option.map (fun v -> v.Rendu.Reprise) |> Option.defaultValue 0.0
                let vive = voix |> Array.tryFind (fun v -> List.contains (c + 1) (canauxDe v)) |> Option.map (fun v -> v.Rendu.RepriseVive) |> Option.defaultValue 0.0
                // part de silence propre à certaines mesures (fast_repeat_gap d'un bounce)
                let locales = voix |> Array.tryFind (fun v -> List.contains (c + 1) (canauxDe v)) |> Option.map (fun v -> v.Rendu.Rebonds |> List.filter (fun r -> r.RepriseVive.IsSome)) |> Option.defaultValue []
                let sigsLocales = Midi.signatures f
                let viveDe (n: Midi.Note) =
                    if locales.IsEmpty then vive, 1.0 else
                    let m, _, _, _ = Midi.position f.Division sigsLocales (n.Debut + f.Division / 96)
                    match locales |> List.tryFind (fun r -> r.Plages |> List.exists (fun (a, b) -> m >= a && m <= b)) with
                    | Some r -> r.RepriseVive.Value, 0.5   // relâchement moins sec
                    | None -> vive, 1.0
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
                        // l'attaque suivante, et dans un accord la note de même hauteur : sinon une seule des deux cordes était séparée
                        let suivante = siennes |> Seq.skip (i + 1) |> Seq.tryFind (fun m -> m.Debut > n.Debut)
                        let rejouee = suivante |> Option.bind (fun s -> siennes |> Seq.skip (i + 1) |> Seq.takeWhile (fun m -> m.Debut <= s.Debut + f.Division / 64) |> Seq.tryFind (fun m -> m.Debut > n.Debut && m.Hauteur = n.Hauteur))
                        match rejouee with
                        | Some m when silence > 0.0 && secondes m.Debut - secondes n.Fin < silence / 1000.0 ->
                            let ecart = secondes m.Debut - secondes n.Debut
                            // notes rapides (steady_below_ms) : à peine détachées et sans relâchement court, sinon on entend un trou entre deux doubles croches
                            let vite = ecart < rapide
                            let vive, sec = viveDe n
                            // croches de basse (repeat_ring) : la corde sonne encore quand l'archet revient, silence et relâchement moins secs
                            let coupe = if not vite && ecart < 0.3 then 1.0 - resonance else 1.0
                            let fin = max (n.Debut + 1) (tickA (secondes m.Debut - (if vite && vive > 0.0 then vive * ecart else coupe * min (silence / 1000.0) ((if vite then 0.08 else 0.4) * ecart))))
                            if fin >= n.Fin then n
                            else
                                reprises <- reprises + 1
                                if not vite || vive > 0.0 then
                                    controles.Add { Midi.Tick = max 0 (fin - 1); Midi.Ev = Midi.Canal(0xB0 ||| c, [| 68uy; byte (round (127.0 * coupe * (if vite then sec else 1.0))) |]) }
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

/// Permet à la vue d'ouvrir la partition d'un morceau de cette banque sans le jouer (?read=<fichier>).
let lirePartitions (racine: string) =
    View.lister <- fun () -> Banque.Doctor.ranger (Banque.Doctor.mouvementsDe racine)
    View.chercher <- fun fichier ->
        Banque.Doctor.mouvementsDe racine
        |> List.tryFind (fun m -> Path.GetFileName m.Mid = fichier)
        |> Option.map (fun m -> scoreFsx, outilsGravure, m.Mid)

/// La partition de ce mouvement (son MIDI de partition) est-elle déjà gravée ?
let estGrave (partition: string) = View.estGrave scoreFsx outilsGravure partition

/// Copie la gravure d'un mouvement dans un dossier, pour un serveur qui ne grave pas (bank scores).
let exporterPartition graverSiManquante cible (partition: string) =
    View.exporter scoreFsx outilsGravure graverSiManquante cible partition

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
    /// Aller à cet instant du morceau (tick), au début de la prochaine mesure : l'autre platine prend le relais
    | Aller of int
    /// Continuer le morceau avec ces sons (nomVoix → son, à la place du descriptif), à une mesure à venir, de la même façon
    /// et ce mixage. La mesure : pas avant celle-ci ; 0 : dès que possible.
    | Changer of Map<string, string> * Map<string, Dosage> * int
    /// Ces sons seront bientôt demandés (Changer) pour ce morceau : leurs plugins s'ouvrent d'avance sur la platine au repos. None : ils ne le seront plus.
    | Prevoir of Map<string, string> option
    /// Mixage des voix (nomVoix → écarts) dans ce fichier joué, tout de suite ; un autre morceau les ignore
    | Doser of string * Map<string, Dosage>
    /// Les courbes de ce fichier joué (Curves.fs) deviennent celles-ci, sauf le tempo, fixé au départ du morceau
    | Courber of string * Curves.Automation option
    /// N'entendre que cette voix (nomVoix) de ce fichier joué, avec ses passages réglés à part ; "" : toutes. Pour l'écoute seulement.
    | Isoler of string * string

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

/// Boîtes VST du lecteur (pd/lecteur.pd, le même nombre) : autant d’emplacements par platine, où s'ouvrent les plugins du morceau, quel que soit leur nombre au
/// catalogue. Un piano est commun aux voix qui le jouent (ses deux mains) ; un synthé a ses réglages (et le Moog une seule note à la fois),
/// donc chaque voix a le sien. Un plugin garde sa boîte d'un morceau à l'autre, et d'un runAvec à l'autre, jusqu'à ce qu'un autre en ait besoin.
type private Boite = { Plugin: string; Preset: string; Voix: string }   // Voix : "" si le plugin est commun
let private nombreBoites = 16
let private boites : Boite option [][] = Array.init 2 (fun _ -> Array.create nombreBoites None)   // par platine
let private derniersUsages : int64 [][] = Array.init 2 (fun _ -> Array.zeroCreate nombreBoites)
let mutable private usages = 0L
/// La platine qui reçoit les commandes, comme dans stream.pd ; l'autre se prépare par /lecteur/prepare.
let mutable private cote = 0
let private changerDePlatine (pd: Sender) =
    cote <- 1 - cote
    pd.Send("/lecteur/deck", [])
/// Plugins ouverts au lancement (longs à préparer) : les derniers à céder leur boîte.
let mutable private gardes: Set<string> = Set.empty
let private boiteVoulue (v: Voix) =
    let nom = nomVoix v
    { Plugin = v.Rendu.Vst; Preset = v.Rendu.Preset
      Voix = (if not (estSynthe v.Rendu) then "" elif estPartie nom then pisteDePartie nom else nom) }

/// Ce qui relie une lecture à la séance. Annoncer : ce morceau se prépare ; Pret : ses sons sont chargés ;
/// Place : où il doit en être à cet instant (UTC). Sons : les sons choisis pour cette lecture à la place de ceux du
/// descriptif (nomVoix → son), demandés une fois, avant tout calcul : le jeu est fait pour eux comme à tout départ.
type Seance =
    { /// L'autre platine vient de prendre le relais en plein morceau (Aller, Changer) : les sons entendus à présent
      Relais: Map<string, string> -> unit
      /// Demandé avant chaque mouvement : une partition à jouer d'abord, en plus de la suite (playlist) ; None : la suite.
      Inserer: unit -> string option
      /// Ce qui devrait se jouer ensuite (fichier et sons choisis), sans rien retirer des files : ses plugins s'ouvrent d'avance.
      /// None : la suite de la liste.
      Ensuite: unit -> (string * Map<string, string>) option
      /// Demandé avant chaque partition de la suite : vrai pour la passer (mise de côté depuis que la liste est faite).
      Ecarter: string -> bool
      Sons: string -> Map<string, string>
      /// Mixage des voix (nomVoix → écarts), demandé avec les sons
      Dosages: string -> Map<string, Dosage>
      /// Ses courbes au fil des mesures (Curves.fs). Les sons qui changent en route passent par Changer.
      Curves: string -> Curves.Automation option
      /// La seule voix à entendre (nomVoix) ; "" : toutes
      Seule: string -> string
      /// Vitesse au départ de cette partition, en % ; None : celle de l'option --speed
      Vitesse: string -> int option
      /// Les mesures à jouer (« 76-81 ») de cette partition ; "" : tout
      Bornes: string -> string
      Annoncer: string -> unit
      /// Faux : ses sons ont changé depuis qu'on les a demandés ; le lecteur le prépare de nouveau, sur la même platine, encore muette.
      Pret: string -> bool
      Place: string -> DateTime -> Place
      /// Volume d'ensemble de cette partition, en dB, d'après la signature de la version (signatureDe)
      Gain: string -> string -> float
      /// Au départ d'un morceau joué depuis son début (partition, signature) : le fichier WAV où Pd écrit cette platine, "" : aucun
      Record: string -> string -> string }

/// Ce qui change le niveau d'une version, en une empreinte : notes, voix et leurs sons, presets, mixage, salle.
let private signatureDe (racine: string) (midi: string) (voix: Voix[]) (dosages: Map<string, Dosage>) (courbes: Curves.Automation option) (salle: string) =
    use h = Security.Cryptography.IncrementalHash.CreateHash Security.Cryptography.HashAlgorithmName.SHA256
    h.AppendData(File.ReadAllBytes midi)
    // sans écho, l'empreinte reste celle d'avant l'écho : les volumes déjà mesurés servent encore
    let version = Text.Json.JsonSerializer.Serialize((voix, dosages, salle)).Replace(",\"Echo\":0", "").Replace(",\"EchoType\":0", "").Replace(",\"EchoType\":null", "")
                    .Replace(",\"EchoTime\":\"" + dureeEchoDefaut + "\"", "").Replace(",\"EchoTime\":null", "")
                    .Replace(sprintf ",\"EchoFeedback\":%d" echoFeedbackDefaut, "").Replace(",\"EchoFeedback\":null", "")
                    .Replace(sprintf ",\"EchoMix\":%d" echoMixDefaut, "").Replace(",\"EchoMix\":null", "")
    h.AppendData(Text.Encoding.UTF8.GetBytes version)
    // sans courbe de synthé, l'empreinte reste celle d'avant elles
    if courbes.IsSome then h.AppendData(Text.Encoding.UTF8.GetBytes(Text.Json.JsonSerializer.Serialize(courbes.Value).Replace(",\"Tone\":{}", "")))
    for v in voix do
        let preset = Path.Combine(racine, v.Rendu.Preset)
        if v.Rendu.Vst <> "" && File.Exists preset then h.AppendData(File.ReadAllBytes preset)
    Convert.ToHexString(h.GetHashAndReset()).Substring(0, 24)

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

/// Le filtre des synthés suit leurs notes longues (SynthTone.respirer). En dernier : les notes ont alors leur durée et leur force jouées.
let private respirerSynthes (voix: Voix[]) (chemin: string) =
    let canaux = voix |> Array.filter (fun v -> SynthTone.monophonique v.Rendu) |> Array.collect (fun v -> canauxDe v |> List.map (fun c -> c - 1) |> Array.ofList) |> Set.ofArray
    if canaux.IsEmpty then chemin else
    let sortie = Path.Combine(Path.GetTempPath(), sprintf "bank-render-%s.mid" (Guid.NewGuid().ToString "N"))
    Midi.ecrire sortie (SynthTone.respirer canaux (Midi.lire chemin))
    sortie

/// Donne à chaque plugin de ces voix une boîte de cette platine. Au-delà de nombreBoites à la fois, le reste joue dans la dernière boîte.
let private attribuerBoites (cote: int) (voix: Voix[]) =
    let boites, derniersUsages = boites[cote], derniersUsages[cote]
    let voulus = voix |> Array.filter (fun v -> v.Rendu.Vst <> "") |> Array.map boiteVoulue |> Array.distinct
    for p in voulus do
        if not (Array.contains (Some p) boites) then
            let libre (o: Boite) = not (Array.contains o voulus)
            // le même plugin déjà ouvert (seul son préréglage change), puis une boîte vide, puis celle qui n'a pas servi depuis le plus longtemps
            let ancienne () =
                [ 0 .. boites.Length - 1 ] |> List.filter (fun i -> boites[i] |> Option.forall libre)
                |> List.sortBy (fun i -> boites[i] |> Option.exists (fun o -> gardes.Contains o.Plugin), derniersUsages[i]) |> List.tryHead
            let place =
                boites |> Array.tryFindIndex (function Some o -> o.Plugin = p.Plugin && libre o | None -> false)
                |> Option.orElse (boites |> Array.tryFindIndex Option.isNone)
                |> Option.orElseWith ancienne
            match place with
            | Some i -> boites[i] <- Some p
            | None -> eprintfn "   %s: the player has %d plugin boxes, all taken in this piece; this voice shares the last one" p.Plugin boites.Length
    usages <- usages + 1L
    boites |> Array.iteri (fun i o -> if o |> Option.exists (fun o -> Array.contains o voulus) then derniersUsages[i] <- usages)
let private boiteSur (cote: int) (v: Voix) = (boites[cote] |> Array.tryFindIndex ((=) (Some(boiteVoulue v))) |> Option.defaultValue (boites[cote].Length - 1)) + 1
/// Sur la platine qui reçoit les commandes.
let private boiteDe (v: Voix) = boiteSur cote v
/// Une fois ouvert, un instrument échantillonné charge encore ses sons (Ravel : 3 s mesurées) ; un synthé sonne en 0,4 s au plus (mesuré).
let private delaiPlugin (v: Voix) = if estSynthe v.Rendu then 500 else 4000
/// Ouvre les plugins de ces voix sur la platine au repos, sans rien changer à celle qui joue. Un plugin déjà ouvert ne se rouvre pas.
let private preparerPlugins (pd: Sender) (voix: Voix[]) =
    let repos = 1 - cote
    attribuerBoites repos voix
    for v in voix |> Array.distinctBy (boiteSur repos) do pd.Send("/lecteur/prepare", [ I(boiteSur repos v); S(cheminPlugin v.Rendu.Vst); I(delaiPlugin v) ])

/// Erreur qui arrête la lecture, avec le code de sortie de bank play.
exception ErreurLecture of message: string * code: int

/// Limiteur de sortie, coupé depuis le dock (osc/src/Limiter.fs) : le ratio devient 1, sans toucher aux réglages de bank play.
let mutable limiteur = true
let compressionSortie (seuil: int) (ratio: int) = [ I seuil; I (if limiteur then ratio else 1) ]

/// Mesure de pd/dsp.load.pd, une par seconde pendant qu'on joue : charge du calcul du son en %, retard sur le temps réel en ms.
let mutable surCharge: float -> float -> unit = fun _ _ -> ()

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
    let aJouer (partition: string) =
        let mid = Banque.Lieux.actuel racine partition
        let j = Path.ChangeExtension(mid, ".played.mid")
        if not brut && not (mid.EndsWith ".played.mid") && File.Exists j then j else mid
    let midis = partitions |> List.map aJouer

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

    // Retour de Pd : /lecteur/pret, /lecteur/fin…, sans argument ; /sortie/load finit par trois flottants (charge, pire bloc, retard).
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
    let pluginsPrets = new Threading.AutoResetEvent(false)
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
                    if adresse = "/lecteur/plugins.ready" then pluginsPrets.Set() |> ignore
                    if adresse = "/lecteur/demarre" then pdRelance.Set() |> ignore
                    if adresse = "/sortie/load" && paquet.Length >= 36 then
                        let nombre k = float (Buffers.Binary.BinaryPrimitives.ReadSingleBigEndian(ReadOnlySpan(paquet, paquet.Length - 12 + 4 * k, 4)))
                        surCharge (nombre 0) (nombre 2)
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
    let envoyerCompression () = pd.Send("/sortie/compression", compressionSortie seuil ratio)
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

    /// Combien le filtre du synthé s'ouvre pendant ses notes longues (0 : Pd n'y touche pas).
    let envoyerMouvement (v: Voix) (tone: Tone option) =
        if SynthTone.monophonique v.Rendu then
            SynthTone.mouvement v.Rendu.Vst (Path.Combine(racine, v.Rendu.Preset)) (defaultArg tone toneNeutre)
            |> Option.iter (fun (numero, position, ampleur) -> pd.Send("/lecteur/vstmouvement", [ I(boiteDe v); I numero; F(float32 position); F(float32 ampleur) ]))
    /// Préréglage d'un plugin, avec les réglages de son de la voix.
    let envoyerPreset (v: Voix) (tone: Tone option) =
        let preset = Path.Combine(racine, v.Rendu.Preset)
        if File.Exists preset then
            pd.Send("/lecteur/vstpreset", [ I(boiteDe v); S(if SynthTone.supporte v.Rendu then SynthTone.preset v.Rendu.Vst preset tone else preset) ])
            envoyerMouvement v tone
    /// Change les réglages de son pendant la lecture : par les boutons si c'est possible, la note tenue continue.
    let changerDeSon (v: Voix) (avant: Tone option) (apres: Tone option) =
        let preset = Path.Combine(racine, v.Rendu.Preset)
        match (if SynthTone.supporte v.Rendu then SynthTone.gestes v.Rendu.Vst preset avant apres else None) with
        | Some gestes ->
            for numero, position in gestes do pd.Send("/lecteur/vstparam", [ I(boiteDe v); I numero; F(float32 position) ])
            let ampleur (t: Tone option) = t |> Option.map (fun t -> t.Movement) |> Option.defaultValue 0
            if ampleur avant > 0 || ampleur apres > 0 then envoyerMouvement v apres
            // arrêté au milieu d'une note : le filtre revient où le preset le met
            if ampleur avant > 0 && ampleur apres = 0 then
                SynthTone.mouvement v.Rendu.Vst preset (defaultArg apres toneNeutre)
                |> Option.iter (fun (numero, position, _) -> pd.Send("/lecteur/vstparam", [ I(boiteDe v); I numero; F(float32 position) ]))
        | None -> envoyerPreset v apres
    /// Ouvre le plugin dans sa boîte (sans effet s'il y est déjà), avec son préréglage.
    let ouvrirPlugin (v: Voix) (tone: Tone option) =
        pd.Send("/lecteur/plugin", [ I(boiteDe v); S(cheminPlugin v.Rendu.Vst); I(delaiPlugin v) ])
        envoyerPreset v tone

    let replis = lireReplis racine
    /// Sur un poste qui ne tient pas tous les synthés du morceau, les moins en vue jouent leur remplaçant.
    let limiter (midi: string) (sons: Map<string, string>) =
        let permis = limiterSynthes limiteSynthes racine midi sons
        for KeyValue(voix, son) in permis do
            if sons.TryFind voix <> Some son then printfn "   %s plays %s: this machine allows %d synths in a piece" voix son (defaultArg limiteSynthes 0)
        permis
    /// Un plugin met des secondes à charger ses sons (Ravel : une quinzaine la première fois). Pas prêt sur la platine qui va jouer :
    /// ce morceau joue le son libre qui le remplace, et part à l'heure ; le plugin finit de s'ouvrir pour la suite.
    /// Des synthés seuls s'attendent un peu (le plus lent, le Moog, s'ouvre en 2 à 3 s, mesuré), et d'habitude `preparerSuite` les a déjà ouverts ;
    /// sinon le morceau passe aux vrais sons en route, à une barre de mesure (`rattraper`).
    /// bank play (interactif) attend tout : on y vient l'écouter.
    let sonsPrets (sons: Map<string, string>) (dosages: Map<string, Dosage>) (midi: string) =
        let voix = voixAvecParties sons (partiesReglees dosages) racine midi |> List.filter (fun v -> v.Rendu.Vst <> "") |> Array.ofList
        if voix.Length = 0 then sons
        else
            changerDePlatine pd
            attribuerBoites cote voix
            for v in voix |> Array.distinctBy boiteDe do ouvrirPlugin v (toneDe (dosages.TryFind(nomVoix v) |> Option.defaultValue dosageNeutre) v)
            pluginsPrets.Reset() |> ignore
            pd.Send("/lecteur/plugins", [])
            changerDePlatine pd   // retour à la platine qui joue
            let attente = if interactif then 40000 elif voix |> Array.forall (fun v -> estSynthe v.Rendu) then 4000 else 300
            if pluginsPrets.WaitOne attente then sons
            else
                (sons, voix) ||> Array.fold (fun sons v ->
                    match replis.TryFind v.Son with
                    | Some repli -> printfn "   %s: plugin still loading, plays %s for this piece" (nomVoix v) repli; Map.add (nomVoix v) repli sons
                    | None -> eprintfn "   %s: plugin still loading, and no fallback for %s" (nomVoix v) v.Son; sons)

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
    let mutable apresCelui: string option = None   // le suivant dans la liste
    let mutable rang = 0
    let mutable courant = ""
    let mutable mesurePubliee = -1
    // part de salle et compression envoyées en route (`hall` et `compress` d'un `bounce`), par canal
    let envois = Collections.Generic.Dictionary<int, int * (float * float * float)>()
    let mutable pausePubliee = false
    let mutable vitessePubliee = int (opt "--speed" "100")
    let mutable enchainePubliee = false
    let mutable positionPubliee = 0.0
    let mutable instantPublie = DateTime.UtcNow
    let mutable rattrapagePublie = 1.0
    let publierEtat () =
        publier { Mouvement = courant; Rang = rang; Total = total; Mesure = mesurePubliee; Pause = pausePubliee; Volume = volume; Vitesse = vitessePubliee; Enchaine = enchainePubliee; Position = positionPubliee; Instant = instantPublie; Rattrapage = rattrapagePublie }
    // insere : hors de la suite, le rang ne bouge pas
    // encore : ce morceau vient d'être préparé avec d'autres sons, il reste sur sa platine
    let rec jouer (insere: bool) (encore: bool) (midi: string, partition: string) =
        // l'œuvre a pu changer de dossier (validée) depuis le début de la passe
        let midi, partition = Banque.Lieux.actuel racine midi, Banque.Lieux.actuel racine partition
        // la vitesse se compose avec le tempo_scale du fichier entendu, pas avec celui du descriptif, qui a pu
        // changer depuis (s répété sans bank run donnait 1,3 × 1,3 × 1,3) ; None : inconnu, on n'enregistre pas
        let echelleEntendue = if midi = partition then None else Banque.Etapes.echelleJouee racine partition
        // réglages en cours : son et volume de chaque voix, modifiables pendant la lecture
        let sonsVoulus = seance.Sons partition
        let sonsDemandes = limiter midi sonsVoulus
        let sonsChoisis = sonsPrets sonsDemandes (seance.Dosages partition) midi
        let mutable sonsEntendus = sonsVoulus   // un changement en route les remplace
        let mutable dosages = seance.Dosages partition
        /// Les courbes de cette version ; celle du tempo est déjà dans le fichier qu'on lit, et ne change plus.
        let mutable courbes = seance.Curves partition
        let courbeTempo = Curves.tempoOf courbes
        let lireMidi () = Curves.read courbeTempo midi
        let debutsNumerotes = lazy (Excerpt.barStarts midi (Midi.lire midi))
        let mutable tickIci = 0.0
        let dosageFixe (v: Voix) = dosages.TryFind(nomVoix v) |> Option.defaultValue dosageNeutre
        let dosageDe (v: Voix) =
            if courbes.IsNone then dosageFixe v else Curves.dosageAt debutsNumerotes.Value courbes (nomVoix v) tickIci (dosageFixe v)
        let dosagesEnvoyes = Collections.Generic.Dictionary<string, Dosage>()   // le dernier mixage envoyé à Pd, voix par voix
        /// Les réglages du synthé de cette voix, là où on en est de ses courbes.
        let toneIci (v: Voix) =
            let fixe = toneDe (dosageFixe v) v
            if courbes.IsNone || v.Rendu.Vst = "" then fixe
            else
                match Curves.toneAt debutsNumerotes.Value courbes (nomVoix v) tickIci fixe with
                | Some(cles, t) -> Some(SynthTone.armer v.Rendu.Vst (Path.Combine(racine, v.Rendu.Preset)) cles t)
                | None -> fixe
        let tonesEnvoyes = Collections.Generic.Dictionary<string, Tone option>()   // ceux que le synthé de chaque voix a reçus
        let suivreTone (v: Voix) =
            if v.Rendu.Vst <> "" then
                let voulue = toneIci v
                match tonesEnvoyes.TryGetValue(nomVoix v) with
                | true, t when t = voulue -> ()
                | connue, t ->
                    tonesEnvoyes[nomVoix v] <- voulue
                    changerDeSon v (if connue then t else None) voulue
        let voix = ref (voixAvecParties sonsChoisis (partiesReglees dosages) racine midi |> List.map (fun v -> intentionsAvec (dosageDe v) v) |> Array.ofList)
        for v in voix.Value do
            if sonsChoisis.ContainsKey(nomVoix v) then printfn "   voice %s plays %s, for this playback" (nomVoix v) v.Son
        let mutable choisie = 0
        let mutable modifie = false
        // salle du descriptif, sinon celle par défaut ; l / L en changent pendant la lecture
        let mutable salle =
            let cle = lireSalle midi |> Option.defaultValue salleParDefaut
            match salles |> List.tryFind (fun s -> s.Cle = cle) with
            | Some s -> s
            | None -> failwithf "%s: hall \"%s\" missing from halls.toml" (Path.GetFileName midi) cle
        let coupes = Collections.Generic.HashSet<int>()
        let mutable seule = seance.Seule partition
        /// Voix coupées quand une seule est à entendre ; une voix que ce morceau n'a pas (ou plus) ne coupe rien.
        let isoler () =
            coupes.Clear()
            let gardee (v: Voix) = let nom = nomVoix v in nom = seule || (estPartie nom && pisteDePartie nom = seule)
            if seule <> "" && voix.Value |> Array.exists gardee then
                for v in voix.Value do if not (gardee v) then for c in canauxDe v do coupes.Add c |> ignore
        isoler ()
        let envoyerCoupes (v: Voix) = for c in canauxDe v do pd.Send("/lecteur/coupe", [ I c; I (if coupes.Contains c then 1 else 0) ])
        let ligne i =
            let v = voix.Value[i]
            let rendu = if v.Rendu.Vst <> "" then sprintf "vst %-27s" (nomGM v.Rendu) elif v.Rendu.Sfz <> "" then sprintf "sfz %-27s" (nomGM v.Rendu) else sprintf "%d GM %3d %-22s" (indiceSoundfont v.Rendu) v.Rendu.Programme (nomGM v.Rendu)
            printfn " %s channel %2d  %-30s %-10s %-26s %s volume %3d hall %3d%s%s" (if i = choisie then "›" else " ")
                v.Canal v.Nom v.Rendu.Famille v.Son rendu v.Volume v.Rendu.Salle (if estBrut v.Son then "  raw" else "") (if coupes.Contains v.Canal then "  muted" else "")
        /// Un plugin ne suit pas le contrôleur 7 (mesuré sur Ravel) et ses voix partagent sa sortie : le plus haut de leurs niveaux passe
        /// par le gain du compresseur de la boîte, l'écart entre elles par la force des notes (envoyerTouches).
        let niveauPlugin (v: Voix) =
            voix.Value |> Array.filter (fun w -> w.Rendu.Vst <> "" && boiteDe w = boiteDe v) |> Array.map (fun w -> w.Gain + (dosageDe w).Level) |> Array.max
        let sousBatterie (v: Voix) = retraitSousBatterie (voix.Value |> Seq.map (fun w -> w.Rendu)) v.Rendu
        let comprimer (v: Voix) canal (seuil: float, ratio: float, gain: float) =
            let ecart = if v.Rendu.Vst <> "" then niveauPlugin v + sousBatterie v else 0
            pd.Send("/lecteur/compression", [ I canal; F (float32 seuil); F (float32 ratio); F (float32 (gain + float ecart)) ])
        /// Force des notes de chaque voix d'un plugin : 1 dB vaut `pasParDb` pas de vélocité (Ravel, do 60 : 25,5 dB de 32 à 127).
        let envoyerTouches (v: Voix) =
            let pasParDb = 3.7
            for w in voix.Value do
                if w.Rendu.Vst <> "" && boiteDe w = boiteDe v then
                    let pas = int (Math.Round(float (w.Gain + (dosageDe w).Level - niveauPlugin w) * pasParDb))
                    for c in canauxDe w do pd.Send("/lecteur/touche", [ I c; I pas ])
        // une voix et son jumeau (notes répétées alternées, phrase.fsx) reçoivent les mêmes réglages
        let envoyerSon (v: Voix) =
            if v.Rendu.Vst <> "" then
                attribuerBoites cote voix.Value
                let tone = toneIci v
                tonesEnvoyes[nomVoix v] <- tone
                ouvrirPlugin v tone
            for c in canauxDe v do
                if v.Rendu.Sfz <> "" then pd.Send("/lecteur/sfz", [ I c; S v.Rendu.Sfz ])
                if v.Rendu.Vst <> "" then
                    pd.Send("/lecteur/vst", [ I c; I (boiteDe v) ])
                pd.Send("/lecteur/voix", [ I c; I (v.Rendu.Programme - 1); I v.Rendu.Banque; S v.Nom; I (indiceSoundfont v.Rendu) ])  // Pd : programme compté à partir de 0
                pd.Send("/lecteur/salle", [ I c; I v.Rendu.Salle ])
                comprimer v c (v.Rendu.Seuil, v.Rendu.Ratio, v.Rendu.Gain)
        envois.Clear()
        let voixPlacees () = voix.Value |> Array.map (fun v -> { v with Place = placeAvec (dosageDe v) v })
        /// L'envoi vers l'écho : les voix d'un même plugin partagent sa sortie, la plus forte le règle.
        let echoDe (v: Voix) =
            if v.Rendu.Vst = "" then echoAvec (dosageDe v) v
            else voix.Value |> Array.filter (fun w -> w.Rendu.Vst <> "" && boiteDe w = boiteDe v) |> Array.map (fun w -> echoAvec (dosageDe w) w) |> Array.max
        /// L'écho du morceau a les réglages des voix qui en ont ; None : aucune.
        let voixEcho () = voix.Value |> Array.tryFind (fun v -> echoAvec (dosageDe v) v > 0)
        let envoyerReglagesEcho () =
            voixEcho ()
            |> Option.iter (fun v ->
                let d = dosageDe v
                pd.Send("/lecteur/echo.type", [ I (typeEchoAvec d v) ])
                pd.Send("/lecteur/echo.feedback", [ I (feedbackEchoAvec d v) ])
                pd.Send("/lecteur/echo.mix", [ I (mixEchoAvec d v) ]))
        let envoyerVolume (v: Voix) =
            envoyerReglagesEcho ()
            let d = dosageDe v
            dosagesEnvoyes[nomVoix v] <- d
            for c in canauxDe v do
                pd.Send("/lecteur/volume", [ I c; I (volumeAvec (d.Level + sousBatterie v) v) ])
                pd.Send("/lecteur/place", [ I c; I (controleurPlace (placeAvec d v)) ])
                // l'envoi et la compression de l'humeur en cours (bounce), sinon ceux du son
                let salle, serrage = match envois.TryGetValue c with | true, e -> e | _ -> v.Rendu.Salle, (v.Rendu.Seuil, v.Rendu.Ratio, v.Rendu.Gain)
                pd.Send("/lecteur/salle", [ I c; I (salleAvec d salle) ])
                pd.Send("/lecteur/echo", [ I c; I (echoDe v) ])
                if v.Rendu.Vst <> "" then comprimer v c serrage
            if v.Rendu.Vst <> "" then envoyerTouches v
        let echelleAffichee = match lireEchelleTempo midi with 1.0 -> "" | e -> sprintf " (tempo_scale %g)" e
        // --marker / --bars : Pd joue un extrait temporaire (du repère au suivant, ou les mesures demandées)
        // coups d'archet d'après les liaisons de la partition, avant toute coupe
        let f = lireMidi () |> separerSolos voix.Value midi |> separerParties voix.Value midi |> marquerLiaisons voix.Value midi |> respirerArchet voix.Value |> respirerPointsOrgue voix.Value midi |> jouerIntentions voix.Value |> tremblerAccords voix.Value |> signalerAlternances voix.Value |> rebondir voix.Value |> egaliserPrises voix.Value |> regrouperTremolos voix.Value |> animerBattements voix.Value |> jouerEnsemble voix.Value |> fixerPrises voix.Value |> resonnerCordes voix.Value |> placer voix.Value
        let fichier, departTick, finDemandee =
            let bornes = seance.Bornes partition
            let extrait =
                if bornes = "" then extraitDe midi f
                else
                    let start, finish, a, b = Excerpt.barsSpan midi f bornes
                    Some(start, finish, sprintf "bars %d-%d" a b)
            match extrait with
            | None ->
                printfn "\n▶ %s%s" (Path.GetFileName midi) echelleAffichee
                if not courbeTempo.IsEmpty || voix.Value |> Array.exists (fun v -> v.Rendu.Liaisons || v.Rendu.Ensemble.IsSome || v.Solo.IsSome || v.Partie.IsSome) then
                    let marque = Path.Combine(Path.GetTempPath(), sprintf "bank-render-%s.mid" (Guid.NewGuid().ToString "N"))
                    Midi.ecrire marque f
                    marque, 0, Int32.MaxValue
                else midi, 0, Int32.MaxValue
            | Some(start, finish, quoi) ->
                let extrait = Path.Combine(Path.GetTempPath(), sprintf "bank-excerpt-%s.mid" (Guid.NewGuid().ToString "N"))
                Midi.ecrire extrait (Excerpt.cut f start finish)
                printfn "\n▶ %s, %s%s" (Path.GetFileName midi) quoi echelleAffichee
                extrait, start, finish
        tickIci <- float departTick
        let finTick = ref finDemandee   // aller ailleurs dans le morceau (Aller) lève la limite d'un extrait
        // rendu selon les sons des voix (trilles au pitch bend…) : fichier temporaire, la banque ne change pas
        let fichier = rendreTrilles voix.Value fichier |> rendreResonance voix.Value |> rendreVelocites voix.Value |> rendreArticulations voix.Value |> respirerSynthes voix.Value
        seance.Annoncer partition
        // partition gravée pour la vue : en cache, sinon gravée à côté pendant que la musique joue. Montrée dès maintenant, avant le
        // chargement des sons : la page met une à deux secondes à la mettre en place, les premières mesures passeraient sans elle
        if vue then montrer (fun () -> View.afficherSansAttendre scoreFsx outilsGravure partition)
        let signature () = signatureDe racine midi voix.Value dosages courbes salle.Cle
        /// Le volume d'ensemble de la version : fixé au départ, il ne bouge pas pendant qu'on l'entend.
        let envoyerGain () =
            let gain = seance.Gain partition (signature ())
            if gain <> 0.0 then printfn "   level: %+.1f dB" gain
            pd.Send("/lecteur/gain", [ F(float32 gain) ])
        // l'autre platine (stream.pd) : le morceau précédent joue encore pendant qu'on prépare celui-ci
        let chargement = Diagnostics.Stopwatch.StartNew()
        if not encore then changerDePlatine pd
        pd.Send("/lecteur/charger", [ S fichier ])
        envoyerGain ()
        for i in 0 .. voix.Value.Length - 1 do
            ligne i
            envoyerSon voix.Value[i]
            envoyerVolume voix.Value[i]
            envoyerCoupes voix.Value[i]
            respirer ()
        envoyerSalle salle
        let vitesseDepart = seance.Vitesse partition |> Option.defaultValue (int (opt "--speed" "100"))
        pd.Send("/lecteur/vitesse", [ I vitesseDepart ])
        // Pd traite ses messages dans l'ordre : son « pret » arrive une fois les instruments chargés (les SFZ
        // prennent du temps). Sans cette attente, l'horloge de la vue partait avant la musique.
        pretRecu.Reset() |> ignore
        pd.Send("/lecteur/ping", [])
        if pretRecu.WaitOne 60000 then printfn "   sounds loaded in %.1f s" chargement.Elapsed.TotalSeconds
        else eprintfn "   Pd did not answer within 60 s after loading the sounds; starting anyway"
        // mesure en cours : débuts de mesure (secondes depuis le début du fichier entier, numéro), et
        // temps de lecture compté à part (arrêté en pause, multiplié par la vitesse)
        let fichierJoue = lireMidi ()
        let carteJouee = Midi.carteTempo fichierJoue
        let debutsMesures =
            let f = fichierJoue
            let sigs = Midi.signatures f
            let fin = f.Pistes |> List.collect (fun p -> p.Evenements) |> List.fold (fun m h -> max m h.Tick) 0
            [ for t in 0 .. f.Division / 8 .. fin -> t, (let (m, _, _, _) = Midi.position f.Division sigs t in m) ]
            |> List.distinctBy snd
            |> Array.ofList
        /// Début de la dernière note : passé lui, il n'y a plus rien à rejoindre (Pd n'annoncerait jamais la fin d'une suite vide).
        let derniereNote = fichierJoue.Pistes |> List.collect (fun p -> fst (Midi.notes p)) |> List.fold (fun m n -> max m n.Debut) 0
        let mesures = debutsMesures |> Array.map (fun (t, m) -> Midi.secondes fichierJoue.Division carteJouee t, m)

        // facteur de rattrapage (séance) ; allure : vitesse réelle de la lecture, rattrapage compris
        let departSecondes = Midi.secondes fichierJoue.Division carteJouee departTick
        let mutable vitesse = vitesseDepart
        let mutable rattrapage = 1.0
        let allure () = float vitesse / 100.0 * rattrapage
        let mutable vitesseEnvoyee = DateTime.Now
        let envoyerVitesse () =
            vitesseEnvoyee <- DateTime.Now
            // entière quand elle l'est : ce que Pd a toujours reçu ; sinon fraction de pourcent (else/midi la suit)
            pd.Send("/lecteur/vitesse", [ (if rattrapage = 1.0 then I vitesse else F (float32 (allure () * 100.0))) ])
        /// Durée d'une noire à chaque mesure, en ms à la vitesse 100.
        let noires =
            debutsMesures |> Array.pairwise |> Array.map (fun ((a, _), (b, _)) ->
                let duree t = Midi.secondes fichierJoue.Division carteJouee t
                duree a, (duree b - duree a) * 1000.0 * float fichierJoue.Division / float (b - a))
        let mutable echoEnvoye = 0.0
        /// La durée de l'écho : des ms telles quelles, ou une division au tempo de la mesure jouée à `secondes`. Une division trop longue
        /// pour la ligne à retard est coupée en deux, elle reste en rythme.
        let suivreEcho (secondes: float) =
            let voulue =
                match voixEcho () |> Option.bind (fun v -> lireDureeEcho (dureeEchoAvec (dosageDe v) v)) with
                | Some(DureeEcho.Ms ms) -> Some(float ms, 0.0)
                | Some(DureeEcho.Noires n) ->
                    noires |> Array.tryFindBack (fun (debut, _) -> debut <= secondes + 0.001) |> Option.orElse (Array.tryHead noires)
                    |> Option.map (fun (_, noire) ->
                        let rec replier ms = if ms > float echoMax then replier (ms / 2.0) else ms
                        replier (n * noire / (float vitesse / 100.0)), 0.02)   // les petits écarts du rubato ne la font pas changer
                | None -> None
            match voulue with
            | Some(ms, tolerance) when abs (ms - echoEnvoye) > tolerance * echoEnvoye ->
                echoEnvoye <- ms
                pd.Send("/lecteur/echo.time", [ F(float32 ms) ])
            | _ -> ()
        suivreEcho departSecondes
        /// Rejoint le morceau en cours de route : le découpe à une mesure à venir, le charge, et le lance quand
        /// `place` y arrive. Rend la position du départ (secondes, fichier entier) et la mesure ; None : annulé, ou
        /// plus de mesure à rejoindre. Trop tard : une mesure plus loin, avec deux fois plus d'avance.
        /// `vise` : reprendre à cette mesure (tick, numéro) au lieu de celle où `place` arrive (saut).
        /// `des` : pas avant la mesure de ce numéro (0 : la première possible).
        let rejoindre (vise: (int * int) option) (des: int) (place: unit -> Place) =
            let rec essai n (avance: float) =
                match place () with
                | Inconnue -> Threading.Thread.Sleep 5; essai n avance
                | Libre | Abandon -> None
                | En _ when n > 5 -> None
                | En p ->
                    match debutsMesures |> Array.tryFind (fun (tick, numero) -> numero >= des && Midi.secondes fichierJoue.Division carteJouee tick >= p + avance) with
                    | Some(sortie, suivante) when sortie < finTick.Value && (vise.IsSome || sortie <= derniereNote) ->
                        let cible = Midi.secondes fichierJoue.Division carteJouee sortie
                        let tick, mesure = vise |> Option.defaultValue (sortie, suivante)
                        let extrait = Path.Combine(Path.GetTempPath(), sprintf "bank-rejoin-%s.mid" (Guid.NewGuid().ToString "N"))
                        Midi.ecrire extrait (Excerpt.cut (separerSolos voix.Value midi fichierJoue |> separerParties voix.Value midi |> marquerLiaisons voix.Value midi |> respirerArchet voix.Value |> respirerPointsOrgue voix.Value midi |> jouerIntentions voix.Value |> tremblerAccords voix.Value |> signalerAlternances voix.Value |> rebondir voix.Value |> egaliserPrises voix.Value |> regrouperTremolos voix.Value |> animerBattements voix.Value |> jouerEnsemble voix.Value |> fixerPrises voix.Value |> resonnerCordes voix.Value |> placer (voixPlacees ())) tick finTick.Value)
                        let rendu = rendreTrilles voix.Value extrait |> rendreResonance voix.Value |> rendreVelocites voix.Value |> rendreArticulations voix.Value |> respirerSynthes voix.Value
                        // charger remet les voix à zéro (raz) : leur configuration repart, les sons restent ouverts. Il efface aussi le
                        // volume et la place dans sfont~ (panic) : on les renvoie après
                        pd.Send("/lecteur/charger", [ S rendu ])
                        tickIci <- float tick
                        envoyerGain ()
                        for v in voix.Value do
                            for c in canauxDe v do
                                pd.Send("/lecteur/voix", [ I c; I (v.Rendu.Programme - 1); I v.Rendu.Banque; S v.Nom; I (indiceSoundfont v.Rendu) ])
                                pd.Send("/lecteur/coupe", [ I c; I (if coupes.Contains c then 1 else 0) ])
                            envoyerVolume v
                        envoyerVitesse ()
                        echoEnvoye <- 0.0   // l'autre platine ne le connaît pas
                        suivreEcho (Midi.secondes fichierJoue.Division carteJouee tick)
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
                        if parti then Some(Midi.secondes fichierJoue.Division carteJouee tick, mesure) else essai (n + 1) (avance * 2.0)
                    | _ -> None
            essai 1 0.5
        if not (seance.Pret partition) then
            if fichier <> midi then (try File.Delete fichier with _ -> ())
            printfn "   its sounds changed before it started: loading it again"
            jouer insere true (midi, partition)
        else
        let place () = seance.Place partition DateTime.UtcNow
        /// Attend le départ ; rend la position d'où l'on part (secondes, fichier entier), None si annulé.
        let rec partir () =
            match place () with
            | Abandon -> None
            | Inconnue -> Threading.Thread.Sleep 2; partir ()
            | En p when p < departSecondes -> Threading.Thread.Sleep 1; partir ()
            | En p when p > departSecondes + 0.05 ->
                rejoindre None 0 place |> Option.map (fun (s, m) -> printfn "   joined at bar %d" m; s)
            | En _ | Libre ->
                (match seance.Record partition (signature ()) with "" -> () | fichier -> pd.Send("/lecteur/record", [ S fichier ]))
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
        positionPubliee <- origine
        rattrapagePublie <- 1.0
        instantPublie <- debut.ToUniversalTime()
        if not insere then rang <- rang + 1
        courant <- Path.GetFileName midi
        mesurePubliee <- -1
        pausePubliee <- false
        enchainePubliee <- false
        vitessePubliee <- vitesseDepart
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
            let jumeaux = voix.Value |> Array.tryFind (fun v -> v.Canal = canal) |> Option.bind (fun v -> v.Jumeau) |> Option.toList
            for c in canal :: jumeaux do pd.Send("/lecteur/coupe", [ I c; I (if coupe then 1 else 0) ])
            match voix.Value |> Array.tryFindIndex (fun v -> v.Canal = canal) with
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
        let mutable dernierDepart = debut   // départ du morceau, ou relais de l'autre platine
        let remis = Collections.Generic.Queue<Commande>()   // reçus pendant l'attente d'un plugin, traités juste après
        /// Les plugins de la platine qui prend le relais finissent de s'ouvrir (CA-72, Minimoog : quelques secondes) ; le son d'avant
        /// joue pendant ce temps. Faux si un autre ordre arrive, si le morceau finit ou au bout de 12 s : on garde le son d'avant.
        let attendrePlugins (avancer: unit -> unit) =
            pluginsPrets.Reset() |> ignore
            pd.Send("/lecteur/plugins", [])
            let limite = DateTime.Now.AddSeconds 12.0
            let mutable prets, renonce = false, false
            while not prets && not renonce do
                prets <- pluginsPrets.WaitOne 50
                avancer ()
                if finRecue.WaitOne 0 then
                    finRecue.Set() |> ignore   // la boucle de lecture la traitera
                    renonce <- true
                if DateTime.Now > limite then
                    printfn "   plugin still loading: the sound stays as it was"
                    renonce <- true
                match lire () with
                | None -> ()
                | Some(Volume v) ->
                    volume <- max 0 (min 100 v)
                    pd.Send("/sortie/volume", [ I volume ])
                | Some(Doser _ | Isoler _ | Vitesse _ | Rattrapage _ as c) -> remis.Enqueue c
                | Some c ->
                    remis.Enqueue c
                    renonce <- not prets
            prets
        // synthés pas prêts au départ : le morceau, parti avec leurs remplaçants, passe aux sons demandés par un relais. Une fois : s'il échoue, rien ne change
        let mutable aRattraper =
            not interactif && voixAvec sonsDemandes racine midi |> List.exists (fun v -> v.Rendu.Vst <> "" && estSynthe v.Rendu && sonsChoisis.TryFind(nomVoix v) <> sonsDemandes.TryFind(nomVoix v))
        let rattraper () =
            if aRattraper && not enPause && (DateTime.Now - dernierDepart).TotalSeconds >= 1.0 then
                aRattraper <- false
                printfn "   back to the chosen sounds"
                remis.Enqueue(Changer(sonsEntendus, dosages, 0))
        /// Relais en plein morceau : l'autre platine charge les sons des voix, puis la suite du morceau (à la prochaine mesure, ou
        /// à celle qu'on vise), et part au début d'une mesure ; celle qui jouait relâche ses notes et résonne dessous.
        /// Rend faux si le morceau est trop près de sa fin : il finit alors comme il était.
        let relayer (vise: (int * int) option) (des: int) =
            let ici () =
                let m = DateTime.Now
                joue <- joue + (m - dernierInstant).TotalSeconds * allure ()
                dernierInstant <- m
                suivreVue (departSecondes + joue) false
                En(departSecondes + joue)
            let tonesAvant = Collections.Generic.Dictionary tonesEnvoyes
            changerDePlatine pd
            for v in voix.Value do
                envoyerSon v
                envoyerVolume v
                respirer ()
                ici () |> ignore
            envoyerSalle salle
            envois.Clear()
            let pret = voix.Value |> Array.forall (fun v -> v.Rendu.Vst = "") || attendrePlugins (fun () -> ici () |> ignore)
            let relaye = if pret then rejoindre vise des ici else None
            dosagesEnvoyes.Clear()   // ce qui est parti pendant l'attente n'est pas allé à la platine qui joue
            if relaye.IsNone then   // l'ancienne platine continue, avec ses réglages à elle
                tonesEnvoyes.Clear()
                for KeyValue(nom, t) in tonesAvant do tonesEnvoyes[nom] <- t
            match relaye with
            | Some(position, mesure) ->
                joue <- position - departSecondes
                dernierInstant <- DateTime.Now
                dernierDepart <- dernierInstant
                positionPubliee <- position
                instantPublie <- dernierInstant.ToUniversalTime()
                mesurePubliee <- mesure
                printfn "   continues at bar %d" mesure
                true
            | None ->
                changerDePlatine pd   // retour à la platine qui joue
                if pret then printfn "   too close to the end"
                false
        // plugins du morceau suivant, ouverts sur la platine au repos pendant que celle-ci joue ; revu toutes les 5 s, car une demande change la
        // suite et un relais change de platine. Pas avant 10 s : la platine au repos finit de résonner
        let mutable suitePreparee = None
        let mutable prochainExamen = DateTime.Now.AddSeconds 10.0
        let mutable sonsPrevus: Map<string, string> option = None   // un changement d'instruments annoncé dans ce morceau : il passe avant le suivant
        let preparerSuite () =
            if sonsPrevus.IsSome then
                // la platine au repos a eu le temps de finir de résonner, sauf deux changements très proches
                if (DateTime.Now - dernierDepart).TotalSeconds >= 5.0 && suitePreparee <> Some(cote, Some(midi, sonsPrevus.Value)) then
                    suitePreparee <- Some(cote, Some(midi, sonsPrevus.Value))
                    try
                        let voix = voixAvec (limiterSynthes limiteSynthes racine midi sonsPrevus.Value) racine midi |> List.filter (fun v -> v.Rendu.Vst <> "") |> Array.ofList
                        if voix.Length > 0 then preparerPlugins pd voix
                    with e -> eprintfn "   next sounds: plugins not opened in advance: %s" e.Message
            elif (DateTime.Now - dernierDepart).TotalSeconds >= 10.0 && DateTime.Now >= prochainExamen then
                prochainExamen <- DateTime.Now.AddSeconds 5.0
                let ensuite = seance.Ensuite () |> Option.orElse (apresCelui |> Option.map (fun m -> m, Map.empty))
                if ensuite.IsSome && suitePreparee <> Some(cote, ensuite) then
                    suitePreparee <- Some(cote, ensuite)
                    let midi, sons = ensuite.Value
                    // la musique ne dépend pas de cette avance : au pire, le morceau suivant ouvre ses plugins lui-même
                    try
                        let voix = voixAvec (limiterSynthes limiteSynthes racine midi sons) racine midi |> List.filter (fun v -> v.Rendu.Vst <> "") |> Array.ofList
                        if voix.Length > 0 then
                            preparerPlugins pd voix
                            printfn "   next, %s: %s" (Path.GetFileNameWithoutExtension midi) (voix |> Array.distinctBy boiteVoulue |> Array.countBy (fun v -> v.Rendu.Vst) |> Array.map (fun (p, n) -> sprintf "%s x%d" p n) |> String.concat ", ")
                    with e -> eprintfn "   next: plugins not opened in advance: %s" e.Message
        let mutable passe = false   // passé ou remplacé : il joue encore jusqu'au départ du suivant
        while resultat.IsNone do
            let maintenant = DateTime.Now
            if not enPause then joue <- joue + (maintenant - dernierInstant).TotalSeconds * allure ()
            dernierInstant <- maintenant
            positionPubliee <- departSecondes + joue
            instantPublie <- maintenant.ToUniversalTime()
            // les courbes : ce qui a bougé depuis le dernier envoi
            if courbes.IsSome && not enPause then
                tickIci <- Midi.tickA fichierJoue.Division carteJouee (departSecondes + joue)
                for v in voix.Value do
                    match dosagesEnvoyes.TryGetValue(nomVoix v) with
                    | true, d when d = dosageDe v -> ()
                    | _ -> envoyerVolume v
                    suivreTone v
            // Pd relancé en pleine lecture : il a tout oublié. On lui renvoie les réglages et les sons (le plus long à
            // charger), puis le morceau découpé deux mesures plus loin, lancé pile au début de cette mesure. En
            // pause, l'annonce attend la reprise.
            if not enPause && pdRelance.WaitOne 0 then
                printfn "\n   Pd restarted: sending the movement again"
                pd.Send("/sortie/volume", [ I volume ])
                envoyerCompression ()
                soundfonts |> List.iteri (fun i f -> pd.Send("/lecteur/soundfont", [ I i; S f ]))
                for v in voix.Value do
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
                envois.Clear()
                match rejoindre None 0 ici with
                | Some(_, m) -> printfn "   Pd back at bar %d" m
                | None -> ()   // plus de mesure à rejoindre : le morceau finit sans Pd
            // un ordre de vitesse peut se perdre (UDP, Pd bloqué un instant) : Pd garderait l'ancienne jusqu'au morceau suivant, et le son
            // s'éloignerait de la partition. Redite, la même vitesse ne change rien ; pas au tout début, où Pd l'ignore.
            if not enPause && (DateTime.Now - vitesseEnvoyee).TotalSeconds >= 2.0 && (DateTime.Now - dernierDepart).TotalSeconds >= 3.0 then envoyerVitesse ()
            suivreVue (departSecondes + joue) enPause
            rattraper ()
            preparerSuite ()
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
            // un tour de boucle (100 ms) d'avance : la salle change sur la fin de la note d'avant, pas après l'attaque
            match mesures |> Array.tryFindBack (fun (d, _) -> d <= departSecondes + joue + 0.1) with
            | Some(_, m) ->
                for v in voix.Value do
                    if v.Rendu.Rebonds |> List.exists (fun r -> r.Envoi.IsSome || r.Serrage.IsSome) then
                        let ici = v.Rendu.Rebonds |> List.tryFind (fun r -> r.Plages |> List.exists (fun (a, b) -> m >= a && m <= b))
                        let salleVoulue = ici |> Option.bind (fun r -> r.Envoi) |> Option.defaultValue v.Rendu.Salle
                        let seuil, ratio, gain = ici |> Option.bind (fun r -> r.Serrage) |> Option.defaultValue (v.Rendu.Seuil, v.Rendu.Ratio, v.Rendu.Gain)
                        let voulu = salleVoulue, (seuil, ratio, gain)
                        for c in canauxDe v do
                            match envois.TryGetValue c with
                            | true, e when e = voulu -> ()
                            | _ ->
                                pd.Send("/lecteur/salle", [ I c; I (salleAvec (dosageDe v) salleVoulue) ])
                                comprimer v c (seuil, ratio, gain)
                                envois[c] <- voulu
            | None -> ()
            suivreEcho (departSecondes + joue)
            match mesures |> Array.tryFindBack (fun (d, _) -> d <= departSecondes + joue + 0.001) with
            | Some(_, m) when m <> mesurePubliee ->
                mesurePubliee <- m
                publierEtat ()
            | _ -> ()
            // une fin reçue juste au départ est celle du morceau précédent, qui s'est fini pendant le chargement
            if finRecue.WaitOne 100 then (if (DateTime.Now - dernierDepart).TotalSeconds > 0.3 then resultat <- Some true)
            elif duree |> Option.exists (fun d -> (DateTime.Now - debut).TotalSeconds >= d) then
                pd.Send("/lecteur/lecture", [ I 0 ])
                resultat <- Some true
            else
                match (if remis.Count > 0 then Some(remis.Dequeue()) else lire ()) with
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
                | Some(Aller _ | Changer _) when enPause -> printfn "   paused: resume first"
                | Some(Aller tick) ->
                    // la dernière mesure qui commence là, ou juste avant
                    match debutsMesures |> Array.tryFindBack (fun (t, _) -> t <= tick) with
                    | Some vise when fst vise <= derniereNote ->
                        let avant = finTick.Value
                        finTick.Value <- Int32.MaxValue
                        if relayer (Some vise) 0 then
                            seance.Relais sonsEntendus
                            publierEtat ()
                        else finTick.Value <- avant
                    | _ -> ()
                | Some(Doser(fichier, voulus)) ->
                    if fichier = courant then
                        let avant = dosages
                        dosages <- voulus
                        for v in voix.Value do
                            let ancien, nouveau = avant.TryFind(nomVoix v) |> Option.defaultValue dosageNeutre, dosageFixe v
                            if { ancien with Tone = None } <> { nouveau with Tone = None } then envoyerVolume v
                            suivreTone v
                | Some(Courber(fichier, voulues)) ->
                    if fichier = courant then
                        courbes <- { (voulues |> Option.defaultValue Curves.none) with Tempo = courbeTempo } |> Curves.clean
                        for v in voix.Value do
                            envoyerVolume v
                            suivreTone v
                | Some(Isoler(fichier, voulue)) ->
                    if fichier = courant && voulue <> seule then
                        seule <- voulue
                        isoler ()
                        for v in voix.Value do envoyerCoupes v
                | Some(Prevoir sons) -> sonsPrevus <- sons
                | Some(Changer(sons, voulus, des)) ->
                    let avant, dosagesAvant = Array.copy voix.Value, dosages
                    dosages <- voulus
                    let nouvelles = voixAvecParties (limiter midi sons) (partiesReglees voulus) racine midi |> List.map (fun v -> intentionsAvec (dosageDe v) v) |> Array.ofList
                    voix.Value <- nouvelles
                    if seule <> "" then isoler ()   // un passage de plus ou de moins change les canaux
                    sonsPrevus <- None
                    if relayer None des then
                        sonsEntendus <- sons
                        seance.Relais sons
                        publierEtat ()
                    else
                        voix.Value <- avant
                        dosages <- dosagesAvant
                        if seule <> "" then isoler ()
                | Some(Touche touche) ->
                match touche.Key with
                | ConsoleKey.LeftArrow | ConsoleKey.RightArrow when voix.Value.Length > 0 ->
                    choisie <- (choisie + (if touche.Key = ConsoleKey.RightArrow then 1 else voix.Value.Length - 1)) % voix.Value.Length
                    ligne choisie
                | ConsoleKey.UpArrow | ConsoleKey.DownArrow when voix.Value.Length > 0 ->
                    let v = voix.Value[choisie]
                    voix.Value[choisie] <- { v with Volume = max 0 (min 127 (v.Volume + (if touche.Key = ConsoleKey.UpArrow then 5 else -5))) }
                    envoyerVolume voix.Value[choisie]
                    modifie <- true
                    ligne choisie
                | _ ->
                match touche.KeyChar with
                | '<' | '>' as t when voix.Value.Length > 0 ->
                    // son suivant dans la famille de la voix
                    let v = voix.Value[choisie]
                    let dans = sons |> List.filter (fun (_, r) -> r.Famille = v.Rendu.Famille) |> List.map fst
                    let i = dans |> List.tryFindIndex ((=) v.Son) |> Option.defaultValue 0
                    let son = dans[(i + (if t = '>' then 1 else dans.Length - 1)) % dans.Length]
                    voix.Value[choisie] <- { v with Son = son; Rendu = renduDe[son] }
                    envoyerSon voix.Value[choisie]
                    modifie <- true
                    ligne choisie
                | '(' | ')' as t when voix.Value.Length > 0 ->
                    // famille suivante (parmi celles qui ont des sons) ; on y prend son premier son
                    let v = voix.Value[choisie]
                    let presentes = familles |> List.filter (fun f -> sons |> List.exists (fun (_, r) -> r.Famille = f))
                    let i = presentes |> List.tryFindIndex ((=) v.Rendu.Famille) |> Option.defaultValue 0
                    let famille = presentes[(i + (if t = ')' then 1 else presentes.Length - 1)) % presentes.Length]
                    let son = sons |> List.find (fun (_, r) -> r.Famille = famille) |> fst
                    voix.Value[choisie] <- { v with Son = son; Rendu = renduDe[son] }
                    envoyerSon voix.Value[choisie]
                    modifie <- true
                    ligne choisie
                | 'w' | 'W' as t when voix.Value.Length > 0 ->
                    // envoi de la voix vers la salle (reverb), par pas de 8
                    let v = voix.Value[choisie]
                    let s = max 0 (min 127 (v.Rendu.Salle + (if t = 'W' then 8 else -8)))
                    voix.Value[choisie] <- { v with Rendu = { v.Rendu with Salle = s } }
                    for c in canauxDe v do pd.Send("/lecteur/salle", [ I c; I s ])
                    ligne choisie
                | 'm' when voix.Value.Length > 0 -> couper voix.Value[choisie].Canal
                | 'l' | 'L' as t ->
                    let i = salles |> List.findIndex (fun s -> s.Cle = salle.Cle)
                    salle <- salles[(i + (if t = 'l' then 1 else salles.Length - 1)) % salles.Length]
                    envoyerSalle salle
                    modifie <- true
                | 'h' -> aideTouches ()
                | 'e' | 'P' as t when voix.Value.Length > 0 ->
                    let v = voix.Value[choisie]
                    if v.Rendu.Vst = "" then printfn "   %s: not a plugin sound" v.Son
                    elif t = 'e' then pd.Send("/lecteur/vstplugin", [ I (boiteDe v); S "vis"; I 1 ])
                    else
                        // réglage du plugin de cette voix, écrit dans la banque ; les autres voix du même son le
                        // reprendront au prochain chargement
                        let preset = Path.Combine(racine, v.Rendu.Preset)
                        Directory.CreateDirectory(Path.GetDirectoryName preset) |> ignore
                        pd.Send("/lecteur/vstplugin", [ I (boiteDe v); S "program_write"; S preset ])
                        printfn "   %s: plugin settings saved in %s" v.Son (Path.GetRelativePath(racine, preset))
                | 's' ->
                    // un son brut gardé entre au catalogue, avec des réglages neutres à affiner
                    for v in voix.Value |> Array.distinctBy (fun v -> v.Son) do
                        if estBrut v.Son then
                            declarerSon racine v.Son v.Rendu
                            declaresIci.Add v.Son |> ignore
                            printfn "   %s: new sound in instrumentation.toml (neutral settings, to refine)" v.Son
                    let d = enregistrerReglages midi (List.ofArray voix.Value)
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
    let rec suite l =
        match seance.Inserer() with
        | Some partition -> if jouer true false (aJouer partition, partition) then suite l
        | None ->
            match l with
            | m :: reste when seance.Ecarter(snd m) ->
                rang <- rang + 1
                suite reste
            | m :: reste ->
                apresCelui <- reste |> List.tryHead |> Option.map fst
                if jouer false false m then suite reste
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

/// Ouvre d'avance, au lancement du serveur et sur les deux platines, ce qui est long à préparer : le piano du catalogue, et les sons marqués
/// `preload = <nombre de boîtes>`. Le reste s'ouvre à la demande, morceau par morceau. Redemandé toutes les 10 s, sans effet si c'est ouvert :
/// stream.pd peut s'ouvrir, ou se rouvrir, après le serveur.
let prechauffer (racine: string) (hote: string) (port: int) =
    let plugins =
        try lireCatalogue racine |> Map.toList |> List.map snd |> List.filter (fun r -> r.Vst <> "")
        with e -> eprintfn "music: no plugin opened in advance: %s" e.Message; []
    let piano = plugins |> List.tryFind (fun r -> not (estSynthe r)) |> Option.map (fun r -> { Plugin = r.Vst; Preset = r.Preset; Voix = "" }, 4000) |> Option.toList
    // sans voix : la première qui veut ce synthé prend la boîte
    let synthes =
        (try lirePrecharges racine |> Map.toList with _ -> [])
        |> List.filter (fun (plugin, _) -> plugins |> List.exists (fun r -> r.Vst = plugin))
        |> List.collect (fun (plugin, n) -> List.replicate n ({ Plugin = plugin; Preset = ""; Voix = "" }, 500))
    let ouverts = piano @ synthes |> List.truncate boites[0].Length |> List.map (fun (b, delai) -> b, cheminPlugin b.Plugin, delai) |> Array.ofList
    gardes <- ouverts |> Array.map (fun (b, _, _) -> b.Plugin) |> Set.ofArray
    for b in boites do ouverts |> Array.iteri (fun i (o, _, _) -> b[i] <- Some o)
    if ouverts.Length > 0 then
        let pd = Sender(hote, port)
        printfn "music: %s open with Pd" (ouverts |> Array.countBy (fun (b, _, _) -> b.Plugin) |> Array.map (fun (nom, n) -> if n = 1 then nom else sprintf "%s x%d" nom n) |> String.concat ", ")
        Threading.Thread((fun () ->
            while true do
                ouverts |> Array.iteri (fun i (o, chemin, delai) ->
                    // sauf si un autre plugin a pris la boîte sur une platine
                    if boites |> Array.forall (fun b -> b[i] |> Option.exists (fun b -> b.Plugin = o.Plugin)) then
                        try pd.Send("/lecteur/preload", [ I(i + 1); S chemin; I delai ]) with _ -> ())
                Threading.Thread.Sleep 10000), IsBackground = true, Name = "preload").Start()

/// Ouvre d'avance les plugins de ce morceau avec ces sons, sur la platine qui va jouer : choisis dans le dock quand rien ne joue, ils sont
/// prêts au départ.
let ouvrirDAvance (racine: string) (hote: string) (port: int) (sons: Map<string, string>) (midi: string) =
    let voix = voixAvec (limiterSynthes limiteSynthes racine midi sons) racine midi |> List.filter (fun v -> v.Rendu.Vst <> "") |> Array.ofList
    if voix.Length > 0 then preparerPlugins (Sender(hote, port)) voix

/// Rien ne suit : chaque platine relâche ses notes, finit de résonner, puis cesse de calculer. Sans cela, la dernière à avoir joué
/// calculait du silence jusqu'au morceau suivant (Ravel : plus d'un cœur). `release` vise la platine que `deck` vient de quitter : deux
/// tours pour les deux, et l'on revient à celle de départ.
let endormir (hote: string) (port: int) =
    let pd = Sender(hote, port)
    for _ in 1 .. 2 do
        changerDePlatine pd
        pd.Send("/lecteur/release", [])

/// Joue les mouvements sans attente au départ (bank play, serveur de musique seul).
let run racine partitions opts interactif lire publier =
    // --sound <voix>=<son>, séparés par des virgules : essai d'un autre son, joué comme s'il était au descriptif
    let sons =
        match (opts: Map<string, string>).TryFind "--sound" with
        | None -> Map.empty
        | Some s ->
            s.Split([| ',' |], StringSplitOptions.RemoveEmptyEntries)
            |> Array.map (fun c -> match c.Split '=' with [| v; son |] -> v.Trim(), son.Trim() | _ -> echouer 2 "--sound %s: expected <voice>=<sound>" c)
            |> Map.ofArray
    runAvec { Relais = ignore; Inserer = (fun () -> None); Ensuite = (fun () -> None); Ecarter = (fun _ -> false); Sons = (fun _ -> sons); Dosages = (fun _ -> Map.empty); Curves = (fun _ -> None); Seule = (fun _ -> ""); Vitesse = (fun _ -> None); Bornes = (fun _ -> ""); Annoncer = ignore; Pret = (fun _ -> true); Place = (fun _ _ -> Libre); Gain = (fun _ _ -> 0.0); Record = fun _ _ -> "" } racine partitions opts interactif lire publier
    // n sur le dernier morceau : personne ne prend la suite
    let texte k d = opts |> Map.tryFind k |> Option.defaultValue d
    endormir (texte "--host" "127.0.0.1") (int (texte "--port" "9000"))
