/// Indications de tempo d'un mouvement, telles qu'on les entend, et leur correction dans le descriptif ([[tempo]] bar, beat, bpm).
/// Lues dans la version jouée, où tempo.fsx pose un repère à chaque changement : la liste dit donc ce qui sonne. S'y ajoutent les
/// tempos du descriptif qui ne changent rien là où ils sont : cachés, on ne pourrait plus les retirer. Partagé avec le dock.
module Banque.TempoMarks

open System
open System.IO
open Tomlyn.Model

type Repere =
    { Bar: int
      Beat: float      // à partir de 1
      Name: string     // « Allegro », le texte de la partition ; "" : aucun
      Bpm: float       // dans la battue de la mesure, comme bpm dans [[tempo]]
      Unit: string     // quarter, dotted-quarter, eighth, half, bar
      Gradual: bool    // début d'un changement progressif (rit., accelerando)
      Own: bool }      // écrit dans le descriptif, pas dans la partition

let private inv = Globalization.CultureInfo.InvariantCulture
let private jouee (mid: string) = Path.ChangeExtension(mid, ".played.mid")
let private descriptif (mid: string) = Path.ChangeExtension(mid, ".toml")

/// [[tempo]] du descriptif qui fixent un tempo : (mesure, temps).
let private corrections (toml: TomlTable) =
    match toml.TryGetValue "tempo" with
    | true, (:? TomlTableArray as a) ->
        [ for c in a do
            if c.ContainsKey "bpm" || c.ContainsKey "marking" then
                yield int (Interpretation.nombre c "bar"), (if c.ContainsKey "beat" then Interpretation.nombre c "beat" else 1.0) ]
    | _ -> []

/// as_played = true : un MIDI importé, dont le jeu reste celui du fichier.
let telQueJoue (mid: string) =
    File.Exists(descriptif mid) && (match Tomlyn.Toml.ToModel(File.ReadAllText(descriptif mid)).TryGetValue "as_played" with | true, (:? bool as b) -> b | _ -> false)
/// … et ses tempos aussi : trop nombreux pour être écrits dans le descriptif.
let gardeCeuxDuFichier (mid: string) = telQueJoue mid && (corrections (Tomlyn.Toml.ToModel(File.ReadAllText(descriptif mid)))).IsEmpty

let private proche (a: float) (b: float) = abs (a - b) < 0.01

/// Chiffrage écrit et battue à un tick : la battue d'une mesure de cadence reste celle de la partition (tempo.fsx).
let private battueEn (racine: string) (mid: string) (f: Midi.Fichier) (toml: TomlTable) =
    let table = Interpretation.lireTable racine
    let ecrits = Midi.avecLevee f.Division (Midi.levee f) (Midi.signatures (Midi.lire mid))
    fun t ->
        let _, num, den = ecrits |> List.filter (fun (t0, _, _) -> t0 <= t) |> List.last
        let cle = sprintf "%d/%d" num den
        let dans (t: TomlTable) = match t.TryGetValue cle with | true, (:? string as s) -> Some s | _ -> None
        num, den,
        (match toml.TryGetValue "beat" with | true, (:? TomlTable as t) -> dans t | _ -> None)
        |> Option.orElseWith (fun () -> dans (Interpretation.section table "beat"))
        |> Option.defaultValue (if den = 8 && num % 3 = 0 then "dotted-quarter" else "quarter")

/// Les changements de tempo qui sonnent.
let private entendus (racine: string) (mid: string) : Repere list =
    let f = Midi.lire (jouee mid)
    let toml = Tomlyn.Toml.ToModel(File.ReadAllText(descriptif mid))
    let table = Interpretation.lireTable racine
    let sigs = Midi.signatures f
    let battueEn = battueEn racine mid f toml
    let rubato = match toml.TryGetValue "rubato" with | true, x -> Convert.ToDouble x <> 0.0 | _ -> false
    let siens = corrections toml
    let textes =
        Interpretation.lireEvenements (Interpretation.cheminEvenements mid)
        |> List.filter (fun e -> (e.Type = "text" || e.Type = "mark") && not e.Grace)
        |> List.map (fun e -> Interpretation.tick f.Division e.Rondes, String.Join(" ", e.Valeurs))
    // un texte de tempo, pas une lettre de repère, une nuance ou un vers du sonnet
    let termes = "tempo primo" :: "tempo i" :: [ for s in [ "terms"; "relative-terms" ] do for kv in Interpretation.section table s -> kv.Key.Replace('-', ' ') ]
    let estTempo (s: string) = let n = Interpretation.normaliser s in termes |> List.exists (fun k -> n.Contains(" " + k + " "))
    let evs = f.Pistes |> List.collect (fun p -> p.Evenements)
    let reperes =
        evs |> List.choose (fun h ->
            match h.Ev with
            | Midi.Meta(0x01, d) ->
                let s = Text.Encoding.UTF8.GetString d
                if s.StartsWith "tempo " then Some(h.Tick, s.Substring 6) else None
            | _ -> None)
        |> List.sortBy fst
    [ let mutable progressif = false
      for t, etiquette in reperes do
        // « andante × 0.95 (rit » : l'étiquette d'un pas progressif est coupée dans sa parenthèse ; seul le premier compte
        let pas = etiquette.LastIndexOf '(' > etiquette.LastIndexOf ')'
        if not (pas && progressif) then
            let mesure, temps, _, _ = Midi.position f.Division sigs t
            // une levée se désigne en entier (bar = 0) : tempo.fsx y pose le tempo dès la première note
            let temps = if mesure = 0 && t = 0 then 0.0 else temps
            let num, den, battue = battueEn t
            let enBattue noire =
                match battue with
                | "eighth" -> noire * 2.0 | "dotted-quarter" -> noire / 1.5 | "half" -> noire / 2.0
                | "bar" -> noire / (4.0 * float num / float den) | _ -> noire
            let bpm =
                // le premier tempo posé là : un point d'orgue au même endroit pose le sien après
                let entendu =
                    evs |> List.tryPick (fun h -> match h.Ev with Midi.Meta(0x51, d) when h.Tick = t -> Some(6e7 / float ((int d[0] <<< 16) ||| (int d[1] <<< 8) ||| int d[2])) | _ -> None)
                    |> Option.map enBattue
                let i = etiquette.LastIndexOf " = "
                match (if rubato && i > 0 then Double.TryParse(etiquette.Substring(i + 3), Globalization.NumberStyles.Float, inv) else (false, 0.0)) with
                | true, ecrit ->
                    // avec rubato, le tempo posé est déjà retenu : celui de l'étiquette, avec ses facteurs
                    let unite = (let g = etiquette.Substring(0, i) in g.Substring(g.LastIndexOf(' ') + 1))
                    let facteurs = Text.RegularExpressions.Regex.Matches(etiquette, "× ([0-9.]+)") |> Seq.map (fun m -> Double.Parse(m.Groups[1].Value, inv)) |> Seq.fold (*) 1.0
                    if unite = battue then Some(ecrit * facteurs) else entendu
                | _ -> entendu
            match bpm with
            | None -> ()
            | Some bpm ->
                let court (s: string) = s.Trim().Split(' ').Length <= 6
                let nom =
                    match textes |> List.tryFind (fun (t0, s) -> t0 = t && court s && estTempo s) with
                    | Some(_, s) -> s
                    | None -> if t <= 0 then (match toml.TryGetValue "tempo_marking" with | true, (:? string as s) -> s | _ -> "") else ""
                yield { Bar = mesure; Beat = temps + 1.0; Name = nom; Bpm = Math.Round(bpm, 1); Unit = battue; Gradual = pas
                        Own = siens |> List.exists (fun (m, b) -> m = mesure && proche b (temps + 1.0)) }
        progressif <- pas ]

let lire (racine: string) (mid: string) : Repere list =
    let vus = entendus racine mid
    let toml = Tomlyn.Toml.ToModel(File.ReadAllText(descriptif mid))
    match corrections toml |> List.filter (fun (m, b) -> not (vus |> List.exists (fun r -> r.Bar = m && proche r.Beat b))) with
    | [] -> vus
    | muets ->
        let f = Midi.lire (jouee mid)
        let debuts, battueEn = Excerpt.barStarts (jouee mid) f, battueEn racine mid f toml
        let ajoutes =
            [ for m, b in muets do
                // sans repère à lui, il répète le tempo qui règne à cet endroit
                match Map.tryFind m debuts, vus |> List.filter (fun r -> r.Bar < m || (r.Bar = m && r.Beat <= b)) |> List.tryLast with
                | Some t, Some r ->
                    // la battue a pu changer depuis : même vitesse, dite dans celle d'ici
                    let noires (num, den, battue) =
                        match battue with
                        | "eighth" -> 0.5 | "dotted-quarter" -> 1.5 | "half" -> 2.0 | "bar" -> 4.0 * float num / float den | _ -> 1.0
                    let ici, la = battueEn t, battueEn (Map.tryFind r.Bar debuts |> Option.defaultValue 0)
                    let _, _, battue = ici
                    yield { Bar = m; Beat = b; Name = ""; Bpm = Math.Round(r.Bpm * noires la / noires ici, 1); Unit = battue; Gradual = false; Own = true }
                | _ -> () ]
        vus @ ajoutes |> List.sortBy (fun r -> r.Bar, r.Beat)

/// Dernière mesure du mouvement.
let derniereMesure (mid: string) =
    let j = jouee mid
    let f = Midi.lire j
    let fin = f.Pistes |> List.collect (fun p -> fst (Midi.notes p)) |> List.fold (fun m n -> max m n.Debut) 0
    Excerpt.barStarts j f |> Map.toList |> List.filter (fun (_, t) -> t <= fin) |> List.map fst |> List.max

/// Écrit des tempos dans le texte d'un descriptif : (mesure, temps, Some bpm), ou None pour rendre la mesure à la partition. Le reste du texte ne bouge pas.
let ecrire (texte: string) (changements: (int * float * float option) list) =
    let cle (l: string) = let t = l.TrimStart() in if t.StartsWith "#" || not (t.Contains '=') then "" else t.Substring(0, t.IndexOf '=').Trim()
    let valeur (l: string) = let v = l.Substring(l.IndexOf '=' + 1) in Double.Parse((match v.IndexOf '#' with -1 -> v | i -> v.Substring(0, i)).Trim(), inv)
    let nombre (x: float) = x.ToString("0.###", inv)
    let mutable lignes = texte.Split '\n' |> List.ofArray
    for mesure, temps, bpm in changements do
        let estTable (l: string) = l.TrimStart().StartsWith "["
        let blocs =   // début et fin (exclue) des clés de chaque [[tempo]] ; ce qui suit (vide, commentaires) appartient à la suite
            [ for i, l in List.indexed lignes do
                if l.TrimStart().StartsWith "[[tempo]]" then
                    let corps = lignes[i + 1 ..] |> List.takeWhile (estTable >> not)
                    let n = match corps |> List.tryFindIndexBack (fun l -> cle l <> "") with Some k -> k + 1 | None -> 0
                    yield i, i + 1 + n ]
        let trouve =
            blocs |> List.tryFind (fun (a, b) ->
                let lu nom defaut = lignes[a + 1 .. b - 1] |> List.tryFind (fun l -> cle l = nom) |> Option.map valeur |> Option.defaultValue defaut
                int (lu "bar" 0.0) = mesure && proche (lu "beat" 1.0) temps)
        lignes <-
            match trouve, bpm with
            | Some(a, b), _ ->
                let autres = lignes[a .. b - 1] |> List.filter (fun l -> cle l <> "bpm" && cle l <> "marking")
                let garde =
                    match bpm with
                    | Some x -> autres @ [ "bpm = " + nombre x ]
                    | None when autres |> List.exists (fun l -> cle l = "breath") -> autres
                    | None -> []
                // un bloc retiré entre deux lignes vides n'en laisse qu'une
                let vide i = i < 0 || i >= lignes.Length || lignes[i].Trim() = ""
                lignes[.. (if garde.IsEmpty && a > 0 && vide (a - 1) && vide b then a - 2 else a - 1)] @ garde @ lignes[b ..]
            | None, None -> lignes
            | None, Some x ->
                let bloc = [ "[[tempo]]"; sprintf "bar = %d" mesure ] @ (if temps = 1.0 then [] else [ "beat = " + nombre temps ]) @ [ "bpm = " + nombre x ]
                match List.tryLast blocs with
                | Some(_, b) -> lignes[.. b - 1] @ bloc @ lignes[b ..]
                | None ->
                    let corps = match lignes |> List.tryFindIndexBack (fun l -> l.Trim() <> "") with Some k -> lignes[.. k] | None -> []
                    corps @ [ "" ] @ bloc @ [ "" ]
    String.Join("\n", lignes)

/// Enregistre ces tempos dans le mouvement, puis refait sa version jouée (coups d'archet compris). Relu ensuite : au moindre écart, rien n'a changé.
let enregistrer (racine: string) (mid: string) (changements: (int * float * float option) list) (rejouer: unit -> unit) =
    if changements.IsEmpty then failwith "no tempo to keep"
    if gardeCeuxDuFichier mid then failwith "this piece keeps the tempo played in its MIDI file: only its overall speed can change"
    let derniere = derniereMesure mid
    let f = Midi.lire (jouee mid)
    let debuts = Excerpt.barStarts (jouee mid) f
    for mesure, temps, bpm in changements do
        if mesure = 0 && Midi.levee (Midi.lire (jouee mid)) = 0 then failwith "bar 0: this piece has no pickup, it starts at bar 1"
        if mesure < 0 || mesure > derniere then failwithf "bar %d: this piece has bars 1 to %d" mesure derniere
        if temps < 1.0 then failwithf "bar %d: beats start at 1" mesure
        // un temps au-delà de la mesure tomberait dans la suivante sans le dire
        if mesure > 0 then
            let _, _, (num, den), tickTemps = Midi.position f.Division (Midi.signatures f) debuts[mesure]
            let nb = float (f.Division * 4 * num / den) / float tickTemps
            if temps >= nb + 1.0 then failwithf "bar %d: beat %g is past its end (%d/%d: %g beats)" mesure temps num den nb
        elif temps <> 1.0 then failwith "bar 0: a pickup takes its tempo from its first note, without a beat"
        match bpm with
        | Some x when not (x >= 10.0 && x <= 400.0) -> failwithf "bar %d: %g is not a tempo (10 to 400)" mesure x
        | _ -> ()
    let toml, joue = descriptif mid, jouee mid
    let traces = Path.Combine(Path.GetDirectoryName mid, "fingerprints.json")
    let avant = [ for f in [ toml; joue; traces ] -> f, File.ReadAllBytes f ]
    try
        File.WriteAllText(toml, ecrire (File.ReadAllText toml) changements)
        let siens = corrections (Tomlyn.Toml.ToModel(File.ReadAllText toml))
        rejouer ()
        let lus = entendus racine mid
        for mesure, temps, bpm in changements do
            let ecrit = siens |> List.exists (fun (m, b) -> m = mesure && proche b temps)
            if ecrit <> bpm.IsSome then failwithf "bar %d: not written" mesure
            match bpm with
            | Some x ->
                // le même tempo que juste avant n'a pas de repère à lui : on compare avec celui qui règne à cet endroit
                match lus |> List.filter (fun r -> r.Bar < mesure || (r.Bar = mesure && r.Beat <= temps + 0.01)) |> List.tryLast with
                | Some r when abs (r.Bpm - x) <= 0.11 -> ()
                | r -> failwithf "bar %d: %g was asked, the piece plays %s" mesure x (match r with Some r -> string r.Bpm | None -> "nothing")
            | None -> ()
    with e ->
        for f, octets in avant do File.WriteAllBytes(f, octets)
        failwithf "%s: tempos not saved, nothing was changed: %s" (Path.GetFileNameWithoutExtension mid) e.Message
