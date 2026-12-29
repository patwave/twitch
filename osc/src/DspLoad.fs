/// Charge du calcul du son du Pd de ce poste, pour le dock. pd/dsp.load.pd chronomètre chaque bloc, attente des synthés
/// comprise, et envoie une mesure par seconde (/sortie/load) : à 100 %, Pd rend le son en retard et il se troue. Mesuré le
/// 2026-12-29 sur un Mac M2 : aucune coupure jusqu'à 98 %, des pertes dès 100 %, avec 50 comme avec 300 ms de tampon.
module TwitchOsc.DspLoad

open System
open System.Collections.Generic

let private verrou = obj ()
let private derniere = Queue<float>()   // une minute
let mutable private recue = DateTime.MinValue
let mutable private retard: float option = None
let mutable private coupures = 0
let mutable private perdu = 0.0
let mutable private coupureA: DateTime option = None

/// Une hausse du retard d'une seconde à l'autre est du son perdu ; les petites viennent de l'horloge de la carte son.
let private perteMs = 3.0

let private recevoir (charge: float) (retardMs: float) =
    lock verrou (fun () ->
        // mesures interrompues (rien ne jouait) : le retard d'avant ne dit plus rien
        let suivie = DateTime.UtcNow - recue < TimeSpan.FromSeconds 2.5
        match retard with
        | Some r when suivie && retardMs - r > perteMs ->
            coupures <- coupures + 1
            perdu <- perdu + retardMs - r
            coupureA <- Some DateTime.UtcNow
        | _ -> ()
        if not suivie then derniere.Clear()
        retard <- Some retardMs
        recue <- DateTime.UtcNow
        derniere.Enqueue charge
        while derniere.Count > 60 do derniere.Dequeue() |> ignore)

let demarrer () = Banque.Player.surCharge <- recevoir

/// load : null quand Pd n'envoie rien (rien ne joue, ou Pd fermé).
let etat () =
    lock verrou (fun () ->
        let vivante = derniere.Count > 0 && DateTime.UtcNow - recue < TimeSpan.FromSeconds 3.0
        {| load = (if vivante then Nullable(Seq.last derniere) else Nullable())
           max = (if vivante then Nullable(Seq.max derniere) else Nullable())
           dropouts = coupures
           lostMs = perdu
           lastAt = Option.toNullable coupureA |})
