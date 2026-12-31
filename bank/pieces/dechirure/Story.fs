/// L'histoire de l'image. Elle a la sienne : on laisse notre lumière à sa place, on s'approche de la leur, on passe, on se retourne.
/// Elle ne retrouve le son que quatre fois : 35 s (le mur s'ouvre), 122,4 s (tout s'arrête), 167 s (noir), 206 s (la lumière s'éteint avec le dernier souffle).
/// Et une fois elle le manque : à 143 s la salle s'ouvre en grand, et l'image se ferme.
module Story
open System
open Scene
open Score

let crossing, beyond = 167.0, crossed - 2.5
/// Le balancement de quelqu'un qui respire ; il s'éteint d'un coup avec le souffle, et ne revient que de l'autre côté.
let sway t =
    let calm = if t < beyond then 1.0 - Math.Clamp((t - held) / 0.25, 0.0, 1.0) else Math.Clamp((t - beyond) / 4.0, 0.0, 1.0)
    0.0012 * calm * sin (2.0 * Math.PI * t / 5.4), 0.0007 * calm * sin (2.0 * Math.PI * t / 8.9 + 1.0)
// 122,4 s : on se retient, le temps d'une surprise ; puis on avance encore, sans respirer
let flow t = if t < held then t elif t < 124.6 then held elif t < 130.6 then held + (t - 124.6) ** 2.0 / 12.0 else held + 3.0 + (t - 130.6)
let walk = interpolate [ 14.0, 0.0; 46.0, 0.03; 55.0, 0.04; 67.0, 0.115; 96.0, 0.15; 122.4, 0.19; 140.0, 0.24 ]
let wall = interpolate [ 32.0, 2.9; 36.0, 3.03; 58.0, 3.0; 64.0, 3.03; 70.0, 2.98; 76.0, 3.04; 83.0, 2.99; 96.0, 3.05; 122.4, 3.04; 127.0, 3.04; 150.0, 2.9; 167.0, 2.86 ]
let ours = interpolate [ 1.5, 0.0; 14.0, 0.0004; 34.0, 0.0008; 90.0, 0.0006; 122.4, 0.0005; 134.0, 0.0005; 166.0, 0.0001 ]
let theirs = interpolate [ 31.0, 0.0; 36.0, 0.010; 60.0, 0.007; 100.0, 0.014; 122.4, 0.014; 134.0, 0.014; 158.0, 0.0008; 166.9, 0.0002 ]
let gaze = interpolate [ 0.0, 0.10; 34.0, 0.02; 62.0, -0.16; 84.0, -0.05; 100.0, 0.06; 121.0, 0.0; 160.0, 0.08 ]
/// On finit par ne plus regarder que la déchirure.
let fov = interpolate [ 30.0, 84.0; 60.0, 78.0; 121.0, 50.0; 134.0, 50.0; 160.0, 78.0 ]
/// Ce qu’on devine sans lampe ; il monte doucement, sinon le noir saute.
let faint = interpolate [ 1.5, 0.0; 7.0, 0.03; 166.0, 0.03; beyond, 0.0; beyond + 4.0, 0.03; 202.0, 0.03; 206.0, 0.0 ]
let ember = between -0.035      // derrière notre œil : on voit ce qu’elle éclaire, pas elle

/// None : noir.
let at t =
    let forward, side = sway t
    if t < 1.5 then None
    elif t < crossing then
        let u = flow t
        let k = walk u
        Some { Eye = add (between k) 1.0 (side, side, forward); Look = add (between 1.6) 1.0 (gaze u, gaze u * 0.6, gaze u * 0.4); Power = wall t; Ours = ours t; OursAt = ember; Theirs = theirs t; Fog = 1.0; Ambient = faint t; Fov = fov t }
    elif t < beyond then None
    else
        let k = interpolate [ beyond, 1.40; 206.0, 1.13 ] t
        Some { Eye = add (between k) 1.0 (side, side, forward); Look = ourPlace; Power = interpolate [ 193.0, 3.05; 206.0, 2.93 ] t; Ours = interpolate [ beyond, 0.0; 190.0, 0.02; 199.0, 0.02; 206.0, 0.0 ] t; OursAt = ourPlace; Theirs = 0.0; Fog = 1.0; Ambient = faint t; Fov = interpolate [ 188.0, 80.0; 206.0, 50.0 ] t }
