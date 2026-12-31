// Vers la déchirure : on avance, la lampe reste où elle est ; puis la même vue, la puissance un peu changée.
open System
open System.IO
let ci = Globalization.CultureInfo "fr-FR"
let l = File.ReadAllLines "place.fract"
let v (name: string) = (l |> Array.find (fun x -> x.StartsWith(name + " "))).Split([| ' '; ';' |]) |> Array.skip 1 |> Array.truncate 3 |> Array.map (fun x -> Double.Parse(x, ci))
let show (a: float[]) = String.Join(" ", a |> Array.map (fun x -> x.ToString("0.######", ci)))
let cam, target, lamp = v "camera", v "target", v "aux_light_position_1"
let write name (k: float) (power: float) (light: float) =
    let at = Array.map2 (fun a b -> a + k * (b - a)) cam lamp
    l |> Array.map (fun x ->
        if x.StartsWith "camera " then "camera " + show at + ";"
        elif x.StartsWith "camera_distance" then "camera_distance_to_target " + (Array.map2 (fun a b -> (a - b) ** 2.0) at target |> Array.sum |> sqrt).ToString("0.######", ci) + ";"
        elif x.StartsWith "power" then "power " + power.ToString ci + ";"
        elif x.StartsWith "aux_light_intensity" then "aux_light_intensity_1 " + light.ToString("0.######", ci) + ";"
        elif x.StartsWith "basic_fog_vis" then "basic_fog_visibility 0,35;"
        elif x.StartsWith "detail" then "detail_level 2;" else x)
    |> fun x -> File.WriteAllLines("near/" + name + ".fract", x)
for i, k in List.indexed [ 0.0; 0.08; 0.16; 0.24 ] do write (sprintf "a%d" i) k 3.0 0.03
for i, p in List.indexed [ 2.9; 2.96; 3.04; 3.1 ] do write (sprintf "b%d" i) 0.0 p 0.03
