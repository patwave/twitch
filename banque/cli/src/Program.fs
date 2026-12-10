/// banque : une seule commande pour la banque musicale, à la manière de franz.
module Banque.Program

open System
open System.IO
open Banque.Lieux

let aide = """banque — la banque musicale du stream

  banque liste [mots…]          mouvements numérotés (titre, durée, état) ; avec des mots : ceux qui
                                les contiennent tous (titre, compositeur, tags, description, sonnet…)
  banque jouer <quoi> [options] fait jouer par Pd (pd/stream.pd ouvert) : numéros (4 5 7-9), œuvres
                                (L-Hiver) ou mots-clés ; options de jouer.fsx (--duree, --volume,
                                --vitesse, --partition, --port, --retour, --hote)
  banque status [œuvres]        ce qui est à jour, périmé ou retouché à la main (empreintes)
  banque run [œuvres] [--force] reconstruit et réinterprète ce qui a changé, et seulement ça
  banque doctor                 descriptifs, sons, événements, versions jouées, durée vers l'objectif
  banque acquerir|preparer|dump|reperes|cmp …   les scripts de banque/, arguments transmis

  Options générales : --banque <dossier> (sinon $BANQUE, le dossier courant, ou ../stream-midi)
"""

let couleur (code: string) (s: string) = if Console.IsOutputRedirected then s else sprintf "\u001b[%sm%s\u001b[0m" code s
let vert, jaune, rouge, gris, gras = couleur "32", couleur "33", couleur "31", couleur "90", couleur "1"

let afficherEtat (e: Empreintes.Etat) =
    match e with
    | Empreintes.AJour -> vert "à jour"
    | Empreintes.Jamais -> gris "jamais tracé"
    | Empreintes.Perime p -> jaune ("périmé : " + p)
    | Empreintes.Retouche fs -> rouge ("retouché à la main : " + String.Join(", ", fs))

// ── liste ───────────────────────────────────────────────────────────────────────────────────────

let liste racine (mots: string list) =
    let tous = Doctor.mouvementsDe racine
    let ms = if mots.IsEmpty then tous else Doctor.chercher mots tous
    let mutable oeuvre = ""
    for m in ms do
        if m.Oeuvre.Nom <> oeuvre then
            oeuvre <- m.Oeuvre.Nom
            printfn "\n%s" (gras m.Oeuvre.Nom)
        let traces = Empreintes.lire m.Oeuvre.Dossier
        let marque =
            match File.Exists(joue m.Mid), Etapes.etatInterpreter racine m.Mid traces with
            | false, _ -> gris "partition"
            | true, Empreintes.AJour -> vert "jouée"
            | true, Empreintes.Jamais -> vert "jouée"
            | true, Empreintes.Retouche _ -> jaune "retouchée"
            | true, Empreintes.Perime _ -> jaune "à refaire"
        let titre = match m.Titre.LastIndexOf " — " with i when i > 0 -> m.Titre.Substring(i + 3) | _ -> m.Titre
        printfn "  %3d  %-58s %10s  %-10s %s" m.Numero titre (Etapes.formatDuree m.Duree) marque (gris m.Statut)
    let total = ms |> List.sumBy (fun m -> m.Duree)
    printfn "\n%d mouvement(s), %s%s" ms.Length (Etapes.formatDuree total)
        (if mots.IsEmpty then "" else sprintf " (sur %d)" tous.Length)

// ── jouer ───────────────────────────────────────────────────────────────────────────────────────

let optionsJouer = set [ "--duree"; "--volume"; "--vitesse"; "--port"; "--retour"; "--hote" ]

let jouer racine (args: string list) =
    let rec separer quoi opts = function
        | o :: v :: r when optionsJouer.Contains o -> separer quoi (opts @ [ o; v ]) r
        | "--partition" :: r -> separer quoi (opts @ [ "--partition" ]) r
        | a :: r -> separer (quoi @ [ a ]) opts r
        | [] -> quoi, opts
    let quoi, opts = separer [] [] args
    if quoi.IsEmpty then failwith "banque jouer <numéros | œuvres | mots-clés> : quoi jouer ?"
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
                                  | None -> failwithf "pas de mouvement n° %d (banque liste)" n)
        else
            let parOeuvre = try Some(choisir racine quoi) with _ -> None
            match parOeuvre with
            | Some os -> tous |> List.filter (fun m -> os |> List.exists (fun o -> o.Dossier = m.Oeuvre.Dossier))
            | None -> Doctor.chercher quoi tous
    if choisis.IsEmpty then failwith "rien ne correspond (banque liste <mots> pour chercher)"
    for m in choisis do printfn "  %3d  %s" m.Numero m.Titre
    exit (Etapes.lancer ([ script "jouer.fsx" ] @ (choisis |> List.map (fun m -> m.Mid)) @ opts))

// ── status et run ───────────────────────────────────────────────────────────────────────────────

let status racine noms =
    for o in choisir racine noms do
        let traces = Empreintes.lire o.Dossier
        printfn "%s\n  construction        %s" (gras o.Nom) (afficherEtat (Etapes.etatConstruire racine o traces))
        for m in mouvements o do
            printfn "  %-36s %s" (Path.GetFileNameWithoutExtension m) (afficherEtat (Etapes.etatInterpreter racine m traces))

let run racine (args: string list) =
    let force = args |> List.contains "--force"
    let noms = args |> List.filter (fun a -> a <> "--force")
    let mutable faits = 0
    for o in choisir racine noms do
        let traces = Empreintes.lire o.Dossier
        match Etapes.etatConstruire racine o traces with
        | Empreintes.Retouche fs when not force ->
            printfn "%s : %s modifié(s) à la main depuis la construction ; rien d'écrasé (--force pour reconstruire)" o.Nom (String.Join(", ", fs))
        | Empreintes.AJour when not force -> ()
        | e ->
            printfn "%s %s : construction (%s)" (gras "▶") o.Nom (afficherEtat e)
            Etapes.construire racine o
            faits <- faits + 1
        let traces = Empreintes.lire o.Dossier
        for m in mouvements o do
            match Etapes.etatInterpreter racine m traces with
            | Empreintes.Retouche fs when not force ->
                printfn "%s : retouché à la main ; rien d'écrasé (--force pour réinterpréter)" (String.Join(", ", fs))
            | Empreintes.AJour when not force -> ()
            | e ->
                printfn "%s %s : interprétation (%s)" (gras "▶") (Path.GetFileNameWithoutExtension m) (afficherEtat e)
                Etapes.interpreter racine o m
                faits <- faits + 1
    printfn "%s" (if faits = 0 then vert "tout est à jour" else sprintf "%d étape(s) refaite(s)" faits)

// ── doctor ──────────────────────────────────────────────────────────────────────────────────────

let objectif = 2.0 * 3600.0   // deux heures de musique validée avant le premier stream

let doctor racine =
    let ms = Doctor.mouvementsDe racine
    let constats = Doctor.diagnostiquer racine ms
    for c in constats |> List.sortBy (fun c -> not c.Grave, c.Ou) do
        printfn "  %s %-34s %s" (if c.Grave then rouge "✗" else jaune "·") c.Ou c.Quoi
    let valide = ms |> List.filter (fun m -> m.Statut = "valide") |> List.sumBy (fun m -> m.Duree)
    let total = ms |> List.sumBy (fun m -> m.Duree)
    printfn "\nvalidé : %s sur %s visées (%.0f %%) ; à valider : %s"
        (Etapes.formatDuree valide) (Etapes.formatDuree objectif) (100.0 * valide / objectif) (Etapes.formatDuree (total - valide))
    let graves = constats |> List.filter (fun c -> c.Grave) |> List.length
    printfn "%s" (if graves = 0 then vert "rien de grave" else rouge (sprintf "%d problème(s)" graves))
    if graves > 0 then exit 1

// ── entrée ──────────────────────────────────────────────────────────────────────────────────────

let scripts = Map [ "acquerir", "acquerir.fsx"; "preparer", "preparer.fsx"; "dump", "mididump.fsx"
                    "reperes", "reperes.fsx"; "cmp", "midicmp.fsx" ]

[<EntryPoint>]
let main argv =
    let args = List.ofArray argv
    let rec extraire acc = function
        | "--banque" :: d :: r -> Some d, (List.rev acc) @ r
        | a :: r -> extraire (a :: acc) r
        | [] -> None, List.rev acc
    let banqueOpt, args = extraire [] args
    try
        match args with
        | [] | [ "aide" ] | [ "--help" ] | [ "-h" ] -> printf "%s" aide; 0
        | cmd :: reste when scripts.ContainsKey cmd -> Etapes.lancer (script scripts[cmd] :: reste)
        | cmd :: reste ->
            let racine = racine banqueOpt
            match cmd with
            | "liste" | "ls" -> liste racine reste; 0
            | "jouer" -> jouer racine reste; 0
            | "status" -> status racine reste; 0
            | "run" -> run racine reste; 0
            | "doctor" -> doctor racine; 0
            | _ -> eprintfn "commande inconnue : %s\n\n%s" cmd aide; 2
    with e ->
        eprintfn "%s" (rouge e.Message)
        1
