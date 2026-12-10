// Nuances d'un mouvement : la vélocité de chaque note d'après les nuances écrites dans la partition.
//
//   dotnet fsi banque/nuances.fsx <entrée.mid> <sortie.mid>
//
// Chaque portée garde la nuance indiquée (Piano, Forte, Pianissimo, Più piano, ou p/f/pp…) jusqu'à
// la suivante ; les valeurs viennent de [nuances] dans interpretation.toml. « Solo » / « Tutti » sur
// la portée du soliste règlent [solo-tutti] : le soliste passe devant, l'orchestre se retire.
// Les vélocités d'origine (celles de LilyPond) sont remplacées.
#load "Interpretation.fsx"
open System
open System.IO
open Interpretation

let args = fsi.CommandLineArgs |> Array.skip 1
let entree, sortie = Path.GetFullPath args[0], Path.GetFullPath args[1]
let option nom = args |> Array.tryFindIndex ((=) nom) |> Option.map (fun i -> args[i + 1])
let evenementsChemin = option "--evenements" |> Option.defaultValue (cheminEvenements entree)

let racine = racineBanque (Path.GetDirectoryName(Path.GetFullPath evenementsChemin))
let table = lireTable racine
let tn = section table "nuances"
let st = section table "solo-tutti"
let f = Midi.lire entree
let div = f.Division
let evs = lireEvenements evenementsChemin |> List.filter (fun e -> not e.Grace)

let depart = tn["depart"] :?> string
// Mots des textes, du plus précis au plus général.
let mots = [ "pianissimo", "pianissimo"; "piu piano", "piu-piano"; "fortissimo", "fortissimo"
             "mezzo piano", "mezzo-piano"; "mezzo forte", "mezzo-forte"; "piano", "piano"; "forte", "forte" ]
let signes = Map [ "pp", "pianissimo"; "p", "piano"; "mp", "mezzo-piano"; "mf", "mezzo-forte"
                   "f", "forte"; "ff", "fortissimo"; "ppp", "pianissimo"; "fff", "fortissimo" ]

let nuanceDe (e: Evenement) =
    match e.Type with
    | "nuance" -> signes |> Map.tryFind (String.Join("", e.Valeurs))
    | "texte" ->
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
let estSolo (e: Evenement) = e.Type = "texte" && (normaliser (String.Join(" ", e.Valeurs))).Contains " solo "
let estTutti (e: Evenement) = e.Type = "texte" && (normaliser (String.Join(" ", e.Valeurs))).Contains " tutti "
let soliste = evs |> List.tryFind estSolo |> Option.map (fun e -> e.Portee)
let passages =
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
let bonusSoliste = int (nombre st "soliste_en_solo")
let retraitOrchestre = int (nombre st "orchestre_sous_solo")

printfn "%s : nuances" (Path.GetFileName entree)
let sigs = Midi.signatures f
let pistes =
    f.Pistes |> List.map (fun p ->
        let ns, autres = Midi.notes p
        if ns.IsEmpty then p
        else
            let portee = Midi.portee p
            let ch = changements portee
            let nuanceA t = ch |> List.filter (fun (t0, _) -> t0 <= t) |> List.tryLast |> Option.map snd |> Option.defaultValue depart
            let ns2 =
                ns |> List.map (fun n ->
                    let niveau = int (nombre tn (nuanceA n.Debut))
                    let ajust =
                        if not (enSolo n.Debut) then 0
                        elif Some portee = soliste then bonusSoliste
                        else retraitOrchestre
                    { n with Velocite = max 1 (min 127 (niveau + ajust)) })
            let resume =
                ch |> List.map (fun (t, n) -> let (m, _, _, _) = Midi.position div sigs t in sprintf "m%d %s" m n)
            printfn "  %-10s %s%s" portee (if resume.IsEmpty then "(" + depart + " partout)" else String.Join(", ", resume))
                (if Some portee = soliste then sprintf "  — soliste, %d passage(s) solo" passages.Length else "")
            Midi.piste p.Nom ns2 autres)
Midi.ecrire sortie { f with Pistes = pistes }
