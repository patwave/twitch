// Carte de tempo d'un mouvement, d'après ce que veulent dire ses indications.
//
//   dotnet fsi bank/tempo.fsx <entrée.mid> <sortie.mid> [--description <mouvement.toml>]
//
// Lit les indications de tempo de la partition (<mouvement>.events.tsv, à côté du MIDI de la
// banque), les traduit par la table interpretation.toml (milieu de la plage du terme, pour la battue
// de la mesure), « Tempo primo » (le tempo du début), allonge les points d'orgue, pose un silence aux
// respirations (\breathe, doubles barres où la mesure change), et remplace tous les tempos du MIDI par cette carte.
// Le descriptif peut corriger : [[tempo]] bar = N, bpm = X (beat = T facultatif, à partir de 1), et
// tempo_scale = x, qui multiplie les tempos des indications (0.92 = 8 % plus lent ; bank play, touche s).
// Indications relatives ([relative-terms] de la table : Un poco mosso, Calmato, a Tempo…) : un facteur sur le
// tempo du dernier terme absolu (Andante…). Progressives (gradual : En animant, rit., morendo, ou tout texte
// « peu à peu » / « poco a poco ») : le facteur est atteint pas à pas à l'indication suivante, ou à la fin.
// Le descriptif peut changer un facteur pour son œuvre : relative_terms = { calmato = 1.05 }.
// Rubato (rubato = 1.0 dans le descriptif, 0 ou absent : aucun) : chaque phrase part un peu retenue, presse au
// milieu et s'élargit à la fin ([rubato] de la table) ; les phrases sont les sections entre deux indications
// non progressives, recoupées par phrases = [mesures où une phrase commence] du descriptif. La durée de chaque
// section est conservée : le rubato reprend au milieu ce qu'il donne aux bords.
module Tempo

open System
open System.IO
open Interpretation


type Indication =
    | Absolu of string * string
    | Relatif of string * float * bool
    | Pas      // pas intermédiaire d'une indication progressive, ou changement de mesure
/// L'étape entière : mêmes arguments que le script (dotnet fsi bank/tempo.fsx …).
let run (args: string[]) =
    // --show : affiche la carte sans rien écrire (bank tempo) ; le second argument est alors facultatif.
    let montrer = args |> Array.contains "--show"
    let entree = Path.GetFullPath args[0]
    let sortie =
        if montrer then Path.Combine(Path.GetTempPath(), sprintf "tempo-%s.mid" (Guid.NewGuid().ToString "N"))
        else Path.GetFullPath args[1]
    let option nom = args |> Array.tryFindIndex ((=) nom) |> Option.map (fun i -> args[i + 1])
    let descriptif = option "--description"
    let evenementsChemin = option "--events" |> Option.defaultValue (cheminEvenements entree)

    let racine = racineBanque (Path.GetDirectoryName(Path.GetFullPath evenementsChemin))
    let table = lireTable racine
    let f = Midi.lire entree
    let div = f.Division
    let evs = lireEvenements evenementsChemin
    // levée (\partial, exportée par events.ly) : la mesure 1 commence après elle ; posée dans la version jouée
    // (méta « pickup »), pour que les outils suivants et bank play comptent les mesures comme la partition
    let levee =
        evs |> List.tryFind (fun e -> e.Type = "partial") |> Option.map (fun e -> tick div (float e.Valeurs[0])) |> Option.defaultValue 0
    // mesures de la partition (events.ly : « measure <n> » au début de chaque mesure). LilyPond ne compte pas une
    // cadence (\cadenzaOn) : la mesure qui la contient est plus longue que son chiffrage. Le MIDI de LilyPond n'en
    // dit rien ; sans correction, tout ce qui suit est décalé (curseur de bank play, temps forts du phrasé).
    // Chaque mesure d'une autre longueur que le chiffrage reçoit le sien (en 8e, 16e… : 16/8 pour une mesure
    // à 6/8 qui contient une cadence de dix croches), puis le chiffrage revient.
    let signaturesReelles =
        let nominales = Midi.signatures f   // celles de LilyPond (le MIDI d'entrée n'a pas de levée)
        let nominaleA tk = nominales |> List.filter (fun (t0, _, _) -> t0 <= tk) |> List.tryLast |> Option.defaultValue (List.head nominales)
        let debuts =
            evs |> List.filter (fun e -> e.Type = "measure")   // y compris sur une note d'ornement (Rondes : le moment principal)
            |> List.map (fun e -> tick div e.Rondes, int e.Valeurs[0]) |> List.distinctBy fst |> List.sortBy fst
        if debuts.Length < 2 then None
        else
            let enFraction longueur =
                [ 4; 8; 16; 32; 64 ] |> List.tryPick (fun den ->
                    if (longueur * den) % (4 * div) = 0 && longueur * den / (4 * div) <= 255 then Some(longueur * den / (4 * div), den) else None)
            let parMesure =
                [ for ((a, na), (b, nb)) in List.pairwise debuts do
                    let (_, num, den) = nominaleA a
                    let longueur = (b - a) / max 1 (nb - na)
                    let nominale = div * 4 * num / den
                    match (if longueur = nominale || nb - na <> 1 then None else enFraction (b - a)) with
                    | Some (n2, d2) -> yield (a, n2, d2)
                    | None -> yield (a, num, den)
                  // dernière mesure : jusqu'à la fin de la dernière note (une cadence peut finir le mouvement)
                  let (dernier, _) = List.last debuts
                  let (_, num, den) = nominaleA dernier
                  let fin =
                      evs |> List.filter (fun e -> e.Type = "note" && not e.Grace)
                      |> List.map (fun e -> tick div (e.Rondes + float e.Valeurs[1])) |> List.fold max 0
                  match (if fin - dernier > div * 4 * num / den then enFraction (fin - dernier) else None) with
                  | Some (n2, d2) -> yield (dernier, n2, d2)
                  | None -> yield (dernier, num, den) ]
            // avant la première mesure (levée) : le chiffrage du début, posé au tick 0
            let tout = (let (_, num, den) = nominaleA 0 in (0, num, den)) :: (parMesure |> List.filter (fun (a, _, _) -> a > 0))
            // ne garder que les changements
            let changements =
                tout |> List.fold (fun acc (a, n, d) ->
                    match acc with
                    | (_, n0, d0) :: _ when n0 = n && d0 = d -> acc
                    | _ -> (a, n, d) :: acc) [] |> List.rev
            Some changements
    // sigs : mesures telles que gravées, pour les numéros et les positions ; sigsEcrites : chiffrages écrits, pour les
    // règles de tempo (battue, changement de mesure) : la mesure d'une cadence n'est pas un changement de mesure
    let sigsEcrites = Midi.avecLevee div levee (Midi.signatures f)
    let sigs = Midi.avecLevee div levee (defaultArg signaturesReelles (Midi.signatures f))
    match signaturesReelles with
    | Some s ->
        let speciales = s |> List.filter (fun (a, n, d) -> let (_, n0, d0) = List.head s in a > 0 && (n, d) <> (n0, d0))
        for (a, n, d) in speciales do
            let (m, _, _, _) = Midi.position div sigs a
            printfn "  bar %d: %d/%d (as engraved: a cadenza or a bar of another length)" m n d
    | None -> ()

    // Les marques (\mark "Vif", Satie) comptent comme textes de tempo ; une lettre de repère (A, B…) n'est reconnue comme aucun terme.
    // Termes de la table, du plus long au plus court : « allegro non molto » avant « allegro ».
    let termes =
        let t = section table "terms"
        [ for kv in t -> kv.Key, (kv.Value :?> Tomlyn.Model.TomlTable) ]
        |> List.sortByDescending (fun (k, _) -> k.Length)

    /// Terme de tempo d'un texte court (6 mots au plus : un vers du sonnet qui dit « lento » n'en est pas un).
    let reconnaitre (texte: string) =
        let n = normaliser texte
        if n.Trim().Split(' ').Length > 6 then None
        else termes |> List.tryFind (fun (k, _) -> n.Contains(" " + k.Replace('-', ' ') + " ")) |> Option.map fst

    /// Battue d'une mesure : "quarter", "eighth", "dotted-quarter", "half" (plusieurs par mesure) ou "bar" (à un temps).
    /// Un [beat] du descriptif l'emporte sur celui de la table (Été I : "3/8" = "eighth", la croche du
    /// 3/8 vaut la noire du 4/4).
    let battueDescriptif =
        descriptif |> Option.bind (fun d ->
            match (Tomlyn.Toml.ToModel(File.ReadAllText d)).TryGetValue "beat" with
            | true, (:? Tomlyn.Model.TomlTable as b) -> Some b
            | _ -> None)
    let battueDe (num: int) (den: int) =
        let cle = sprintf "%d/%d" num den
        let b = section table "beat"
        match battueDescriptif |> Option.bind (fun d -> match d.TryGetValue cle with | true, (:? string as s) -> Some s | _ -> None) with
        | Some s -> s
        | None ->
        match b.TryGetValue cle with
        | true, (:? string as s) -> s
        | _ -> if den = 8 && num % 3 = 0 then "dotted-quarter" else "quarter"

    /// Noires par minute pour une battue donnée.
    let enNoires (battue: string) (num: int) (den: int) (v: float) =
        match battue with
        | "dotted-quarter" -> v * 1.5
        | "half" -> v * 2.0
        | "eighth" -> v / 2.0
        | "bar" -> v * 4.0 * float num / float den
        | _ -> v

    /// Battements de la battue pour un terme, équivalent en noires par minute, et nom de la battue.
    let tempoDe (terme: string) (num: int) (den: int) =
        let t = section table ("terms." + terme)
        let battue = battueDe num den
        let cle = match battue with "dotted-quarter" -> "compound" | "bar" -> "one_beat" | _ -> "simple"
        match plage t cle, plage t "simple" with
        | Some(a, b), _ -> let v = round ((a + b) / 2.0) in v, enNoires battue num den v, battue, sprintf "[terms.%s] %s = [%g, %g]" terme cle a b
        | None, Some(a, b) -> let v = round ((a + b) / 2.0) in v, v, "quarter", sprintf "[terms.%s] simple = [%g, %g]" terme a b   // terme lent : battu à la noire
        | _ -> failwithf "term %s has no range" terme

    let sigA tick = sigsEcrites |> List.filter (fun (t, _, _) -> t <= tick) |> List.last

    // Indications relatives, du plus long au plus court ; le descriptif peut en changer le facteur.
    let facteursDescriptif =
        descriptif |> Option.map (fun d ->
            match (Tomlyn.Toml.ToModel(File.ReadAllText d)).TryGetValue "relative_terms" with
            | true, (:? Tomlyn.Model.TomlTable as r) -> [ for kv in r -> kv.Key, Convert.ToDouble kv.Value ] |> Map.ofList
            | _ -> Map.empty)
        |> Option.defaultValue Map.empty
    let relatifs =
        let t = section table "relative-terms"
        [ for kv in t ->
            let e = kv.Value :?> Tomlyn.Model.TomlTable
            let progressif = match e.TryGetValue "gradual" with | true, (:? bool as b) -> b | _ -> false
            let facteur = facteursDescriptif |> Map.tryFind kv.Key |> Option.defaultValue (nombre e "factor")
            kv.Key, facteur, progressif ]
        |> List.sortByDescending (fun (k, _, _) -> k.Length)
    for k in facteursDescriptif.Keys do
        if not (relatifs |> List.exists (fun (r, _, _) -> r = k)) then failwithf "relative_terms: %s is not in [relative-terms]" k
    /// Indication relative d'un texte court : (terme, facteur, progressive).
    let reconnaitreRelatif (texte: string) =
        let n = normaliser texte
        if n.Trim().Split(' ').Length > 6 then None
        else
            relatifs |> List.tryFind (fun (k, _, _) -> n.Contains(" " + k.Replace('-', ' ') + " "))
            |> Option.map (fun (k, fa, g) -> k, fa, g || n.Contains " peu a peu " || n.Contains " poco a poco ")

    // 1. Indications de la partition, une par position (la première portée qui en porte une).
    let indications =
        evs
        |> List.filter (fun e -> (e.Type = "text" || e.Type = "mark") && not e.Grace)
        |> List.choose (fun e -> reconnaitre (String.Join(" ", e.Valeurs)) |> Option.map (fun k -> tick div e.Rondes, k, String.Join(" ", e.Valeurs)))
        |> List.distinctBy (fun (t, _, _) -> t)
        |> List.sortBy (fun (t, _, _) -> t)

    // Terme initial : celui de la partition au début, sinon celui du descriptif (tempo_marking).
    let termeDescriptif =
        descriptif |> Option.bind (fun d ->
            let m = Tomlyn.Toml.ToModel(File.ReadAllText d)
            match m.TryGetValue "tempo_marking" with
            | true, (:? string as s) -> reconnaitre s
            | _ -> None)
    let indications0 =
        match indications with
        | (0, _, _) :: _ -> indications
        | _ ->
            match termeDescriptif with
            | Some k -> (0, k, "(descriptif)") :: indications
            | None -> failwith "no tempo marking at the start, neither in the score nor in the description"

    // 1 bis. Indications relatives, là où il n'y a pas de terme absolu.
    let relatives =
        let absolus = indications0 |> List.map (fun (t, _, _) -> t) |> Set.ofList
        evs
        |> List.filter (fun e -> e.Type = "text" && not e.Grace)
        |> List.choose (fun e -> reconnaitreRelatif (String.Join(" ", e.Valeurs)) |> Option.map (fun r -> tick div e.Rondes, r))
        |> List.filter (fun (t, _) -> not (absolus.Contains t))
        |> List.distinctBy fst
        |> List.sortBy fst
    let finMorceau = f.Pistes |> List.collect (fun p -> fst (Midi.notes p)) |> List.map (fun n -> n.Fin) |> List.fold max 0
    let ticksIndications = (indications0 |> List.map (fun (t, _, _) -> t)) @ (relatives |> List.map fst) |> List.sort
    /// Fin d'une indication progressive : l'indication suivante, sinon la fin du morceau.
    let finRampe t0 = ticksIndications |> List.tryFind (fun t -> t > t0) |> Option.defaultValue finMorceau


    // 2. Points de changement : indications, changements de mesure (la battue change avec la mesure), et une
    //    noire sur deux pendant une indication progressive.
    let points =
        (indications0 |> List.map (fun (t, k, src) -> t, Absolu(k, src)))
        @ (relatives |> List.map (fun (t, (k, fa, g)) -> t, Relatif(k, fa, g)))
        @ (sigsEcrites |> List.map (fun (t, _, _) -> max 0 t, Pas))
        @ [ for (t0, (_, _, g)) in relatives do
              if g then
                  let t1 = finRampe t0
                  for t in t0 + 2 * div .. 2 * div .. t1 - 1 -> t, Pas ]
        |> List.groupBy fst
        |> List.map (fun (t, l) ->
            t, (l |> List.map snd |> List.tryFind (function Absolu _ -> true | _ -> false))
               |> Option.orElse (l |> List.map snd |> List.tryFind (function Relatif _ -> true | _ -> false))
               |> Option.defaultValue Pas)
        |> List.sortBy fst

    let mutable terme = ""
    // Échelle du descriptif (tempo_scale, 1 par défaut) : multiplie les tempos tirés des indications ; les
    // [[tempo]] du descriptif, en bpm absolus, n'y sont pas soumis.
    let echelle =
        match descriptif with
        | None -> 1.0
        | Some d ->
            match (Tomlyn.Toml.ToModel(File.ReadAllText d)).TryGetValue "tempo_scale" with
            | true, (:? float as x) -> x
            | true, (:? int64 as n) -> float n
            | true, x -> failwithf "%s: tempo_scale %O, expected a number" (Path.GetFileName d) x
            | _ -> 1.0
    if echelle < 0.25 || echelle > 4.0 then failwithf "tempo_scale %g, expected 0.25 to 4" echelle

    // facteur des indications relatives sur le terme en cours ; rampe : (début, fin, facteur de départ, d'arrivée, terme)
    let mutable facteur = 1.0
    let mutable rampe: (int * int * float * float * string) option = None
    let mutable relatif = ""
    let carteBase =
        [ for (t, ind) in points do
            // une rampe arrivée à son terme laisse son facteur d'arrivée
            match rampe with
            | Some(_, t1, _, f1, _) when t >= t1 -> facteur <- f1; rampe <- None
            | _ -> ()
            match ind with
            | Absolu(k, _) -> terme <- k; facteur <- 1.0; rampe <- None; relatif <- ""
            | Relatif(k, fa, false) -> facteur <- fa; rampe <- None; relatif <- k
            | Relatif(k, fa, true) -> rampe <- Some(t, finRampe t, facteur, facteur * fa, k); relatif <- k
            | Pas -> ()
            let fa, detail =
                match rampe with
                | Some(t0, t1, f0, f1, k) ->
                    let x = f0 + (f1 - f0) * float (t - t0) / float (t1 - t0)
                    x, sprintf " × %.2f (%s, gradually to × %.2f)" x k f1
                | None -> facteur, (if relatif = "" then "" else sprintf " × %.2f (%s)" facteur relatif)
            let _, num, den = sigA t
            let battue, noire, unite, origine = tempoDe terme num den
            let etiquette =
                sprintf "%s%s%s: %s = %.0f, middle of %s in interpretation.toml" terme detail
                    (if echelle = 1.0 then "" else sprintf " × %g (tempo_scale)" echelle) unite battue origine
            yield t, noire * fa * echelle, etiquette ]

    // 3. Corrections du descriptif : [[tempo]] bar, beat, bpm.
    // breath = true : la respiration de la double barre précédente est déplacée là (Été I, mesure 52 : le sol
    // qui finit le coucou est écrit après la barre).
    let mutable souffles: int list = []
    let corrections =
        match descriptif with
        | None -> []
        | Some d ->
            let m = Tomlyn.Toml.ToModel(File.ReadAllText d)
            match m.TryGetValue "tempo" with
            | true, (:? Tomlyn.Model.TomlTableArray as a) ->
                [ for c in a do
                    let mesure = int (nombre c "bar")
                    let temps = match c.TryGetValue "beat" with | true, _ -> nombre c "beat" - 1.0 | _ -> 0.0
                    // tick du début de la mesure demandée
                    let t0 = Seq.initInfinite id |> Seq.map (fun k -> k * div / 4) |> Seq.find (fun t ->
                                let (ms, _, _, _) = Midi.position div sigs t in ms >= mesure)
                    let (_, _, (num, den), tickTemps) = Midi.position div sigs t0
                    let t = t0 + int (temps * float tickTemps)
                    match c.TryGetValue "breath" with
                    | true, (:? bool as b) when b -> souffles <- t :: souffles
                    | _ -> ()
                    match c.TryGetValue "marking", c.TryGetValue "bpm" with
                    | (false, _), (false, _) -> ()   // breath seul : la respiration déplacée, sans toucher au tempo
                    | _ ->
                    match c.TryGetValue "marking" with
                    | true, (:? string as s) ->
                        // une indication que la partition a oubliée (Été I, mesure 52 : le « Tempo primo » du rappel de A)
                        let k = match reconnaitre s with Some k -> k | None -> failwithf "[[tempo]] bar = %d: unknown marking \"%s\"" mesure s
                        let v, noire, unite, origine = tempoDe k num den
                        yield t, noire * echelle, sprintf "%s: %s = %.0f, middle of %s ; [[tempo]] bar = %d marking in the description" k unite v origine mesure
                    | _ ->
                    let battue = nombre c "bpm"
                    let noire = enNoires (battueDe num den) num den battue
                    yield t, noire, sprintf "%s = %.0f, [[tempo]] bar = %d in the description" (battueDe num den) battue mesure ]
            | _ -> []

    let carteCorrigee0 =
        let corrigees = corrections |> List.map (fun (t, _, _) -> t) |> Set.ofList
        // une correction interrompt l'indication progressive en cours : ses pas suivants tombent, jusqu'à la
        // prochaine indication de la partition (Clair de lune, mesure 25 : l'animé se relâche au « diminuendo molto »)
        let pasDeRampe (l: string) = l.Contains "gradually"
        let coupe t =
            corrections |> List.exists (fun (tc, _, _) ->
                tc < t && not (carteBase |> List.exists (fun (tb, _, l) -> tb > tc && tb <= t && not (pasDeRampe l))))
        (carteBase |> List.filter (fun (t, _, l) -> not (corrigees.Contains t) && not (pasDeRampe l && coupe t))) @ corrections
        |> List.sortBy (fun (t, _, _) -> t)

    // 3 ter. « Tempo primo » (ou « Tempo I ») : le tempo du début du mouvement, correction du descriptif comprise.
    let primos =
        evs
        |> List.filter (fun e -> e.Type = "text" && not e.Grace)
        |> List.filter (fun e -> let n = normaliser (String.Join(" ", e.Valeurs)) in n.Contains " tempo primo " || n.Trim() = "tempo i")
        |> List.map (fun e -> tick div e.Rondes)
        |> List.distinct
        |> List.filter (fun t -> t > 0 && not (corrections |> List.exists (fun (tc, _, _) -> tc = t)))
    let carteCorrigee =
        match carteCorrigee0 with
        | [] -> []
        | (_, n0, _) :: _ ->
            let ps = Set.ofList primos
            (carteCorrigee0 |> List.filter (fun (t, _, _) -> not (ps.Contains t)))
            @ [ for t in primos ->
                  let _, num, den = sigA t
                  let b = battueDe num den
                  let v = match b with "eighth" -> n0 * 2.0 | "dotted-quarter" -> n0 / 1.5 | "half" -> n0 / 2.0 | "bar" -> n0 / (4.0 * float num / float den) | _ -> n0
                  t, n0, sprintf "tempo primo: %s = %.0f, tempo of bar 1" b v ]
            |> List.sortBy (fun (t, _, _) -> t)

    // 3 bis. Retour sans indication à une mesure déjà jouée (Été I, mesure 52 : 4/4 → 3/8) : on reprend le tempo
    // qu'avait cette mesure, au lieu de relire la dernière indication dans l'unité de la nouvelle mesure
    // (« Allegro » du 4/4 devenu un Allegro à un temps). Un [[tempo]] au même endroit l'emporte.
    let carteSansRubato =
        // une levée commence avant 0 : avant la première indication, c'est son tempo
        let tempoDans t =
            carteCorrigee |> List.filter (fun (t2, _, _) -> t2 <= t) |> List.tryLast
            |> Option.defaultWith (fun () -> List.head carteCorrigee) |> fun (_, n, _) -> n
        let reprises =
            [ for (t, num, den) in sigsEcrites do
                let marquee = indications0 |> List.exists (fun (ti, _, _) -> ti = t) || List.contains t primos
                let corrigee = corrections |> List.exists (fun (tc, _, _) -> tc = t)
                if t > 0 && not marquee && not corrigee then
                    match sigsEcrites |> List.filter (fun (t0, n0, d0) -> t0 < t && n0 = num && d0 = den) |> List.tryLast with
                    | Some(t0, _, _) ->
                        let (m0, _, _, _) = Midi.position div sigs t0
                        let n = tempoDans t0
                        let b = battueDe num den
                        let v = match b with "eighth" -> n * 2.0 | "dotted-quarter" -> n / 1.5 | "half" -> n / 2.0 | "bar" -> n / (4.0 * float num / float den) | _ -> n
                        yield t, n, sprintf "%s = %.0f, tempo of bar %d, back to %d/%d without marking" b v m0 num den
                    | None -> () ]
        let ticks = reprises |> List.map (fun (t, _, _) -> t) |> Set.ofList
        (carteCorrigee |> List.filter (fun (t, _, _) -> not (ticks.Contains t))) @ reprises |> List.sortBy (fun (t, _, _) -> t)
        // deux tempos égaux qui se suivent : le second ne change rien. Fusionnés à la fin seulement : plus tôt,
        // une indication pouvait disparaître derrière un tempo provisoire que la suite remplace (Été I, mesure 78)
        |> List.fold (fun acc (t, n, l) -> match acc with (_, n0, _) :: _ when n0 = n -> acc | _ -> (t, n, l) :: acc) []
        |> List.rev

    // 3 quater. Rubato : arc de tempo de chaque phrase, sur une grille d'une croche.
    let rubato =
        match descriptif with
        | None -> 0.0
        | Some d ->
            match (Tomlyn.Toml.ToModel(File.ReadAllText d)).TryGetValue "rubato" with
            | true, (:? float as x) -> x
            | true, (:? int64 as n) -> float n
            | true, x -> failwithf "%s: rubato %O, expected a number (1.0 = the table's arc)" (Path.GetFileName d) x
            | _ -> 0.0
    let debutMesure (mesure: int) =
        Seq.initInfinite id |> Seq.map (fun k -> k * div / 4) |> Seq.find (fun t -> let (ms, _, _, _) = Midi.position div sigs t in ms >= mesure)
    let phrasesDeclarees =
        match descriptif with
        | None -> []
        | Some d ->
            match (Tomlyn.Toml.ToModel(File.ReadAllText d)).TryGetValue "phrases" with
            | true, (:? Tomlyn.Model.TomlArray as a) -> [ for x in a -> debutMesure (int (Convert.ToInt64 x)) ]
            | true, x -> failwithf "phrases %O, expected a list of bar numbers" x
            | _ -> []
    let carte =
        if rubato = 0.0 then carteSansRubato
        else
        let tr = section table "rubato"
        let retenueDebut, largeurFin = nombre tr "start" * rubato, nombre tr "end" * rubato
        let largeurFinale = nombre tr "final_end" * rubato   // la dernière phrase du morceau : le ritardando final
        let mesureTicks = let (_, num, den) = sigA 0 in div * 4 * num / den
        let fenDebut, fenFin = int (nombre tr "start_bars" * float mesureTicks), int (nombre tr "end_bars" * float mesureTicks)
        let tempoBase tick = carteSansRubato |> List.filter (fun (t0, _, _) -> t0 <= tick) |> List.tryLast |> Option.map (fun (_, n, _) -> n) |> Option.defaultValue 120.0
        // sections : bornes des indications non progressives, des corrections et des « Tempo primo »
        let bornesSections =
            [ 0; finMorceau ]
            @ (indications0 |> List.map (fun (t, _, _) -> t))
            @ (relatives |> List.filter (fun (_, (_, _, g)) -> not g) |> List.map fst)
            @ (corrections |> List.map (fun (t, _, _) -> t)) @ primos
            |> List.filter (fun t -> t >= 0 && t <= finMorceau) |> List.distinct |> List.sort
        let bornesPhrases = bornesSections @ phrasesDeclarees |> List.filter (fun t -> t <= finMorceau) |> List.distinct |> List.sort
        let pas = div / 2
        // facteur de durée brut en t : retenue au début de la phrase, élargissement à la fin (carré : doux puis net)
        let brut tick =
            match bornesPhrases |> List.pairwise |> List.tryFind (fun (a, b) -> tick >= a && tick < b) with
            | None -> 1.0
            | Some(a, b) ->
                let longueur = b - a
                // retenue au départ d'une section seulement : une phrase qui en suit une autre repart à tempo (sinon,
                // élargissement puis retenue : un double frein, « un trou de mémoire » (Gnossienne 1) ;
                // l'élargissement de fin ne prend pas plus du tiers de la phrase
                let fd = if List.contains a bornesSections then min fenDebut (longueur / 2) else 0
                let ff = min fenFin (longueur / 3)
                let u0 = if fd > 0 then max 0.0 (1.0 - float (tick - a) / float fd) else 0.0
                let u1 = if ff > 0 then max 0.0 (1.0 - float (b - tick) / float ff) else 0.0
                1.0 + retenueDebut * u0 * u0 + (if b = finMorceau then largeurFinale else largeurFin) * u1 * u1
        // normalisation par section : même durée qu'avant le rubato
        let facteur =
            let normes =
                bornesSections |> List.pairwise |> List.map (fun (a, b) ->
                    let grille = [ a .. pas .. b - 1 ]
                    let poids = grille |> List.map (fun x -> float pas / tempoBase x)
                    let k = List.map2 (fun w x -> w * brut x) poids grille |> List.sum
                    (a, b), k / List.sum poids)
            fun tick ->
                match normes |> List.tryFind (fun ((a, b), _) -> tick >= a && tick < b) with
                | Some(_, k) -> brut tick / k
                | None -> 1.0
        let grille = [ 0 .. pas .. finMorceau - 1 ]
        let ticks = (carteSansRubato |> List.map (fun (t, _, _) -> t)) @ grille |> List.distinct |> List.sort
        let etiquette tick = carteSansRubato |> List.tryFind (fun (t0, _, _) -> t0 = tick) |> Option.map (fun (_, _, l) -> l)
        [ for tick in ticks ->
            let n = tempoBase tick / facteur tick
            match etiquette tick with
            | Some l -> tick, n, l
            | None -> tick, n, "rubato" ]

    // 4. Points d'orgue : la note la plus longue qui commence là est tenue `allongement` fois ; sur un
    //    silence, c'est le silence qui l'est, jusqu'à la note suivante.
    let allongement = nombre (section table "fermata") "stretch"
    let toutesNotes = f.Pistes |> List.collect (fun p -> fst (Midi.notes p))
    let tempoA tick = carte |> List.filter (fun (t, _, _) -> t <= tick) |> List.tryLast |> Option.map (fun (_, n, _) -> n) |> Option.defaultValue 120.0
    let orgues =
        evs
        |> List.filter (fun e -> e.Type = "script" && e.Valeurs = [ "fermata" ] && not e.Grace)
        |> List.map (fun e -> tick div e.Rondes)
        |> List.distinct
        |> List.choose (fun t ->
            let ns = toutesNotes |> List.filter (fun n -> n.Debut = t)
            if not ns.IsEmpty then Some(t, ns |> List.map (fun n -> n.Fin) |> List.max)
            else
                // point d'orgue sur un silence (Été III, mesure 5) : le silence s'allonge jusqu'à la reprise
                match toutesNotes |> List.filter (fun n -> n.Debut > t) |> List.map (fun n -> n.Debut) with
                | [] -> None
                | reprises -> Some(t, List.min reprises))
    // 4 bis. Respiration à une double barre où la mesure ou le tempo change (Été I, mesures 30 et 51) : un
    //    silence de `respiration` secondes juste avant la barre, quand les dernières notes, raccourcies par le
    //    phrasé, sont déjà relâchées. Une fenêtre de quelques ticks jouée très lentement : les notes ne
    //    ralentissent pas (ralentir le dernier temps ne s'entend pas comme un arrêt).
    let respiration = nombre (section table "double_bar") "pause_s"
    let changements = Set.ofList ((carteSansRubato |> List.map (fun (t, _, _) -> t)) @ (sigsEcrites |> List.map (fun (t, _, _) -> t)))
    let respirations =
        evs
        |> List.filter (fun e -> e.Type = "bar" && e.Valeurs = [ "||" ] && not e.Grace)
        |> List.map (fun e -> tick div e.Rondes)
        |> List.distinct
        |> List.filter (fun t -> t > 0 && changements.Contains t)
        |> fun barres ->
            // respiration écrite (\breathe) : un silence là où elle tombe ; dans la mesure qui suit une double
            // barre, elle remplace la respiration tacite de cette barre (Été I, mesure 52 : le sol qui finit le
            // coucou est écrit après la barre, la respiration après lui)
            let ecrites = evs |> List.filter (fun e -> e.Type = "breathe" && not e.Grace) |> List.map (fun e -> tick div e.Rondes) |> List.distinct
            let mesureDe t = let (m, _, _, _) = Midi.position div sigs t in m
            let remplacees = barres |> List.filter (fun b -> ecrites |> List.exists (fun s -> s > b && mesureDe s = mesureDe b)) |> Set.ofList
            (barres |> List.filter (fun b -> not (remplacees.Contains b))) @ ecrites |> List.distinct |> List.sort
        |> fun barres ->
            // une respiration déplacée (breath = true) remplace celle de la dernière double barre avant elle
            let deplacees = souffles |> List.choose (fun s -> barres |> List.filter (fun b -> b <= s) |> List.tryLast) |> Set.ofList
            (barres |> List.filter (fun b -> not (deplacees.Contains b))) @ souffles |> List.sort
        // fenêtre la plus courte possible (les notes y sont déjà relâchées), mais assez longue pour que son
        // tempo reste au-dessus de 4 à la noire : le format MIDI ne peut pas écrire plus lent (24 bits)
        |> List.map (fun t -> t - 2 - max (div / 32) (int (ceil (4.0 * float div * respiration / 60.0))), t - 2)
    let metas =
        [ if levee > 0 then yield { Midi.Tick = 0; Midi.Ev = Midi.metaLevee levee }
          for (t, n, l) in carte do
            yield { Midi.Tick = t; Midi.Ev = Midi.tempoMeta n }
            // repère pour bank play, qui annonce le prochain tempo : le début de l'étiquette (« allegro: eighth = 128 »),
            // pas à chaque pas du rubato
            if l <> "rubato" then
                let court = match l.IndexOf ", " with -1 -> l | i -> l.Substring(0, i)
                yield { Midi.Tick = t; Midi.Ev = Midi.Meta(0x01, Text.Encoding.UTF8.GetBytes("tempo " + court)) }
          for (t0, t1) in orgues do
              yield { Midi.Tick = t0; Midi.Ev = Midi.tempoMeta (tempoA t0 / allongement) }
              // reprise, sauf si la carte change déjà de tempo à cet endroit
              if not (carte |> List.exists (fun (t, _, _) -> t = t1)) then
                  yield { Midi.Tick = t1; Midi.Ev = Midi.tempoMeta (tempoA t1) }
          for (t0, t1) in respirations do
              // repère pour phrase.fsx, qui relâche avant lui toute note encore tenue
              yield { Midi.Tick = t0; Midi.Ev = Midi.Meta(0x01, Text.Encoding.ASCII.GetBytes "breath") }
              yield { Midi.Tick = t0; Midi.Ev = Midi.tempoMeta (60.0 * float (t1 - t0) / float div / respiration) }
              yield { Midi.Tick = t1; Midi.Ev = Midi.tempoMeta (tempoA t1) } ]

    // 5. Écriture : tous les anciens tempos retirés, la carte dans la première piste.
    // avec les mesures de la partition, ses chiffrages remplacent ceux du MIDI
    let sansTempo (p: Midi.Piste) =
        { p with Evenements = p.Evenements |> List.filter (fun h ->
                    match h.Ev with
                    | Midi.Meta(0x51, _) -> false
                    | Midi.Meta(0x58, _) -> signaturesReelles.IsNone
                    | _ -> true) }
    let chiffrages =
        match signaturesReelles with
        | Some s ->
            s |> List.map (fun (a, n, d) ->
                { Midi.Tick = a; Midi.Ev = Midi.Meta(0x58, [| byte n; byte (int (Math.Log2(float d))); 24uy; 8uy |]) })
        | None -> []
    let pistes =
        f.Pistes |> List.mapi (fun i p ->
            let p = sansTempo p
            if i = 0 then { p with Evenements = p.Evenements @ chiffrages @ metas } else p)
    Midi.ecrire sortie { f with Pistes = pistes }

    let mesureDe t = let (m, temps, _, _) = Midi.position div sigs t in if temps = 0.0 then string m else sprintf "%d beat %g" m (temps + 1.0)
    printfn "%s: tempo map (quarter notes per minute)" (Path.GetFileName entree)
    for (t, n, l) in carteSansRubato do
        printfn "  bar %-12s quarter = %3.0f  %s" (mesureDe t) n l
    if rubato <> 0.0 then
        let nb = phrasesDeclarees.Length
        printfn "  rubato ×%g: an arc on each phrase (sections between markings%s), section durations kept ([rubato] in interpretation.toml)" rubato
            (if nb = 0 then "" else sprintf ", cut at the %d phrase start(s) of the description" nb)
    if not orgues.IsEmpty then
        let ms = orgues |> List.map (fun (t, _) -> let (m, _, _, _) = Midi.position div sigs t in string m)
        printfn "  fermatas: bars %s, held ×%g ([fermata] stretch in interpretation.toml)" (String.Join(", ", ms)) allongement
    if not respirations.IsEmpty then
        let ms = respirations |> List.map (fun (_, t) -> mesureDe (t + 2))
        printfn "  breaths (double bars, \\breathe in the score, or breath = true in the description): before bar %s, silence of %g s ([double_bar] pause_s in interpretation.toml)" (String.Join(", ", ms)) respiration
    // Tempo au début de chaque partie (repères de la partition), pour savoir quoi écrire dans [[tempo]].
    let reperes =
        f.Pistes |> List.collect (fun p -> p.Evenements |> List.choose (fun h ->
            match h.Ev with Midi.Meta(0x06, d) -> Some(h.Tick, Text.Encoding.UTF8.GetString(d).Trim()) | _ -> None))
        |> List.distinct |> List.sortBy fst
    if not reperes.IsEmpty then
        // dans la battue de la mesure, comme bpm dans [[tempo]]
        let enBattue t =
            let _, num, den = sigA t
            let battue = battueDe num den
            let n = tempoA t
            let v = match battue with "eighth" -> n * 2.0 | "dotted-quarter" -> n / 1.5 | "half" -> n / 2.0 | "bar" -> n / (4.0 * float num / float den) | _ -> n
            sprintf "%s = %.0f" battue v
        printfn "  parts (in the beat of the bar, as bpm in [[tempo]]):"
        for (t, nom) in reperes do printfn "    %-3s bar %-12s %s" nom (mesureDe t) (enBattue t)
    let carteFinale = Midi.carteTempo (Midi.lire sortie)
    let derniere = toutesNotes |> List.map (fun n -> n.Fin) |> List.max
    let s = Midi.secondes div carteFinale derniere
    printfn "  duration: %d min %02d s" (int s / 60) (int s % 60)
    if montrer then
        File.Delete sortie
        let nom = descriptif |> Option.map Path.GetFileName |> Option.defaultValue "<movement>.toml"
        printfn "  to change it:"
        printfn "    from a bar, in %s:  [[tempo]]  bar = N  bpm = X  (beat = T to start inside the bar)" nom
        printfn "      bpm counts the beat of the bar: quarter, dotted quarter in 6/8 and 12/8, whole bar in 3/8;"
        printfn "      add another [[tempo]] where the old tempo comes back"
        printfn "    the whole movement, in %s:  tempo_scale = 0.9  (10 %% slower)" nom
        printfn "    every work with the same marking: its range in interpretation.toml"
        printfn "    then: bank run"
    ()
