// Pédale de sustain (contrôleur 64) des voix de piano, déduite de l'harmonie quand la partition n'en écrit pas.
//
//   dotnet fsi bank/pedal.fsx <entrée.mid> <sortie.mid> [--events <…>] [--description <mouvement.toml>]
//
// Seules les voix marquées `pedal = "auto"` dans le descriptif ([[voices]]) sont pédalées ; une piste qui porte
// déjà des contrôleurs 64 (pédale écrite dans la partition) garde les siens. Les voix pédalées forment un seul
// instrument : l'harmonie se lit sur leurs notes réunies, et chacune reçoit la même pédale sur tous ses canaux
// (canal jumeau compris).
//
// Pédale « syncopée », comme au piano : à chaque changement d'harmonie, la pédale se relève avec l'attaque
// nouvelle et se rabaisse un instant après (`change_delay_ms`), une fois les nouvelles notes prises sous les
// doigts. L'harmonie change quand :
//   - une nouvelle basse arrive : la note la plus grave d'une attaque est au plus aussi grave que la basse du
//     segment en cours, et d'une autre classe de hauteur ;
//   - ou, au premier temps d'une mesure, la note la plus grave de l'attaque est une vraie basse (sous le do
//     central), d'une autre classe de hauteur que la basse du segment et dans son octave (au plus 12
//     demi-tons au-dessus) : une basse qui remonte au temps fort change l'harmonie (Gymnopédies : ré → la).
//     Hors du premier temps (arpèges), ou à l'aigu (une mélodie sans basse), elle reste dans l'harmonie ;
//   - ou une note nouvelle frotte d'un demi-ton contre une note tenue par la pédale (le flou que l'oreille
//     refuse) ;
// mais jamais moins de `min_change_ms` après le changement précédent (traits rapides : la pédale ne bat pas).
// Un silence complet (aucune touche enfoncée) d'au moins `rest_lift_ms` relève la pédale au début du silence.
// Réglages : [pedal] dans interpretation.toml.
module Pedal

open System
open System.IO
open Interpretation

/// L'étape entière : mêmes arguments que le script (dotnet fsi bank/pedal.fsx …).
let run (args: string[]) =
    let entree, sortie = Path.GetFullPath args[0], Path.GetFullPath args[1]
    let option nom = args |> Array.tryFindIndex ((=) nom) |> Option.map (fun i -> args[i + 1])

    let f = Midi.lire entree
    let div = f.Division
    let carte = Midi.carteTempo f
    let secondes = Midi.secondes div carte

    // voix pédalées (portées), d'après le descriptif
    let pedalees =
        match option "--description" with
        | Some d when File.Exists d ->
            match (Tomlyn.Toml.ToModel(File.ReadAllText d)).TryGetValue "voices" with
            | true, (:? Tomlyn.Model.TomlTableArray as vs) ->
                vs |> Seq.choose (fun v ->
                    match v.TryGetValue "pedal" with
                    | true, (:? string as s) when s = "auto" -> Some((v["track"] :?> string).Split(':')[0])
                    | true, (:? string as s) when s <> "none" -> failwithf "pedal = \"%s\": expected \"auto\" or \"none\"" s
                    | _ -> None)
                |> Set.ofSeq
            | _ -> Set.empty
        | _ -> Set.empty

    let ecrites (p: Midi.Piste) =
        p.Evenements |> List.exists (fun h -> match h.Ev with Midi.Canal(s, d) when s &&& 0xF0 = 0xB0 && d.Length > 0 && d[0] = 64uy -> true | _ -> false)

    let cibles = f.Pistes |> List.filter (fun p -> pedalees.Contains(Midi.portee p) && not (ecrites p))

    if cibles.IsEmpty then
        if not pedalees.IsEmpty then printfn "pedal: written in the score, kept"
        File.Copy(entree, sortie, true)
    else
        // la banque se retrouve depuis les événements (l'entrée vit dans un dossier temporaire)
        let evenements = option "--events" |> Option.defaultValue (cheminEvenements entree)
        let racine = racineBanque (Path.GetDirectoryName(Path.GetFullPath evenements))
        let pe = section (lireTable racine) "pedal"
        let delai, minChange, silence = nombre pe "change_delay_ms" / 1000.0, nombre pe "min_change_ms" / 1000.0, nombre pe "rest_lift_ms" / 1000.0
        // tick à `s` secondes après le tick t (au tempo local)
        let apres t s =
            let cible = secondes t + s
            let mutable k = t
            while secondes k < cible do k <- k + max 1 (div / 96)
            k
        // premier temps d'une mesure, à une tolérance près (le phrasé, passé avant, décale les attaques de
        // quelques millisecondes) : 1/8 de noire avant ou après la barre
        let signatures = Midi.signatures f
        let premierTemps t =
            let _, temps, (num, den), tickTemps = Midi.position div signatures t
            let dans = int (Math.Round(temps * float tickTemps))
            let longueur = div * 4 * num / den
            dans <= div / 8 || longueur - dans <= div / 8
        let notes = cibles |> List.collect (fun p -> fst (Midi.notes p)) |> List.sortBy (fun n -> n.Debut)
        let attaques = notes |> List.groupBy (fun n -> n.Debut) |> List.sortBy fst
        // (tick, appuyée) : la suite des mouvements de pédale
        let mouvements = Collections.Generic.List<int * bool>()
        let mutable tenues = Set.empty<int>        // classes de hauteur prises sous la pédale depuis le dernier changement
        let mutable basse = Int32.MaxValue          // note la plus grave du segment
        let mutable dernierChangement = Double.NegativeInfinity
        let mutable baissee = false
        let mutable finTouches = 0                  // dernière fin de note vue : silence complet après elle
        let changements = ref 0
        for (t, ns) in attaques do
            let pcs = ns |> List.map (fun n -> n.Hauteur % 12) |> Set.ofList
            let grave = ns |> List.map (fun n -> n.Hauteur) |> List.min
            // silence complet assez long : la pédale s'est relevée au début du silence
            if baissee && t > finTouches && secondes t - secondes finTouches >= silence then
                mouvements.Add((finTouches, false))
                baissee <- false
            let nouvelleBasse =
                basse <> Int32.MaxValue && grave % 12 <> basse % 12
                && (grave <= basse || (premierTemps t && grave < 60 && grave <= basse + 12))
            let frottement = pcs |> Set.exists (fun p -> tenues |> Set.exists (fun q -> let d = (p - q + 12) % 12 in d = 1 || d = 11))
            let assezLoin = secondes t - dernierChangement >= minChange
            if not baissee then
                // première attaque, ou reprise après un silence : la pédale descend après l'attaque
                mouvements.Add((apres t delai, true))
                baissee <- true
                tenues <- pcs
                basse <- grave
                dernierChangement <- secondes t
            elif (nouvelleBasse || frottement) && assezLoin then
                mouvements.Add((t, false))
                mouvements.Add((apres t delai, true))
                changements.Value <- changements.Value + 1
                tenues <- pcs
                basse <- grave
                dernierChangement <- secondes t
            else
                tenues <- Set.union tenues pcs
                basse <- min basse grave
            finTouches <- max finTouches (ns |> List.map (fun n -> n.Fin) |> List.max)
            // les touches encore enfoncées repoussent la fin du silence
            finTouches <- max finTouches (notes |> List.filter (fun n -> n.Debut <= t && n.Fin > t) |> List.fold (fun m n -> max m n.Fin) 0)
        if baissee then mouvements.Add((finTouches, false))
        let evs canal = [ for (t, bas) in mouvements -> { Midi.Tick = t; Midi.Ev = Midi.Canal(0xB0 ||| canal, [| 64uy; (if bas then 127uy else 0uy) |]) } ]
        let pistes =
            f.Pistes |> List.map (fun p ->
                if cibles |> List.exists (fun c -> obj.ReferenceEquals(c, p)) then
                    let canaux = fst (Midi.notes p) |> List.map (fun n -> n.Canal) |> List.distinct
                    { p with Evenements = p.Evenements @ (canaux |> List.collect evs) }
                else p)
        Midi.ecrire sortie { f with Pistes = pistes }
        printfn "pedal: %s — %d changes, %d presses over %.0f s"
            (cibles |> List.map Midi.portee |> String.concat ", ") changements.Value
            (mouvements |> Seq.filter snd |> Seq.length) (secondes (notes |> List.map (fun n -> n.Fin) |> List.max))
    ()
