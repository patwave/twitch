/// Les étapes de la chaîne, leurs entrées et leurs sorties, et leur exécution par les scripts F#.
///   construire (par œuvre)    : source + corrections (+ score.patch) → MIDI de partition + événements
///   interpreter (par mouvement) : MIDI + événements + interpretation.toml + descriptif → .played.mid
module Banque.Etapes

open System
open System.Diagnostics
open System.IO
open Banque.Lieux

let lancer (arguments: string list) =
    let psi = ProcessStartInfo("dotnet")
    "fsi" :: arguments |> List.iter psi.ArgumentList.Add
    use p = Process.Start psi
    p.WaitForExit()
    p.ExitCode

// ── Entrées et sorties ──────────────────────────────────────────────────────────────────────────

let entreesConstruire (racine: string) (o: Oeuvre) =
    match MidiImport.source o.Dossier with
    | Some(fichier, _) -> [ fichier; Path.Combine(o.Dossier, "build.json") ]   // importée d'un MIDI : pas de partition
    | None ->
    [ yield! Directory.GetFiles(Path.Combine(o.Dossier, "source"))
      yield Path.Combine(o.Dossier, "corrections.patch")
      yield Path.Combine(o.Dossier, "build.json")
      let r = Path.Combine(o.Dossier, "edits.json")
      if File.Exists r then yield r
      let p = Path.Combine(o.Dossier, "score.patch")
      if File.Exists p then yield p
      yield Path.Combine(racine, "bank.json")
      for s in [ "build.fsx"; "events.ly"; "lyscan.fsx"; "midicmp.fsx"; "lilypond.sb" ] -> script s ]

let sortiesConstruire (o: Oeuvre) =
    mouvements o |> List.collect (fun m -> [ m; evenements m ])

let entreesInterpreter (racine: string) (mid: string) =
    [ yield mid; yield evenements mid; yield descriptif mid; yield Path.Combine(racine, "interpretation.toml")
      for s in [ "Interpret.fs"; "Tempo.fs"; "Dynamics.fs"; "Phrase.fs"; "Ornaments.fs"; "Pedal.fs"
                 "Midi.fs"; "Interpretation.fs" ] -> script s ]

let cleInterpreter (mid: string) = "interpret/" + Path.GetFileNameWithoutExtension mid

// ── États ───────────────────────────────────────────────────────────────────────────────────────

let etatConstruire racine (o: Oeuvre) traces =
    Empreintes.etat traces "build" (entreesConstruire racine o) (sortiesConstruire o)

let etatInterpreter racine mid traces =
    Empreintes.etat traces (cleInterpreter mid) (entreesInterpreter racine mid) [ joue mid ]

// ── Exécution ───────────────────────────────────────────────────────────────────────────────────

/// Reconstruit une œuvre (MIDI et événements écrits dans la banque) et note ses empreintes.
let construire racine (o: Oeuvre) =
    if (MidiImport.source o.Dossier).IsSome then MidiImport.build o.Dossier
    else
        let code = lancer [ script "build.fsx"; o.Dossier; "--write" ]
        if code <> 0 then failwithf "%s: build failed" o.Nom
    Empreintes.lire o.Dossier
    |> fun t -> Empreintes.tracer t "build" (entreesConstruire racine o) (sortiesConstruire o)
    |> Empreintes.ecrire o.Dossier

/// Réglages d'interprétation propres à un mouvement, dans son descriptif : [interpretation.<section>] remplace des valeurs
/// d'interpretation.toml pour lui seul ; [[interpretation.added_dynamics]] (bar, beat = 1, level, tracks?) ajoute une nuance à toutes les
/// portées, ou à celles de tracks, soliste compris ([[dynamics]] ne le touche pas). Régler un morceau ne périme donc pas la banque. L'interprétation se fait
/// dans une banque temporaire qui porte ces valeurs ; seule la version jouée en revient.
let private interpreterAvecReglages racine (mid: string) =
    let propres =
        match (Tomlyn.Toml.ToModel(File.ReadAllText(descriptif mid))).TryGetValue "interpretation" with
        | true, (:? Tomlyn.Model.TomlTable as t) -> Some t
        | true, _ -> failwith "[interpretation] in the description: a table is expected"
        | _ -> None
    match propres with
    | None -> Interpret.run [| mid |]
    | Some propres ->
        let table = Interpretation.lireTable racine
        /// Remplace dans `cible` les valeurs de `source` ; une clé absente d'interpretation.toml est une faute de frappe.
        let rec remplacer (chemin: string) (cible: Tomlyn.Model.TomlTable) (source: Tomlyn.Model.TomlTable) =
            for KeyValue(k, v) in source do
                if chemin <> "" || k <> "added_dynamics" then
                    if not (cible.ContainsKey k) then failwithf "[interpretation%s] in the description: %s is not in interpretation.toml" chemin k
                    match cible[k], v with
                    | (:? Tomlyn.Model.TomlTable as c), (:? Tomlyn.Model.TomlTable as s) -> remplacer (chemin + "." + k) c s
                    | (:? Tomlyn.Model.TomlTable), _ | _, (:? Tomlyn.Model.TomlTable) -> failwithf "[interpretation%s] in the description: %s has the wrong type" chemin k
                    | _ -> cible[k] <- v
        remplacer "" table propres
        let ajouts =
            match propres.TryGetValue "added_dynamics" with
            | true, (:? Tomlyn.Model.TomlTableArray as a) ->
                let f = Midi.lire mid
                let sigs = Midi.signatures f
                let fin = f.Pistes |> List.collect (fun p -> p.Evenements) |> List.fold (fun m h -> max m h.Tick) 0
                let portees = f.Pistes |> List.filter (fun p -> not (fst (Midi.notes p)).IsEmpty) |> List.map Midi.portee |> List.distinct
                [ for c in a do
                    let mesure = int (Interpretation.nombre c "bar")
                    let temps = if c.ContainsKey "beat" then Interpretation.nombre c "beat" else 1.0
                    let niveau = string c["level"]
                    let signe =
                        match niveau with
                        | "pianissimo" -> "pp" | "piano" -> "p" | "mezzo-piano" -> "mp" | "mezzo-forte" -> "mf" | "forte" -> "f" | "fortissimo" -> "ff"
                        | _ -> failwithf "[[interpretation.added_dynamics]] bar = %d: unknown level %s" mesure niveau
                    let pas = f.Division / 8
                    let tick =
                        seq { 0 .. pas .. fin }
                        |> Seq.tryFind (fun t -> let (m, b, _, _) = Midi.position f.Division sigs t in (m, float b) >= (mesure, temps - 1.0))
                        |> Option.defaultWith (fun () -> failwithf "[[interpretation.added_dynamics]] bar = %d: after the end" mesure)
                    let rondes = (float tick / float (4 * f.Division)).ToString("F8", Globalization.CultureInfo.InvariantCulture)
                    let visees =
                        match c.TryGetValue "tracks" with
                        | true, (:? Tomlyn.Model.TomlArray as l) ->
                            let noms = [ for x in l -> string x ]
                            for n in noms do if not (List.contains n portees) then failwithf "[[interpretation.added_dynamics]] bar = %d: unknown track %s" mesure n
                            noms
                        | true, _ -> failwithf "[[interpretation.added_dynamics]] bar = %d: tracks must be a list" mesure
                        | _ -> portees
                    for p in visees -> String.Join("\t", [ rondes; p; "-"; "dynamic"; signe ]) ]
            | true, _ -> failwith "[[interpretation.added_dynamics]] in the description: an array of tables is expected"
            | _ -> []
        let tmp = Path.Combine(Path.GetTempPath(), "interpret-bank-" + Guid.NewGuid().ToString("N"))
        Directory.CreateDirectory tmp |> ignore
        try
            for n in [ "bank.json"; "halls.toml"; "instrumentation.toml" ] do
                let c = Path.Combine(racine, n)
                if File.Exists c then File.Copy(c, Path.Combine(tmp, n))
            File.WriteAllText(Path.Combine(tmp, "interpretation.toml"), Tomlyn.Toml.FromModel table)
            let copie = Path.Combine(tmp, Path.GetFileName mid)
            File.Copy(mid, copie)
            File.Copy(descriptif mid, descriptif copie)
            File.WriteAllLines(evenements copie, Array.append (File.ReadAllLines(evenements mid)) (Array.ofList ajouts))
            printfn "  own interpretation settings, %d added dynamic(s)" (ajouts |> List.length)
            Interpret.run [| copie |]
            File.Copy(joue copie, joue mid, true)
        finally
            Directory.Delete(tmp, true)

/// Le jeu du fichier importé (as_played = true) : seuls les tempos du descriptif s'appliquent. Sans [[tempo]], ceux du fichier restent, au
/// tempo_scale près.
let private garderLeJeu (mid: string) =
    if TempoMarks.gardeCeuxDuFichier mid then
        let echelle = Instrumentation.lireEchelleTempo mid
        let f = Midi.lire mid
        let allure (h: Midi.Horodate) =
            match h.Ev with
            | Midi.Meta(0x51, d) -> { h with Ev = Midi.tempoMeta (6e7 / float ((int d[0] <<< 16) ||| (int d[1] <<< 8) ||| int d[2]) * echelle) }
            | _ -> h
        Midi.ecrire (joue mid) { f with Pistes = f.Pistes |> List.map (fun p -> { p with Evenements = p.Evenements |> List.map allure }) }
    else Interpret.run [| mid; "--skip"; "dynamics,phrase,ornaments,pedal" |]

/// Une batterie importée ne se phrase pas : ses coups restent ceux du fichier, au tempo du morceau.
let private garderLaBatterie (mid: string) =
    if not (MidiImport.hasScore mid) then
        let estBatterie (p: Midi.Piste) = fst (Midi.notes p) |> List.exists (fun n -> n.Canal = 9)
        let coups = (Midi.lire mid).Pistes |> List.filter estBatterie |> List.map (fun p -> p.Nom, p) |> Map.ofList
        if not coups.IsEmpty then
            let f = Midi.lire (joue mid)
            Midi.ecrire (joue mid) { f with Pistes = f.Pistes |> List.map (fun p -> coups.TryFind p.Nom |> Option.defaultValue p) }

/// Interprète un mouvement et note ses empreintes.
let interpreter racine (o: Oeuvre) (mid: string) =
    // dans le processus de la CLI (Interpret.fs compilé) : plus de dotnet fsi par étape
    try (if TempoMarks.telQueJoue mid then garderLeJeu mid else interpreterAvecReglages racine mid; garderLaBatterie mid)
    with e -> failwithf "%s: interpretation failed: %s" (Path.GetFileName mid) e.Message
    // tempo_scale lu au moment où la version jouée est faite, noté avec ses empreintes (voir bank play)
    let echelle = try Instrumentation.lireEchelleTempo mid with _ -> 1.0
    Empreintes.lire o.Dossier
    |> fun t -> Empreintes.tracer t (cleInterpreter mid) (entreesInterpreter racine mid) [ joue mid ]
    |> fun t -> t.Add(cleInterpreter mid, { t[cleInterpreter mid] with Echelle = Some echelle })
    |> Empreintes.ecrire o.Dossier

/// tempo_scale avec lequel la version jouée de `mid` a été faite : celui noté à l'interprétation, tant que la
/// version jouée n'a pas été touchée depuis ; pour une version faite avant cette note, celui du descriptif si
/// elle est à jour ; sinon inconnu (None).
let echelleJouee racine (mid: string) =
    let traces = Empreintes.lire (Path.GetDirectoryName mid)
    match traces.TryFind(cleInterpreter mid) with
    | None -> None
    | Some t ->
        let intacte = t.Sorties.TryFind(Path.GetFileName(joue mid)) = Some(Empreintes.fichier (joue mid))
        match t.Echelle with
        | Some x when intacte -> Some x
        | None when etatInterpreter racine mid traces = Empreintes.AJour -> Some(try Instrumentation.lireEchelleTempo mid with _ -> 1.0)
        | _ -> None

// ── Durée d'un MIDI (carte de tempo comprise) ───────────────────────────────────────────────────

let duree (chemin: string) =
    let b = File.ReadAllBytes chemin
    let be32 i = (int b[i] <<< 24) ||| (int b[i + 1] <<< 16) ||| (int b[i + 2] <<< 8) ||| int b[i + 3]
    let rec vlq i acc = let v = acc * 128 + int (b[i] &&& 0x7Fuy) in if b[i] &&& 0x80uy = 0uy then v, i + 1 else vlq (i + 1) v
    let div = (int b[12] <<< 8) ||| int b[13]
    let tempos = Collections.Generic.List<int * int>()
    let mutable dernier = 0
    let mutable p = 8 + be32 4
    while p < b.Length do
        let fin = p + 8 + be32 (p + 4)
        let mutable i = p + 8
        let mutable t = 0
        let mutable st = 0
        while i < fin do
            let d, j = vlq i 0
            t <- t + d
            i <- j
            let s = int b[i]
            if s = 0xFF then
                let l, k = vlq (i + 2) 0
                if b[i + 1] = 0x51uy then tempos.Add((t, (int b[k] <<< 16) ||| (int b[k + 1] <<< 8) ||| int b[k + 2]))
                i <- k + l
            elif s = 0xF0 || s = 0xF7 then
                let l, k = vlq (i + 1) 0
                i <- k + l
            else
                let s2, k = if s >= 0x80 then s, i + 1 else st, i
                st <- s2
                let ty = s2 &&& 0xF0
                i <- k + (if ty = 0xC0 || ty = 0xD0 then 1 else 2)
                dernier <- max dernier t
        p <- fin
    let carte = tempos |> Seq.sortBy fst |> List.ofSeq
    let carte = if carte |> List.exists (fun (t, _) -> t = 0) then carte else (0, 500_000) :: carte
    let rec go acc (t0, us) reste =
        match reste with
        | (t1, us1) :: suite when t1 <= dernier -> go (acc + float (t1 - t0) * float us) (t1, us1) suite
        | _ -> acc + float (dernier - t0) * float us
    go 0.0 carte.Head carte.Tail / 1e6 / float div

let formatDuree (s: float) =
    let s = int (round s)
    if s >= 3600 then sprintf "%d h %02d min" (s / 3600) (s % 3600 / 60) else sprintf "%d min %02d s" (s / 60) (s % 60)
