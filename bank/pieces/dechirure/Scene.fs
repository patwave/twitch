/// Le lieu, et une image de ce lieu : ce que Mandelbulber doit lire.
module Scene
open System

let private french = Globalization.CultureInfo "fr-FR"   // Mandelbulber lit les nombres avec la virgule du poste
let number (x: float) = x.ToString("0.#######", french)
let vector (x: float, y: float, z: float) = String.Join(" ", [ number x; number y; number z ])
let add (a, b, c) (k: float) (x, y, z) = a + k * x, b + k * y, c + k * z
let sub (a: float, b: float, c: float) (x: float, y: float, z: float) = a - x, b - y, c - z
let length (x: float, y: float, z: float) = sqrt (x * x + y * y + z * z)
/// Notre place, devant le mur ; la lampe, derrière. Entre les deux, une ligne qui ne touche pas la pierre.
let ourPlace, theirLamp = (0.48286, -0.260833, 0.373193), (0.342608, -0.170594, 0.54988)
let between k = add ourPlace k (sub theirLamp ourPlace)

/// Ours : notre lumière, tiède. Theirs : la leur, froide. Power : la forme du mur (2,9 fermé, 3,1 ouvert).
type Frame = { Eye: float * float * float; Look: float * float * float; Power: float; Ours: float; OursAt: float * float * float; Theirs: float; Fog: float; Ambient: float; Fov: float }

let text (s: Frame) =
    let light i at color power size =
        [ sprintf "aux_light_enabled_%d %s;" i (if power > 0.0 then "true" else "false")
          sprintf "aux_light_position_%d %s;" i (vector at)
          sprintf "aux_light_intensity_%d %s;" i (number power)
          sprintf "aux_light_colour_%d %s;" i color ]
    [ "# Mandelbulber settings file"; "# version 2.21"; "# only modified parameters"; "[main_parameters]"
      "ambient_occlusion_enabled true;"; sprintf "ambient_occlusion %s;" (number s.Ambient); "ambient_occlusion_color 7000 9000 c000;" ]
    @ light 1 theirLamp "d000 e800 ffff" s.Theirs 0.2 @ light 2 s.OursAt "ffff a800 5800" s.Ours 0.2
    @ [ "aux_light_visibility 1,5;"; "aux_light_visibility_size 0,2;"; "glow_enabled false;"
        "background_color_1 0000 0000 0000;"; "background_color_2 0000 0000 0000;"; "background_color_3 0000 0000 0000;"
        "basic_fog_enabled true;"; "basic_fog_color 0000 0000 0000;"; sprintf "basic_fog_visibility %s;" (number s.Fog)
        sprintf "camera %s;" (vector s.Eye); sprintf "target %s;" (vector s.Look); sprintf "camera_distance_to_target %s;" (number (length (sub s.Look s.Eye)))
        "camera_top 0 0 1;"; "detail_level 2;"; sprintf "fov %s;" (number s.Fov); "main_light_enable false;"; "view_distance_max 6;"
        "mat1_is_defined true;"; "mat1_specular 1;"; "mat1_surface_color_gradient 0 8b7a6a 2500 5f6a72 5000 a08a78 7500 65757a;"
        "raytraced_reflections false;"; "[fractal_1]"; sprintf "power %s;" (number s.Power) ]
