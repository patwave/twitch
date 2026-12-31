// Essai : un morceau prend un style (balancement, accents, allure, batterie qui suit la musique). Écrit un .mid par partie.
//   dotnet fsi bank/style.fsx <morceau.mid> <morceau.toml> <own|swing|jazz|waltz|bossa|hiphop> <graine> <dossier de sortie> [mesures] [parties] [touches] [niveau] [rythmes]
//   mesures : nombre de mesures écrites gardées (l'extrait finit sur le premier temps de la suivante)
//   parties : qui joue quoi, « melody=0;keys=1>54;bass=1<54-12 » : numéro de piste, notes au-dessus ou au-dessous d'une hauteur, transposition ;
//             « keys=0# » garde les accords de la piste, « melody=0~ » ce qui n'est pas dans un accord ;
//             « bass=1_ » la note la plus grave de chaque instant, « keys=1^ » les autres
//   touches : pièces que ce kit range ailleurs, « 47>48,45>43 »
//   niveau   : complexité du rythme « own », 1 (rythme de base, régulier), 2 (la même base, qui suit le morceau), 3 (le motif vient du morceau et se transforme) ; « 20:1/46:2/83:3 » change en route
//   rythmes  : dossier du Groove MIDI Dataset ; les niveaux 2 et 3 sont alors joués par de vrais batteurs, dépouillé puis riche
// Pas du style par noire écrite : 4 en swing, bossa et hip-hop (une noire de Bach y vaut deux temps ou quatre doubles), 2 en jazz et en valse.
#load "MidiLib.fsx" "Grooves.fsx"
open System
open System.IO
open System.Text.RegularExpressions

/// Position et durée en croches du style (Pos 0 = début du morceau).
type N = { Pos: float; Len: float; Key: int; Vel: float }
/// Swing : part de la première croche dans le temps (0,5 = droit). Bpm : allure préférée du style ; le morceau garde la sienne, à 10 % près en swing et bossa, exactement ailleurs.
type Style = { Steps: float; Cell: int; Bpm: float; Swing: float; Kit: int; Melody: int; Bass: int; MelodyGate: float }

let a = fsi.CommandLineArgs
let name, seed, out = a[3], int a[4], a[5]
let preferred =
    match name with
    | "swing" -> { Steps = 4.0; Cell = 8; Bpm = 144.0; Swing = 0.635; Kit = 32; Melody = 11; Bass = 32; MelodyGate = 1.0 }
    // aucun motif d'emprunt : la batterie tire le sien du rythme du morceau, un par passage
    | "own" -> { Steps = 4.0; Cell = 8; Bpm = 200.0; Swing = 0.5; Kit = 32; Melody = 4; Bass = 32; MelodyGate = 1.0 }
    | "jazz" -> { Steps = 2.0; Cell = 8; Bpm = 116.0; Swing = 0.64; Kit = 32; Melody = 11; Bass = 32; MelodyGate = 1.0 }
    | "waltz" -> { Steps = 2.0; Cell = 6; Bpm = 104.0; Swing = 0.62; Kit = 40; Melody = 4; Bass = 32; MelodyGate = 1.0 }
    | "bossa" -> { Steps = 4.0; Cell = 8; Bpm = 132.0; Swing = 0.5; Kit = 0; Melody = 4; Bass = 32; MelodyGate = 0.85 }
    // une double croche écrite reste une double croche : la noire bat à 82, le balancement est sur les doubles
    | "hiphop" -> { Steps = 4.0; Cell = 8; Bpm = 164.0; Swing = 0.58; Kit = 25; Melody = 4; Bass = 38; MelodyGate = 0.9 }
    | s -> failwithf "unknown style: %s" s
let dice = Random seed
let chance p = dice.NextDouble() < p
let vary v = v + (dice.NextDouble() - 0.5) * 8.0

let written = MidiLib.lireNotes a[1]
/// Allure du morceau : noires par minute, médiane des tempos de la version jouée.
let pace =
    let b = File.ReadAllBytes(Path.ChangeExtension(a[1], ".played.mid"))
    let marks = [ for i in 0 .. b.Length - 6 do if b[i] = 0xffuy && b[i + 1] = 0x51uy && b[i + 2] = 3uy then 6e7 / float ((int b[i + 3] <<< 16) + (int b[i + 4] <<< 8) + int b[i + 5]) ]
    marks |> List.sort |> List.item (marks.Length / 2)
let style =
    // un morceau très lent garde son allure : en hip-hop, la croche écrite devient le temps
    let steps = if name = "hiphop" && pace < 52.0 then 8.0 else preferred.Steps
    let own = pace * steps / 2.0
    let room = if name = "swing" || name = "bossa" then 0.1 else 0.0
    { preferred with Steps = steps; Bpm = preferred.Bpm |> max (own * (1.0 - room)) |> min (own * (1.0 + room)) }
let beatsPerBar = if style.Cell = 6 then 3.0 elif Regex.IsMatch(File.ReadAllText a[2], "time_signature = \"2/4") then 2.0 else 4.0
let perBar = int (beatsPerBar * style.Steps) / style.Cell      // cellules du style par mesure écrite
let kept = if a.Length > 6 && a[6] <> "" then float a[6] * beatsPerBar else infinity
let track n =
    written |> List.item n |> List.filter (fun x -> float x.Debut < kept + 0.01)
    |> List.map (fun x ->
        let final = float x.Debut > kept - 0.01
        { Pos = float x.Debut * style.Steps; Len = (if final then beatsPerBar else min (float x.Duree) (kept - float x.Debut)) * style.Steps; Key = x.Hauteur; Vel = 80.0 })
/// Les accords d'une piste : au moins trois notes ensemble ; au-delà de trois, la plus haute est la mélodie.
let chords (notes: N list) =
    notes |> List.groupBy _.Pos |> List.collect (fun (_, g) -> if g.Length < 3 then [] elif g.Length = 3 then g else g |> List.sortBy _.Key |> List.take (g.Length - 1))
let parts =
    (if a.Length > 7 then a[7] else "melody=0;bass=1").Split ';' |> List.ofArray |> List.map (fun p ->
        let m = Regex.Match(p, @"^(\w+)=(\d+)([#~_^]?)(?:([<>])(\d+))?([+-]\d+)?$")
        if not m.Success then failwithf "part: %s" p
        let notes = track (int m.Groups[2].Value)
        let notes = match m.Groups[3].Value with "#" -> chords notes | "~" -> List.except (chords notes) notes
                                                    | "_" -> notes |> List.groupBy _.Pos |> List.map (fun (_, g) -> List.minBy _.Key g)
                                                    | "^" -> notes |> List.groupBy _.Pos |> List.collect (fun (_, g) -> g |> List.sortBy _.Key |> List.tail)
                                                    | _ -> notes
        let limit = if m.Groups[5].Success then int m.Groups[5].Value else 0
        let notes = match m.Groups[4].Value with "<" -> notes |> List.filter (fun n -> n.Key < limit) | ">" -> notes |> List.filter (fun n -> n.Key >= limit) | _ -> notes
        let shift = if m.Groups[6].Success then int m.Groups[6].Value else 0
        m.Groups[1].Value, notes |> List.map (fun n -> { n with Key = n.Key + shift }))
let voices = List.map snd parts
let bass = parts |> List.find (fun (n, _) -> n = "bass") |> snd
/// Pour la batterie, la mélodie est la note la plus haute de chaque instant.
let melody = parts |> List.filter (fun (n, _) -> n <> "bass" && not (n.StartsWith "keys")) |> List.collect snd |> List.groupBy _.Pos |> List.map (fun (_, g) -> List.maxBy _.Key g) |> List.sortBy _.Pos
let total = voices |> List.concat |> List.map (fun n -> n.Pos + n.Len) |> List.max |> round
let last = voices |> List.concat |> List.map _.Pos |> List.max

// ---- Ce que la musique dit à la batterie ----
let passages =
    Regex.Matches(File.ReadAllText a[2], @"\[\[passages\]\]\s*start = (\d+)\s*end = (\d+)\s*tags = \[(.*?)\]")
    |> Seq.map (fun m -> int m.Groups[1].Value, int m.Groups[2].Value, m.Groups[3].Value) |> List.ofSeq
/// Énergie d'une demi-mesure écrite (huit croches du style) : le sens du passage, puis ce que jouent les voix (notes vives, ambitus).
let energy (bar: int) =
    let written = bar / perBar + 1
    let tags = passages |> List.tryPick (fun (s, e, t) -> if written >= s && written <= e then Some t else None) |> Option.defaultValue ""
    let sense = (if tags.Contains "douceur" then -0.15 else 0.0) + (if tags.Contains "animation" then 0.1 else 0.0) + (if tags.Contains "élan" || name = "own" && tags.Contains "éclat" then 0.25 else 0.0)
    let here = List.concat voices |> List.filter (fun n -> n.Pos >= float (bar * style.Cell) && n.Pos < float ((bar + 1) * style.Cell))
    let busy = float here.Length / (if style.Steps = 8.0 then 14.0 elif style.Cell = 8 then 22.0 else 14.0)
    let height = if here.IsEmpty then 0.0 else (here |> List.map (fun n -> float n.Key) |> List.max) - 72.0
    max 0.1 (min 1.0 (0.25 + sense + 0.35 * busy + 0.02 * height))
let ends = passages |> List.map (fun (_, e, _) -> e * perBar - 1) |> set      // dernière mesure de style de chaque passage
let starts (voice: N list) = voice |> List.map (fun n -> int (round n.Pos)) |> set
let bassAt, melodyAt = starts bass, starts melody
/// Sommets de la mélodie : une note plus haute que ses voisines.
let peaks = melody |> List.windowed 3 |> List.filter (fun w -> w[1].Key > w[0].Key + 2 && w[1].Key >= w[2].Key) |> List.map (fun w -> int (round w[1].Pos)) |> set

// ---- Les voix prennent le style ----
let mutable moved = 0
/// Bossa : les noires des temps 2 et 4 attendent une croche (basse noire pointée, croche), si rien ne suit trop vite.
let lean (voice: N list) =
    if name <> "bossa" then voice
    else
        let v = Array.ofList voice
        for i in 1 .. v.Length - 1 do
            let n = v[i]
            if abs (n.Pos % 4.0 - 2.0) < 0.01 && n.Len >= 1.9 && n.Len < 3.0 && v[i - 1].Len >= 1.9 && abs (v[i - 1].Pos + v[i - 1].Len - n.Pos) < 0.1 then
                v[i] <- { n with Pos = n.Pos + 1.0; Len = n.Len - 1.0 }
                v[i - 1] <- { v[i - 1] with Len = v[i - 1].Len + 1.0 }
                moved <- moved + 1
        List.ofArray v
let accent (n: N) =
    let e = int (round n.Pos)
    let onGrid = abs (n.Pos - float e) < 0.01
    let v =
        match name with
        | "swing" | "jazz" | "waltz" -> (if onGrid && e % 2 = 1 then 9.0 else 0.0) + (if peaks.Contains e then 12.0 else 0.0) - (if onGrid then 0.0 else 10.0)
        | "own" -> if peaks.Contains e then 8.0 else 0.0
        | "hiphop" -> (if onGrid && e % 4 = 0 then 8.0 else 0.0) + (if peaks.Contains e then 8.0 else 0.0) - (if onGrid then 0.0 else 8.0)
        | _ -> (if onGrid && Set.contains (e % 16) (set [ 0; 3; 6; 10; 13 ]) then 12.0 else 0.0) + (if peaks.Contains e then 6.0 else 0.0) - (if onGrid then 0.0 else 8.0)
    { n with Vel = vary (68.0 + v + 14.0 * energy (int n.Pos / style.Cell)) }
let played gate voice = voice |> lean |> List.map (fun n -> accent { n with Len = if n.Len < 3.0 then n.Len * gate else n.Len })

// ---- La batterie ----
let kick, rim, snare, closed, pedal, opened, crash, ride, shaker = 36, 37, 38, 42, 44, 46, 49, 51, 82
let toms = [| 48; 47; 45; 43 |]
let hit pos key vel = { Pos = pos; Len = 0.4; Key = key; Vel = vary vel }
let fill bar (e: float) =
    // le break se densifie avec l'énergie, laisse la place aux accents de la mélodie et finit sur la première note du passage suivant
    let at = float ((bar + 1) * style.Cell) - 4.0
    [ for i in 0 .. 7 do
        let p = at + float i * 0.5
        if i % 2 = 0 || chance (0.3 + 0.5 * e) then hit p (if i < 3 then snare else toms[min 3 ((i - 3) / 2 + (if chance 0.3 then 1 else 0))]) (58.0 + 5.0 * float i) ]
/// Motif d'un passage, sur seize pas : ce que la musique joue presque toujours aux mêmes places, et les places qu'elle laisse libres.
type Motif = { Low: int list; Chords: int list; Ghosts: int list; Spare: int list }
let spans = passages |> List.map (fun (s, e, tags) -> (s - 1) * perBar, e * perBar, tags) |> Array.ofList      // cellules : première, suivante, sens
/// Niveau de complexité d'un passage.
let levelOf p =
    let first, _, _ = spans[p]
    (if a.Length > 9 then a[9] else "3").Split '/' |> Array.pick (fun l ->
        match l.Split ':' with
        | [| until; level |] -> if first < int until * perBar then Some(int level) else None
        | _ -> Some(int l))
let spanOf b = spans |> Array.tryFindIndex (fun (_, next, _) -> b < next) |> Option.defaultValue (spans.Length - 1)
let born =
    lazy ([| for first, next, _ in spans do
              let start, turns = first * style.Cell, max 1.0 (float (next - first) / 2.0)
              let often (voice: N list) limit =
                  voice |> List.map _.Pos |> List.distinct |> List.filter (fun p -> p >= float start && p < float (next * style.Cell) && abs (p - round p) < 0.01)
                  |> List.countBy (fun p -> (int p - start) % 16) |> List.filter (fun (_, n) -> float n >= limit * turns) |> List.map fst |> List.sort
              // une basse qui martèle ne fait pas marteler la grosse caisse : elle garde les appuis et une note entre eux, le reste passe aux toms et au charleston
              let heard = often bass 0.4
              let strong, other = heard |> List.partition (fun i -> i % 8 = 0)
              let extra = if other.IsEmpty || heard.Length < 3 then other else [ other[dice.Next other.Length] ]
              let low = List.sort (strong @ extra)
              let left = List.except low heard
              let chords = parts |> List.filter (fun (n, _) -> n.StartsWith "keys") |> List.collect snd |> fun v -> (often v 0.4 @ (left |> List.filter (fun i -> i % 4 = 0))) |> List.distinct |> List.except low |> List.filter (fun i -> i % 2 = 0) |> List.sortBy (fun i -> i % 4, i) |> List.truncate 3 |> List.sort
              let free = [ 1 .. 15 ] |> List.except (low @ chords @ often melody 0.4)
              // les réponses tombent hors des temps forts, jamais deux de suite
              let picked = free |> List.filter (fun i -> i % 4 <> 0) |> List.sortBy (fun i -> dice.NextDouble() + (if i % 4 = 1 then 1.0 else 0.0)) |> List.fold (fun got i -> if List.length got < 4 && not (List.exists (fun g -> abs (g - i) < 2) got) then i :: got else got) []
              { Low = low; Chords = chords; Ghosts = List.sort picked; Spare = (free |> List.except picked) @ left |> List.except (chords @ picked) |> List.distinct |> List.filter (fun i -> i % 2 = 0) |> List.sort } |])
/// Le motif grandit au fil du passage : à chaque tour une seule chose change, si bien qu'on le reconnaît toujours.
let grown =
    lazy ([| for p in 0 .. spans.Length - 1 do
              let first, next, tags = spans[p]
              // un retour reprend les réponses du premier passage
              let m = if p > 0 && (tags: string).Contains "retour" then { born.Value[p] with Ghosts = born.Value[0].Ghosts } else born.Value[p]
              let turns = (next - first + 1) / 2
              let mutable now = m
              [| for k in 0 .. turns - 1 do
                    let pause = 2
                    if k > 0 && k % pause = 0 && not now.Ghosts.IsEmpty then
                        // une réponse se déplace d'un pas
                        let g = now.Ghosts[dice.Next now.Ghosts.Length]
                        let spots = [ g - 1; g + 1; g - 2; g + 2 ] |> List.filter (fun i -> i > 0 && i < 16 && not (List.exists (fun o -> o <> g && abs (o - i) < 2) now.Ghosts) && not (List.contains i (m.Low @ m.Chords)))
                        if not spots.IsEmpty then now <- { now with Ghosts = now.Ghosts |> List.map (fun i -> if i = g then spots[dice.Next(min 2 spots.Length)] else i) |> List.sort }
                    now, float k / float (max 1 (turns - 1)) |] |])
/// La batterie joue une seule chose à la fois : grosse caisse avec la basse, toms avec les accords, caisse claire très douce dans les trous.
let ownBar b =
    let p = spanOf b
    let first, next, _ = spans[p]
    let turn, side = (b - first) / 2, (b - first) % 2
    let m, growth = grown.Value[p][turn]
    let growth = 0.36 + 0.64 * growth
    let e, at = energy b, b * style.Cell
    let here l = l |> List.filter (fun i -> i / 8 = side) |> List.map (fun i -> i, i - side * 8)
    let closing = ends.Contains b && b < int last / style.Cell - 1
    let hold i = not closing || i < 4
    let force = 14.0 * growth
    [ for _, i in here m.Low do if hold i then hit (float (at + i)) kick (58.0 + 22.0 * e + force)
      for n, i in here m.Chords do
          if hold i then
              let tom = if n = List.head m.Chords then toms[3] else toms[0]
              hit (float (at + i)) tom (46.0 + 24.0 * e + force)
              // en fin de passage, les toms se dédoublent
              if growth > 0.7 && turn % 2 = 1 then hit (float (at + i) + 0.5) tom (36.0 + 20.0 * e)
      // les réponses entrent une par une
      for n, i in here m.Ghosts do
          let rank = List.findIndex ((=) n) m.Ghosts
          if hold i && float rank <= 1.0 + 4.0 * growth then
              if rank = 0 then hit (float (at + i)) rim (54.0 + 20.0 * e + force)
              elif rank = 3 && growth > 0.65 then hit (float (at + i)) kick (52.0 + 16.0 * e)
              else hit (float (at + i)) snare (34.0 + 18.0 * e + force)
      // au milieu du passage, le charleston tisse les places libres ; à la fin il s'ouvre une fois
      if growth > 0.35 then for n, i in here m.Spare do if hold i then hit (float (at + i)) closed (36.0 + 22.0 * e + force)
      if growth > 0.7 && side = 1 && turn % 2 = 0 && hold 6 then hit (float (at + 6)) opened (46.0 + 16.0 * e)
      // niveau 3 : la caisse claire murmure juste avant ou après chaque réponse
      if growth > 0.55 then for n, i in here m.Ghosts do if hold i && chance (0.3 + 0.5 * growth) then hit (float (at + i) + (if n % 2 = 1 then 0.5 else -0.5)) snare (26.0 + 14.0 * e)
      // la caisse claire souligne les sommets de la mélodie quand le passage s'est installé
      if growth > 0.5 then for i in 0 .. 7 do if hold i && peaks.Contains(at + i) then hit (float (at + i)) snare (58.0 + 26.0 * e)
      // la mélodie se tait : une petite phrase lui répond, jamais la même
      if not closing && Seq.forall (fun i -> not (melodyAt.Contains(at + i))) [ 3 .. 7 ] then
          for i in 0 .. 5 do if i = 0 || chance 0.65 then hit (float at + 4.5 + 0.5 * float i) (if i < 2 then snare elif chance 0.5 then toms[0] else toms[3]) (42.0 + 5.0 * float i + 14.0 * e)
      if closing then for i in 0 .. 6 do if i % 2 = 0 || chance (0.3 + 0.6 * e) then hit (float at + 4.0 + 0.5 * float i) (if i < 3 then snare elif i < 5 then toms[0] else toms[3]) (48.0 + 5.0 * float i + 10.0 * e) ]
/// Ce que jouent les vrais batteurs : une prise par niveau, un endroit de la prise par passage, et un break de la même personne à la fin.
let recorded =
    if name <> "own" || a.Length < 11 || style.Steps <> 4.0 || beatsPerBar <> 4.0 then []
    else
        let pace = style.Bpm / 2.0
        let takes, fills = Grooves.load a[10] "beat" pace, Grooves.load a[10] "fill" pace
        [ for level in [ 2; 3 ] do
            let mine =
                [ for p in 0 .. spans.Length - 1 do
                    let first, next, _ = spans[p]
                    let first = if p = 0 then first else (let _, before, _ = spans[p - 1] in max first before)
                    let next = min next (int last / style.Cell)
                    if levelOf p = level && next > first then
                        let start = first * style.Cell
                        let accents = Array.zeroCreate 16
                        for v in voices do
                            for n in v do
                                let q = int (round n.Pos) - start
                                if q >= 0 && q < (next - first) * style.Cell then accents[q % 16] <- accents[q % 16] + 1.0
                        for q in starts bass do if q >= start && q < next * style.Cell then accents[(q - start) % 16] <- accents[(q - start) % 16] + 2.0
                        yield first, next, accents ]
            if not mine.IsEmpty then
                let ranked = Grooves.choose takes (if level = 2 then 0.1, 0.35 else 0.65, 0.9) [ for f, n, acc in mine -> (n - f + 1) / 2, acc ]
                let score, take, places = ranked[0]
                printfn "level %d: %s, %s, %.0f bpm, score %.2f" level take.File take.Style take.Bpm score
                for (f, n, _), (_, from, fit, rich) in List.zip mine places do
                    let e = List.averageBy energy [ f .. n - 1 ]
                    let bars = (n - f + 1) / 2
                    let closing = n * style.Cell < int last
                    printfn "  bars %d-%d: take bar %d, fit %.2f, rich %.1f" (f / perBar + 1) (n / perBar) from fit rich
                    // le break d'une mesure remplace la dernière, choisi chez le même batteur si possible
                    let breaks = fills |> Array.filter (fun x -> x.Bars = 1 && x.Strokes.Length >= 6) |> Array.sortBy (fun x -> (if x.Drummer = take.Drummer then 0 else 1), (if x.Style.Split('/')[0] = take.Style.Split('/')[0] then 0 else 1), abs (x.Bpm - pace))
                    let keep = if closing && breaks.Length > 0 then float ((bars - 1) * 16) - 0.4 else infinity
                    let strokes = (Grooves.excerpt take from bars |> List.filter (fun s -> s.At < keep))
                                  @ (if keep < infinity then breaks[dice.Next(min 6 breaks.Length)].Strokes |> Array.map (fun s -> { s with At = s.At + float ((bars - 1) * 16) }) |> List.ofArray else [])
                    for s in strokes do
                        if s.At + float (f * style.Cell) < last - 0.4 then
                            yield { Pos = max 0.0 (s.At + float (f * style.Cell)); Len = 0.4; Key = s.Piece; Vel = min 127.0 (s.Force * (0.85 + 0.3 * e)) } ]
/// Niveaux 1 et 2 : un rythme de base qu'on peut taper du pied. Grosse caisse sur un et trois, caisse claire sur deux et quatre, charleston à la croche.
let plainBar level b =
    let p = spanOf b
    let first, _, _ = spans[p]
    let side, at = (b - first) % 2, b * style.Cell
    let e = energy (if level = 1 then first else b)
    let closing = ends.Contains b && b < int last / style.Cell - 1
    let hold i = not closing || i < 4
    [ for i in 0 .. 2 .. 6 do if hold i then hit (float (at + i)) closed ((if i % 4 = 0 then 62.0 else 48.0) + 14.0 * e)
      hit (float at) kick (76.0 + 12.0 * e)
      hit (float (at + 4)) snare (74.0 + 14.0 * e)
      if level = 2 then
          // la grosse caisse ajoute les notes de basse entre les temps, une réponse murmurée prend une place libre
          let m, _ = grown.Value[p].[(b - first) / 2]
          for i in [ 2; 3; 6; 7 ] do if hold i && bassAt.Contains(at + i) && (i = 6 || side = 1) then hit (float (at + i)) kick (64.0 + 12.0 * e)
          for n in m.Ghosts do if n / 8 = side && n % 2 = 1 && hold (n % 8) then hit (float (at + n % 8)) snare (32.0 + 16.0 * e)
          if hold 6 && side = 1 && ((b - first) / 2) % 2 = 1 then hit (float (at + 6)) opened (48.0 + 14.0 * e)
      if closing then for i in 5 .. 7 do hit (float (at + i)) (if level = 1 || i = 5 then snare elif i = 6 then toms[0] else toms[3]) (58.0 + 6.0 * float (i - 5) + 10.0 * e) ]
let bar b =
  if name = "own" then (match levelOf (spanOf b) with (2 | 3) when not recorded.IsEmpty -> [] | 3 -> ownBar b | level -> plainBar level b) else
    let e, at = energy b, b * style.Cell
    let f i = float (at + i)
    let breaking = ends.Contains b && b < int last / style.Cell - 1
    let keep i = not breaking || i < style.Cell - 4
    if name = "waltz" then
        // aux baguettes, motif constant : cymbale « un, deux-et trois », charleston au pied sur deux ; seules les réponses changent
        [ for i in [ 0; 2; 3; 4 ] do if keep i then hit (f i) (if e < 0.35 then closed else ride) ((match i with 0 -> 64.0 | 3 -> 48.0 | _ -> 58.0) + 16.0 * e)
          hit (f 2) pedal 60.0
          hit (f 0) kick (46.0 + 22.0 * e)
          for i in [ 3; 5 ] do if keep i && peaks.Contains(at + i) && chance e then hit (f i) snare (40.0 + 24.0 * e)
          if breaking then for i, v in [ 3, 50.0; 4, 60.0; 5, 70.0 ] do hit (f i) (if i < 5 then snare else toms[2]) v ]
    elif name = "swing" || name = "jazz" then
        [ for i in [ 0; 2; 3; 4; 6; 7 ] do
            if keep i && (i % 2 = 0 || chance (0.35 + 0.6 * e)) then hit (f i) (if e < 0.42 then closed else ride) ((if i % 4 = 2 then 74.0 else 62.0) + 18.0 * e)
          for i in [ 2; 6 ] do hit (f i) pedal 62.0
          for i in 0 .. 7 do
            if keep i && bassAt.Contains(at + i) && (i % 4 = 0 || chance (0.12 * e)) then hit (f i) kick (42.0 + 26.0 * e)
          // la caisse claire répond aux sommets de la mélodie
          for i in 0 .. 7 do
            if keep i && peaks.Contains(at + i) && i % 2 = 1 && chance (0.9 * e) then hit (f i) snare (46.0 + 34.0 * e)
          if keep 7 && not (melodyAt.Contains(at + 7)) && chance e then hit (f 7) snare 52.0
          if breaking then yield! fill b e ]
    elif name = "hiphop" then
        // une mesure de hip-hop = deux tours de huit doubles : caisse claire sur 2 et 4, la grosse caisse cherche les notes de la basse
        let second = b % 2 = 1
        [ for i in 0 .. 7 do
            if keep i && (i % 2 = 0 || chance (0.35 * e)) then hit (f i) closed ((if i % 4 = 0 then 70.0 else 52.0) + 14.0 * e)
          if keep 4 then hit (f 4) snare 92.0
          if keep 7 && not second && chance (0.5 * e) then hit (f 7) snare 34.0
          for i in (if second then [ 2; 3 ] else [ 0; 6; 7 ]) do
            if keep i && (i = 0 || (bassAt.Contains(at + i) && chance (0.35 + 0.6 * e))) then hit (f i) kick (if i = 0 then 96.0 else 80.0)
          if keep 6 && second && e > 0.6 && chance 0.5 then hit (f 6) opened 56.0
          if breaking then yield! fill b e ]
    else
        let clave = if b % 2 = 0 then [ 0; 3; 6 ] else [ 2; 5 ]
        [ for i in 0 .. 7 do
            if keep i && (e >= 0.42 || i % 2 = 0 || chance 0.5) then hit (f i) (if e < 0.5 then shaker else closed) ((if i % 2 = 0 then 62.0 else 48.0) + 16.0 * e)
          for i in clave do if keep i && (e >= 0.35 || i <> 6) then hit (f i) rim (62.0 + 22.0 * e)
          for i in [ 0; 3; 4; 7 ] do
            // la grosse caisse suit la basse, et garde seulement les temps quand elle se tait
            if keep i && (i % 4 = 0 || bassAt.Contains(at + i) || bassAt.Contains(at + i - 1) && e > 0.4) then hit (f i) kick ((if i % 4 = 0 then 66.0 else 54.0) + 18.0 * e)
          if keep 7 && e > 0.6 && b % 2 = 1 && chance 0.6 then hit (f 7) opened 58.0
          if breaking then yield! fill b e ]
let lastBar = int last / style.Cell
let drums =
    [ // deux mesures seules pour installer le style
      if name = "own" then
          let m, _ = grown.Value[0].[0]
          if levelOf 0 < 3 then
              for i in -16 .. 2 .. -2 do hit (float i) closed (if i % 4 = 0 then 68.0 else 52.0)
              for i in [ -16; -8 ] do hit (float i) kick 80.0
              for i in [ -12; -4 ] do hit (float i) snare 78.0
          else
          for i in m.Low do hit (float (i - 16)) kick 66.0
          for i in m.Chords do hit (float (i - 16)) (if i = m.Chords.Head then toms[3] else toms[0]) 56.0
          for i in m.Ghosts do hit (float (i - 16)) (if i = m.Ghosts.Head then rim else snare) (if i = m.Ghosts.Head then 60.0 else 40.0)
      elif name = "waltz" then
          for b in [ -2; -1 ] do
              for i, v in [ 0, 70.0; 2, 62.0; 3, 50.0; 4, 62.0 ] do hit (float (b * 6 + i)) closed v
              hit (float (b * 6 + 2)) pedal 60.0
      elif name = "swing" || name = "jazz" then
          for b in [ -2; -1 ] do
              for i in [ 0; 2; 3; 4; 6; 7 ] do hit (float (b * 8 + i)) closed (if i % 4 = 2 then 80.0 else 66.0)
              for i in [ 2; 6 ] do hit (float (b * 8 + i)) pedal 62.0
          for p, v in [ -1.0, 60.0; -0.5, 72.0 ] do hit p snare v
      elif name = "hiphop" then
          for i in -16 .. 2 .. -2 do hit (float i) closed (if i % 4 = 0 then 76.0 else 58.0)
          for i in [ -12; -4 ] do hit (float i) snare 92.0
          for i, v in [ -16, 96.0; -9, 78.0; -6, 84.0 ] do hit (float i) kick v
      else
          for i in -16 .. -1 do hit (float i) shaker (if i % 2 = 0 then 72.0 else 56.0)
          for i in [ -16; -13; -10; -6; -3 ] do hit (float i) rim 78.0
          for i in [ -8; -5; -4; -1 ] do hit (float i) kick 64.0
      for b in 0 .. lastBar - 1 do yield! bar b
      yield! recorded
      for p in ends do if p < lastBar - 1 then hit (float ((p + 1) * style.Cell)) (if energy (p + 1) > 0.5 then crash else ride) 70.0
      hit last crash 84.0
      hit last kick 88.0 ]

// ---- Le temps : balancement, puis ralenti sur les deux derniers temps ----
let warp (pos: float) =
    let beat = floor (pos / 2.0)
    let x = pos / 2.0 - beat
    beat + (if x < 0.5 then x * 2.0 * style.Swing else style.Swing + (x - 0.5) * 2.0 * (1.0 - style.Swing))
let seconds pos =
    let intro = float style.Cell
    let beats, slow = warp pos + intro, last / 2.0 + intro - 4.0
    let extra = if beats > slow then 0.035 * (min 4.0 (beats - slow)) ** 2.0 else 0.0
    0.3 + (beats + extra) * 60.0 / style.Bpm

// ---- Un .mid par partie : 1000 divisions par seconde ----
let write file channel program (notes: N list) =
    let events =
        notes |> List.collect (fun n ->
            let t = max 0 (int (1000.0 * seconds n.Pos) + dice.Next(-6, 7))
            let stop = max (t + 40) (int (1000.0 * seconds (n.Pos + n.Len)) - 8)
            [ t, 1, [| 0x90uy ||| byte channel; byte n.Key; byte (max 1.0 (min 127.0 n.Vel)) |]; stop, 0, [| 0x80uy ||| byte channel; byte n.Key; 0uy |] ])
        |> List.sortBy (fun (t, order, _) -> t, order)
    use m = new MemoryStream()
    let vlq (v: int) = [| for s in [ 21; 14; 7 ] do if v >>> s > 0 then byte ((v >>> s) &&& 0x7f ||| 0x80)
                          byte (v &&& 0x7f) |]
    m.Write(ReadOnlySpan<byte> [| 0uy; 0xffuy; 0x51uy; 3uy; 0x0fuy; 0x42uy; 0x40uy; 0uy; 0xc0uy ||| byte channel; byte program |])
    let mutable now = 0
    for t, _, e in events do
        m.Write(ReadOnlySpan<byte>(vlq (t - now))); m.Write(ReadOnlySpan<byte> e); now <- t
    m.Write(ReadOnlySpan<byte> [| 0uy; 0xffuy; 0x2fuy; 0uy |])
    let be n (v: int) = [| for i in n - 1 .. -1 .. 0 -> byte (v >>> (8 * i)) |]
    File.WriteAllBytes(file, Array.concat [ "MThd"B; be 4 6; be 2 0; be 2 1; be 2 1000; "MTrk"B; be 4 (int m.Length); m.ToArray() ])

Directory.CreateDirectory out |> ignore
let file part = Path.Combine(out, part + ".mid")
// chaque partie en .mid, et en secondes pour les sons qui viennent d'un plugin : début, durée, note, vélocité
// « 20:47>48/51:43>41 » : un kit jusqu'à la mesure 20, le suivant jusqu'à la 51 ; les cymbales restent au premier
let kits =
    [ let mutable from = -infinity
      for i, k in List.indexed (List.ofArray ((if a.Length > 8 then a[8] else "").Split '/')) do
          let until, moves = if k.Contains ':' then float ((k.Split ':')[0]) * float (perBar * style.Cell) - 0.3, (k.Split ':')[1] else infinity, k
          let moves = moves.Split(',', StringSplitOptions.RemoveEmptyEntries) |> Array.map (fun m -> let c = m.Split '>' in int c[0], int c[1]) |> Map.ofArray
          let start = from
          from <- until
          let mine = drums |> List.filter (fun n -> if n.Key = crash || n.Key = ride then i = 0 else n.Pos >= start && n.Pos < until)
          (if k.Contains ':' then sprintf "drums-%d" (i + 1) else "drums"), 9, style.Kit, mine |> List.map (fun n -> { n with Key = Map.tryFind n.Key moves |> Option.defaultValue n.Key }) ]
let finished = [ for i, (part, notes) in List.indexed parts -> part, i, (if part = "bass" then style.Bass else style.Melody), played (if part = "bass" then 1.0 else style.MelodyGate) notes ] @ kits
for part, channel, program, notes in finished do
    write (file part) channel program notes
    File.WriteAllLines(Path.Combine(out, part + ".tsv"), notes |> List.sortBy _.Pos |> List.map (fun n ->
        String.Format(Globalization.CultureInfo.InvariantCulture, "{0:0.0000}\t{1:0.0000}\t{2}\t{3:0}", seconds n.Pos, max 0.05 (seconds (n.Pos + n.Len) - seconds n.Pos - 0.01), n.Key, n.Vel)))
printfn "%s: %s, %d moved, %.0f s" name (finished |> List.map (fun (p, _, _, n) -> sprintf "%s %d" p n.Length) |> String.concat ", ") moved (seconds total)
if name = "own" then for m in born.Value do printfn "motif low %A chords %A ghosts %A spare %A" m.Low m.Chords m.Ghosts m.Spare
printfn "energy %s" (String.concat " " [ for i in 0 .. lastBar -> sprintf "%.1f" (energy i) ])
