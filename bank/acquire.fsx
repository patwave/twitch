// Acquiert une œuvre du Mutopia Project : sources LilyPond, MIDI publiés, provenance.
//
//   dotnet fsi bank/acquire.fsx <chemin Mutopia> <dossier de l'œuvre>
//   ex. : dotnet fsi bank/acquire.fsx ftp/VivaldiA/O8/spring <banque>/to-validate/Vivaldi/Spring
//
// Remplit source/ (fichiers .ly, .lyi, .ily et Makefile, à plat, intacts), reference/ (MIDI publiés par
// Mutopia, construits avec la version de LilyPond d'origine) et un build.json de départ.
// N'exécute rien de ce qui est téléchargé : la liste blanche et la compilation viennent après
// (prepare.fsx). Les appels à l'API GitHub sont anonymes (60 par heure, assez pour quelques œuvres) ; avec un jeton
// dans GITHUB_TOKEN (par exemple `GITHUB_TOKEN=$(gh auth token)`), 5000 par heure pour une acquisition en série.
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

// le jeton ne part que vers l'API GitHub (jamais vers Mutopia ni les fichiers bruts)
let jeton = match Environment.GetEnvironmentVariable "GITHUB_TOKEN" with null -> "" | s -> s
let json (url: string) =
    use requete = new HttpRequestMessage(HttpMethod.Get, url)
    if jeton <> "" && Uri(url).Host = "api.github.com" then
        requete.Headers.Authorization <- Headers.AuthenticationHeaderValue("Bearer", jeton)
    use r = http.Send requete
    r.EnsureSuccessStatusCode() |> ignore
    use flux = r.Content.ReadAsStream()
    JsonDocument.Parse(flux).RootElement.Clone()

/// Tous les fichiers sous un dossier du dépôt (récursif) : (chemin, url brute).
let rec lister (chemin: string) : (string * string) list =
    [ for e in (json (sprintf "https://api.github.com/repos/%s/contents/%s" depot chemin)).EnumerateArray() do
        match e.GetProperty("type").GetString() with
        | "dir" -> yield! lister (e.GetProperty("path").GetString())
        | "file" -> yield e.GetProperty("path").GetString(), e.GetProperty("download_url").GetString()
        | _ -> () ]

if Directory.Exists(Path.Combine(oeuvre, "source")) then
    eprintfn "FAILED: %s/source already exists; acquire refused so nothing is overwritten" oeuvre
    exit 1

// 1. Sources
let source = Directory.CreateDirectory(Path.Combine(oeuvre, "source")).FullName
let fichiers =
    lister cheminMutopia
    |> List.filter (fun (p, _) -> p.EndsWith ".ly" || p.EndsWith ".lyi" || p.EndsWith ".ily" || Path.GetFileName p = "Makefile")
for p, url in fichiers do
    let nom = Path.GetFileName p
    let cible = Path.Combine(source, nom)
    if File.Exists cible then failwithf "two source files have the same name: %s" nom
    File.WriteAllBytes(cible, http.GetByteArrayAsync(url).Result)
printfn "source: %d files" fichiers.Length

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
    | None -> printfn "WARNING: no published MIDI found (neither %s-mids.zip nor %s.mid)" nomCourt nomCourt
printfn "reference: %s" (Directory.GetFiles reference |> Array.map Path.GetFileName |> String.concat ", ")

// 3. Provenance
let commitSource =
    let commits = json (sprintf "https://api.github.com/repos/%s/commits?path=%s&per_page=1" depot cheminMutopia)
    commits[0].GetProperty("sha").GetString()
let commitMaitre = (json (sprintf "https://api.github.com/repos/%s/commits/master" depot)).GetProperty("sha").GetString()
let enTetes = Directory.GetFiles(source) |> Array.filter (fun f -> f.EndsWith ".ly" || f.EndsWith ".lyi" || f.EndsWith ".ily") |> Array.map File.ReadAllText |> String.concat "\n"
let champ nom =
    let m = Regex.Match(enTetes, nom + @"\s*=\s*""([^""]*)""")
    if m.Success then m.Groups[1].Value else ""
// licence : champ « license » des en-têtes récents ; les anciens la mettaient dans « copyright » (texte simple)
let licence = match champ "license" with "" -> champ "copyright" | l -> l
let version =
    let m = Regex.Match(enTetes, @"\\version\s+""([^""]+)""")
    if m.Success then m.Groups[1].Value else ""

let construction =
    {| source = "Mutopia Project, " + cheminMutopia
       mutopiaCommitSource = commitSource
       mutopiaCommitDownload = commitMaitre
       mutopiaReference = champ "footer"
       license = licence
       typesetter = champ "maintainer"
       lilypondSource = version
       targets = ([||]: obj[]) |}
File.WriteAllText(
    Path.Combine(oeuvre, "build.json"),
    JsonSerializer.Serialize(construction, JsonSerializerOptions(WriteIndented = true, Encoder = Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping)))
printfn "provenance: %s, license \"%s\", LilyPond %s" (champ "footer") licence version
