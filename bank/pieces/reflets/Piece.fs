/// « Reflets dans l'ensemble » : la partition. Tout est calculé, rien n'est tiré au hasard.
/// Durées : 55 + 34 + 55 + 55 + 34 = 233 s, sommet à 144 s (section d'or).
module Piece
open System
open System.Numerics
open Rig

let tA, tB, tC, tD, tE, tEnd = 0.0, 55.0, 89.0, 144.0, 199.0, 233.0
let total = 250.0
let phi = (1.0 + sqrt 5.0) / 2.0

// ── gammes : pentatonique (brume), acoustique (eau vive), par tons (marée) ──
let penta, acoustic, whole = [| 0; 2; 4; 7; 9 |], [| 0; 2; 4; 6; 7; 9; 10 |], [| 0; 2; 4; 6; 8; 10 |]
let harmony t =
    if t < 34.0 then 1, penta
    elif t < tB then 6, penta
    elif t < 72.0 then 1, acoustic
    elif t < tC then 9, acoustic
    elif t < 110.0 then 1, whole
    elif t < 131.0 then 2, whole
    elif t < tD then 1, whole
    elif t < 165.0 then 1, penta
    elif t < tE then 6, acoustic
    else 1, penta
let key t octave degree =
    let root, scale = harmony t
    let n = scale.Length
    let o = if degree >= 0 then degree / n else (degree - n + 1) / n
    12 * (octave + 1) + root + 12 * o + scale[degree - n * o]

// ── Mandelbrot : chaque geste est l'orbite d'un point du bord ; l'angle p/q (fractions de Fibonacci) donne un motif de q notes ──
let parameter (rho: float) (turn: float) =
    let e = Complex.FromPolarCoordinates(1.0, 2.0 * Math.PI * turn)
    rho * (e / Complex(2.0, 0.0) - e * e / Complex(4.0, 0.0))
let orbit rho turn count =
    let c = parameter rho turn
    (Complex.Zero, seq { 1 .. count }) ||> Seq.scan (fun z _ -> z * z + c) |> Seq.skip 1 |> Seq.takeWhile (fun z -> z.Magnitude < 4.0) |> List.ofSeq
/// Ce que le clip dessine : instant, paramètre c, point de l'orbite, force.
let points = ResizeArray<float * Complex * Complex * int>()
let splash stem t octave rho turn count (step: float) (dur: float) vel =
    orbit rho turn count |> List.mapi (fun i z ->
        let t = t + float i * step * (1.0 + 0.35 * z.Imaginary)
        points.Add(t, parameter rho turn, z, vel)
        let degree = int (round ((max -0.9 (min 1.2 z.Real) + 0.75) * 9.0))
        note stem t dur (key t octave degree) (int (float vel * (0.55 + 0.6 * min 1.0 z.Magnitude)))) |> List.concat
let fibonacci = [ 1.0 / 2.0; 2.0 / 3.0; 3.0 / 5.0; 5.0 / 8.0; 8.0 / 13.0; 13.0 / 21.0; 21.0 / 34.0 ]

// ── thème autosemblable : cinq notes, chacune peut contenir le thème entier, cinq fois plus vite ──
let theme = [ 4, 3.0; 3, 1.0; 4, 1.0; 2, 2.0; 0, 5.0 ]
let sing stem t octave shift (unit: float) vel =
    ((t, []), theme) ||> List.fold (fun (t, acc) (d, len) ->
        t + len * unit, acc @ note stem t (len * unit * 0.97) (key t octave (d + shift)) vel) |> snd
let nested stem t octave shift (unit: float) vel =
    ((t, []), theme) ||> List.fold (fun (t, acc) (d, len) ->
        t + len * unit, acc @ sing stem t octave (shift + d - 2) (len * unit / 12.0) vel) |> snd

// ── suite logistique : une note stable, puis deux, quatre, le chaos, trois (l'œil calme), et le chaos encore ──
let rate t =
    let u = (t - tC) / (tD - tC)
    if u < 0.16 then 2.9 elif u < 0.36 then 3.2 + (u - 0.16) * 0.6 elif u < 0.52 then 3.46 + (u - 0.36) * 0.5
    elif u < 0.70 then 3.6 + (u - 0.52) * 1.1 elif u < 0.84 then 3.8319 else 3.88 + (u - 0.84) * 0.7
let logistic =
    ((tC, 0.4), seq { 1 .. 400 }) ||> Seq.scan (fun (t, x) _ ->
        let u = (t - tC) / (tD - tC)
        t + 0.34 - 0.13 * u, (let r = min 3.99 (rate t) in r * x * (1.0 - x)))
    |> Seq.takeWhile (fun (t, _) -> t < tD - 0.6) |> List.ofSeq

// ── ensemble de Cantor : ce qui reste d'un accord quand on ôte sans fin le tiers du milieu ──
let rec cantor a b depth =
    if depth = 0 then [ (a, b) ] else
        let third = (b - a) / 3.0
        cantor a (a + third) (depth - 1) @ cantor (b - third) b (depth - 1)

let chord stem t dur octave degrees vel = degrees |> List.collect (fun d -> note stem t dur (key t octave d) vel)

let events =
    let swell = [ for i in 0 .. 11 -> float i * 21.0 ]
    [ // la mer, du début à la fin : son volume est dessiné au mixage
      yield! swell |> List.collect (fun t -> note "sea" t 22.5 (key t 2 0) 84)
      // brume : bourdon, voix fermées
      yield! note "drone" 2.0 32.0 37 60
      yield! note "drone" 34.0 21.0 42 64
      yield! note "drone" 165.0 34.0 42 58
      yield! note "drone" 199.0 34.0 37 54
      for t, d, ds in [ 8.0, 13.0, [ 0; 3; 6 ]; 21.0, 13.0, [ 1; 4; 7 ]; 34.0, 13.0, [ 0; 3; 6; 8 ]; 47.0, 9.0, [ 1; 4; 6; 9 ]
                        55.0, 8.5, [ 0; 4; 8 ]; 63.5, 8.5, [ 1; 5; 9 ]; 72.0, 8.5, [ 0; 4; 8; 10 ]; 80.5, 8.5, [ 2; 6; 10 ]
                        199.0, 13.0, [ 0; 3; 6 ]; 212.0, 18.0, [ 0; 3; 7; 9 ] ] do
          yield! chord "hum" t d 3 ds 62
      // le thème seul, à la flûte, comme au début du Faune
      yield! sing "flute" 13.0 4 2 0.62 74
      yield! sing "flute" 34.0 4 3 0.55 80
      yield! nested "flute" 55.0 4 3 1.35 78
      yield! sing "flute" 76.0 4 5 0.62 86
      yield! sing "flute" 212.0 4 2 0.85 66
      // le même, douze fois plus lent, au cor
      yield! sing "horn" 89.0 3 0 3.4 74
      yield! sing "horn" 131.0 3 3 1.05 92
      // gouttes : 2, 3, 5, 8, 13, 21, 34 notes
      for i, turn in List.indexed fibonacci do
          let t = 5.0 + 50.0 * (1.0 - phi ** (-0.55 * float i)) * 1.06
          yield! splash (if i % 2 = 0 then "celesta" else "glass") t 4 0.985 turn (min 21 (3 + 3 * i)) 0.21 1.2 (52 + 4 * i)
      for i in 0 .. 16 do
          let t = tB + 2.0 * float i
          let turn = fibonacci[i % 7]
          yield! splash "harp" t 3 (0.99 + 0.012 * float (i % 3)) turn (8 + i) (0.125 - 0.003 * float i) 2.0 (60 + 2 * i)
          if i % 3 = 1 then yield! splash "celesta" (t + 0.9) 5 1.0 fibonacci[(i + 3) % 7] 13 0.105 0.8 70
      for i in 0 .. 3 do yield! note "rain" (tB + 8.5 * float i) 8.0 (key (tB + 8.5 * float i) 4 (2 * i)) 72
      for i in 0 .. 3 do yield! note "rain" (tE + 8.0 * float i) 7.5 (key tE 4 (3 * i)) 60
      // marée : la suite logistique
      for i, (t, x) in List.indexed logistic do
          yield! note "pulse" t 0.3 (key t 3 (int (round (x * 13.0)))) (int (46.0 + 40.0 * (t - tC) / 55.0 + 22.0 * x))
          if x > 0.9 then yield! note "zap" t 0.25 (key t 4 (int (x * 9.0))) 84
          if x < 0.2 && t > 115.0 then yield! note "tom" t 0.3 (36 + int (x * 60.0)) 88
      for t, d in [ 97.0, 9.0; 110.0, 8.0; 122.0, 7.0; 131.0, 12.5 ] do
          yield! note "bubble" t d (key t 3 (int (t / 10.0) % 5)) 78
      for t, d in [ 110.0, 6.0; 123.0, 5.0; 137.0, 6.5 ] do yield! note "socket" t d (key t 3 4) 80
      yield! note "riser" 123.0 20.9 49 92
      for i, t in List.indexed [ 89.0; 99.5; 110.0; 117.0; 124.0; 131.0; 135.3; 138.0; 139.7; 140.8; 141.5; 142.1; 142.6; 143.0 ] do
          yield! chord "choir" t (max 0.5 ([ 10.5; 10.5; 7.0; 7.0; 7.0; 4.3; 2.7; 1.7; 1.1; 0.7; 0.6; 0.5; 0.4; 0.6 ][i])) 3 [ i / 2; i / 2 + 2; i / 2 + 4 ] (50 + 5 * i)
      // sommet : accords parallèles, la cathédrale sort de l'eau
      for t in [ 144.0; 149.0; 157.0 ] do yield! note "boom" t 2.5 37 (if t < 145.0 then 118 else 88)
      yield! note "crash" 144.0 3.0 60 112
      yield! note "crash" 157.0 3.0 60 74
      for t, d, deg in [ 144.0, 3.1, 4; 147.0, 1.1, 3; 148.0, 1.1, 4; 149.0, 2.1, 2; 151.0, 6.1, 0; 157.0, 2.1, 5; 159.0, 1.1, 4; 160.0, 5.5, 2 ] do
          yield! chord "choir" t d 4 [ deg; deg + 2; deg + 3; deg + 5 ] 104
          yield! chord "organ" t d 3 [ deg; deg + 2; deg + 3; deg + 5; deg + 7 ] 92
          yield! chord "low" t d 2 [ deg; deg + 3 ] 100
          yield! note "bell" t (d + 2.0) (key t 4 (deg + 5)) 96
      // engloutie : l'accord troué par Cantor, les cloches de plus en plus espacées
      for depth, start, ds, vel in [ 2, 165.0, [ 0; 4; 8 ], 74; 3, 172.0, [ 2; 6; 11 ], 64 ] do
          for a, b in cantor start (start + 27.0) depth do yield! chord "choir" a (b - a) 3 ds vel
      let mutable t, gap = 165.0, 1.6
      for i in 0 .. 7 do
          yield! note "bell" t 6.0 (key t (if i % 2 = 0 then 3 else 4) (7 - i)) (84 - 5 * i)
          t <- t + gap
          gap <- gap * 1.35
      // évaporation : les points sortent de l'ensemble, les orbites s'échappent vers l'aigu
      for i in 0 .. 6 do
          let t = tE + 1.5 + 34.0 * (1.0 - phi ** (-0.5 * float i))
          yield! splash (if i % 2 = 0 then "celesta" else "harp") t 4 (1.08 + 0.05 * float i) fibonacci[6 - i] 21 0.17 1.5 (66 - 4 * i)
      yield! note "bell" 233.0 9.0 85 48 ]

let stems =
    [ "sea", "CA-72.vst3", "night-surf"; "drone", "CA-72.vst3", "warp-field"; "flute", "CA-72.vst3", "smoke-flute"; "horn", "CA-72.vst3", "horn-bloom"
      "glass", "CA-72.vst3", "glass-bell"; "bell", "CA-72.vst3", "glass-bell"; "rain", "CA-72.vst3", "random-glass"; "bubble", "CA-72.vst3", "bubble-computer"
      "socket", "CA-72.vst3", "finger-in-a-light-socket"; "zap", "CA-72.vst3", "ray-gun"; "tom", "CA-72.vst3", "pitch-tom"; "riser", "CA-72.vst3", "swarm-riser"
      "boom", "CA-72.vst3", "deep-boom"; "crash", "CA-72.vst3", "wide-crash"; "hum", "ensemblewright.vst3", "ensemble-hum"
      "choir", "ensemblewright.vst3", "ensemble-choir"; "low", "ensemblewright.vst3", "ensemble-low"; "organ", "pipewright.vst3", "organ-flutes"
      "celesta", "hammerwright.vst3", "keys-celesta"; "harp", "hammerwright.vst3", "keys-harp"; "pulse", "openwurli.vst3", "wurlitzer" ]
    |> List.map (fun (n, p, s) -> { Name = n; Plugin = p; Preset = s })

/// Une note rejouée pendant qu'elle sonne : on la lâche juste avant, et l'ancien relâchement ne coupe pas la nouvelle.
let score =
    events |> List.groupBy (fun e -> e.Stem, e.Msg.Split(' ')[2]) |> List.collect (fun (_, l) ->
        let isOn (e: Event) = e.Msg.StartsWith "midi_note "
        ((0, []), l |> List.sortBy (fun e -> e.T, isOn e)) ||> List.fold (fun (active, acc) e ->
            if isOn e then
                active + 1, (if active > 0 then [ e; { e with T = e.T - 0.004; Msg = sprintf "midi_noteoff 1 %s" (e.Msg.Split(' ')[2]) } ] else [ e ]) @ acc
            else active - 1, (if active = 1 then e :: acc else acc)) |> snd)
