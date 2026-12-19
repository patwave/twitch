/// Désigner des mouvements de la banque, comme bank play et bank info : numéros (4 5 7-9), nom exact d'un
/// mouvement, œuvres (Winter) ou mots-clés. Partagé par bank et le serveur de musique (osc/).
module Banque.Selection

open System
open System.IO
open Banque.Lieux

/// Mouvements désignés par des numéros (4 5 7-9), des œuvres (Winter) ou des mots-clés.
let designer racine (quoi: string list) =
    let tous = Doctor.mouvementsDe racine
    let numeros (a: string) =
        match a.Split('-') with
        | [| x |] when fst (Int32.TryParse x) -> Some [ int x ]
        | [| x; y |] when fst (Int32.TryParse x) && fst (Int32.TryParse y) -> Some [ int x .. int y ]
        | _ -> None
    let choisis =
        if quoi |> List.forall (fun a -> (numeros a).IsSome) then
            quoi |> List.collect (fun a -> (numeros a).Value)
            |> List.map (fun n -> match tous |> List.tryFind (fun m -> m.Numero = n) with
                                  | Some m -> m
                                  | None -> failwithf "no movement #%d (bank list)" n)
        else
            // nom exact d'un mouvement (autumn-2-adagio-molto) : lui seul, avant la recherche par mots, qui le
            // trouverait aussi dans le descriptif du mouvement précédent (next = "autumn-2-adagio-molto")
            let nomDe (m: Doctor.Mouvement) = Path.GetFileNameWithoutExtension m.Mid
            let parNom = quoi |> List.map (fun a -> tous |> List.tryFind (fun m -> nomDe m = a))
            if parNom |> List.forall Option.isSome then parNom |> List.choose id else
            let parOeuvre = try Some(choisir racine quoi) with _ -> None
            match parOeuvre with
            | Some os -> tous |> List.filter (fun m -> os |> List.exists (fun o -> o.Dossier = m.Oeuvre.Dossier))
            | None -> Doctor.chercher quoi tous
    if choisis.IsEmpty then failwith "nothing matches (bank list <words> to search)"
    choisis
