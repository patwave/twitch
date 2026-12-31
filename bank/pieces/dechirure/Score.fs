/// « La déchirure » : ce qui arrive, et quand. Le son et l'image le lisent ; ils ne se retrouvent qu'aux rendez-vous.
module Score

let total = 210.0

/// Ouverture du mur : 0 fermé, 1 grand ouvert. [temps, ouverture]
let opening =
    [ 0.0, 0.0; 32.0, 0.0; 35.0, 0.6; 43.0, 0.62; 46.0, 0.0      // on les entend pour la première fois
      64.0, 0.0; 67.0, 0.78; 80.5, 0.74; 84.0, 0.0                // ils parlent de nous
      109.0, 0.0; 112.0, 0.4; 125.5, 0.4; 129.0, 0.0              // étroite : elle est tout près
      134.0, 0.0; 143.0, 1.0; 158.0, 1.0; 167.0, 0.0 ]            // la plus grande : personne

type Side = Behind | Near      // derrière le mur, ou juste derrière nous
/// Une réplique : quand, de quel côté, à gauche (-1) ou à droite (1), fichier, passage (secondes ; 0, 0 : tout), vitesse.
type Line = { T: float; Side: Side; Pan: float; File: string; From: float; To: float; Speed: float }
let man, woman = 1.13, 1.08
let lines =
    let him t side pan file = { T = t; Side = side; Pan = pan; File = file; From = 0.0; To = 0.0; Speed = man }
    let her t side pan from until = { T = t; Side = side; Pan = pan; File = "lines-woman"; From = from; To = until; Speed = woman }
    [ { him 19.0 Behind -0.3 "lines-man" with From = 0.30; To = 2.86 }          // onze, douze, treize
      her 35.6 Behind 0.15 0.70 1.08                                             // là
      her 36.5 Behind 0.15 1.84 2.42                                             // tu l'as vue ?
      him 37.7 Behind -0.35 "man-quoi-29"
      her 38.9 Behind 0.15 2.80 4.64                                             // la lumière, derrière le mur
      { him 54.0 Behind -0.3 "lines-man" with From = 3.61; To = 5.20 }           // un, deux, trois
      him 67.8 Behind -0.35 "man-rapprochee-3"
      her 70.1 Behind 0.15 5.00 7.22                                             // non, c'est le mur qui respire
      him 72.8 Behind -0.3 "man-moinsfort-29"
      her 74.6 Behind 0.1 7.50 7.98                                              // pourquoi ?
      him 75.7 Behind -0.25 "man-savoir-5"
      { her 113.0 Behind 0.0 0.0 0.0 with File = "low-woman-42" }                // j'ai passé la main
      him 175.0 Near -0.75 "man-petit-3"
      her 177.4 Near 0.75 8.08 8.40                                              // oui
      him 178.4 Near -0.75 "man-lumiere-2"
      her 180.3 Near 0.75 8.90 10.25                                             // de l'autre côté, maintenant
      her 191.0 Near 0.5 0.70 1.08                                               // là
      her 191.9 Near 0.5 1.84 2.42 ]                                             // tu l'as vue ?

/// Notre souffle : il s'arrête quand elle dit « Ce n'est pas moi », et revient de l'autre côté du mur.
let held, crossed = 122.4, 184.5
/// La seule goutte de la grande salle vide.
let lonelyDrop = 150.0

let interpolate (points: (float * float) list) =
    let p = Array.ofList points
    fun t ->
        if t <= fst p[0] then snd p[0]
        elif t >= fst p[p.Length - 1] then snd p[p.Length - 1]
        else
            let i = Array.findIndex (fun (x, _) -> x > t) p
            let (a, u), (b, v) = p[i - 1], p[i]
            let w = (t - a) / (b - a)
            u + (v - u) * w * w * (3.0 - 2.0 * w)
let isOpen = interpolate opening
