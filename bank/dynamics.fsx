// Nuances d'un mouvement : la vélocité de chaque note d'après les nuances écrites dans la partition.
//
//   dotnet fsi bank/dynamics.fsx <entrée.mid> <sortie.mid> [--description <mouvement.toml>]
//
// Chaque portée garde la nuance indiquée (Piano, Forte, Pianissimo, Più piano, ou p/f/pp…) jusqu'à
// la suivante ; les valeurs viennent de [nuances] dans interpretation.toml. « Solo » / « Tutti » sur
// la portée du soliste règlent [solo-tutti] : le soliste passe devant, l'orchestre se retire.
// Le soliste est la voix `soloist = true` du descriptif ; sans elle, la portée qui porte « Solo » (Vivaldi :
// dans un concerto classique, « Solo » sur une flûte veut dire « un seul pupitre », pas le soliste).
// Soufflets (crescendo / decrescendo) : la vélocité glisse vers la nuance qui suit le soufflet, ou d'un
// cran ([dynamics] hairpin_step) s'il n'y en a pas, puis y reste. sf / sfz / fz / rfz accentuent leur
// note seule ([dynamics] sforzando) ; fp attaque forte puis piano, sfp attaque accentué puis piano.
// Les vélocités d'origine (celles de LilyPond) sont remplacées.
#load "Interpretation.fsx"
open System
open System.IO
open Interpretation

let args = fsi.CommandLineArgs |> Array.skip 1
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

let nuanceDe (e: Evenement) =
    match e.Type with
    | "dynamic" when String.Join("", e.Valeurs) = "fp" || String.Join("", e.Valeurs) = "sfp" -> Some "piano"
    | "dynamic" -> signes |> Map.tryFind (String.Join("", e.Valeurs))
    | "text" ->
        let n = normaliser (String.Join(" ", e.Valeurs))
        mots |> List.tryFind (fun (m, _) -> n.Contains(" " + m + " ")) |> Option.map snd
    | _ -> None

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
let passages = if passagesMarques.IsEmpty && solisteDeclare.IsSome then [ 0, Int32.MaxValue ] else passagesMarques
let retraitPossible = not passagesMarques.IsEmpty
/// Nuances d'une portée : les siennes ; pour l'orchestre, aussi celles des autres portées de
/// l'orchestre aux instants où elle n'en écrit pas (un « Presto e Forte » des violons vaut tutti).
let changements portee =
    let siennes = propres portee
    if Some portee = soliste then siennes
    else
        let instants = siennes |> List.map fst |> Set.ofList
        let autres =
            evs |> List.map (fun e -> e.Portee) |> List.distinct
            |> List.filter (fun q -> q <> portee && q <> "-" && Some q <> soliste)
            |> List.collect propres
            |> List.filter (fun (t, _) -> not (instants.Contains t))
            |> List.distinctBy fst
        siennes @ autres |> List.sortBy fst
let enSolo t = passages |> List.exists (fun (a, b) -> t >= a && t < b)
let bonusSoliste = int (nombre st "soloist_in_solo")
let retraitOrchestre = int (nombre st "orchestra_under_solo")

let pas = int (nombre tn "hairpin_step")
let sforzando = int (nombre tn "sforzando")
let niveauDe n = int (nombre tn n)
/// Accents d'une portée : tick → (niveau imposé à la note, s'il y en a un ; vélocité ajoutée).
let accents portee =
    evs |> List.filter (fun e -> e.Portee = portee && e.Type = "dynamic")
    |> List.choose (fun e ->
        let t = tick div e.Rondes
        match String.Join("", e.Valeurs) with
        | "sf" | "sfz" | "fz" | "rfz" | "sfp" -> Some(t, (None, sforzando))
        | "fp" -> Some(t, (Some(niveauDe "forte"), 0))
        | _ -> None)
    |> Map.ofList
/// Soufflets d'une portée : (début, fin, +1 crescendo / -1 decrescendo). Fin : le signe de fin (\!), sinon
/// la nuance suivante de la portée, sinon une mesure de 4/4 plus loin.
let soufflets portee (ch: (int * string) list) =
    let marques =
        evs |> List.filter (fun e -> e.Portee = portee && (e.Type = "cresc" || e.Type = "decresc"))
        |> List.map (fun e -> tick div e.Rondes, (if e.Type = "cresc" then 1 else -1), List.head e.Valeurs = "-1")
        |> List.sortBy (fun (t, _, _) -> t)
    [ for (t0, sens, debut) in marques do
        if debut then
            let finSigne = marques |> List.tryFind (fun (t, _, d) -> t > t0 && not d) |> Option.map (fun (t, _, _) -> t)
            let autreDebut = marques |> List.tryFind (fun (t, _, d) -> t > t0 && d) |> Option.map (fun (t, _, _) -> t)
            let nuance = ch |> List.tryFind (fun (t, _) -> t > t0) |> Option.map fst
            let fin = [ finSigne; autreDebut; nuance ] |> List.choose id |> function [] -> t0 + 4 * div | l -> List.min l
            yield t0, max (t0 + 1) fin, sens ]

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
            // niveau à t : la dernière nuance, puis les soufflets qui ont commencé depuis, enchaînés
            let niveauA t =
                let tc = ch |> List.filter (fun (t0, _) -> t0 <= t) |> List.tryLast |> Option.map fst |> Option.defaultValue 0
                let mutable v = float (niveauDe (nuanceA t))
                let mutable resultat = None
                for (t0, t1, sens) in sfl |> List.filter (fun (t0, _, _) -> t0 >= tc && t0 <= t) do
                    if resultat.IsNone then
                        let cible =
                            match ch |> List.tryFind (fun (tn, _) -> tn > t0 && tn <= t1 + 4 * div) with
                            | Some(_, n) when float (sign (float (niveauDe n) - v)) = float sens -> float (niveauDe n)
                            | _ -> max 1.0 (min 127.0 (v + float (sens * pas)))
                        if t < t1 then resultat <- Some(v + (cible - v) * float (t - t0) / float (t1 - t0))
                        else v <- cible
                int (round (defaultArg resultat v))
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
Midi.ecrire sortie { f with Pistes = pistes }
