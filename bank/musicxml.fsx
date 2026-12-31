// Convertit une partition de piano MusicXML (deux portées) en source LilyPond pour la banque.
//
//   dotnet fsi bank/musicxml.fsx <fichier.musicxml> <sortie.ly> --title "…" --composer "…" [--opus "…"]
//     [--license "…"] [--maintainer "…"] [--bars <première>-<dernière>]
//
// Pour les œuvres que Mutopia n'a pas : le fichier produit prend la place de la source, puis prepare.fsx suit
// son chemin ordinaire (liste blanche, bac à sable, comparaison). musicxml2ly (livré avec LilyPond) perd des
// silences et des liaisons entre voix, et s'arrête sur certains triolets : d'où cet outil.
// Garde : hauteurs, durées, voix, changements de portée, liaisons, articulations, agréments, arpèges, points d'orgue,
// nuances, soufflets, textes, clés, octaves, armures, mesures irrégulières.
// Écarte, en le disant : tempos chiffrés et pédales (réglages de lecture du saisisseur, pas la partition).
// --bars : rang des mesures dans le fichier (un recueil en un seul fichier), à partir de 1.
// Reprises : jouées une fois, comme le reste de la banque ; une première fin suivie d'une seconde est donc sautée.
open System
open System.Collections.Generic
open System.IO
open System.Text
open System.Xml
open System.Xml.Linq
open System.Text.RegularExpressions

let args = fsi.CommandLineArgs |> Array.skip 1
let option name =
    match Array.tryFindIndex ((=) name) args with
    | Some i when i + 1 < args.Length -> Some args[i + 1]
    | _ -> None
let source, target = args[0], args[1]

let n (s: string) = XName.Get s
let child (e: XElement) name = match e.Element(n name) with null -> None | x -> Some x
let text e name = child e name |> Option.map (fun x -> x.Value.Trim())
let attr (e: XElement) name = match e.Attribute(n name) with null -> None | x -> Some x.Value
let has e name = (child e name).IsSome

/// Fraction exacte, en rondes.
let rec gcd (a: int64) b = if b = 0L then abs a else gcd b (a % b)
[<CustomEquality; CustomComparison>]
type Frac =
    { N: int64; D: int64 }
    static member Of(a: int64, b: int64) = let g = max 1L (gcd a b) in { N = a / g; D = b / g }
    static member (+)(a, b) = Frac.Of(a.N * b.D + b.N * a.D, a.D * b.D)
    static member (-)(a, b) = Frac.Of(a.N * b.D - b.N * a.D, a.D * b.D)
    static member (*)(a, b) = Frac.Of(a.N * b.N, a.D * b.D)
    static member (/)(a, b) = Frac.Of(a.N * b.D, a.D * b.N)
    override a.Equals o = (match o with :? Frac as b -> a.N = b.N && a.D = b.D | _ -> false)
    override a.GetHashCode() = hash (a.N, a.D)
    interface IComparable with
        member a.CompareTo o = let b = o :?> Frac in compare (a.N * b.D) (b.N * a.D)
let zero = Frac.Of(0L, 1L)
let skip (f: Frac) = if f = zero then "" elif f.D = 1L && f.N = 1L then "s1 " else sprintf "s1*%d/%d " f.N f.D

// DTD ignorée : rien n'est cherché sur le réseau
let document =
    use reader = XmlReader.Create(source, XmlReaderSettings(DtdProcessing = DtdProcessing.Ignore, XmlResolver = null))
    XDocument.Load reader
let part = document.Descendants(n "part") |> Seq.exactlyOne
let all = part.Elements(n "measure") |> Seq.toArray
let firstBar, lastBar =
    match option "--bars" with
    | Some b -> let t = b.Split '-' in int t[0], int t[1]
    | None -> 1, all.Length

type Note =
    { Start: Frac; Length: Frac; Staff: int; Voice: string; Head: XElement; Chord: XElement list; Graces: XElement list }
type Sign = { At: Frac; Staff: int; Ly: string; Rank: int }
type Bar =
    { Nominal: Frac; Actual: Frac; Notes: Note list; Global: string list; Staves: Sign list; Marks: Sign list; Tail: Sign list
      Close: string option; Trailing: Map<string, XElement list> }

let ignored = Dictionary<string, int>()
let ignore' what = ignored[what] <- (match ignored.TryGetValue what with | true, k -> k + 1 | _ -> 1)

let quote (s: string) = "\"" + s.Replace("\\", "").Replace("\"", "'") + "\""
let dynamicsKnown = set [ "pppp"; "ppp"; "pp"; "p"; "mp"; "mf"; "f"; "ff"; "fff"; "ffff"; "fp"; "sf"; "sfz"; "sff"; "sfp"; "sfpp"; "rf"; "rfz"; "fz"; "sp"; "spp" ]
// un texte qui fixe un tempo devient un \tempo ; les autres (cresc., rit.) restent des textes entre les portées
let tempoWord =
    Regex(@"^(tempo|a tempo|andant|allegr|adagi|largo|larghett|lent|quasi andante|vivace|vif|presto|mod[eé]r|très calme|au mouv|mouv|schneller|langsam)", RegexOptions.IgnoreCase)
let cleanWord (s: string) =
    let t = Regex.Replace(s.Replace("\u00a0", " "), @"\s+", " ").Trim()
    if Regex.IsMatch(t, @"^\d") then None                         // chiffres de tempo de lecture
    elif Regex.IsMatch(t, @"^rit?[\s-]") && Regex.IsMatch(t, @"do$") then Some "ritardando"   // ri - tar - dan - do
    else
        match Regex.Replace(t, @"[\s_/-]+$", "").Trim() with
        | "" -> None
        | u -> Some u

let mutable divisions = 1L
let mutable nominal = Frac.Of(1L, 1L)
let mutable key, time = "", ""
let clefs = Dictionary<int, string>()

let readClef (e: XElement) =
    let staff = attr e "number" |> Option.map int |> Option.defaultValue 1
    let name =
        match text e "sign", text e "line" with
        | Some "G", _ -> "treble"
        | Some "F", _ -> "bass"
        | Some "C", Some "4" -> "tenor"
        | Some "C", _ -> "alto"
        | s, _ -> failwithf "clef not supported: %A" s
    staff, sprintf "\\clef %s" name

let readBar (inside: bool) (m: XElement) =
    let mutable position = zero
    let mutable longest = zero
    let notes, staves, marks = ResizeArray<Note>(), ResizeArray<Sign>(), ResizeArray<Sign>()
    let globals = ResizeArray<string>()
    let graces = Dictionary<string, ResizeArray<XElement>>()
    let mutable close = None
    let length (e: XElement) = Frac.Of(int64 (text e "duration").Value, 4L * divisions)
    for e in m.Elements() do
        match e.Name.LocalName with
        | "attributes" ->
            text e "divisions" |> Option.iter (fun d -> divisions <- int64 d)
            child e "key" |> Option.iter (fun k ->
                let f = int (text k "fifths").Value
                let major = [| "ces"; "ges"; "des"; "aes"; "ees"; "bes"; "f"; "c"; "g"; "d"; "a"; "e"; "b"; "fis"; "cis" |]
                key <- sprintf "\\key %s \\major" major[f + 7]
                globals.Add key)
            child e "time" |> Option.iter (fun t ->
                let a, b = int64 (text t "beats").Value, int64 (text t "beat-type").Value
                nominal <- Frac.Of(a, b)
                time <- sprintf "\\time %d/%d" a b
                globals.Add time)
            for c in e.Elements(n "clef") do
                let staff, ly = readClef c
                clefs[staff] <- ly
                staves.Add { At = position; Staff = staff; Ly = ly; Rank = 0 }
        | "backup" -> position <- position - length e
        | "forward" -> position <- position + length e; longest <- max longest position
        | "note" ->
            let voice = text e "voice" |> Option.defaultValue "1"
            let staff = text e "staff" |> Option.map int |> Option.defaultValue 1
            if has e "grace" then
                if not (graces.ContainsKey voice) then graces[voice] <- ResizeArray()
                graces[voice].Add e
            elif has e "chord" then
                let last = notes[notes.Count - 1]
                notes[notes.Count - 1] <- { last with Chord = last.Chord @ [ e ] }
            else
                let l = length e
                let g = match graces.TryGetValue voice with | true, x -> (let y = List.ofSeq x in graces.Remove voice |> ignore; y) | _ -> []
                notes.Add { Start = position; Length = l; Staff = staff; Voice = voice; Head = e; Chord = []; Graces = g }
                position <- position + l
                longest <- max longest position
        | "direction" ->
            let offset = text e "offset" |> Option.map (fun o -> Frac.Of(int64 (float o), 4L * divisions)) |> Option.defaultValue zero
            let at = position + offset
            let staff = text e "staff" |> Option.map int |> Option.defaultValue 1
            let words = ResizeArray<string>()
            for t in e.Elements(n "direction-type") |> Seq.collect (fun t -> t.Elements()) do
                match t.Name.LocalName with
                | "dynamics" ->
                    for d in t.Elements() do
                        if dynamicsKnown.Contains d.Name.LocalName then
                            marks.Add { At = at; Staff = staff; Ly = "\\" + d.Name.LocalName; Rank = 1 }
                        elif d.Value.Trim() = "fpp" then marks.Add { At = at; Staff = staff; Ly = "\\fp"; Rank = 1 }   // absent de LilyPond
                        elif Regex.IsMatch(d.Value.Trim(), "^[a-zà-ü]{3,}\\.?$") then words.Add(d.Value)   // un mot (sempre, dim.) saisi comme une nuance
                        else ignore' ("dynamic " + d.Name.LocalName + " " + d.Value)
                | "wedge" ->
                    let ly = match attr t "type" with Some "crescendo" -> "\\<" | Some "diminuendo" -> "\\>" | Some "stop" -> "\\!" | _ -> ""
                    if ly <> "" then marks.Add { At = at; Staff = staff; Ly = ly; Rank = (if ly = "\\!" then 0 else 2) }
                | "words" -> words.Add t.Value
                | "octave-shift" ->
                    let k = match attr t "size" with Some "15" -> 2 | _ -> 1
                    let v = match attr t "type" with Some "down" -> k | Some "up" -> -k | _ -> 0
                    staves.Add { At = at; Staff = staff; Ly = sprintf "\\ottava #%d" v; Rank = 1 }
                | "metronome" -> ignore' "metronome"
                | "pedal" -> ignore' "pedal"
                | other -> ignore' ("direction " + other)
            // un même texte en plusieurs morceaux (« Mouv » + « t » en exposant)
            match cleanWord (String.Join("", words)) with
            | Some w when tempoWord.IsMatch w -> marks.Add { At = at; Staff = 0; Ly = w; Rank = 9 }
            | Some w -> marks.Add { At = at; Staff = staff; Ly = sprintf "_\\markup { \\italic %s }" (quote w); Rank = 3 }
            | None -> ()
        | "barline" ->
            if attr e "location" = Some "right" then
                match text e "bar-style" with
                | Some "light-light" -> close <- Some "||"
                | Some "light-heavy" when not (has e "repeat") -> close <- Some "|."
                | Some "light-heavy" -> close <- Some "||"
                | _ -> ()
            if has e "repeat" then ignore' "repeat sign (played once)"
        | _ -> ()
    if not inside then None
    else
        Some { Nominal = nominal; Actual = longest; Notes = List.ofSeq notes; Global = List.ofSeq globals
               Staves = List.ofSeq staves; Marks = List.ofSeq marks; Tail = []; Close = close
               Trailing = graces |> Seq.map (fun kv -> kv.Key, List.ofSeq kv.Value) |> Map.ofSeq }

// premières fins : sautées si une seconde fin suit (la reprise n'est pas jouée)
let firstEnding =
    let inFirst = Array.zeroCreate<bool> all.Length
    let mutable openAt = -1
    for i in firstBar - 1 .. lastBar - 1 do
        for e in all[i].Descendants(n "ending") do
            match attr e "number", attr e "type" with
            | Some "1", Some "start" -> openAt <- i
            | Some "1", _ when openAt >= 0 ->
                let next = if i + 1 < lastBar then all[i + 1].Descendants(n "ending") |> Seq.exists (fun x -> attr x "number" = Some "2" && attr x "type" = Some "start") else false
                if next then (for k in openAt .. i do inFirst[k] <- true)
                openAt <- -1
            | _ -> ()
    inFirst

let mutable startState = None
let bars =
    [ for i in 0 .. lastBar - 1 do
        let inside = i >= firstBar - 1
        if i = firstBar - 1 then startState <- Some(key, time, [ for kv in clefs -> kv.Key, kv.Value ])
        match readBar (inside && not firstEnding[i]) all[i] with
        | Some b -> yield i, b
        | None -> if inside then printfn "first ending skipped: bar %d of the file" (i + 1) ]

// ---- écriture
let pitchLy (e: XElement) =
    let p = e.Element(n "pitch")
    let alter = match text p "alter" with Some a -> int (float a) | None -> 0
    let name = (text p "step").Value.ToLowerInvariant() + (match alter with 1 -> "is" | -1 -> "es" | 2 -> "isis" | -2 -> "eses" | _ -> "")
    let o = int (text p "octave").Value - 3
    name + (if o >= 0 then String('\'', o) else String(',', -o))
let notations (e: XElement) = e.Elements(n "notations") |> Seq.collect (fun x -> x.Elements()) |> List.ofSeq
let isTied (e: XElement) = notations e |> List.exists (fun x -> x.Name.LocalName = "tied" && attr x "type" = Some "start")

let baseLength (e: XElement) =
    let types = dict [ "breve", (2L, 1L); "whole", (1L, 1L); "half", (1L, 2L); "quarter", (1L, 4L); "eighth", (1L, 8L); "16th", (1L, 16L); "32nd", (1L, 32L); "64th", (1L, 64L); "128th", (1L, 128L) ]
    match text e "type" with
    | None -> None
    | Some t ->
        let a, b = types[t]
        let dots = e.Elements(n "dot") |> Seq.length
        let f = Frac.Of(a, b) * Frac.Of((1L <<< (dots + 1)) - 1L, 1L <<< dots)
        Some(f, (if t = "breve" then "\\breve" else string b) + String('.', dots))

/// Durée écrite, puis un facteur quand la durée réelle n'est pas celle de la figure.
let duration (e: XElement) (actual: Frac) (ratio: Frac) =
    match baseLength e with
    | None -> sprintf "1*%d/%d" actual.N actual.D
    | Some(f, ly) ->
        let r = actual / (f * ratio)
        if r.N = r.D then ly else sprintf "%s*%d/%d" ly r.N r.D

let marksOf (heads: XElement list) =
    let sb = StringBuilder()
    let add (s: string) = if not (sb.ToString().Contains s) then sb.Append s |> ignore
    for e in heads do
        for x in notations e do
            match x.Name.LocalName with
            | "articulations" ->
                for a in x.Elements() do
                    match a.Name.LocalName with
                    | "staccato" -> add "-."
                    | "accent" -> add "->"
                    | "tenuto" -> add "--"
                    | "strong-accent" -> add "-^"
                    | "staccatissimo" -> add "-!"
                    | "detached-legato" -> add "-_"
                    | other -> ignore' ("articulation " + other)
            | "ornaments" ->
                for a in x.Elements() do
                    match a.Name.LocalName with
                    | "trill-mark" -> add "\\trill"
                    | "inverted-mordent" -> add "\\prall"
                    | "mordent" -> add "\\mordent"
                    | "turn" -> add "\\turn"
                    | other -> ignore' ("ornament " + other)
            | "fermata" -> add "\\fermata"
            | "arpeggiate" -> add "\\arpeggio"
            | "slur" ->
                let k = attr x "number" |> Option.defaultValue "1"
                let id = if k = "1" then "" else "\\=" + k
                match attr x "type" with
                | Some "start" -> add (id + "(")
                | Some "stop" -> add (id + ")")
                | _ -> ()
            | "tied" | "tuplet" | "technical" -> ()
            | other -> ignore' ("notation " + other)
    sb.ToString()

let chordLy (heads: XElement list) (dur: string) =
    match heads with
    | [ e ] -> pitchLy e + dur + (if isTied e then "~" else "")
    | _ -> "<" + String.Join(" ", heads |> List.map (fun e -> pitchLy e + (if isTied e then "~" else ""))) + ">" + dur

let gracesLy (g: XElement list) =
    if g.IsEmpty then ""
    else
        let groups = ResizeArray<ResizeArray<XElement>>()
        for e in g do
            if has e "chord" && groups.Count > 0 then groups[groups.Count - 1].Add e else groups.Add(ResizeArray [ e ])
        let slash = g |> List.exists (fun e -> attr (e.Element(n "grace")) "slash" = Some "yes")
        let body = groups |> Seq.map (fun c -> let l = List.ofSeq c in chordLy l (snd (baseLength l.Head).Value) + marksOf l) |> String.concat " "
        sprintf "%s { %s } " (if slash && groups.Count = 1 then "\\slashedGrace" else "\\grace") body

let staffName = function 1 -> "upper" | 2 -> "lower" | k -> failwithf "staff %d not supported" k
let sounding (x: Note) = has x.Head "pitch"
let voices = bars |> List.collect (fun (_, b) -> b.Notes |> List.map (fun x -> x.Voice)) |> List.distinct |> List.sortBy int
let home =
    voices |> List.map (fun v ->
        let notes = bars |> List.collect (fun (_, b) -> b.Notes |> List.filter (fun x -> x.Voice = v))
        v, (notes |> List.countBy (fun x -> x.Staff) |> List.maxBy snd |> fst)) |> Map.ofList

let mutable gaps = 0
let writeVoice (v: string) =
    let sb = StringBuilder()
    let mutable staff = home[v]
    for number, (_, b) in List.indexed bars do
        let mine = b.Notes |> List.filter (fun x -> x.Voice = v) |> List.sortBy (fun x -> x.Start)
        sb.Append "  " |> ignore
        if mine.IsEmpty then sb.Append(skip b.Actual) |> ignore
        else
            // rang de la voix dans sa portée, pour le sens des hampes de cette mesure
            let active = voices |> List.filter (fun w -> home[w] = home[v] && b.Notes |> List.exists (fun x -> x.Voice = w && sounding x))
            let command =
                if active.Length <= 1 then "\\oneVoice "
                else match List.tryFindIndex ((=) v) active with
                     | Some 0 -> "\\voiceOne " | Some 1 -> "\\voiceTwo " | Some 2 -> "\\voiceThree " | Some _ -> "\\voiceFour " | None -> ""
            sb.Append command |> ignore
            let mutable at = zero
            let mutable tuplet: Frac option = None
            for x in mine do
                if x.Start > at then
                    if tuplet.IsSome then (sb.Append "} " |> ignore; tuplet <- None)
                    sb.Append(skip (x.Start - at)) |> ignore
                    gaps <- gaps + 1
                elif x.Start < at then failwithf "voice %s overlaps itself in bar %d" v (number + 1)
                let modification =
                    child x.Head "time-modification"
                    |> Option.map (fun t -> Frac.Of(int64 (text t "normal-notes").Value, int64 (text t "actual-notes").Value), (text t "actual-notes").Value, (text t "normal-notes").Value)
                let tuplets kind = notations x.Head |> List.exists (fun t -> t.Name.LocalName = "tuplet" && attr t "type" = Some kind)
                // le changement de portée reste hors du \grace, avant lui
                if x.Staff <> staff then
                    staff <- x.Staff
                    sb.Append(sprintf "\\change Staff = \"%s\" " (staffName staff)) |> ignore
                sb.Append(gracesLy x.Graces) |> ignore
                match modification with
                | Some(r, a, k) when tuplets "start" && tuplet.IsNone ->
                    sb.Append(sprintf "\\tuplet %s/%s { " a k) |> ignore
                    tuplet <- Some r
                | None when tuplet.IsSome -> sb.Append "} " |> ignore; tuplet <- None
                | _ -> ()
                let ratio = tuplet |> Option.defaultValue (Frac.Of(1L, 1L))
                let dur = duration x.Head x.Length ratio
                let hidden = attr x.Head "print-object" = Some "no"
                if sounding x then
                    let heads = x.Head :: x.Chord
                    if hidden then sb.Append "\\once \\hideNotes " |> ignore
                    sb.Append(chordLy heads dur).Append(marksOf heads).Append(" ") |> ignore
                else
                    let fermata = marksOf [ x.Head ]
                    let whole = (match child x.Head "rest" with Some r -> attr r "measure" = Some "yes" | None -> false)
                    if hidden && fermata = "" then sb.Append("s" + dur + " ") |> ignore
                    elif whole && fermata = "" && active.Length <= 1 then sb.Append(sprintf "R1*%d/%d " x.Length.N x.Length.D) |> ignore
                    else sb.Append("r" + dur + fermata + " ") |> ignore
                if tuplet.IsSome && tuplets "stop" then (sb.Append "} " |> ignore; tuplet <- None)
                at <- x.Start + x.Length
            if tuplet.IsSome then sb.Append "} " |> ignore
            match b.Trailing.TryFind v with
            | Some g -> sb.Append(gracesLy g) |> ignore
            | None -> ()
            sb.Append(skip (b.Actual - at)) |> ignore
        sb.Append(sprintf "| %% %d\n" (number + 1)) |> ignore
    sb.ToString()

/// Une ligne de signes posés à des instants : silences invisibles entre eux.
let writeSigns (render: Sign list -> string) (after: bool) (pick: Bar -> Sign list) =
    let sb = StringBuilder()
    for number, (_, b) in List.indexed bars do
        let signs = pick b |> List.map (fun s -> { s with At = max zero (min s.At b.Actual) }) |> List.groupBy (fun s -> s.At) |> List.sortBy fst
        let times = signs |> List.map fst
        sb.Append "  " |> ignore
        let first = match times with t :: _ -> t | [] -> b.Actual
        sb.Append(skip first) |> ignore
        for (t, group), next in List.zip signs ((times |> List.skip (min 1 times.Length)) @ (if times.IsEmpty then [] else [ b.Actual ])) do
            let ly = render (group |> List.sortBy (fun s -> s.Rank))
            // un signe au bout de la mesure n'a plus de silence pour le porter : sur un silence de durée nulle
            let space = if next = t then "s1*0 " else skip (next - t)
            sb.Append(if after then space.TrimEnd() + ly + " " else ly + " " + (if next = t then "" else space)) |> ignore
        sb.Append(sprintf "| %% %d\n" (number + 1)) |> ignore
    sb.ToString()

let dynamicsLine =
    writeSigns (fun g ->
        let seen = HashSet<string>()
        let marks = g |> List.filter (fun s -> seen.Add s.Ly)
        let absolute = marks |> List.filter (fun s -> s.Rank = 1)
        // une seule nuance par instant ; un soufflet qui finit sur une nuance s'arrête de lui-même
        String.Join("", marks |> List.filter (fun s -> (s.Rank <> 1 || s = absolute.Head) && not (s.Rank = 0 && not absolute.IsEmpty)) |> List.map (fun s -> s.Ly)))
        true (fun b -> b.Marks |> List.filter (fun s -> s.Rank <> 9))
let staffLine k = writeSigns (fun g -> String.Join(" ", g |> List.map (fun s -> s.Ly))) false (fun b -> b.Staves |> List.filter (fun s -> s.Staff = k))

let globalLine =
    let sb = StringBuilder()
    let k0, t0, _ = startState.Value
    if k0 <> "" then sb.Append(sprintf "  %s %s\n" k0 t0) |> ignore
    let mutable changed = false
    for number, (_, b) in List.indexed bars do
        sb.Append "  " |> ignore
        for g in b.Global do sb.Append(g + " ") |> ignore
        if number = 0 && b.Actual < b.Nominal then sb.Append(sprintf "\\partial 1*%d/%d " b.Actual.N b.Actual.D) |> ignore
        elif b.Actual <> b.Nominal then
            sb.Append(sprintf "\\set Timing.measureLength = #(ly:make-moment %d/%d) " b.Actual.N b.Actual.D) |> ignore
            changed <- true
        elif changed then
            sb.Append(sprintf "\\set Timing.measureLength = #(ly:make-moment %d/%d) " b.Nominal.N b.Nominal.D) |> ignore
            changed <- false
        let tempi = b.Marks |> List.filter (fun s -> s.Rank = 9) |> List.sortBy (fun s -> s.At)
        let mutable at = zero
        for t in tempi do
            sb.Append(skip (t.At - at)).Append(sprintf "\\tempo %s " (quote t.Ly)) |> ignore
            at <- t.At
        sb.Append(skip (b.Actual - at)) |> ignore
        b.Close |> Option.iter (fun c -> sb.Append(sprintf "\\bar \"%s\" " c) |> ignore)
        sb.Append(sprintf "| %% %d\n" (number + 1)) |> ignore
    sb.ToString()

let letters = [| "One"; "Two"; "Three"; "Four"; "Five"; "Six"; "Seven"; "Eight" |]
let voiceId (v: string) = "part" + letters[int v - 1]
let out = StringBuilder()
let line (s: string) = out.Append(s + "\n") |> ignore
line "\\version \"2.24.4\""
line "% Converted from MusicXML by bank/musicxml.fsx"
line "\\header {"
for name, opt in [ "title", "--title"; "composer", "--composer"; "opus", "--opus"; "license", "--license"; "maintainer", "--maintainer" ] do
    option opt |> Option.iter (fun v -> line (sprintf "  %s = %s" name (quote v)))
line "}\n"
line (sprintf "global = {\n%s}\n" globalLine)
let _, _, clefs0 = startState.Value
for k in 1 .. 2 do
    let initial = clefs0 |> List.tryFind (fun (s, _) -> s = k) |> Option.map snd |> Option.defaultValue ""
    line (sprintf "%sSigns = {\n  %s\n%s}\n" (staffName k) initial (staffLine k))
line (sprintf "pianoDynamics = {\n%s}\n" dynamicsLine)
for v in voices do line (sprintf "%s = {\n%s}\n" (voiceId v) (writeVoice v))
line "\\score {\n  \\new PianoStaff <<"
for k in 1 .. 2 do
    line (sprintf "    \\new Staff = \"%s\" <<\n      \\global\n      \\%sSigns" (staffName k) (staffName k))
    for v in voices |> List.filter (fun v -> home[v] = k) do line (sprintf "      \\new Voice = \"%s\" \\%s" (voiceId v) (voiceId v))
    line "    >>"
    if k = 1 then line "    \\new Dynamics = \"dynamics\" \\pianoDynamics"
// une liaison de tenue peut passer d'une voix à l'autre : elle se résout dans la portée, pas dans la voix
line "  >>\n  \\layout {\n    \\context { \\Voice \\remove \"Tie_engraver\" }\n    \\context { \\Staff \\consists \"Tie_engraver\" }\n  }"
line "  \\midi {\n    \\context { \\Voice \\remove \"Tie_performer\" }\n    \\context { \\Staff \\consists \"Tie_performer\" }\n  }\n}"
File.WriteAllText(target, out.ToString())
printfn "%s: %d bars, %d voices" (Path.GetFileName target) bars.Length voices.Length
for number, (i, b) in List.indexed bars do
    if b.Actual <> b.Nominal then printfn "  bar %d (file %d): length %d/%d instead of %d/%d" (number + 1) (i + 1) b.Actual.N b.Actual.D b.Nominal.N b.Nominal.D
for kv in ignored do printfn "  left out: %s × %d" kv.Key kv.Value
