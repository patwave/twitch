/// Mettre un mouvement de côté (ou le reprendre) : `hold = true` dans son .toml. Tout mouvement est joué et demandé dès qu'il est prêt
/// (Doctor.Mouvement.Manque) ; celui-là ne l'est plus. Partagé par bank hold et par le bouton du dock (osc/src/Bank.fs).
/// Aussi : ce qui change un descriptif sans toucher aux notes, et les auteurs de l'orchestration par défaut.
module Banque.Hold

open System
open System.IO
open Banque.Lieux

/// Change le descriptif d'un mouvement sans toucher à ses notes (sons, mixage) : une version jouée à jour le reste, empreintes réécrites.
let sansRejouer racine (m: Doctor.Mouvement) (changer: unit -> unit) =
    let avant = Etapes.etatInterpreter racine m.Mid (Empreintes.lire m.Oeuvre.Dossier)
    changer ()
    if avant = Empreintes.AJour then
        let traces = Empreintes.lire m.Oeuvre.Dossier
        let cle = Etapes.cleInterpreter m.Mid
        Empreintes.tracer traces cle (Etapes.entreesInterpreter racine m.Mid) [ joue m.Mid ]
        // le tempo_scale de la version jouée reste celui noté à l'interprétation
        |> fun t -> t.Add(cle, { t[cle] with Echelle = traces.TryFind cle |> Option.bind (fun x -> x.Echelle) })
        |> Empreintes.ecrire m.Oeuvre.Dossier

/// Écrit, remplace ou retire (None) la ligne `cle = …` en tête d'un descriptif, sans toucher au reste du fichier. Ces clés ne comptent
/// pas dans les empreintes (Empreintes.fs).
let private ecrireCle (toml: string) (cle: string) (valeur: string option) =
    let texte = File.ReadAllText toml
    let premiereTable = Text.RegularExpressions.Regex.Match(texte, @"(?m)^\[")
    let fin = if premiereTable.Success then premiereTable.Index else texte.Length
    let tete = Text.RegularExpressions.Regex(sprintf @"(?m)^%s[ \t]*=.*\r?\n" cle).Replace(texte.Substring(0, fin), "")
    let nouveau = (match valeur with Some v -> sprintf "%s = %s\n" cle v | None -> "") + tete + texte.Substring fin
    if nouveau <> texte then
        Tomlyn.Toml.ToModel nouveau |> ignore   // jamais un descriptif illisible
        File.WriteAllText(toml, nouveau)

/// Met ces mouvements de côté, ou les reprend ; rend ceux qui ont changé.
let appliquer (deCote: bool) (choisis: Doctor.Mouvement list) =
    let changes = choisis |> List.filter (fun m -> m.DeCote <> deCote)
    for m in changes do ecrireCle (descriptif m.Mid) "hold" (if deCote then Some "true" else None)
    changes

/// Note qui a fait l'orchestration par défaut ; personne : la ligne s'en va.
let signer (m: Doctor.Mouvement) (auteurs: string list) =
    let citer (s: string) = "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\""
    ecrireCle (descriptif m.Mid) "orchestrated_by" (if auteurs.IsEmpty then None else Some("[" + String.Join(", ", auteurs |> List.map citer) + "]"))

/// Ce qui fait entendre ce mouvement, sur ce poste : son descriptif et sa version jouée, à l'octet près. Deux copies de la banque se comparent ainsi.
let trace (m: Doctor.Mouvement) =
    use h = Security.Cryptography.IncrementalHash.CreateHash Security.Cryptography.HashAlgorithmName.SHA256
    for f in [ descriptif m.Mid; joue m.Mid ] do h.AppendData(if File.Exists f then File.ReadAllBytes f else [||])
    Convert.ToHexString(h.GetHashAndReset()).ToLowerInvariant()
