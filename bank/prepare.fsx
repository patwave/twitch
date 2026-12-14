// Prépare une œuvre acquise (acquire.fsx) : de la source d'origine aux MIDI, avec le patch.
//
//   dotnet fsi bank/prepare.fsx <dossier de l'œuvre> <préfixe> [<numéro du premier bloc>]
//   ex. : dotnet fsi bank/prepare.fsx <banque>/to-validate/Vivaldi/Spring spring
//
// Étapes, dans un dossier temporaire :
//   liste blanche sur la source d'origine → retouches avant conversion (old-relative)
//   → convert-ly → retouches après conversion (réglages de ligature disparus)
//   → un fichier <préfixe>-<n>-midi.ly par bloc \score du fichier *-score.ly (à défaut, l'unique .ly
//     qui a un bloc \score : une œuvre dont Mutopia publie chaque mouvement à part, dans un dossier par
//     mouvement ; le numéro du premier bloc garde alors la numérotation de l'œuvre)
//   → LilyPond dans le bac à sable → comparaison note par note avec le MIDI publié
// Écrit dans l'œuvre : corrections.patch (source d'origine → source compilable, wrappers compris),
// les MIDI <préfixe>-<n>-<morceau>.mid et la liste des cibles de build.json.
// Un écart avec la référence n'arrête rien : il est signalé, à examiner puis à accepter ou corriger.
// Ensuite : dotnet fsi bank/build.fsx <dossier> doit redonner les mêmes MIDI.
open System
open System.Diagnostics
open System.Globalization
open System.IO
open System.Text
open System.Text.Json.Nodes
open System.Text.RegularExpressions

let outils = __SOURCE_DIRECTORY__
let args = fsi.CommandLineArgs |> Array.skip 1
let oeuvre = Path.GetFullPath args[0]
let prefixe = args[1]
let premier = if args.Length > 2 then int args[2] else 1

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

/// « Allegro non molto » → « allegro-non-molto »
let slug (texte: string) =
    let sansAccents =
        texte.Normalize(NormalizationForm.FormD)
        |> String.filter (fun c -> CharUnicodeInfo.GetUnicodeCategory c <> UnicodeCategory.NonSpacingMark)
    Regex.Replace(sansAccents.ToLowerInvariant(), "[^a-z0-9]+", "-").Trim('-')

// Dossier temporaire, par son chemin réel : le profil du bac à sable compare des chemins sans liens
// symboliques, et le dossier temporaire du système peut passer par un lien. realpath les résout.
let tmp =
    let d = Path.Combine(Path.GetTempPath(), "stream-midi-prep-" + Guid.NewGuid().ToString("N"))
    Directory.CreateDirectory d |> ignore
    let code, reel = lancer d "realpath" [ d ]
    if code <> 0 then failwithf "realpath failed: %s" reel
    reel.Trim()
let a, b, sortie = Path.Combine(tmp, "a"), Path.Combine(tmp, "b"), Path.Combine(tmp, "out")
for d in [ a; b; sortie ] do Directory.CreateDirectory d |> ignore
for f in Directory.GetFiles(Path.Combine(oeuvre, "source")) do
    File.Copy(f, Path.Combine(a, Path.GetFileName f))
    File.Copy(f, Path.Combine(b, Path.GetFileName f))

// 0. Relecture : retouches d'edits.json marquées "stage": "review", appliquées à la source d'origine avant la
// liste blanche. Elles retirent ou remplacent à la main du Scheme refusé (fonctions de gravure, nuances
// faites maison) : le code refusé n'est jamais compilé, et la liste blanche contrôle la source relue.
let cheminRetouches = Path.Combine(oeuvre, "edits.json")
let retouches etape =
    if File.Exists cheminRetouches then
        (JsonNode.Parse(File.ReadAllText cheminRetouches)).AsArray()
        |> Seq.filter (fun r -> (match r["stage"] with null -> "" | s -> string s) = etape) |> List.ofSeq
    else []
let appliquer (r: JsonNode) =
    let f = Path.Combine(b, string r["file"])
    let avant, apres = string r["before"], string r["after"]
    let texte = File.ReadAllText f
    let n = (texte.Split([| avant |], StringSplitOptions.None).Length) - 1
    // "count" : un texte qui revient tel quel (reprise recopiée) se retouche partout, mais le nombre exact est dit
    let attendu = match r["count"] with null -> 1 | c -> int c
    if n <> attendu then echouer (sprintf "edit found %d time(s), %d expected, in %s: %s" n attendu (string r["file"]) avant)
    File.WriteAllText(f, texte.Replace(avant, apres))
    printfn "manual edit: %s — %s" (string r["file"]) (string r["reason"])
retouches "review" |> List.iter appliquer

// 1. Liste blanche sur la source relue (la source d'origine, sans retouche de relecture)
let codeScan, journalScan = lancer tmp "dotnet" [ "fsi"; Path.Combine(outils, "lyscan.fsx"); b ]
printf "%s" journalScan
if codeScan <> 0 then echouer "allow list: source refused, check it by hand"

// 2. Retouches avant conversion : convert-ly s'arrête sur l'ancien mode relatif
// fichiers LilyPond de la source : les .ly et leurs inclusions (.lyi, .ily)
let estLilyPond (f: string) = f.EndsWith ".ly" || f.EndsWith ".lyi" || f.EndsWith ".ily"
let retirerLignes (motif: string) =
    for f in Directory.GetFiles(b) |> Array.filter estLilyPond do
        let lignes = File.ReadAllLines f
        let gardees = lignes |> Array.filter (fun l -> not (l.Contains motif))
        if gardees.Length <> lignes.Length then
            File.WriteAllLines(f, gardees)
            printfn "edit: %s, %d line(s) \"%s\" removed" (Path.GetFileName f) (lignes.Length - gardees.Length) motif
retirerLignes "ly:set-option 'old-relative"

// 3. Conversion vers la version de LilyPond installée
let lys = Directory.GetFiles(b) |> Array.filter estLilyPond |> Array.map Path.GetFileName |> List.ofArray
let codeConv, journalConv = lancer b "convert-ly" ("-e" :: lys)
if codeConv <> 0 then
    printfn "convert-ly reports errors:"
    journalConv.Split('\n') |> Array.filter (fun l -> l.Contains "rreur" || l.Contains "intelligent") |> Array.iter (printfn "  %s")

// 4. Retouches après conversion : fonctions de ligature retirées de LilyPond (mise en page seule)
retirerLignes "override-auto-beam-setting"
retirerLignes "revert-auto-beam-setting"

// 4 bis. Retouches manuelles propres à l'œuvre : edits.json = [ { file, before, after, reason } ], sans
// "stage" (celles de relecture sont déjà faites). Chaque « avant » doit apparaître exactement une fois dans
// la source convertie.
retouches "" |> List.iter appliquer

// 5. Un wrapper par bloc \score du fichier de partition
//    "scoreFile" de build.json le désigne quand l'œuvre publie aussi ses parties séparées, chacune avec son
//    \score (Pachelbel, Canon : la partition générale et quatre parties)
let fichierImpose =
    match JsonNode.Parse(File.ReadAllText(Path.Combine(oeuvre, "build.json")))["scoreFile"] with
    | null -> None
    | n -> Some(Path.Combine(b, string n))
let fichierScore =
    let avecScore () =
        Directory.GetFiles(b, "*.ly") |> Array.filter (fun f -> File.ReadAllLines f |> Array.exists (fun l -> l.StartsWith "\\score"))
    match fichierImpose, Directory.GetFiles(b, "*-score.ly") with
    | Some f, _ when File.Exists f -> f
    | Some f, _ -> echouer (sprintf "scoreFile %s: no such file in the source" (Path.GetFileName f))
    | None, [| f |] -> f
    | None, [||] ->
        match avecScore () with
        | [| f |] -> f
        | t -> echouer (sprintf "no *-score.ly, and %d .ly files with a \\score block (one expected; or name it: \"scoreFile\" in build.json)" t.Length)
    | _, t -> echouer (sprintf "one *-score.ly file expected, %d found" t.Length)
let lignesScore = File.ReadAllLines fichierScore
let version =
    lignesScore |> Array.tryPick (fun l -> let m = Regex.Match(l, @"^\\version\s+""([^""]+)""") in if m.Success then Some m.Groups[1].Value else None)
    |> Option.defaultValue "2.24.0"
let debuts = lignesScore |> Array.indexed |> Array.choose (fun (i, l) -> if l.StartsWith "\\score" then Some i else None)
if debuts.Length = 0 then echouer "no \\score block at the start of a line in the score file"
// prologue : tout ce qui précède le premier \score (inclusions, et variables d'une œuvre en un seul fichier),
// sans \version, que le wrapper écrit lui-même
let prologue = lignesScore[0 .. debuts[0] - 1] |> Array.filter (fun l -> not (Regex.IsMatch(l, @"^\s*\\version\s")))
// un bloc de gravure seule (\layout sans \midi, à côté d'un bloc MIDI) ne produit pas de MIDI : écarté
let blocs =
    let tous =
        debuts |> Array.mapi (fun k d ->
            let f = if k + 1 < debuts.Length then debuts[k + 1] else lignesScore.Length
            lignesScore[d .. f - 1])
    let avecMidi = tous |> Array.filter (Array.exists (fun l -> l.Contains "\\midi"))
    if avecMidi.Length > 0 && avecMidi.Length < tous.Length then
        printfn "%d \\score block(s) without \\midi (engraving only) skipped" (tous.Length - avecMidi.Length)
        avecMidi
    else tous

// Références : <x>-score.mid pour le 1er bloc, <x>-score-1.mid pour le 2e, etc.
let references = Directory.GetFiles(Path.Combine(oeuvre, "reference"), "*.mid") |> Array.map Path.GetFileName
let referencePour n =
    let attendu suffixe = references |> Array.tryFind (fun r -> r.EndsWith("-score" + suffixe + ".mid"))
    let k = n - premier + 1
    match (if k = 1 then attendu "" else attendu (sprintf "-%d" (k - 1))) with
    | Some r -> Some r
    | None when references.Length = 1 && blocs.Length = 1 -> Some references[0]
    // partition désignée par scoreFile : le MIDI publié du même nom
    | None when fichierImpose.IsSome && blocs.Length = 1
                && references |> Array.contains (Path.GetFileNameWithoutExtension fichierScore + ".mid") ->
        Some(Path.GetFileNameWithoutExtension fichierScore + ".mid")
    | None -> None

let cibles = JsonArray()
// Écarts déjà acceptés lors d'une préparation précédente (par nom de MIDI) : conservés
let acceptes =
    let c = JsonNode.Parse(File.ReadAllText(Path.Combine(oeuvre, "build.json")))
    match c["targets"] with
    | null -> Map.empty
    | t -> t.AsArray() |> Seq.choose (fun x -> match x["acceptedDifference"] with null -> None | e -> Some(string x["mid"], string e)) |> Map.ofSeq
// type d'écart accepté (« durations » : les attaques doivent rester identiques, vérifié à chaque préparation)
let typesEcart =
    let c = JsonNode.Parse(File.ReadAllText(Path.Combine(oeuvre, "build.json")))
    match c["targets"] with
    | null -> Map.empty
    | t -> t.AsArray() |> Seq.choose (fun x -> match x["differenceType"] with null -> None | e -> Some(string x["mid"], string e)) |> Map.ofSeq
let mutable ecarts = 0
for n, bloc in Array.indexed blocs |> Array.map (fun (i, bl) -> i + premier, bl) do
    let morceau =
        bloc |> Array.tryPick (fun l -> let m = Regex.Match(l, @"piece\s*=\s*""([^""]+)""") in if m.Success then Some m.Groups[1].Value else None)
    let nom = sprintf "%s-%d%s" prefixe n (match morceau with Some p -> "-" + slug p | None -> "")
    let wrapper = sprintf "%s-%d-midi.ly" prefixe n
    let contenu = Array.concat [ [| sprintf "\\version \"%s\"" version |]; prologue; bloc ]
    File.WriteAllLines(Path.Combine(b, wrapper), contenu)
    let code, journal =
        lancer b "sandbox-exec"
            [ "-f"; Path.Combine(outils, "lilypond.sb"); "-D"; "SORTIE=" + sortie
              "lilypond"; "-dno-print-pages"; "-dmidi-extension=mid"; "-o"; Path.Combine(sortie, nom); wrapper ]
    let produit = Path.Combine(sortie, nom + ".mid")
    if code <> 0 || not (File.Exists produit) then
        printfn "%s: LilyPond failed\n%s" wrapper (journal.Split('\n') |> Array.filter (fun l -> l.Contains "rreur") |> String.concat "\n")
        ecarts <- ecarts + 1
    else
        File.Copy(produit, Path.Combine(oeuvre, nom + ".mid"), true)
        let cible = JsonObject()
        cible["ly"] <- JsonValue.Create wrapper
        cible["mid"] <- JsonValue.Create(nom + ".mid")
        match referencePour n with
        | Some r ->
            cible["reference"] <- JsonValue.Create("reference/" + r)
            let codeCmp, rapport = lancer tmp "dotnet" [ "fsi"; Path.Combine(outils, "midicmp.fsx"); Path.Combine(oeuvre, "reference", r); produit ]
            if codeCmp = 0 then printfn "%s.mid: identical to reference %s" nom r
            elif acceptes.ContainsKey(nom + ".mid") then
                let typ = typesEcart.TryFind(nom + ".mid")
                let attaquesIdentiques () =
                    fst (lancer tmp "dotnet" [ "fsi"; Path.Combine(outils, "midicmp.fsx"); Path.Combine(oeuvre, "reference", r); produit; "--ignore-durations" ]) = 0
                if typ = Some "durations" && not (attaquesIdentiques ()) then
                    printfn "%s.mid: difference declared as \"durations\" but the onsets differ from %s\n%s" nom r rapport
                    ecarts <- ecarts + 1
                else
                    cible["acceptedDifference"] <- JsonValue.Create acceptes[nom + ".mid"]
                    match typ with Some ty -> cible["differenceType"] <- JsonValue.Create ty | None -> ()
                    printfn "%s.mid: accepted difference from reference %s (%s)" nom r acceptes[nom + ".mid"]
            else
                printfn "%s.mid: DIFFERENCE from reference %s\n%s" nom r rapport
                ecarts <- ecarts + 1
        | None -> printfn "%s.mid: no published reference to compare" nom
        cibles.Add cible

// 6. Patch : de la source d'origine à la source compilable
for f in Directory.GetFiles(b) |> Array.filter (fun f -> not (estLilyPond f || Path.GetFileName f = "Makefile")) do File.Delete f
let _, patch = lancer tmp "diff" [ "-ruN"; "a"; "b" ]
File.WriteAllText(Path.Combine(oeuvre, "corrections.patch"), patch)
printfn "corrections.patch: %d lines" (patch.Split('\n').Length)

// 7. Cibles dans build.json (la provenance écrite par acquire.fsx est conservée)
let cheminConstruction = Path.Combine(oeuvre, "build.json")
let construction = JsonNode.Parse(File.ReadAllText cheminConstruction).AsObject()
construction["targets"] <- cibles
File.WriteAllText(cheminConstruction, construction.ToJsonString(Text.Json.JsonSerializerOptions(WriteIndented = true, Encoder = Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping)))

Directory.Delete(tmp, true)
if ecarts > 0 then echouer (sprintf "%d difference(s) or failure(s) to check" ecarts)
printfn "prepare OK"
