/// Limiteur de sortie du Pd de ce poste, coupé ou remis depuis le dock pour comparer à l'oreille. Coupé : ratio 1, aucune
/// compression ; l'écrêtage à −0,2 dB de pd/sortie.pd reste. Le lecteur (Player.limiteur) garde ce choix d'un morceau à
/// l'autre et après une réouverture de Pd ; il tient dans un fichier (state/limiter, « on » ou « off »).
module TwitchOsc.Limiter

open System.IO

let private fichier = Path.Combine("state", "limiter")

let etat () = {| on = Banque.Player.limiteur |}

/// Au démarrage du serveur : le dernier choix, allumé si rien n'a été choisi.
let demarrer () =
    Banque.Player.limiteur <- (try (File.ReadAllText fichier).Trim() <> "off" with _ -> true)

let regler (osc: Osc.Sender) (allume: bool) =
    Banque.Player.limiteur <- allume
    osc.Send("/sortie/compression", Banque.Player.compressionSortie -3 20)
    Directory.CreateDirectory "state" |> ignore
    File.WriteAllText(fichier, (if allume then "on" else "off"))
