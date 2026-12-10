// Carte de tempo d'un mouvement, d'après ce que veulent dire ses indications.
//
//   dotnet fsi banque/tempo.fsx <entrée.mid> <sortie.mid> [--descriptif <mouvement.toml>]
//
// Lit les indications de tempo de la partition (<mouvement>.evenements.tsv, à côté du MIDI de la
// banque), les traduit par la table interpretation.toml (milieu de la plage du terme, pour la battue
// de la mesure), allonge les points d'orgue, et remplace tous les tempos du MIDI par cette carte.
// Le descriptif peut corriger : [[tempo]] mesure = N, battue = X (temps = T facultatif, à partir de 1).
#load "Interpretation.fsx"
open System
open System.IO
open Interpretation

let args = fsi.CommandLineArgs |> Array.skip 1
let entree, sortie = Path.GetFullPath args[0], Path.GetFullPath args[1]
let option nom = args |> Array.tryFindIndex ((=) nom) |> Option.map (fun i -> args[i + 1])
let descriptif = option "--descriptif"
let evenementsChemin = option "--evenements" |> Option.defaultValue (cheminEvenements entree)

let racine = racineBanque (Path.GetDirectoryName(Path.GetFullPath evenementsChemin))
let table = lireTable racine
let f = Midi.lire entree
let div = f.Division
let sigs = Midi.signatures f
let evs = lireEvenements evenementsChemin

// Termes de la table, du plus long au plus court : « allegro non molto » avant « allegro ».
let termes =
    let t = section table "termes"
    [ for kv in t -> kv.Key, (kv.Value :?> Tomlyn.Model.TomlTable) ]
    |> List.sortByDescending (fun (k, _) -> k.Length)

/// Terme de tempo d'un texte court (6 mots au plus : un vers du sonnet qui dit « lento » n'en est pas un).
let reconnaitre (texte: string) =
    let n = normaliser texte
    if n.Trim().Split(' ').Length > 6 then None
    else termes |> List.tryFind (fun (k, _) -> n.Contains(" " + k.Replace('-', ' ') + " ")) |> Option.map fst

/// Battue d'une mesure : "noire", "noire pointée" (plusieurs par mesure) ou "mesure" (à un temps).
let battueDe (num: int) (den: int) =
    let b = section table "battue"
    match b.TryGetValue(sprintf "%d/%d" num den) with
    | true, (:? string as s) -> s
    | _ -> if den = 8 && num % 3 = 0 then "noire pointée" else "noire"

/// Noires par minute pour une battue donnée.
let enNoires (battue: string) (num: int) (den: int) (v: float) =
    match battue with
    | "noire pointée" -> v * 1.5
    | "mesure" -> v * 4.0 * float num / float den
    | _ -> v

/// Battements de la battue pour un terme, équivalent en noires par minute, et nom de la battue.
let tempoDe (terme: string) (num: int) (den: int) =
    let t = section table ("termes." + terme)
    let battue = battueDe num den
    let cle = match battue with "noire pointée" -> "composee" | "mesure" -> "un_temps" | _ -> "simple"
    match plage t cle, plage t "simple" with
    | Some(a, b), _ -> let v = round ((a + b) / 2.0) in v, enNoires battue num den v, battue
    | None, Some(a, b) -> let v = round ((a + b) / 2.0) in v, v, "noire"   // terme lent : battu à la noire
    | _ -> failwithf "terme %s sans plage" terme

let sigA tick = sigs |> List.filter (fun (t, _, _) -> t <= tick) |> List.last

// 1. Indications de la partition, une par position (la première portée qui en porte une).
let indications =
    evs
    |> List.filter (fun e -> e.Type = "texte" && not e.Grace)
    |> List.choose (fun e -> reconnaitre (String.Join(" ", e.Valeurs)) |> Option.map (fun k -> tick div e.Rondes, k, String.Join(" ", e.Valeurs)))
    |> List.distinctBy (fun (t, _, _) -> t)
    |> List.sortBy (fun (t, _, _) -> t)

// Terme initial : celui de la partition au début, sinon celui du descriptif (tempo_indication).
let termeDescriptif =
    descriptif |> Option.bind (fun d ->
        let m = Tomlyn.Toml.ToModel(File.ReadAllText d)
        match m.TryGetValue "tempo_indication" with
        | true, (:? string as s) -> reconnaitre s
        | _ -> None)
let indications0 =
    match indications with
    | (0, _, _) :: _ -> indications
    | _ ->
        match termeDescriptif with
        | Some k -> (0, k, "(descriptif)") :: indications
        | None -> failwith "aucune indication de tempo au début, ni dans la partition ni dans le descriptif"

// 2. Points de changement : indications et changements de mesure (la battue change avec la mesure).
let points =
    (indications0 |> List.map (fun (t, k, src) -> t, Some(k, src)))
    @ (sigs |> List.map (fun (t, _, _) -> t, None))
    |> List.groupBy fst
    |> List.map (fun (t, l) -> t, l |> List.tryPick snd)
    |> List.sortBy fst

let mutable terme = ""
let carteBase =
    [ for (t, ind) in points do
        match ind with
        | Some(k, _) -> terme <- k
        | None -> ()
        let _, num, den = sigA t
        let battue, noire, unite = tempoDe terme num den
        yield t, noire, sprintf "%s (%s = %.0f)" terme unite battue ]
    |> List.fold (fun acc (t, n, l) -> match acc with (_, n0, _) :: _ when n0 = n -> acc | _ -> (t, n, l) :: acc) []
    |> List.rev

// 3. Corrections du descriptif : [[tempo]] mesure, temps, battue.
let corrections =
    match descriptif with
    | None -> []
    | Some d ->
        let m = Tomlyn.Toml.ToModel(File.ReadAllText d)
        match m.TryGetValue "tempo" with
        | true, (:? Tomlyn.Model.TomlTableArray as a) ->
            [ for c in a do
                let mesure = int (nombre c "mesure")
                let temps = match c.TryGetValue "temps" with | true, _ -> nombre c "temps" - 1.0 | _ -> 0.0
                // tick du début de la mesure demandée
                let t0 = Seq.initInfinite id |> Seq.map (fun k -> k * div / 4) |> Seq.find (fun t ->
                            let (ms, _, _, _) = Midi.position div sigs t in ms >= mesure)
                let (_, _, (num, den), tickTemps) = Midi.position div sigs t0
                let t = t0 + int (temps * float tickTemps)
                let battue = nombre c "battue"
                let noire = enNoires (battueDe num den) num den battue
                yield t, noire, sprintf "correction du descriptif (battue = %.0f)" battue ]
        | _ -> []

let carte =
    let corrigees = corrections |> List.map (fun (t, _, _) -> t) |> Set.ofList
    (carteBase |> List.filter (fun (t, _, _) -> not (corrigees.Contains t))) @ corrections
    |> List.sortBy (fun (t, _, _) -> t)

// 4. Points d'orgue : la note la plus longue qui commence là est tenue `allongement` fois.
let allongement = nombre (section table "fermata") "allongement"
let toutesNotes = f.Pistes |> List.collect (fun p -> fst (Midi.notes p))
let tempoA tick = carte |> List.filter (fun (t, _, _) -> t <= tick) |> List.tryLast |> Option.map (fun (_, n, _) -> n) |> Option.defaultValue 120.0
let orgues =
    evs
    |> List.filter (fun e -> e.Type = "script" && e.Valeurs = [ "fermata" ] && not e.Grace)
    |> List.map (fun e -> tick div e.Rondes)
    |> List.distinct
    |> List.choose (fun t ->
        let ns = toutesNotes |> List.filter (fun n -> n.Debut = t)
        if ns.IsEmpty then None
        else Some(t, ns |> List.map (fun n -> n.Fin) |> List.max))
let metas =
    [ for (t, n, _) in carte -> { Midi.Tick = t; Midi.Ev = Midi.tempoMeta n }
      for (t0, t1) in orgues do
          yield { Midi.Tick = t0; Midi.Ev = Midi.tempoMeta (tempoA t0 / allongement) }
          // reprise, sauf si la carte change déjà de tempo à cet endroit
          if not (carte |> List.exists (fun (t, _, _) -> t = t1)) then
              yield { Midi.Tick = t1; Midi.Ev = Midi.tempoMeta (tempoA t1) } ]

// 5. Écriture : tous les anciens tempos retirés, la carte dans la première piste.
let sansTempo (p: Midi.Piste) = { p with Evenements = p.Evenements |> List.filter (fun h -> match h.Ev with Midi.Meta(0x51, _) -> false | _ -> true) }
let pistes =
    f.Pistes |> List.mapi (fun i p ->
        let p = sansTempo p
        if i = 0 then { p with Evenements = p.Evenements @ metas } else p)
Midi.ecrire sortie { f with Pistes = pistes }

printfn "%s : carte de tempo" (Path.GetFileName entree)
for (t, n, l) in carte do
    let (m, temps, _, _) = Midi.position div sigs t
    printfn "  mesure %3d temps %.2g  noire = %3.0f  %s" m (temps + 1.0) n l
if not orgues.IsEmpty then
    let ms = orgues |> List.map (fun (t, _) -> let (m, _, _, _) = Midi.position div sigs t in string m)
    printfn "  points d'orgue (×%g) : mesures %s" allongement (String.Join(", ", ms))
let carteFinale = Midi.carteTempo (Midi.lire sortie)
let derniere = toutesNotes |> List.map (fun n -> n.Fin) |> List.max
let s = Midi.secondes div carteFinale derniere
printfn "  durée : %d min %02d s" (int s / 60) (int s % 60)
