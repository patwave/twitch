/// Les courbes d'une version : des réglages qui changent au fil des mesures (tempo, volume, réverbération, place, écho, réglages simples des synthés), et des sons qui changent à
/// une mesure. Un point se pose au début d'une mesure ; entre deux points la valeur avance tout droit, avant le premier et après le dernier elle
/// ne bouge plus. Une courbe s'ajoute au réglage fixe de la voix (Dosage) : bouger celui-ci monte ou descend toute la courbe.
module Curves

open Instrumentation

/// Value : un écart, comme dans Dosage ; pour le tempo, un pourcentage du tempo de la version.
type Point = { Bar: int; Value: int }
type SoundAt = { Bar: int; Sound: string }
/// Tone : les réglages simples du synthé (Instrumentation.Tone), par clé (toneKeys).
type VoiceCurves = { Level: Point list; Reverb: Point list; Pan: Point list; Echo: Point list; Sounds: SoundAt list; Tone: Map<string, Point list> }
/// Voices : nomVoix → ses courbes.
type Automation = { Tempo: Point list; Voices: Map<string, VoiceCurves> }

let noVoice = { Level = []; Reverb = []; Pan = []; Echo = []; Sounds = []; Tone = Map.empty }
let none = { Tempo = []; Voices = Map.empty }
/// Les réglages d'un synthé qu'une courbe peut bouger sous une note tenue : clé, nom pour les spectateurs, synthé ("" : ceux de bank/synths.toml, clé « knobs.… »),
/// et comment lire et écrire le réglage. Ceux à positions (« pick ») n'en sont pas ; nuances, mouvement et cible de la vibration non plus : ils couperaient la note.
let toneKeys : (string * (string * string * (Tone -> int) * (int -> Tone -> Tone))) list =
    [ "brightness", ("brillance", "moog", (fun t -> t.Brightness), (fun n t -> { t with Brightness = n }))
      "attack", ("attaque", "moog", (fun t -> t.Attack), (fun n t -> { t with Attack = n }))
      "length", ("durée", "moog", (fun t -> t.Length), (fun n t -> { t with Length = n }))
      "glide", ("glissé", "moog", (fun t -> t.Glide), (fun n t -> { t with Glide = n }))
      "lfoDepth", ("force de la vibration", "moog", (fun t -> t.LfoDepth), (fun n t -> { t with LfoDepth = n }))
      "lfoRate", ("vitesse de la vibration", "moog", (fun t -> t.LfoRate), (fun n t -> { t with LfoRate = n }))
      "lfoRamp", ("rampe de la vibration", "moog", (fun t -> t.LfoRamp), (fun n t -> { t with LfoRamp = n }))
      "tremolo", ("trémolo", "wurlitzer", (fun t -> t.Tremolo), (fun n t -> { t with Tremolo = n }))
      "speaker", ("haut-parleur", "wurlitzer", (fun t -> t.Speaker), (fun n t -> { t with Speaker = n }))
      "amp", ("ampli", "wurlitzer", (fun t -> t.Amp), (fun n t -> { t with Amp = n }))
      for k in SynthKnobs.tous |> List.collect (fun s -> s.Knobs) |> List.filter (fun k -> k.Pick.IsEmpty) |> List.distinctBy (fun k -> k.Key) do
          "knobs." + k.Key, (k.NameFr.ToLowerInvariant(), "", (fun t -> t.Knobs.TryFind k.Key |> Option.defaultValue 0), (fun n t -> { t with Knobs = t.Knobs.Add(k.Key, n) })) ]
let private toneByKey = Map.ofList toneKeys

/// Les courbes lues d'un fichier ou d'un cerveau d'avant celles des synthés : le champ absent devient vide.
let complete (a: Automation) =
    { a with Voices = a.Voices |> Map.map (fun _ v -> if isNull (box v.Tone) then { v with Tone = Map.empty } else v) }
/// None quand il ne reste rien : deux versions sans courbes sont pareilles.
let clean (a: Automation) =
    let a = { a with Voices = a.Voices |> Map.filter (fun _ v -> v <> noVoice) }
    if a = none then None else Some a
let tempoOf (a: Automation option) = a |> Option.map (fun a -> a.Tempo) |> Option.defaultValue []

/// La valeur d'une courbe à ce tick. `starts` : numéro de mesure → tick ; un point dont la mesure n'existe pas est laissé.
let valueAt (starts: Map<int, int>) (points: Point list) (tick: float) : float option =
    let places = points |> List.choose (fun p -> starts.TryFind p.Bar |> Option.map (fun t -> float t, float p.Value))
    match places |> List.tryFindBack (fun (t, _) -> t <= tick), places |> List.tryFind (fun (t, _) -> t > tick) with
    | Some(t0, v0), Some(t1, v1) -> Some(v0 + (v1 - v0) * (tick - t0) / (t1 - t0))
    | Some(_, v), None | None, Some(_, v) -> Some v
    | None, None -> None

/// Ce fichier au tempo de la courbe : chaque temps prend le sien. Tout ce qui lit le fichier (position, curseur, suiveur) suit alors sans rien savoir.
let withTempo (points: Point list) (starts: Map<int, int>) (f: Midi.Fichier) : Midi.Fichier =
    if points.IsEmpty || starts.IsEmpty then f
    else
        let carte = Midi.carteTempo f
        let fin = f.Pistes |> List.fold (fun m p -> p.Evenements |> List.fold (fun m h -> max m h.Tick) m) 0
        let ticks = Seq.append (carte |> Seq.map fst) (seq { 0 .. f.Division .. fin }) |> Seq.distinct |> Seq.sort |> Array.ofSeq
        let mutable reste = carte
        let mutable us = 500_000
        let tempos =
            [ for i in 0 .. ticks.Length - 1 do
                let t = ticks[i]
                while (match reste with (t0, _) :: _ -> t0 <= t | [] -> false) do
                    us <- snd reste.Head
                    reste <- reste.Tail
                let milieu = if i + 1 < ticks.Length then float (t + ticks[i + 1]) / 2.0 else float t
                let part = valueAt starts points milieu |> Option.defaultValue 100.0
                let n = max 1 (min 0xFFFFFF (int (round (float us * 100.0 / part))))
                { Midi.Tick = t; Midi.Ev = Midi.Meta(0x51, [| byte (n >>> 16); byte (n >>> 8); byte n |]) } ]
        let sans (p: Midi.Piste) = { p with Evenements = p.Evenements |> List.filter (fun h -> match h.Ev with Midi.Meta(0x51, _) -> false | _ -> true) }
        { f with Pistes = f.Pistes |> List.mapi (fun i p -> let p = sans p in if i = 0 then { p with Evenements = List.sortBy (fun (h: Midi.Horodate) -> h.Tick) (tempos @ p.Evenements) } else p) }

/// Le fichier joué, lu au tempo de cette courbe.
let read (points: Point list) (file: string) =
    let f = Midi.lire file
    if points.IsEmpty then f else withTempo points (Excerpt.barStarts file f) f

/// Une durée ou une position (s) de ce fichier, comptée à son propre tempo, une fois la courbe appliquée.
let seconds (points: Point list) (file: string) (s: float) =
    if points.IsEmpty then s
    else
        let f = Midi.lire file
        let g = withTempo points (Excerpt.barStarts file f) f
        let tick = Midi.tickA f.Division (Midi.carteTempo f) s
        let bas = int tick
        let a, b = Midi.secondes f.Division (Midi.carteTempo g) bas, Midi.secondes f.Division (Midi.carteTempo g) (bas + 1)
        a + (b - a) * (tick - float bas)

let private curvesOf (a: Automation option) (voice: string) =
    a |> Option.bind (fun a -> a.Voices.TryFind voice |> Option.orElse (if estPartie voice then a.Voices.TryFind(pisteDePartie voice) else None))

/// Les réglages du synthé de cette voix à ce tick, et les clés qui ont une courbe ; None : aucune, les réglages fixes restent.
let toneAt (starts: Map<int, int>) (a: Automation option) (voice: string) (tick: float) (t: Tone option) : (Set<string> * Tone) option =
    match curvesOf a voice with
    | Some c when not c.Tone.IsEmpty ->
        let t =
            (defaultArg t toneNeutre, c.Tone) ||> Map.fold (fun t key points ->
                match toneByKey.TryFind key, valueAt starts points tick with
                | Some(_, _, read, write), Some v -> write (read t + int (round v)) t
                | _ -> t)
        Some(c.Tone |> Map.toSeq |> Seq.map fst |> Set.ofSeq, toneDansBornes t)
    | _ -> None

/// Le mixage d'une voix à ce tick. Un passage réglé à part suit la courbe de sa voix.
let dosageAt (starts: Map<int, int>) (a: Automation option) (voice: string) (tick: float) (d: Dosage) : Dosage =
    match curvesOf a voice with
    | None -> d
    | Some c ->
        let plus points (bas: int) (haut: int) (fixe: int) =
            match valueAt starts points tick with
            | Some v -> max bas (min haut (fixe + int (round v)))
            | None -> fixe
        { d with Level = plus c.Level ecartMin ecartMax d.Level; Reverb = plus c.Reverb -127 127 d.Reverb; Pan = plus c.Pan -200 200 d.Pan; Echo = plus c.Echo -100 100 d.Echo }
/// Cette voix reçoit de l'écho en route.
let hasEcho (a: Automation option) (voice: string) = a |> Option.bind (fun a -> a.Voices.TryFind voice) |> Option.exists (fun c -> c.Echo |> List.exists (fun p -> p.Value > 0))

/// Les mesures où un son change, dans l'ordre.
let soundBars (a: Automation option) =
    match a with
    | None -> []
    | Some a -> a.Voices |> Map.toList |> List.collect (fun (_, v) -> v.Sounds |> List.map (fun s -> s.Bar)) |> List.distinct |> List.sort
/// Les sons de la version à cette mesure : ceux du début, puis ceux qui ont changé depuis.
let soundsAt (a: Automation option) (sounds: Map<string, string>) (bar: int) =
    match a with
    | None -> sounds
    | Some a ->
        (sounds, a.Voices) ||> Map.fold (fun sons voix c ->
            match c.Sounds |> List.filter (fun s -> s.Bar <= bar) |> List.sortBy (fun s -> s.Bar) |> List.tryLast with
            | Some { Sound = "" } -> sons.Remove voix   // le son du morceau
            | Some s -> sons.Add(voix, s.Sound)
            | None -> sons)
