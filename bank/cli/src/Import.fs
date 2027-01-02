/// bank import : un fichier MIDI libre devient un morceau de la banque, prêt à jouer. Voix, descriptif et sons viennent tout seuls ; le jeu
/// reste celui du fichier, sauf --interpret. Sans licence libre ni source, rien n'est importé.
module Banque.Import

open System
open System.IO
open System.Text.RegularExpressions
open Banque.Lieux
open Banque.MidiImport

type Request =
    { File: string; Title: string; Composer: string; License: string; Source: string; Styles: string list
      Interpret: bool; DryRun: bool }

/// La licence, écrite comme dans la banque ; une erreur si elle ne permet pas de jouer le morceau en direct, arrangé.
let license (text: string) =
    let t = Regex.Replace(text.Trim().ToUpperInvariant().Replace("CREATIVE COMMONS", "CC").Replace("ATTRIBUTION", "BY").Replace("SHAREALIKE", "SA").Replace("SHARE ALIKE", "SA"), @"[\s_-]+", " ")
    let version = let m = Regex.Match(t, @"\b[1-4]\.\d\b") in if m.Success then " " + m.Value else ""
    if Regex.IsMatch(t, @"\b(NC|NONCOMMERCIAL|NON COMMERCIAL)\b") then failwithf "license \"%s\": no commercial use, a stream cannot play it" text
    elif Regex.IsMatch(t, @"\b(ND|NODERIVATIVES|NODERIVS|NO DERIVATIVES)\b") then failwithf "license \"%s\": no changes allowed, we could not choose its instruments" text
    elif Regex.IsMatch(t, @"^CC ?0\b") then "CC0 1.0"
    elif Regex.IsMatch(t, @"^(CC )?BY SA\b") then "CC BY-SA" + version
    elif Regex.IsMatch(t, @"^(CC )?BY\b") then "CC BY" + version
    elif Regex.IsMatch(t, @"^PUBLIC DOMAIN$|^PD$") then "Public Domain"
    elif t = "OWN" then "own music"
    else failwithf "license \"%s\": not one we can play. Accepted: CC0, CC BY, CC BY-SA, public domain, own (your music)" text

/// Nom français d'un instrument General MIDI ; les synthés, effets et bruits n'en ont pas : le style choisira leur son.
let private instrumentOf program =
    let exact =
        Map [ 6, "clavecin"; 8, "célesta"; 9, "glockenspiel"; 11, "vibraphone"; 12, "marimba"; 13, "xylophone"; 14, "cloches"
              40, "violon"; 41, "alto"; 42, "violoncelle"; 43, "contrebasse"; 44, "cordes en trémolo"; 45, "cordes en pizzicato"; 46, "harpe"; 47, "timbales"
              52, "chœur"; 53, "chœur"; 54, "chœur"
              56, "trompette"; 57, "trombone"; 58, "tuba"; 59, "trompette"; 60, "cor"; 64, "saxophone"; 65, "saxophone"; 66, "saxophone"; 67, "saxophone"
              68, "hautbois"; 69, "cor anglais"; 70, "basson"; 71, "clarinette"; 72, "piccolo"; 73, "flûte"; 74, "flûte"; 105, "banjo" ]
    match program with
    | Some p when exact.ContainsKey p -> Some exact[p]
    | Some p when p <= 3 -> Some "piano"
    | Some p when p <= 5 -> Some "clavier électrique"
    | Some 7 -> Some "clavinet"
    | Some p when p >= 16 && p <= 20 -> Some "orgue"
    | Some p when p >= 21 && p <= 23 -> Some "accordéon"
    | Some p when p >= 24 && p <= 31 -> Some "guitare"
    | Some p when p >= 32 && p <= 39 -> Some "basse"
    | Some p when p >= 48 && p <= 51 -> Some "ensemble de cordes"
    | Some p when p >= 61 && p <= 63 -> Some "cuivres"
    | _ -> None

/// Le rôle de chaque voix. Un nom de piste ou un instrument le dit ; sinon la basse est la voix la plus grave, si elle est grave, et la mélodie
/// la plus haute de celles qui chantent une note à la fois, longtemps ; une voix grave n'est jamais le contre-chant.
let rolesOf (all: Part list) =
    let parts = all |> List.filter (fun p -> not p.Drums)
    let height (p: Part) = p.Notes |> List.averageBy (fun n -> float n.Hauteur)
    let says pattern (p: Part) = Regex.IsMatch(p.Label, pattern, RegexOptions.IgnoreCase)
    let single = parts |> List.map (fun p -> p, Midi.monophonique p.Notes) |> List.map (fun (p, m) -> p.Track, m) |> Map.ofList
    let longest = parts |> List.map (fun p -> p.Notes.Length) |> List.max |> float
    let bass =
        if parts.Length < 2 then None
        else
            parts |> List.filter (fun p -> says @"\b(sub|bass|basse)" p || (match p.Program with Some n -> n >= 32 && n <= 39 | _ -> false)) |> List.sortBy height |> List.tryHead
            |> Option.orElse (let low = List.minBy height parts in if height low < 52.0 then Some low else None)
    let rest = parts |> List.filter (fun p -> Some p.Track <> (bass |> Option.map (fun b -> b.Track)))
    let melody =
        rest |> List.tryFind (says @"\b(melody|melodie|mélodie|lead|vocal|vocals|voice|chant)\b")
        |> Option.defaultWith (fun () -> rest |> List.maxBy (fun p -> height p + (if single[p.Track] then 12.0 else 0.0) + 12.0 * float p.Notes.Length / longest))
    let counter = rest |> List.filter (fun p -> p.Track <> melody.Track && single[p.Track] && height p >= 52.0) |> List.sortByDescending height |> List.tryHead
    all |> List.map (fun p ->
        let is (o: Part option) = o |> Option.exists (fun x -> x.Track = p.Track)
        if p.Drums then "drums" elif p.Track = melody.Track then "melody" elif is bass then "bass" elif is counter then "countermelody" else "harmony")

let private quote (s: string) = "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\""
let private number (x: float) = x.ToString("0.###", Globalization.CultureInfo.InvariantCulture)

/// Les tempos du fichier en [[tempo]], pour les changer au dock : (mesure, temps, noires par minute). None s'ils sont trop nombreux ou pas
/// sur un temps (un tempo joué) : la version jouée garde alors ceux du fichier.
let private tempoMarks (c: Content) =
    let marks =
        c.Tempos |> List.map (fun (t, us) ->
            let bar, start = c.Bars |> List.filter (fun (_, t0) -> t0 <= t) |> List.last
            let _, _, den = c.Signatures |> List.filter (fun (t0, _, _) -> t0 <= t) |> List.last
            let beat = c.Division * 4 / den
            (if (t - start) % beat = 0 then Some(bar, 1 + (t - start) / beat, 6e7 / float us) else None))
    let marks = if marks.Length <= 12 && marks |> List.forall Option.isSome then Some(marks |> List.choose id) else None
    // bank tempo et le dock acceptent de 10 à 400
    marks |> Option.filter (List.forall (fun (_, _, bpm) -> bpm >= 10.0 && bpm <= 400.0))

let private describe (r: Request) license (c: Content) =
    let marks = tempoMarks c
    let _, num, den = List.head c.Signatures
    let bpm = match marks with Some((_, _, b) :: _) -> b | _ -> 6e7 / float (snd c.Tempos.Head)
    let used = Collections.Generic.Dictionary<string, int>()
    let instruments =
        c.Parts |> List.mapi (fun i p ->
            let name = if p.Drums then "batterie" else instrumentOf p.Program |> Option.defaultValue (if slug p.Label = "" then "voix" else "voix « " + p.Label.Replace("»", "").Replace("«", "").Trim() + " »")
            used[name] <- (match used.TryGetValue name with | true, n -> n + 1 | _ -> 1)
            name)
    let rank = Collections.Generic.Dictionary<string, int>()
    let instruments = instruments |> List.map (fun n -> if used[n] = 1 then n else (rank[n] <- (match rank.TryGetValue n with | true, k -> k + 1 | _ -> 1); sprintf "%s %d" n rank[n]))
    [ yield "# Descriptif écrit par bank import, d'après le fichier MIDI gardé dans source/ ; à compléter (description, tags, passages)."
      yield ""
      yield "title = " + quote r.Title
      yield "composer = " + quote r.Composer
      yield sprintf "time_signature = \"%d/%d\"" num den
      yield sprintf "bars = %d" (fst (List.last c.Bars))
      yield "# Le fichier ne nomme pas son tempo : ce terme n'est là que pour nos outils, les chiffres sont plus bas."
      yield sprintf "tempo_marking = \"%s\"" (if bpm < 72.0 then "Adagio" elif bpm < 92.0 then "Andante" elif bpm < 116.0 then "Allegretto" elif bpm < 160.0 then "Allegro" else "Presto")
      if not r.Interpret then
          yield "# Le jeu du fichier (nuances, appuis, longueurs, pédale) reste tel quel."
          yield "as_played = true"
      yield "styles = [" + String.Join(", ", r.Styles |> List.map quote) + "]"
      yield ""
      match marks with
      | Some l ->
          yield "# Une battue par temps écrit : les tempos ci-dessous sont en noires par minute."
          yield "[beat]"
          for n, d in c.Signatures |> List.map (fun (_, n, d) -> n, d) |> List.distinct do yield sprintf "\"%d/%d\" = \"quarter\"" n d
          yield ""
          for bar, beat, bpm in l do
              yield "[[tempo]]"
              yield sprintf "bar = %d" bar
              // [[tempo]] compte les temps en noires, ou en noires pointées en x/8 composé
              let _, n, d = c.Signatures |> List.filter (fun (t, _, _) -> t <= (c.Bars |> List.find (fun (b, _) -> b = bar) |> snd)) |> List.last
              let perBeat = if d = 8 && n % 3 = 0 && n > 3 then 3.0 else 1.0
              if beat > 1 then yield "beat = " + number (1.0 + float (beat - 1) / perBeat)
              yield "bpm = " + number bpm
              yield ""
      | None ->
          yield "# Tempo joué, trop souvent changé pour être écrit ici : la version jouée garde celui du fichier."
          yield ""
      if r.Interpret then
          yield "# Aucune nuance écrite : on part mezzo-forte."
          yield "[[dynamics]]"
          yield "bar = 1"
          yield "level = \"mezzo-forte\""
          yield ""
      yield "[rights]"
      yield "sequence_license = " + quote license
      yield "credit = " + quote (sprintf "Source : %s, %s — %s" r.Composer r.Source license)
      for p, instrument, role in List.zip3 c.Parts instruments (rolesOf c.Parts) do
          yield ""
          yield "[[voices]]"
          yield "track = " + quote p.Track
          yield "instrument = " + quote instrument
          yield "role = " + quote role ]
    |> String.concat "\n" |> fun s -> s + "\n"

/// Importe le fichier. Tout se fait à côté, puis le dossier prend sa place d'un coup : une erreur ne laisse rien dans la banque. Rend le
/// contenu lu, les sons choisis et le dossier.
let run (root: string) (r: Request) =
    if not (File.Exists r.File) then failwithf "not found: %s" r.File
    for name, value in [ "--title", r.Title; "--composer", r.Composer; "--license", r.License; "--source", r.Source ] do
        if value.Trim() = "" then failwithf "%s is missing" name
    if r.Styles.IsEmpty then failwith "--style is missing (bank styles all lists them)"
    if [ r.Title; r.Composer; r.Source ] |> List.exists (fun s -> s |> Seq.exists Char.IsControl) then failwith "title, composer and source: one line each"
    let license = license r.License
    let known = Styles.catalogue root
    for s in r.Styles do if not (known.ContainsKey s) then failwithf "unknown style \"%s\" (bank styles all lists them)" s
    let name = slug r.Title
    if name = "" || pascal r.Composer = "" then failwith "title and composer need at least one letter or digit without accent"
    let folder = Path.Combine(root, dossierDesOeuvres, pascal r.Composer, pascal r.Title)
    if Directory.Exists folder then failwithf "already in the bank: %s" (Path.GetRelativePath(root, folder))
    // le nom du fichier désigne le morceau partout (dock, chat, arrangements)
    let mid = name + "-1.mid"
    for o in oeuvres root do
        if File.Exists(Path.Combine(o.Dossier, mid)) then failwithf "%s already has a piece named %s: give another title" o.Nom name
    let content = read r.File
    let temporary = Path.Combine(Path.GetTempPath(), "bank-import-" + Guid.NewGuid().ToString "N")
    try
        for f in Array.append (Directory.GetFiles(root, "*.toml")) [| Path.Combine(root, "bank.json") |] do
            Directory.CreateDirectory temporary |> ignore
            File.Copy(f, Path.Combine(temporary, Path.GetFileName f))
        let work = Path.Combine(temporary, Path.GetRelativePath(root, folder))
        Directory.CreateDirectory(Path.Combine(work, "source")) |> ignore
        let original = "source/" + name + ".mid"
        File.Copy(r.File, Path.Combine(work, original))
        let json = Collections.Generic.Dictionary<string, string>()
        for k, v in [ "importedMidi", original; "mid", mid; "license", license; "source", r.Source; "originalFile", Path.GetFileName r.File ] do json[k] <- v
        File.WriteAllText(Path.Combine(work, "build.json"), Text.Json.JsonSerializer.Serialize(json, Text.Json.JsonSerializerOptions(WriteIndented = true, Encoder = Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping)) + "\n")
        File.WriteAllText(Path.Combine(work, name + "-1.toml"), describe r license content)
        let piece = { Nom = Path.GetRelativePath(temporary, work); Dossier = work }
        Etapes.construire temporary piece
        let movement () = Doctor.mouvementsDe temporary |> List.exactlyOne
        let catalogue = Instrumentation.lireCatalogue root
        let choices = Orchestration.plan root (Orchestration.load root catalogue.ContainsKey) catalogue (movement ())
        Orchestration.write temporary (movement ()) choices
        Etapes.interpreter temporary piece (Path.Combine(work, mid))
        let done' = movement ()
        if not r.DryRun then
            Directory.CreateDirectory(Path.GetDirectoryName folder) |> ignore
            // dossier temporaire et banque peuvent être sur deux disques : copie à côté, puis renommage
            let beside = folder + ".part"
            Directory.CreateDirectory(Path.Combine(beside, "source")) |> ignore
            for f in Directory.GetFiles(work, "*", SearchOption.AllDirectories) do File.Copy(f, Path.Combine(beside, Path.GetRelativePath(work, f)), true)
            Directory.Move(beside, folder)
        content, choices, done', folder
    finally
        if Directory.Exists temporary then Directory.Delete(temporary, true)
