/// Valider un mouvement (ou revenir dessus) : son statut dans le .toml, et la place de son œuvre, dans
/// validated/ quand tous ses mouvements sont validés, sinon dans to-validate/. Partagé par bank validate et
/// par le bouton du dock (osc/src/Bank.fs).
module Banque.Validation

open System
open System.IO
open Banque.Lieux

type Resultat =
    { Changes: Doctor.Mouvement list          // mouvements dont le statut a changé
      Deplacees: (string * string) list }     // œuvres déplacées : ancien nom, nouveau nom

/// Remplace la ligne `status = "…"` d'un descriptif, sans toucher au reste du fichier.
let private ecrireStatut (toml: string) (statut: string) =
    let texte = File.ReadAllText toml
    let re = Text.RegularExpressions.Regex("(?m)^status\\s*=\\s*\"[^\"]*\"")
    if not (re.IsMatch texte) then failwithf "%s: no status line" (Path.GetFileName toml)
    File.WriteAllText(toml, re.Replace(texte, sprintf "status = \"%s\"" statut, 1))

/// Déplace une œuvre (git mv si git la suit, pour garder l'historique ; une œuvre pas encore ajoutée se déplace simplement) et retire les
/// dossiers de compositeur restés vides.
let private deplacer racine (source: string) (dest: string) =
    Directory.CreateDirectory(Path.GetDirectoryName dest) |> ignore
    let git (arguments: string list) =
        let psi = Diagnostics.ProcessStartInfo("git", WorkingDirectory = racine, RedirectStandardOutput = true)
        arguments |> List.iter psi.ArgumentList.Add
        use p = Diagnostics.Process.Start psi
        let sortie = p.StandardOutput.ReadToEnd()
        p.WaitForExit()
        if p.ExitCode <> 0 then failwithf "git %s failed" (String.concat " " arguments)
        sortie
    if Directory.Exists(Path.Combine(racine, ".git")) && git [ "ls-files"; "--"; source ] <> "" then git [ "mv"; source; dest ] |> ignore
    else Directory.Move(source, dest)
    let hauts = set [ Path.Combine(racine, "to-validate"); Path.Combine(racine, "validated") ]
    let rec retirerVides (d: string) =
        if not (hauts.Contains d) && d.Length > racine.Length && Directory.Exists d
           && Directory.EnumerateFileSystemEntries d |> Seq.forall (fun f -> Path.GetFileName f = ".DS_Store") then
            Directory.Delete(d, true)
            retirerVides (Path.GetDirectoryName d)
    retirerVides (Path.GetDirectoryName source)

/// Ce qui empêche de valider ces mouvements : les constats graves de bank doctor.
let problemes racine (choisis: Doctor.Mouvement list) =
    let ou =
        choisis |> List.collect (fun m -> [ Path.GetFileNameWithoutExtension m.Mid; m.Oeuvre.Nom ]) |> Set.ofList
    Doctor.diagnostiquer racine choisis |> List.filter (fun c -> c.Grave && ou.Contains c.Ou)

/// Change le descriptif d'un mouvement sans toucher à ses notes (statut, sons, mixage) : une version jouée à jour le reste, empreintes réécrites.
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

/// Passe ces mouvements au statut voulu ("validated" ou "to-validate"), puis range chaque œuvre concernée.
let appliquer racine (statut: string) (choisis: Doctor.Mouvement list) =
    let changes = choisis |> List.filter (fun m -> m.Statut <> statut)
    for m in changes do
        sansRejouer racine m (fun () -> ecrireStatut (descriptif m.Mid) statut)
    let tous = Doctor.mouvementsDe racine
    let deplacees =
        [ for o in choisis |> List.map (fun m -> m.Oeuvre) |> List.distinct do
            let ms = tous |> List.filter (fun m -> m.Oeuvre.Dossier = o.Dossier)
            let cible = if ms |> List.forall (fun m -> m.Statut = "validated") then "validated" else "to-validate"
            let haut = o.Nom.Split('/').[0]
            if haut <> cible && (haut = "validated" || haut = "to-validate") then
                let nom = cible + "/" + o.Nom.Substring(haut.Length + 1)
                deplacer racine o.Dossier (Path.Combine(racine, nom))
                yield o.Nom, nom ]
    { Changes = changes; Deplacees = deplacees }
