// Simile : les liaisons que l'édition marque une fois, reportées sur les passages identiques.
//
//   dotnet fsi bank/simile.fsx <mouvement.mid> [--events <fichier.events.tsv>]
//
// Convention baroque : l'articulation est notée à la première occurrence d'une figure, l'interprète
// l'étend aux répétitions et aux marches. Une figure est une liaison marquée : le rythme, la place dans
// la mesure et le contour des intervalles (classes de taille, pour reconnaître une marche transposée) de
// ses notes (et des deux notes qui encadrent une liaison de deux notes, figure trop banale seule). La même figure sur des notes sans liaison, dans la même section (entre deux repères ou
// changements de mesure), reçoit la liaison du modèle. Le modèle est de la même portée, ou d'une autre
// portée qui joue la même figure au même instant (doublure que l'édition n'a liée qu'une fois).
//
// Pour l'instant : rapport seul (ce qui serait reporté), rien n'est écrit.
#r "nuget: Tomlyn, 0.19.0"
#load "Midi.fs" "Interpretation.fs"
open System
open System.IO
open Interpretation

let args = fsi.CommandLineArgs |> Array.skip 1
let entree = Path.GetFullPath args[0]
let option nom = args |> Array.tryFindIndex ((=) nom) |> Option.map (fun i -> args[i + 1])
let evenementsChemin = option "--events" |> Option.defaultValue (cheminEvenements entree)

let f = Midi.lire entree
let div = f.Division
let sigs = Midi.signatures f
let evs = lireEvenements evenementsChemin |> List.filter (fun e -> not e.Grace)

type Note = { Pos: float; Hauteur: int; Duree: float; Mesure: int; Temps: int; DansMesure: float }

/// Notes d'une portée, une par instant (la plus aiguë d'un accord).
let notes portee =
    evs |> List.filter (fun e -> e.Portee = portee && e.Type = "note")
    |> List.groupBy (fun e -> e.Rondes) |> List.sortBy fst
    |> List.map (fun (p, l) ->
        let e = l |> List.maxBy (fun e -> int e.Valeurs[0])
        let (m, temps, _, _) = Midi.position div sigs (tick div p)
        { Pos = p; Hauteur = int e.Valeurs[0]; Duree = float e.Valeurs[1]; Mesure = m; Temps = int (floor (temps + 1e-6)); DansMesure = Math.Round(temps, 6) })
    |> Array.ofList

/// Liaisons d'une portée en indices de notes (début, fin).
let liaisons portee (ns: Note[]) =
    let indice p = ns |> Array.tryFindIndex (fun n -> abs (n.Pos - p) < 1e-6)
    let l = evs |> List.filter (fun e -> e.Portee = portee && e.Type = "slur")
            |> List.map (fun e -> e.Rondes, e.Valeurs = [ "-1" ]) |> List.sortBy fst
    let rec go acc ouvert = function
        | (p, true) :: r -> go acc (indice p) r
        | (p, false) :: r ->
            (match ouvert, indice p with
             | Some i, Some j -> go ((i, j) :: acc) None r
             | _ -> go acc None r)
        | [] -> List.rev acc
    go [] None l

/// Classe d'intervalle signée : unisson, seconde, tierce, quarte, quinte, sixte, septième, au-delà.
let classe d =
    let a = abs d
    let c = if a = 0 then 0 elif a <= 2 then 1 elif a <= 4 then 2 elif a = 5 then 3 elif a <= 7 then 4
            elif a <= 9 then 5 elif a <= 11 then 6 else 7
    sign d * c

let nomsNotes = [| "c"; "cis"; "d"; "ees"; "e"; "f"; "fis"; "g"; "aes"; "a"; "bes"; "b" |]
let noms (ns: Note[]) i j = [ for k in i .. j -> nomsNotes[ns[k].Hauteur % 12] ] |> String.concat " "

/// Repères (\mark) et changements de mesure : une liaison ne sert de modèle que dans sa section.
let reperes = evs |> List.filter (fun e -> e.Type = "mark" || e.Type = "time") |> List.map (fun e -> e.Rondes) |> List.sort
let section (pos: float) = reperes |> List.filter (fun r -> r <= pos + 1e-6) |> List.length

/// Figure d'une liaison : sa section, la place dans la mesure de sa première note, le rythme et les
/// classes d'intervalles de ses notes. Une liaison de deux notes est une figure trop banale : elle prend
/// aussi la note d'avant et celle d'après.
let figure (ns: Note[]) (i, j) =
    let a, z = (if j - i = 1 then i - 1, j + 1 else i, j)
    if a < 0 || z >= ns.Length then None
    else
        let place = ns[i].DansMesure
        let notes =
            [ for k in a .. z ->
                Math.Round(ns[k].Pos - ns[i].Pos, 6),
                (if k < i || k > j then 0.0 else Math.Round(ns[k].Duree, 6)),     // voisines : attaque seule
                (if k = a then 0 else classe (ns[k].Hauteur - ns[k - 1].Hauteur)) ]
        Some(section ns[i].Pos, place, notes)

let portees = evs |> List.filter (fun e -> e.Type = "note") |> List.map (fun e -> e.Portee) |> List.distinct
let donnees = portees |> List.map (fun p -> let ns = notes p in p, ns, liaisons p ns)

// modèles : chaque liaison marquée, par figure ; la longueur de la liaison fait partie de la figure
let modeles =
    [ for (p, ns, ls) in donnees do
        for (i, j) in ls do
            match figure ns (i, j) with
            | Some f -> yield (p, j - i, f), (p, ns[i], noms ns i j)
            | None -> () ]
    |> List.groupBy fst |> List.map (fun (k, l) -> k, List.map snd l) |> Map.ofList

/// Doublures : une liaison d'une autre portée sur la même figure au même instant.
let doublures =
    [ for (p, ns, ls) in donnees do
        for (i, j) in ls do
            match figure ns (i, j) with
            | Some f -> yield (Math.Round(ns[i].Pos, 6), j - i, f), (p, ns[i], noms ns i j)
            | None -> () ]
    |> List.groupBy fst |> List.map (fun (k, l) -> k, List.map snd l) |> Map.ofList

let lieu (n: Note) = sprintf "bar %d beat %d" n.Mesure (n.Temps + 1)
let mutable total = 0
for (p, ns, ls) in donnees do
    let couvert = Array.zeroCreate ns.Length
    for (i, j) in ls do for k in i .. j do couvert[k] <- true
    let mutable i = 0
    while i < ns.Length do
        // la plus longue liaison modèle qui commence ici sur des notes libres
        let trouve =
            [ 7 .. -1 .. 1 ] |> List.tryPick (fun len ->
                let j = i + len
                if j < ns.Length && [ i .. j ] |> List.forall (fun k -> not couvert[k]) then
                    figure ns (i, j) |> Option.bind (fun f ->
                        match modeles.TryFind(p, len, f) with
                        | Some m -> Some m
                        | None -> doublures.TryFind(Math.Round(ns[i].Pos, 6), len, f))
                    |> Option.map (fun m -> j, m)
                else None)
        match trouve with
        | Some (j, m) ->
            total <- total + 1
            let (mp, mn, mnoms) = m.Head
            printfn "  %-17s %-10s (%s)   like %s %s (%s)%s" (lieu ns[i]) p (noms ns i j) (lieu mn) mp mnoms
                (if m.Length > 1 then sprintf " (+%d)" (m.Length - 1) else "")
            i <- j + 1
        | None -> i <- i + 1
printfn "%d slur(s) would be added (%d marked)" total (donnees |> List.sumBy (fun (_, _, ls) -> ls.Length))
