// Reconstruit les MIDI d'une œuvre depuis sa source Mutopia, de façon reproductible.
//
//   dotnet fsi bank/build.fsx <dossier de l'œuvre dans la banque> [--write]
//
// Étapes : version de LilyPond conforme à bank.json → copie de source/ dans un dossier
// temporaire → corrections.patch → liste blanche du Scheme (lyscan) → LilyPond dans le bac à
// sable (pas de réseau, écriture limitée à la sortie) → comparaison note par note avec le MIDI
// de référence Mutopia → score.patch s'il existe (défauts d'écriture de la partition corrigés dans la
// source), LilyPond à nouveau → comparaison octet par octet avec le MIDI commité. LilyPond exporte en même
// temps les événements de la partition (events.ly → <mouvement>.events.tsv), lus par les
// outils d'interprétation (interpret.fsx) ; le MIDI n'en est pas changé.
// Sans --write, rien n'est modifié dans la banque : on vérifie seulement.
open System
open System.Diagnostics
open System.IO
open System.Text.Json

/// Racine de la banque : premier dossier, en remontant depuis `depart`, qui contient bank.json.
/// Aucun chemin en dur : les outils et la banque vivent dans des dépôts séparés.
let rec racineBanque (depart: string) =
    if File.Exists(Path.Combine(depart, "bank.json")) then depart
    else
        match Directory.GetParent depart with
        | null -> failwithf "bank.json not found above %s: give a path inside the bank" depart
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
    eprintfn "FAILED: %s" message
    exit 1

// 1. Version de LilyPond épinglée
let banque = JsonDocument.Parse(File.ReadAllText(Path.Combine(racine, "bank.json"))).RootElement
let versionAttendue = banque.GetProperty("lilypond").GetString()
let _, versionTexte = lancer racine "lilypond" [ "--version" ]
let premiereLigne = versionTexte.Split('\n')[0]
if not (premiereLigne.Contains(sprintf " %s " versionAttendue)) then
    echouer (sprintf "LilyPond %s expected, found: %s" versionAttendue premiereLigne)
printfn "LilyPond %s" versionAttendue

// 2. Copie de la source et corrections
let construction = JsonDocument.Parse(File.ReadAllText(Path.Combine(oeuvre, "build.json"))).RootElement
// Dossier temporaire, par son chemin réel : le profil du bac à sable compare des chemins sans liens
// symboliques, et le dossier temporaire du système peut passer par un lien. realpath les résout.
let tmp =
    let d = Path.Combine(Path.GetTempPath(), "stream-midi-" + Guid.NewGuid().ToString("N"))
    Directory.CreateDirectory d |> ignore
    let code, reel = lancer d "realpath" [ d ]
    if code <> 0 then failwithf "realpath failed: %s" reel
    reel.Trim()
let sortie = Path.Combine(tmp, "out")
Directory.CreateDirectory sortie |> ignore
for f in Directory.GetFiles(Path.Combine(oeuvre, "source")) do File.Copy(f, Path.Combine(tmp, Path.GetFileName f))
let code, journal = lancer tmp "patch" [ "-s"; "-p1"; "-i"; Path.Combine(oeuvre, "corrections.patch") ]
if code <> 0 then echouer ("corrections.patch does not apply:\n" + journal)
printfn "corrections applied"

// 3. Liste blanche
let code2, journal2 = lancer tmp "dotnet" [ "fsi"; Path.Combine(outils, "lyscan.fsx"); tmp ]
printf "%s" journal2
if code2 <> 0 then echouer "allow list: source refused, check it by hand"

// 4. Chaque cible, source convertie seule : comparaison avec la référence Mutopia. Elle vérifie la
//    conversion ; les corrections de la partition (score.patch) n'y entrent pas.
let cibles = construction.GetProperty("targets").EnumerateArray() |> List.ofSeq
let compiler (dossierSortie: string) (cible: JsonElement) =
    let ly = cible.GetProperty("ly").GetString()
    let nom = Path.GetFileNameWithoutExtension(cible.GetProperty("mid").GetString())
    Directory.CreateDirectory dossierSortie |> ignore
    let code, journal =
        lancer tmp "sandbox-exec"
            [ "-f"; Path.Combine(outils, "lilypond.sb"); "-D"; "SORTIE=" + sortie
              "lilypond"; "-dno-print-pages"; "-dmidi-extension=mid"
              "-dinclude-settings=" + Path.Combine(outils, "events.ly")
              "-o"; Path.Combine(dossierSortie, nom); ly ]
    let produit = Path.Combine(dossierSortie, nom + ".mid")
    if code <> 0 || not (File.Exists produit) then
        echouer (sprintf "%s: LilyPond failed\n%s" ly journal)
    produit
let mutable problemes = 0
let conversion = Path.Combine(sortie, "conversion")
for cible in cibles do
    let mid = cible.GetProperty("mid").GetString()
    let produit = compiler conversion cible
    match cible.TryGetProperty "reference" with
    | false, _ ->
        // pas de MIDI publié pour ce bloc (Carmen : la référence Mutopia ne couvre que le premier) : rien à comparer
        printfn "%s: no Mutopia reference for this block, not compared (check by ear and with bank score)" mid
    | true, ref ->
        let reference = Path.Combine(oeuvre, ref.GetString())
        let codeCmp, rapport = lancer tmp "dotnet" [ "fsi"; Path.Combine(outils, "midicmp.fsx"); reference; produit ]
        let accepte =
            match cible.TryGetProperty "acceptedDifference" with
            | true, v -> Some(v.GetString())
            | _ -> None
        match codeCmp, accepte with
        | 0, _ -> printfn "%s: identical to the Mutopia reference" mid
        | _, Some raison ->
            // ecartType = "durations" : l'écart n'est accepté que si les attaques (début, hauteur) restent identiques
            let typeEcart = match cible.TryGetProperty "differenceType" with | true, v -> v.GetString() | _ -> ""
            let codeAttaques, _ =
                if typeEcart = "durations" then lancer tmp "dotnet" [ "fsi"; Path.Combine(outils, "midicmp.fsx"); reference; produit; "--ignore-durations" ]
                else 0, ""
            if codeAttaques <> 0 then
                printfn "%s: difference declared as \"durations\" but the onsets differ\n%s" mid rapport
                problemes <- problemes + 1
            else printfn "%s: accepted difference from the reference (%s%s)" mid (if typeEcart = "durations" then "same onsets; " else "") raison
        | _, None ->
            printfn "%s: DIFFERENCE NOT ACCEPTED from the reference\n%s" mid rapport
            problemes <- problemes + 1

// 5. Corrections de la partition (score.patch, facultatif) : les défauts d'écriture de l'édition
//    (mesure mal écrite, indication oubliée…), corrigés dans la source, après la conversion.
let cheminPartition = Path.Combine(oeuvre, "score.patch")
let produits =
    if File.Exists cheminPartition then
        let code, journal = lancer tmp "patch" [ "-s"; "-p1"; "-i"; cheminPartition ]
        if code <> 0 then echouer ("score.patch does not apply:\n" + journal)
        printfn "score corrections applied"
        let code2, journal2 = lancer tmp "dotnet" [ "fsi"; Path.Combine(outils, "lyscan.fsx"); tmp ]
        printf "%s" journal2
        if code2 <> 0 then echouer "allow list: corrected source refused, check it by hand"
        let corrige = Path.Combine(sortie, "score")
        cibles |> List.map (compiler corrige)
    else
        cibles |> List.map (fun c -> Path.Combine(conversion, Path.GetFileNameWithoutExtension(c.GetProperty("mid").GetString()) + ".mid"))

// 6. MIDI et événements de la banque
for cible, produit in List.zip cibles produits do
    let mid = cible.GetProperty("mid").GetString()
    let nom = Path.GetFileNameWithoutExtension mid
    // Événements de la partition (events.ly) : à côté du MIDI, pour les outils d'interprétation
    let evenements = Path.ChangeExtension(produit, ".events.tsv")
    if not (File.Exists evenements) then echouer (sprintf "%s: events not produced" mid)
    let evenementsBanque = Path.Combine(oeuvre, nom + ".events.tsv")
    if File.Exists evenementsBanque && File.ReadAllBytes evenementsBanque = File.ReadAllBytes evenements then
        printfn "%s: events unchanged" (Path.GetFileName evenementsBanque)
    elif ecrire then
        File.Copy(evenements, evenementsBanque, true)
        printfn "%s: events WRITTEN to the bank" (Path.GetFileName evenementsBanque)
    else
        printfn "%s: events DIFFERENT or missing (run again with --write)" (Path.GetFileName evenementsBanque)
        problemes <- problemes + 1
    // Comparaison avec le MIDI commité
    let commite = Path.Combine(oeuvre, mid)
    let identique = File.Exists commite && File.ReadAllBytes commite = File.ReadAllBytes produit
    if identique then printfn "%s: unchanged from the bank" mid
    elif ecrire then
        File.Copy(produit, commite, true)
        printfn "%s: WRITTEN to the bank" mid
    else
        printfn "%s: DIFFERENT from the bank (run again with --write to replace)" mid
        problemes <- problemes + 1

Directory.Delete(tmp, true)
if problemes > 0 then echouer (sprintf "%d problem(s)" problemes)
printfn "build OK"
