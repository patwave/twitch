/// Un fichier MIDI sans partition (bank import) : le MIDI de la banque et ses mesures, tirés du fichier d'origine gardé dans source/.
/// Une piste par voix, chacune sur son canal ; la batterie du fichier, entière sur une seule piste, garde le canal 10.
module Banque.MidiImport

open System
open System.IO
open System.Text
open System.Text.Json
open System.Text.RegularExpressions

/// Le fichier d'origine d'une œuvre importée, relatif à son dossier, et le MIDI qu'on en tire ; None : une œuvre qui a sa partition.
let source (folder: string) =
    let file = Path.Combine(folder, "build.json")
    if not (File.Exists file) then None
    else
        let json = JsonDocument.Parse(File.ReadAllText file).RootElement
        match json.TryGetProperty "importedMidi" with
        | true, midi -> Some(Path.Combine(folder, midi.GetString()), Path.Combine(folder, json.GetProperty("mid").GetString()))
        | _ -> None

/// Une œuvre importée n'a pas de partition à graver ni à montrer.
let hasScore (mid: string) = (source (Path.GetDirectoryName mid)).IsNone

/// Une voix du fichier. Program : l'instrument General MIDI, s'il est écrit. Drums : la batterie, une touche par élément.
type Part = { Track: string; Label: string; Drums: bool; Program: int option; Notes: Midi.Note list; Others: Midi.Horodate list }

type Content =
    { Division: int
      Parts: Part list
      Signatures: (int * int * int) list
      Tempos: (int * int) list       // tick, µs par noire
      Bars: (int * int) list         // mesure, tick
      Lost: int }                    // notes jamais relâchées dans le fichier

let private ascii (s: string) =
    String.Join("", s.Normalize NormalizationForm.FormD |> Seq.filter (fun c -> Char.IsAsciiLetterOrDigit c || c = ' ' || c = '-' || c = '_'))
/// « Lead Synth 2 » → « lead-synth-2 ».
let slug (s: string) = Regex.Replace(ascii(s).ToLowerInvariant(), "[^a-z0-9]+", "-").Trim('-')
/// « Scott Buckley » → « ScottBuckley », pour un dossier.
let pascal (s: string) =
    Regex.Split(ascii s, "[^A-Za-z0-9]+") |> Array.filter ((<>) "") |> Array.map (fun w -> string (Char.ToUpperInvariant w[0]) + w.Substring 1) |> String.concat ""

let private decode (bytes: byte[]) =
    (try UTF8Encoding(false, true).GetString bytes with _ -> Encoding.Latin1.GetString bytes).Trim([| ' '; '\000'; '\t'; '\r'; '\n' |])

let read (file: string) : Content =
    let bytes = File.ReadAllBytes file
    if bytes.Length < 14 || Encoding.ASCII.GetString(bytes, 0, 4) <> "MThd" then failwithf "%s: not a MIDI file" (Path.GetFileName file)
    if bytes[12] &&& 0x80uy <> 0uy then failwithf "%s: counts time in film frames, not in beats: not supported" (Path.GetFileName file)
    if bytes[9] = 2uy then failwithf "%s: MIDI format 2 (separate patterns): not supported" (Path.GetFileName file)
    let f = try Midi.lire file with e -> failwithf "%s: damaged MIDI file (%s)" (Path.GetFileName file) e.Message
    // les outils d'interprétation découpent la noire en 24
    let factor = let rec gcd a b = (if b = 0 then a else gcd b (a % b)) in 24 / gcd 24 f.Division
    let division = f.Division * factor
    let tracks = f.Pistes |> List.map (fun p -> { p with Evenements = p.Evenements |> List.map (fun h -> { h with Tick = h.Tick * factor }) })
    let scaled : Midi.Fichier = { Format = 1; Division = division; Pistes = tracks }
    let channelOf (h: Midi.Horodate) = match h.Ev with Midi.Canal(s, _) -> Some(s &&& 0x0F) | _ -> None
    let isProgram (h: Midi.Horodate) = match h.Ev with Midi.Canal(s, _) -> s &&& 0xF0 = 0xC0 | _ -> false
    let everywhere = tracks |> List.collect (fun p -> p.Evenements)
    let drums, parts =
        [ for p in tracks do
            let notes, others = Midi.notes p
            let name = others |> List.tryPick (fun h -> match h.Ev with Midi.Meta(0x03, d) -> Some(decode d) | _ -> None) |> Option.defaultValue ""
            for channel, ns in notes |> List.groupBy (fun n -> n.Canal) do
                let first = (List.head ns).Debut
                // l'instrument peut être écrit dans une autre piste (un fichier de format 0 éclaté)
                let programs = (if others |> List.exists (fun h -> isProgram h && channelOf h = Some channel) then others else everywhere) |> List.filter (fun h -> isProgram h && channelOf h = Some channel)
                let program =
                    programs |> List.filter (fun h -> h.Tick <= first) |> List.tryLast |> Option.orElse (List.tryHead programs)
                    |> Option.map (fun h -> match h.Ev with Midi.Canal(_, d) -> int d[0] | _ -> 0)
                yield channel = 9, { Track = ""; Label = name; Drums = false; Program = program; Notes = ns; Others = others |> List.filter (fun h -> channelOf h = Some channel) } ]
        |> List.partition fst
    let parts = parts |> List.map snd
    let melodic = parts.Length
    if parts.IsEmpty then failwithf "%s: no notes outside the drums" (Path.GetFileName file)
    if parts.Length > 15 then failwithf "%s: %d voices, 15 at most" (Path.GetFileName file) parts.Length
    let parts =
        match drums |> List.collect (fun (_, p) -> p.Notes) with
        | [] -> parts
        | hits ->
            // plusieurs pistes de batterie n'en font qu'une : un élément frappé deux fois au même instant ne sonne qu'une fois, et un coup s'arrête au suivant
            let hits =
                hits |> List.groupBy (fun n -> n.Hauteur) |> List.collect (fun (_, l) ->
                    let l = l |> List.groupBy (fun n -> n.Debut) |> List.map (fun (_, same) -> List.maxBy (fun (n: Midi.Note) -> n.Velocite) same) |> List.sortBy (fun n -> n.Debut)
                    let next = (l |> List.skip 1 |> List.map (fun n -> n.Debut)) @ [ Int32.MaxValue ]
                    List.map2 (fun (n: Midi.Note) stop -> { n with Fin = max (n.Debut + 1) (min n.Fin stop) }) l next)
                |> List.sortBy (fun n -> n.Debut, n.Hauteur)
            parts @ [ { Track = ""; Label = "drums"; Drums = true; Program = None; Notes = hits; Others = drums |> List.collect (fun (_, p) -> p.Others) } ]
    let signatures = match Midi.signatures { scaled with Pistes = tracks } with | (0, _, _) :: _ as l -> l | l -> (0, 4, 4) :: l
    let last = parts |> List.collect (fun p -> p.Notes) |> List.map (fun n -> n.Debut) |> List.max
    let bars =
        let rec go bar acc = function
            | [] -> List.rev acc
            | (t0, num, den) :: rest ->
                let length = division * 4 * num / den
                let stop = match rest with (t1, _, _) :: _ -> min t1 (last + 1) | [] -> last + 1
                let starts = [ for t in t0 .. length .. stop - 1 -> t ]
                go (bar + starts.Length) (List.rev (starts |> List.mapi (fun i t -> bar + i, t)) @ acc) rest
        go 1 [] signatures
    // un fichier de séquenceur commence souvent par des mesures vides
    let first = parts |> List.collect (fun p -> p.Notes) |> List.map (fun n -> n.Debut) |> List.min
    let shift = bars |> List.filter (fun (_, t) -> t <= first) |> List.last |> snd
    let skipped = bars |> List.filter (fun (_, t) -> t < shift) |> List.length
    let move t = max 0 (t - shift)
    /// Ce qui change avant le départ vaut au départ : le dernier l'emporte.
    let moved place l = l |> List.map (fun x -> move (fst x), snd x) |> List.groupBy fst |> List.map (fun (_, same) -> List.last same) |> place
    let tempos = Midi.carteTempo scaled |> moved id |> List.fold (fun acc (t, us) -> match acc with (_, u) :: _ when u = us -> acc | _ -> (t, us) :: acc) [] |> List.rev
    let signatures = signatures |> List.map (fun (t, n, d) -> t, (n, d)) |> moved id |> List.map (fun (t, (n, d)) -> t, n, d)
    /// L'expression (contrôleur 11) passe dans la force des notes : nos sons ne la suivent pas. Restent la pédale et le pitch bend.
    let place (p: Part) =
        let expression = p.Others |> List.choose (fun h -> match h.Ev with Midi.Canal(s, d) when s &&& 0xF0 = 0xB0 && d[0] = 11uy -> Some(h.Tick, int d[1]) | _ -> None) |> Array.ofList
        let level t = match expression |> Array.tryFindBack (fun (t0, _) -> t0 <= t) with Some(_, v) -> float v / 127.0 | None -> 1.0
        // un fichier qui part de zéro et monte sous la note ne doit pas se taire
        let notes = p.Notes |> List.map (fun n -> { n with Debut = n.Debut - shift; Fin = n.Fin - shift; Velocite = max 1 (min 127 (int (round (float n.Velocite * max 0.3 (level n.Debut))))) })
        let kept (h: Midi.Horodate) = not p.Drums && match h.Ev with Midi.Canal(s, d) -> s &&& 0xF0 = 0xE0 || (s &&& 0xF0 = 0xB0 && d[0] = 64uy) | _ -> false
        { p with Notes = notes; Others = p.Others |> List.filter kept |> List.map (fun h -> { h with Tick = move h.Tick }) }
    let named =
        let names = parts |> List.map (fun p -> match slug p.Label with "" -> "voice" | s -> s)
        let counts = names |> List.countBy id |> Map.ofList
        names |> List.mapi (fun i n -> (if counts[n] = 1 && n <> "voice" then n else sprintf "%s-%d" n (1 + (names |> List.take i |> List.filter ((=) n) |> List.length))) + ":")
    // « lead » deux fois et une piste « lead-1 » : rare, mais deux voix ne peuvent pas porter le même nom
    let named = if (List.distinct named).Length = named.Length then named else named |> List.mapi (fun i _ -> sprintf "voice-%d:" (i + 1))
    let attacks = everywhere |> List.filter (fun h -> match h.Ev with Midi.NoteOn _ -> true | _ -> false) |> List.length
    { Division = division
      Parts = List.map2 (fun p n -> place { p with Track = n }) parts named
      Signatures = signatures
      Tempos = tempos
      Bars = bars |> List.skip skipped |> List.mapi (fun i (_, t) -> i + 1, t - shift)
      Lost = attacks - (parts |> List.take melodic |> List.sumBy (fun p -> p.Notes.Length)) - (drums |> List.sumBy (fun (_, p) -> p.Notes.Length)) }

/// Écrit le MIDI de la banque et ses mesures (events.tsv, comme build.fsx).
let write (content: Content) (mid: string) =
    let free = [ 0 .. 15 ] |> List.filter ((<>) 9)
    let channels = content.Parts |> List.mapi (fun i p -> if p.Drums then 9 else free[i])   // la batterie vient en dernier
    let conductor =
        [ for t, us in content.Tempos do yield { Midi.Tick = t; Midi.Ev = Midi.tempoMeta (6e7 / float us) }
          for t, num, den in content.Signatures do yield { Midi.Tick = t; Midi.Ev = Midi.Meta(0x58, [| byte num; byte (round (Math.Log2(float den))); 24uy; 8uy |]) } ]
        |> List.sortBy (fun h -> h.Tick)
    let voices =
        List.zip channels content.Parts
        |> List.map (fun (c, p) ->
            let others =
                { Midi.Tick = 0; Midi.Ev = Midi.Meta(0x03, Encoding.ASCII.GetBytes p.Track) }
                :: (p.Others |> List.map (fun h -> match h.Ev with Midi.Canal(s, d) -> { h with Ev = Midi.Canal((s &&& 0xF0) ||| c, d) } | _ -> h))
            Midi.piste p.Track (p.Notes |> List.map (fun n -> { n with Canal = c })) others)
    Midi.ecrire mid { Format = 1; Division = content.Division; Pistes = { Nom = "control track"; Evenements = conductor } :: voices }
    let whole t = (float t / float (4 * content.Division)).ToString("F8", Globalization.CultureInfo.InvariantCulture)
    File.WriteAllLines(Path.ChangeExtension(mid, ".events.tsv"),
        [ for t, num, den in content.Signatures do yield t, 0, sprintf "%s\t-\t-\ttime\t%d\t/\t%d" (whole t) num den
          for bar, t in content.Bars do yield t, 1, sprintf "%s\t-\t-\tmeasure\t%d" (whole t) bar
          for p in content.Parts do
            for n in p.Notes do yield n.Debut, 2, sprintf "%s\t%s\t-\tnote\t%d\t%s" (whole n.Debut) (p.Track.TrimEnd ':') n.Hauteur (whole (n.Fin - n.Debut)) ]
        |> List.sortBy (fun (t, k, _) -> t, k) |> List.map (fun (_, _, l) -> l))

/// Refait le MIDI de la banque d'une œuvre importée.
let build (folder: string) =
    match source folder with
    | Some(file, mid) -> write (read file) mid
    | None -> failwithf "%s was not imported from a MIDI file" folder
