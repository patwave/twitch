// Une promenade : des points près de la paroi du Mandelbulb, le regard vers l'ouverture, une lampe plus loin dans la grotte.
open System
open System.IO
let ci = Globalization.CultureInfo "fr-FR"   // Mandelbulber écrit ses nombres avec la virgule du poste
let f (x: float) = x.ToString("0.######", ci)
let v3 (x, y, z) = sprintf "%s %s %s" (f x) (f y) (f z)
let add (a, b, c) (k: float) (x, y, z) = a + k * x, b + k * y, c + k * z
let norm (x, y, z) = let l = sqrt (x * x + y * y + z * z) in x / l, y / l, z / l
let distance p (cx: float, cy: float, cz: float) =
    let mutable x, y, z, dr, r, n = cx, cy, cz, 1.0, sqrt (cx * cx + cy * cy + cz * cz), 0
    while n < 60 && r < 4.0 do
        let th, ph, rp = asin (z / r) * p, atan2 y x * p, r ** (p - 1.0)
        dr <- rp * p * dr + 1.0
        let r1 = rp * r
        x <- r1 * cos th * cos ph + cx; y <- r1 * cos th * sin ph + cy; z <- r1 * sin th + cz
        r <- sqrt (x * x + y * y + z * z); n <- n + 1
    if n = 60 then 0.0 else 0.5 * log r * r / dr
let march p from dir = 
    let mutable t, go = 0.0, true
    while go do
        let d = distance p (add from t dir)
        t <- t + d
        if d < 0.0008 || t > 1.5 then go <- false
    t
let rnd = Random(int fsi.CommandLineArgs[1])
let direction () = norm (rnd.NextDouble() * 2.0 - 1.0, rnd.NextDouble() * 2.0 - 1.0, rnd.NextDouble() * 2.0 - 1.0)
let mutable k = 0
while k < 12 do
    let p = [| 3.0; 4.0; 5.0; 6.0; 8.0; 9.0 |][k % 6]
    let at = add (0.0, 0.0, 0.0) (0.55 + 0.6 * rnd.NextDouble()) (direction ())
    let d = distance p at
    if d > 0.006 && d < 0.05 then
        let rays = Array.init 90 (fun _ -> let u = direction () in march p at u, u)
        let closed = rays |> Array.filter (fun (t, _) -> t < 1.4)
        // un creux : le ciel visible par quelques trouées seulement
        let share = float closed.Length / 90.0
        if share > 0.72 && share < 0.985 then
            let far, dir = closed |> Array.maxBy fst
            let s = far
            let lamp = add at (0.62 * far) dir
            let scene =
                [ "# Mandelbulber settings file"; "# version 2.21"; "# only modified parameters"; "[main_parameters]"
                  "ambient_occlusion_enabled true;"; "aux_light_enabled_1 true;"
                  sprintf "aux_light_intensity_1 %s;" (f (0.05 * s * s)); sprintf "aux_light_position_1 %s;" (v3 lamp)
                  "aux_light_visibility 1,5;"; sprintf "aux_light_visibility_size %s;" "0,2"
                  "background_color_1 0100 0200 0600;"; "background_color_2 0200 0500 0c00;"; "background_color_3 0300 0800 1400;"
                  "basic_fog_color 0800 1200 2000;"; "basic_fog_enabled true;"; sprintf "basic_fog_visibility %s;" (f (1.3 * s))
                  sprintf "camera %s;" (v3 at); sprintf "target %s;" (v3 (add at s dir)); sprintf "camera_distance_to_target %s;" (f s)
                  "camera_top 0 0 1;"; "detail_level 1,5;"; "fov 80;"; "main_light_enable false;"; "view_distance_max 6;"
                  "mat1_is_defined true;"; "mat1_specular 1,5;"; "mat1_surface_color_gradient 0 6b5a4a 2500 2f4a52 5000 a08a68 7500 35505a;"
                  "raytraced_reflections false;"; "[fractal_1]"; sprintf "power %s;" (f p) ]
            File.WriteAllLines(sprintf "s%02d.fract" k, scene)
            printfn "%02d power %g closed %.2f depth %.3f wall %.3f at %s" k p share far d (v3 at)
            k <- k + 1
