// Reconstruit les MIDI d'une œuvre depuis sa source Mutopia, de façon reproductible.
//
//   dotnet fsi banque/construire.fsx <dossier de l'œuvre dans la banque> [--write]
//
// Étapes : version de LilyPond conforme à banque.json → copie de source/ dans un dossier
// temporaire → corrections.patch → liste blanche du Scheme (lyscan) → LilyPond dans le bac à
// sable (pas de réseau, écriture limitée à la sortie) → comparaison note par note avec le MIDI
// de référence Mutopia → comparaison octet par octet avec le MIDI commité. LilyPond exporte en même
// temps les événements de la partition (evenements.ly → <mouvement>.evenements.tsv), lus par les
// outils d'interprétation (interpreter.fsx) ; le MIDI n'en est pas changé.
// Sans --write, rien n'est modifié dans la banque : on vérifie seulement.
open System
open System.Diagnostics
open System.IO
open System.Text.Json

/// Racine de la banque : premier dossier, en remontant depuis `depart`, qui contient banque.json.
/// Aucun chemin en dur : les outils et la banque vivent dans des dépôts séparés.
let rec racineBanque (depart: string) =
    if File.Exists(Path.Combine(depart, "banque.json")) then depart
    else
        match Directory.GetParent depart with
        | null -> failwithf "banque.json introuvable au-dessus de %s : donner un chemin dans la banque" depart
        | parent -> racineBanque parent.FullName
let outils = __SOURCE_DIRECTORY__
let args = fsi.CommandLineArgs |> Array.skip 1
let oeuvre = Path.GetFullPath args[0]
let racine = racineBanque oeuvre
let ecrire = args |> Array.contains "--write"

let lancer (dossier: string) (programme: string) (arguments: string list) =
    let psi = ProcessStartInfo(programme, WorkingDirectory = dossier, RedirectStandardOutput = true, RedirectStandardError = true)
    arguments |> List.iter psi.ArgumentList.Add
    use p = Process.Start psi
    let sortie = p.StandardOutput.ReadToEndAsync()
    let erreurs = p.StandardError.ReadToEndAsync()
    p.WaitForExit()
    p.ExitCode, sortie.Result + erreurs.Result

let echouer (message: string) =
    eprintfn "ÉCHEC : %s" message
    exit 1

// 1. Version de LilyPond épinglée
let banque = JsonDocument.Parse(File.ReadAllText(Path.Combine(racine, "banque.json"))).RootElement
let versionAttendue = banque.GetProperty("lilypond").GetString()
let _, versionTexte = lancer racine "lilypond" [ "--version" ]
let premiereLigne = versionTexte.Split('\n')[0]
if not (premiereLigne.Contains(sprintf " %s " versionAttendue)) then
    echouer (sprintf "LilyPond %s attendu, trouvé : %s" versionAttendue premiereLigne)
printfn "LilyPond %s" versionAttendue

// 2. Copie de la source et corrections
let construction = JsonDocument.Parse(File.ReadAllText(Path.Combine(oeuvre, "construction.json"))).RootElement
// Dossier temporaire, par son chemin réel : le profil du bac à sable compare des chemins sans liens
// symboliques, et le dossier temporaire du système peut passer par un lien. realpath les résout.
let tmp =
    let d = Path.Combine(Path.GetTempPath(), "stream-midi-" + Guid.NewGuid().ToString("N"))
    Directory.CreateDirectory d |> ignore
    let code, reel = lancer d "realpath" [ d ]
    if code <> 0 then failwithf "realpath a échoué : %s" reel
    reel.Trim()
let sortie = Path.Combine(tmp, "out")
Directory.CreateDirectory sortie |> ignore
for f in Directory.GetFiles(Path.Combine(oeuvre, "source")) do File.Copy(f, Path.Combine(tmp, Path.GetFileName f))
let code, journal = lancer tmp "patch" [ "-s"; "-p1"; "-i"; Path.Combine(oeuvre, "corrections.patch") ]
if code <> 0 then echouer ("corrections.patch ne s'applique pas :\n" + journal)
printfn "corrections appliquées"

// 3. Liste blanche
let code2, journal2 = lancer tmp "dotnet" [ "fsi"; Path.Combine(outils, "lyscan.fsx"); tmp ]
printf "%s" journal2
if code2 <> 0 then echouer "liste blanche : source refusée, à examiner à la main"

// 4. à 6. Chaque cible
let mutable problemes = 0
for cible in construction.GetProperty("cibles").EnumerateArray() do
    let ly = cible.GetProperty("ly").GetString()
    let mid = cible.GetProperty("mid").GetString()
    let nom = Path.GetFileNameWithoutExtension mid
    let code, journal =
        lancer tmp "sandbox-exec"
            [ "-f"; Path.Combine(outils, "lilypond.sb"); "-D"; "SORTIE=" + sortie
              "lilypond"; "-dno-print-pages"; "-dmidi-extension=mid"
              "-dinclude-settings=" + Path.Combine(outils, "evenements.ly")
              "-o"; Path.Combine(sortie, nom); ly ]
    let produit = Path.Combine(sortie, nom + ".mid")
    if code <> 0 || not (File.Exists produit) then
        echouer (sprintf "%s : LilyPond a échoué\n%s" ly journal)
    // Événements de la partition (evenements.ly) : à côté du MIDI, pour les outils d'interprétation
    let evenements = Path.Combine(sortie, nom + ".evenements.tsv")
    if not (File.Exists evenements) then echouer (sprintf "%s : événements non produits" ly)
    let evenementsBanque = Path.Combine(oeuvre, nom + ".evenements.tsv")
    if File.Exists evenementsBanque && File.ReadAllBytes evenementsBanque = File.ReadAllBytes evenements then
        printfn "%s : événements inchangés" (Path.GetFileName evenementsBanque)
    elif ecrire then
        File.Copy(evenements, evenementsBanque, true)
        printfn "%s : événements ÉCRITS dans la banque" (Path.GetFileName evenementsBanque)
    else
        printfn "%s : événements DIFFÉRENTS ou absents (relancer avec --write)" (Path.GetFileName evenementsBanque)
        problemes <- problemes + 1
    // Comparaison avec la référence Mutopia
    let reference = Path.Combine(oeuvre, cible.GetProperty("reference").GetString())
    let codeCmp, rapport = lancer tmp "dotnet" [ "fsi"; Path.Combine(outils, "midicmp.fsx"); reference; produit ]
    let accepte =
        match cible.TryGetProperty "ecartAccepte" with
        | true, v -> Some(v.GetString())
        | _ -> None
    match codeCmp, accepte with
    | 0, _ -> printfn "%s : identique à la référence Mutopia" mid
    | _, Some raison ->
        // ecartType = "durees" : l'écart n'est accepté que si les attaques (début, hauteur) restent identiques
        let typeEcart = match cible.TryGetProperty "ecartType" with | true, v -> v.GetString() | _ -> ""
        let codeAttaques, _ =
            if typeEcart = "durees" then lancer tmp "dotnet" [ "fsi"; Path.Combine(outils, "midicmp.fsx"); reference; produit; "--ignore-durations" ]
            else 0, ""
        if codeAttaques <> 0 then
            printfn "%s : écart déclaré « durées » mais les attaques diffèrent\n%s" mid rapport
            problemes <- problemes + 1
        else printfn "%s : écart accepté avec la référence (%s%s)" mid (if typeEcart = "durees" then "attaques identiques ; " else "") raison
    | _, None ->
        printfn "%s : ÉCART NON ACCEPTÉ avec la référence\n%s" mid rapport
        problemes <- problemes + 1
    // Comparaison avec le MIDI commité
    let commite = Path.Combine(oeuvre, mid)
    let identique = File.Exists commite && File.ReadAllBytes commite = File.ReadAllBytes produit
    if identique then printfn "%s : inchangé par rapport à la banque" mid
    elif ecrire then
        File.Copy(produit, commite, true)
        printfn "%s : ÉCRIT dans la banque" mid
    else
        printfn "%s : DIFFÉRENT de la banque (relancer avec --write pour remplacer)" mid
        problemes <- problemes + 1

Directory.Delete(tmp, true)
if problemes > 0 then echouer (sprintf "%d problème(s)" problemes)
printfn "construction conforme"
