// Acquiert une œuvre du Mutopia Project : sources LilyPond, MIDI publiés, provenance.
//
//   dotnet fsi banque/acquerir.fsx <chemin Mutopia> <dossier de l'œuvre>
//   ex. : dotnet fsi banque/acquerir.fsx ftp/VivaldiA/O8/spring <banque>/a-valider/Vivaldi/Le-Printemps
//
// Remplit source/ (fichiers .ly et Makefile, à plat, intacts), reference/ (MIDI publiés par
// Mutopia, construits avec la version de LilyPond d'origine) et un construction.json de départ.
// N'exécute rien de ce qui est téléchargé : la liste blanche et la compilation viennent après
// (preparer.fsx). Les appels à l'API GitHub sont anonymes (60 par heure suffisent).
open System
open System.IO
open System.IO.Compression
open System.Net.Http
open System.Text.Json
open System.Text.RegularExpressions

let args = fsi.CommandLineArgs |> Array.skip 1
let cheminMutopia = args[0].Trim('/')
let oeuvre = Path.GetFullPath args[1]
let depot = "MutopiaProject/MutopiaProject"

let http = new HttpClient()
http.DefaultRequestHeaders.UserAgent.ParseAdd "stream-midi-acquisition"

let json (url: string) = JsonDocument.Parse(http.GetStringAsync(url).Result).RootElement

/// Tous les fichiers sous un dossier du dépôt (récursif) : (chemin, url brute).
let rec lister (chemin: string) : (string * string) list =
    [ for e in (json (sprintf "https://api.github.com/repos/%s/contents/%s" depot chemin)).EnumerateArray() do
        match e.GetProperty("type").GetString() with
        | "dir" -> yield! lister (e.GetProperty("path").GetString())
        | "file" -> yield e.GetProperty("path").GetString(), e.GetProperty("download_url").GetString()
        | _ -> () ]

if Directory.Exists(Path.Combine(oeuvre, "source")) then
    eprintfn "ÉCHEC : %s/source existe déjà ; acquisition refusée pour ne rien écraser" oeuvre
    exit 1

// 1. Sources
let source = Directory.CreateDirectory(Path.Combine(oeuvre, "source")).FullName
let fichiers =
    lister cheminMutopia
    |> List.filter (fun (p, _) -> p.EndsWith ".ly" || Path.GetFileName p = "Makefile")
for p, url in fichiers do
    let nom = Path.GetFileName p
    let cible = Path.Combine(source, nom)
    if File.Exists cible then failwithf "deux fichiers source portent le même nom : %s" nom
    File.WriteAllBytes(cible, http.GetByteArrayAsync(url).Result)
printfn "source : %d fichiers" fichiers.Length

// 2. MIDI publiés : <nom>-mids.zip (plusieurs mouvements) ou <nom>.mid
let reference = Directory.CreateDirectory(Path.Combine(oeuvre, "reference")).FullName
let nomCourt = cheminMutopia.Split('/') |> Array.last
let essayer (fichier: string) =
    let r = http.GetAsync(sprintf "https://www.mutopiaproject.org/%s/%s" cheminMutopia fichier).Result
    let estMidiOuZip (b: byte[]) =
        b.Length > 4 && ((b[0] = 'M'B && b[1] = 'T'B && b[2] = 'h'B) || (b[0] = 'P'B && b[1] = 'K'B))
    if r.IsSuccessStatusCode then
        let b = r.Content.ReadAsByteArrayAsync().Result
        if estMidiOuZip b then Some b else None
    else None
match essayer (nomCourt + "-mids.zip") with
| Some zip ->
    use archive = new ZipArchive(new MemoryStream(zip))
    for e in archive.Entries do
        if e.Name.EndsWith ".mid" then e.ExtractToFile(Path.Combine(reference, e.Name))
| None ->
    match essayer (nomCourt + ".mid") with
    | Some mid -> File.WriteAllBytes(Path.Combine(reference, nomCourt + ".mid"), mid)
    | None -> printfn "AVERTISSEMENT : aucun MIDI publié trouvé (ni %s-mids.zip ni %s.mid)" nomCourt nomCourt
printfn "référence : %s" (Directory.GetFiles reference |> Array.map Path.GetFileName |> String.concat ", ")

// 3. Provenance
let commitSource =
    let commits = json (sprintf "https://api.github.com/repos/%s/commits?path=%s&per_page=1" depot cheminMutopia)
    commits[0].GetProperty("sha").GetString()
let commitMaitre = (json (sprintf "https://api.github.com/repos/%s/commits/master" depot)).GetProperty("sha").GetString()
let enTetes = Directory.GetFiles(source, "*.ly") |> Array.map File.ReadAllText |> String.concat "\n"
let champ nom =
    let m = Regex.Match(enTetes, nom + @"\s*=\s*""([^""]*)""")
    if m.Success then m.Groups[1].Value else ""
let version =
    let m = Regex.Match(enTetes, @"\\version\s+""([^""]+)""")
    if m.Success then m.Groups[1].Value else ""

let construction =
    {| source = "Mutopia Project, " + cheminMutopia
       mutopiaCommitSource = commitSource
       mutopiaCommitTelechargement = commitMaitre
       mutopiaReference = champ "footer"
       licence = champ "copyright"
       saisie = champ "maintainer"
       lilypondSource = version
       cibles = ([||]: obj[]) |}
File.WriteAllText(
    Path.Combine(oeuvre, "construction.json"),
    JsonSerializer.Serialize(construction, JsonSerializerOptions(WriteIndented = true, Encoder = Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping)))
printfn "provenance : %s, licence « %s », LilyPond %s" (champ "footer") (champ "copyright") version
