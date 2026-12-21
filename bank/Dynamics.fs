// Nuances d'un mouvement : la vélocité de chaque note d'après les nuances écrites dans la partition.
//
//   dotnet fsi bank/dynamics.fsx <entrée.mid> <sortie.mid> [--description <mouvement.toml>]
//
// Chaque portée garde la nuance indiquée (Piano, Forte, Pianissimo, Più piano, ou p/f/pp…) jusqu'à
// la suivante ; les valeurs viennent de [nuances] dans interpretation.toml. « Solo » / « Tutti » sur
// la portée du soliste règlent [solo-tutti] : le soliste passe devant, l'orchestre se retire.
// Le soliste est la voix `soloist = true` du descriptif ; sans elle, la portée qui porte « Solo » (Vivaldi :
// dans un concerto classique, « Solo » sur une flûte veut dire « un seul pupitre », pas le soliste).
// Soufflets (crescendo / decrescendo) : la vélocité glisse vers la nuance qui suit le soufflet, puis y reste ;
// sans nuance d'arrivée, elle monte ou descend d'un cran ([dynamics] hairpin_step) puis revient à la nuance écrite
// dans un temps égal au soufflet : une respiration (sinon, chez Satie, les soufflets s'empilent et la main droite
// tombe au plancher — Gnossienne 2). sf / sfz / fz / rfz accentuent leur
// note seule ([dynamics] sforzando) ; fp attaque forte puis piano, sfp attaque accentué puis piano.
// Crescendo / diminuendo écrits en texte (« cresc. », « peu à peu cresc. », « diminuendo molto », « morendo ») :
// un soufflet jusqu'à l'indication suivante (nuance ou texte), sinon jusqu'à la fin ; sans nuance d'arrivée dans
// le bon sens, il monte ou descend de [dynamics] text_hairpin_step. Comme les nuances, ceux d'une portée valent
// pour les autres portées de l'orchestre (les deux mains d'un piano).
// Voix de dessus : parmi les voix `voicing = "top"` du descriptif (les portées d'un même clavier), la note
// la plus haute qui sonne à son attaque passe devant ([dynamics] voicing_lead), les autres reculent
// (voicing_under) : la mélodie chante au-dessus de l'accompagnement. Une de ces voix qui accompagne (role =
// "harmony" ou "bass" : la main gauche) recule en plus de voicing_accompaniment : la basse et l'accord joués entre
// deux notes de la mélodie sont sinon « la note du dessus » (main gauche trop forte, Satie).
// Le descriptif peut ajouter une nuance que la partition n'écrit pas : [[dynamics]] bar = N, level = "piano"
// (un nom de [dynamics] : pianissimo, piano, mezzo-piano…), pour toutes les portées de l'orchestre.
// Les vélocités d'origine (celles de LilyPond) sont remplacées.
module Dynamics

open System
open System.IO
open Interpretation

/// L'étape entière : mêmes arguments que le script (dotnet fsi bank/dynamics.fsx …).
let run (args: string[]) =
    let entree, sortie = Path.GetFullPath args[0], Path.GetFullPath args[1]
    let option nom = args |> Array.tryFindIndex ((=) nom) |> Option.map (fun i -> args[i + 1])
    let descriptif = option "--description"
    let evenementsChemin = option "--events" |> Option.defaultValue (cheminEvenements entree)

    let racine = racineBanque (Path.GetDirectoryName(Path.GetFullPath evenementsChemin))
    let table = lireTable racine
    let tn = section table "dynamics"
    let st = section table "solo-tutti"
    let f = Midi.lire entree
    let div = f.Division
    let evs = lireEvenements evenementsChemin |> List.filter (fun e -> not e.Grace)

    let depart = tn["default"] :?> string
    // Mots des textes, du plus précis au plus général.
    let mots = [ "pianissimo", "pianissimo"; "piu piano", "piu-piano"; "fortissimo", "fortissimo"
                 "mezzo piano", "mezzo-piano"; "mezzo forte", "mezzo-forte"; "piano", "piano"; "forte", "forte" ]
    let signes = Map [ "pp", "pianissimo"; "p", "piano"; "mp", "mezzo-piano"; "mf", "mezzo-forte"
                       "f", "forte"; "ff", "fortissimo"; "ppp", "pianissimo"; "fff", "fortissimo" ]

    /// Un signe en tête d'une nuance composée (« p très doux », « p espress. », « mf espr. ») : ce signe ;
    /// « più p » : più piano, « più pp » : pianissimo. Le mot de caractère qui suit n'est pas encore joué.
    let signeEnTete (e: Evenement) =
        match (normaliser (String.Join(" ", e.Valeurs))).Trim().Split(' ') |> List.ofArray with
        | "piu" :: "p" :: _ -> Some "piu-piano"
        | "piu" :: s :: _ -> signes |> Map.tryFind s
        | s :: _ -> signes |> Map.tryFind s
        | [] -> None
    let nuanceDe (e: Evenement) =
        match e.Type with
        | "dynamic" when String.Join("", e.Valeurs) = "fp" || String.Join("", e.Valeurs) = "sfp" -> Some "piano"
        | "dynamic" -> signes |> Map.tryFind (String.Join("", e.Valeurs)) |> Option.orElse (signeEnTete e)
        | "text" ->
            let n = normaliser (String.Join(" ", e.Valeurs))
            mots |> List.tryFind (fun (m, _) -> n.Contains(" " + m + " ")) |> Option.map snd |> Option.orElse (signeEnTete e)
        | _ -> None

    /// Nuances ajoutées par le descriptif ([[dynamics]] bar, level) : (tick, nom).
    let ajoutees =
        match descriptif with
        | None -> []
        | Some d ->
            match (Tomlyn.Toml.ToModel(File.ReadAllText d)).TryGetValue "dynamics" with
            | true, (:? Tomlyn.Model.TomlTableArray as a) ->
                let sigs = Midi.signatures f
                [ for c in a ->
                    let mesure = int (nombre c "bar")
                    let niveau = c["level"] :?> string
                    if not ((section table "dynamics").ContainsKey niveau) then failwithf "[[dynamics]] bar = %d: level %s is not in [dynamics]" mesure niveau
                    let t0 = Seq.initInfinite id |> Seq.map (fun k -> k * div / 4) |> Seq.find (fun t -> let (ms, _, _, _) = Midi.position div sigs t in ms >= mesure)
                    t0, niveau ]
            | _ -> []
    /// Changements de nuance écrits sur une portée : (tick, nom), triés.
    let propres portee =
        evs |> List.filter (fun e -> e.Portee = portee)
        |> List.choose (fun e -> nuanceDe e |> Option.map (fun n -> tick div e.Rondes, n))
        |> List.distinctBy fst
        |> List.sortBy fst

    /// Portée du soliste : celle qui porte des « Solo » / « Tutti ».
    let estSolo (e: Evenement) = e.Type = "text" && (normaliser (String.Join(" ", e.Valeurs))).Contains " solo "
    let estTutti (e: Evenement) = e.Type = "text" && (normaliser (String.Join(" ", e.Valeurs))).Contains " tutti "
    let solisteDeclare =
        descriptif |> Option.bind (fun d ->
            match (Tomlyn.Toml.ToModel(File.ReadAllText d)).TryGetValue "voices" with
            | true, (:? Tomlyn.Model.TomlTableArray as vs) ->
                vs |> Seq.tryFind (fun v -> match v.TryGetValue "soloist" with | true, (:? bool as b) -> b | _ -> false)
                |> Option.map (fun v -> (v["track"] :?> string).Split(':')[0])
            | _ -> None)
    let soliste = match solisteDeclare with Some s -> Some s | None -> evs |> List.tryFind estSolo |> Option.map (fun e -> e.Portee)
    let passagesMarques =
        // (début, fin) des passages en solo
        let bascules =
            evs |> List.filter (fun e -> Some e.Portee = soliste && (estSolo e || estTutti e))
            |> List.map (fun e -> tick div e.Rondes, estSolo e)
            |> List.distinctBy fst |> List.sortBy fst
        let rec go acc ouvert l =
            match ouvert, l with
            | None, (t, true) :: r -> go acc (Some t) r
            | Some t0, (t, false) :: r -> go ((t0, t) :: acc) None r
            | o, _ :: r -> go acc o r
            | Some t0, [] -> List.rev ((t0, Int32.MaxValue) :: acc)
            | None, [] -> List.rev acc
        go [] None bascules
    // Un soliste déclaré sans « Solo » / « Tutti » sur sa portée est devant tout du long, et l'orchestre ne
    // se retire pas (l'équilibre se règle au mixage).
    let passages = if passagesMarques.IsEmpty && solisteDeclare.IsSome then [ (0, Int32.MaxValue) ] else passagesMarques
    let retraitPossible = not passagesMarques.IsEmpty
    /// Nuances d'une portée : les siennes ; pour l'orchestre, aussi celles des autres portées de
    /// l'orchestre aux instants où elle n'en écrit pas (un « Presto e Forte » des violons vaut tutti).
    let changements portee =
        let siennes = propres portee
        if Some portee = soliste then siennes
        elif not ajoutees.IsEmpty then
            // une nuance du descriptif l'emporte sur une nuance écrite au même instant
            let instants = ajoutees |> List.map fst |> Set.ofList
            let autres =
                evs |> List.map (fun e -> e.Portee) |> List.distinct
                |> List.filter (fun q -> q <> "-" && Some q <> soliste)
                |> List.collect propres
            ajoutees @ (autres |> List.filter (fun (t, _) -> not (instants.Contains t)))
            |> List.distinctBy fst |> List.sortBy fst
        else
            let instants = siennes |> List.map fst |> Set.ofList
            let autres =
                evs |> List.map (fun e -> e.Portee) |> List.distinct
                |> List.filter (fun q -> q <> portee && q <> "-" && Some q <> soliste)
                |> List.collect propres
                |> List.filter (fun (t, _) -> not (instants.Contains t))
                |> List.distinctBy fst
            siennes @ autres |> List.sortBy fst
    /// Lignes de nuances (\new Dynamics entre les portées d'un piano) : des portées sans notes. Leurs soufflets
    /// et leurs accents valent pour les portées hors soliste, comme leurs nuances (voir changements).
    let lignes =
        let avecNotes = evs |> List.filter (fun e -> e.Type = "note") |> List.map (fun e -> e.Portee) |> Set.ofList
        evs |> List.map (fun e -> e.Portee) |> List.filter (fun q -> q <> "-" && not (avecNotes.Contains q)) |> Set.ofList
    let vautPour portee (e: Evenement) = e.Portee = portee || (lignes.Contains e.Portee && Some portee <> soliste)
    let enSolo t = passages |> List.exists (fun (a, b) -> t >= a && t < b)
    let bonusSoliste = int (nombre st "soloist_in_solo")
    let retraitOrchestre = int (nombre st "orchestra_under_solo")

    let pas = int (nombre tn "hairpin_step")
    let pasTexte = int (nombre tn "text_hairpin_step")
    let plusBas = nombre tn "lowest"
    let finMorceau = f.Pistes |> List.collect (fun p -> fst (Midi.notes p)) |> List.map (fun n -> n.Fin) |> List.fold max 0
    let motsSoufflet =
        [ " cresc ", 1; " crescendo ", 1; " dim ", -1; " diminuendo ", -1; " decresc ", -1; " decrescendo ", -1
          " morendo ", -1; " smorzando ", -1; " perdendosi ", -1 ]
    let texteSoufflet (e: Evenement) =
        if e.Type <> "text" then None
        else
            let n = normaliser (String.Join(" ", e.Valeurs))
            motsSoufflet |> List.tryPick (fun (m, s) -> if n.Contains m then Some s else None)
    /// Soufflets écrits en texte qui valent pour une portée : les siens ; pour l'orchestre, aussi ceux des autres
    /// portées de l'orchestre. (tick, sens), triés.
    let textesSoufflets portee =
        let concernees q = q = portee || (Some portee <> soliste && q <> "-" && Some q <> soliste)
        evs |> List.filter (fun e -> concernees e.Portee)
        |> List.choose (fun e -> texteSoufflet e |> Option.map (fun s -> tick div e.Rondes, s))
        |> List.distinctBy fst |> List.sortBy fst
    let sforzando = int (nombre tn "sforzando")
    let niveauDe n = int (nombre tn n)
    /// Accents d'une portée : tick → (niveau imposé à la note, s'il y en a un ; vélocité ajoutée).
    let accents portee =
        evs |> List.filter (fun e -> vautPour portee e && e.Type = "dynamic")
        |> List.choose (fun e ->
            let t = tick div e.Rondes
            match String.Join("", e.Valeurs) with
            | "sf" | "sfz" | "fz" | "rfz" | "sfp" -> Some(t, (None, sforzando))
            | "fp" -> Some(t, (Some(niveauDe "forte"), 0))
            | _ -> None)
        |> Map.ofList
    /// Soufflets d'une portée : (début, fin, +1 crescendo / -1 decrescendo, pas sans nuance d'arrivée). Fin : le
    /// signe de fin (\!), sinon la nuance suivante de la portée, sinon une mesure de 4/4 plus loin. Puis les
    /// soufflets écrits en texte.
    let soufflets portee (ch: (int * string) list) =
        let marques =
            evs |> List.filter (fun e -> vautPour portee e && (e.Type = "cresc" || e.Type = "decresc"))
            |> List.map (fun e -> tick div e.Rondes, (if e.Type = "cresc" then 1 else -1), List.head e.Valeurs = "-1")
            |> List.sortBy (fun (t, _, _) -> t)
        [ for (t0, sens, debut) in marques do
            if debut then
                let finSigne = marques |> List.tryFind (fun (t, _, d) -> t > t0 && not d) |> Option.map (fun (t, _, _) -> t)
                let autreDebut = marques |> List.tryFind (fun (t, _, d) -> t > t0 && d) |> Option.map (fun (t, _, _) -> t)
                let nuance = ch |> List.tryFind (fun (t, _) -> t > t0) |> Option.map fst
                let fin = [ finSigne; autreDebut; nuance ] |> List.choose id |> function [] -> t0 + 4 * div | l -> List.min l
                yield t0, max (t0 + 1) fin, sens, pas, true
          let textes = textesSoufflets portee
          for (t0, sens) in textes do
              let suivant = textes |> List.tryFind (fun (t, _) -> t > t0) |> Option.map fst
              let nuance = ch |> List.tryFind (fun (t, _) -> t > t0) |> Option.map fst
              let fin = [ suivant; nuance ] |> List.choose id |> function [] -> finMorceau | l -> List.min l
              yield t0, max (t0 + 1) fin, sens, pasTexte, false ]
        |> List.sortBy (fun (t0, _, _, _, _) -> t0)

    printfn "%s: dynamics" (Path.GetFileName entree)
    let sigs = Midi.signatures f
    let pistes =
        f.Pistes |> List.map (fun p ->
            let ns, autres = Midi.notes p
            if ns.IsEmpty then p
            else
                let portee = Midi.portee p
                let ch = changements portee
                let nuanceA t = ch |> List.filter (fun (t0, _) -> t0 <= t) |> List.tryLast |> Option.map snd |> Option.defaultValue depart
                let sf = accents portee
                let sfl = soufflets portee (propres portee)
                // niveau à t : la dernière nuance, puis les soufflets qui ont commencé depuis, enchaînés : chacun part
                // du niveau atteint à son début (le dernier commencé l'emporte). Socle : le niveau où revient une
                // respiration (la nuance écrite, ou l'arrivée d'un soufflet qui mène quelque part). Une respiration qui
                // repart vers le socle s'y arrête : < > monte puis redescend à la nuance, sans creuser dessous.
                let niveauA t =
                    let tc = ch |> List.filter (fun (t0, _) -> t0 <= t) |> List.tryLast |> Option.map fst |> Option.defaultValue 0
                    let mutable socle = float (niveauDe (nuanceA t))
                    let mutable niveau: int -> float = let s = socle in fun _ -> s
                    for (t0, t1, sens, pasSoufflet, respiration) in sfl |> List.filter (fun (t0, _, _, _, _) -> t0 >= tc && t0 <= t) do
                        let depart = niveau t0
                        let ecrite =
                            match ch |> List.tryFind (fun (tn, _) -> tn > t0 && tn <= t1 + 4 * div) with
                            | Some(_, n) when float (sign (float (niveauDe n) - depart)) = float sens -> Some(float (niveauDe n))
                            | _ -> None
                        let s = socle
                        let respire = respiration && ecrite.IsNone
                        let cible =
                            match ecrite with
                            | Some e -> e
                            | None when respire && abs (s - depart) > 0.5 && float (sign (s - depart)) = float sens -> s
                            | None -> max plusBas (min 127.0 (depart + float (sens * pasSoufflet)))
                        // après le soufflet : une respiration revient au socle, aussi long qu'elle a duré ; sinon on reste
                        let finale = if respire then s else cible
                        if not respire then socle <- cible
                        let retour = if respire && cible <> s then t1 + (t1 - t0) else t1
                        niveau <- fun x ->
                            if x < t1 then depart + (cible - depart) * float (x - t0) / float (t1 - t0)
                            elif x < retour then cible + (finale - cible) * float (x - t1) / float (retour - t1)
                            else finale
                    int (round (niveau t))
                let accentA t = sf |> Map.tryPick (fun ta a -> if abs (ta - t) <= 2 then Some a else None)
                let ns2 =
                    ns |> List.map (fun n ->
                        let niveau =
                            match accentA n.Debut with
                            | Some(Some impose, plus) -> impose + plus
                            | Some(None, plus) -> niveauA n.Debut + plus
                            | None -> niveauA n.Debut
                        let ajust =
                            if not (enSolo n.Debut) then 0
                            elif Some portee = soliste then bonusSoliste
                            elif retraitPossible then retraitOrchestre
                            else 0
                        { n with Velocite = max 1 (min 127 (niveau + ajust)) })
                let resume =
                    ch |> List.map (fun (t, n) -> let (m, _, _, _) = Midi.position div sigs t in sprintf "b%d %s" m n)
                printfn "  %-10s %s%s" portee (if resume.IsEmpty then "(" + depart + " throughout)" else String.Join(", ", resume))
                    (if Some portee = soliste then sprintf "  — soloist, %d solo passage(s)" passages.Length else "")
                if not sfl.IsEmpty || not sf.IsEmpty then printfn "  %-10s %d hairpin(s), %d accent(s) (sf, fp…)" "" sfl.Length sf.Count
                Midi.piste p.Nom ns2 autres)

    // Voix de dessus, entre les voix `voicing = "top"` du descriptif.
    let voixDessus =
        descriptif |> Option.map (fun d ->
            match (Tomlyn.Toml.ToModel(File.ReadAllText d)).TryGetValue "voices" with
            | true, (:? Tomlyn.Model.TomlTableArray as vs) ->
                vs |> Seq.filter (fun v -> match v.TryGetValue "voicing" with | true, (:? string as s) -> s = "top" | _ -> false)
                |> Seq.map (fun v ->
                    (v["track"] :?> string).Split(':')[0],
                    (match v.TryGetValue "role" with | true, (:? string as r) -> r = "harmony" || r = "bass" | _ -> false))
                |> List.ofSeq
            | _ -> [])
        |> Option.defaultValue []
    let porteesDessus = voixDessus |> List.map fst |> Set.ofList
    let accompagnement = voixDessus |> List.filter snd |> List.map fst |> Set.ofList
    let pistesVoicees =
        if porteesDessus.IsEmpty then pistes
        else
            let dessus, sous = int (nombre tn "voicing_lead"), int (nombre tn "voicing_under")
            let retraitAccomp = int (nombre tn "voicing_accompaniment")
            let ensemble = div / 32   // attaques simultanées, à une triple croche près (le phrasé a pu les décaler)
            let groupe = pistes |> List.filter (fun p -> porteesDessus.Contains(Midi.portee p)) |> List.collect (fun p -> fst (Midi.notes p))
            let mutable nDessus, nSous = 0, 0
            let res =
                pistes |> List.map (fun p ->
                    if not (porteesDessus.Contains(Midi.portee p)) then p
                    else
                        let ns, autres = Midi.notes p
                        let retrait = if accompagnement.Contains(Midi.portee p) then retraitAccomp else 0
                        let ns2 =
                            ns |> List.map (fun n ->
                                let couverte =
                                    groupe |> List.exists (fun m -> m.Hauteur > n.Hauteur && m.Debut <= n.Debut + ensemble && m.Fin > n.Debut)
                                if couverte then nSous <- nSous + 1 else nDessus <- nDessus + 1
                                { n with Velocite = max 1 (min 127 (n.Velocite + (if couverte then sous else dessus) + retrait)) })
                        Midi.piste p.Nom ns2 autres)
            printfn "  voicing    %d top notes (%+d), %d under (%+d), among %s%s" nDessus dessus nSous sous (String.Join(", ", porteesDessus))
                (if accompagnement.IsEmpty then "" else sprintf " ; accompaniment %s %+d" (String.Join(", ", accompagnement)) retraitAccomp)
            res
    Midi.ecrire sortie { f with Pistes = pistesVoicees }
    ()
