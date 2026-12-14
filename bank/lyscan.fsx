// Liste blanche du Scheme dans des sources LilyPond téléchargées.
//
//   dotnet fsi bank/lyscan.fsx <dossier>   → code 0 si tout est accepté, 1 sinon
//
// Lit chaque expression Scheme introduite par # ou $ et vérifie TOUTES les fonctions appelées,
// y compris imbriquées : #(set-global-staff-size (system "…")) est refusé à cause de system.
// Les données citées ('sym, '(liste …)) ne sont pas des appels et ne sont pas vérifiées.
// define n'est accepté que pour nommer une valeur littérale : #(define nom '(…)), #(define nom 3).
// Quasi-citation (`), unquote (,) et blocs #{ #} sont refusés. Les \include doivent viser un fichier
// du même dossier, ou un fichier de langue livré avec LilyPond (english.ly…, des noms de notes). Les
// commentaires (%) et les chaînes LilyPond ("…") sont ignorés.
open System
open System.IO
open System.Text.RegularExpressions

let fonctionsAutorisees =
    set [ "set-global-staff-size"; "override-auto-beam-setting"; "revert-auto-beam-setting"
          "ly:make-moment"; "ly:make-pitch"; "ly:make-duration"; "make-moment"
          "set-octavation"; "set-accidental-style"
          "cons"     // paire de nombres (décalage d'un \translate de gravure)
          "+"; "-"; "*"; "/"   // arithmétique sur des nombres
          "layout-set-staff-size"; "magstep" ]   // taille de la gravure : rien d'autre
// Fichiers livrés avec LilyPond acceptés en \include : les noms de notes d'une langue, rien d'exécutable
let inclusionsLilyPond =
    set [ "english.ly"; "deutsch.ly"; "italiano.ly"; "espanol.ly"; "catalan.ly"; "nederlands.ly"
          "portugues.ly"; "suomi.ly"; "svenska.ly"; "vlaams.ly"; "norsk.ly"; "francais.ly" ]
// Noms de graveurs (\consists #Span_stem_engraver) : un nom, pas un appel
let graveur = Regex(@"^[A-Z][a-z]*(_[a-z]+)*_engraver$")
// Options acceptées pour ly:set-option (les autres changent le comportement global)
let optionsAutorisees = set [ "old-relative"; "point-and-click" ]
// Valeurs nommées acceptées hors parenthèses : #UP, #DOWN, #red…
let constantes = Regex(@"^([A-Z][A-Z-]*|red|blue|green|black|white|grey|darkgreen|darkred|darkblue)$")

type Jeton =
    | Ouvrante
    | Fermante
    | Citation          // '
    | QuasiCitation     // ` , ,@
    | Chaine of string
    | Atome of string

/// Découpe une expression Scheme commençant à texte[debut] = '(' ; renvoie jetons, position de fin, fermée ou non.
let lireExpression (texte: string) (debut: int) =
    let jetons = ResizeArray<Jeton>()
    let mutable i, profondeur, fini = debut, 0, false
    while not fini && i < texte.Length do
        let c = texte[i]
        if c = '(' then
            jetons.Add Ouvrante
            profondeur <- profondeur + 1
            i <- i + 1
        elif c = ')' then
            jetons.Add Fermante
            profondeur <- profondeur - 1
            i <- i + 1
            if profondeur = 0 then fini <- true
        elif c = '\'' then
            jetons.Add Citation
            i <- i + 1
        elif c = '`' || c = ',' then
            jetons.Add QuasiCitation
            i <- i + 1
        elif c = '"' then
            let mutable j = i + 1
            while j < texte.Length && texte[j] <> '"' do j <- j + (if texte[j] = '\\' then 2 else 1)
            jetons.Add(Chaine(texte.Substring(i + 1, max 0 (j - i - 1))))
            i <- j + 1
        elif c = ';' then
            while i < texte.Length && texte[i] <> '\n' do i <- i + 1
        elif Char.IsWhiteSpace c then i <- i + 1
        else
            let mutable j = i
            while j < texte.Length && not (Char.IsWhiteSpace texte[j]) && not ("()'\"`,;".Contains texte[j]) do j <- j + 1
            jetons.Add(Atome(texte.Substring(i, j - i)))
            i <- j
    List.ofSeq jetons, i, fini

/// Saute une donnée citée : un atome, une chaîne ou une liste équilibrée.
let sauterDonnee (jetons: Jeton list) =
    match jetons with
    | Ouvrante :: reste ->
        let rec go prof js =
            match js with
            | [] -> []
            | Ouvrante :: r -> go (prof + 1) r
            | Fermante :: r -> if prof = 1 then r else go (prof - 1) r
            | _ :: r -> go prof r
        go 1 reste
    | _ :: reste -> reste
    | [] -> []

/// Vérifie une expression ; renvoie la liste des refus.
let verifier (jetons: Jeton list) =
    let refus = ResizeArray<string>()
    let litteral j =
        match j with
        | Citation | Chaine _ -> true
        | Atome a -> Regex.IsMatch(a, @"^(#[tf]|[-+]?\d[\d.]*)$")
        | _ -> false
    let rec parcourir js =
        match js with
        | [] -> ()
        | QuasiCitation :: _ -> refus.Add "quasiquote (` or ,) not accepted"
        | Citation :: reste -> parcourir (sauterDonnee reste)
        | Ouvrante :: Atome "define" :: Atome _ :: valeur :: reste ->
            if litteral valeur then parcourir (if valeur = Citation then sauterDonnee reste else reste)
            else refus.Add "define of something other than a literal value"
        | Ouvrante :: Atome "define" :: _ -> refus.Add "malformed define"
        | Ouvrante :: Atome "ly:set-option" :: Citation :: Atome opt :: reste ->
            if optionsAutorisees.Contains opt then parcourir reste else refus.Add("option refused: " + opt)
        | Ouvrante :: Atome "ly:set-option" :: _ -> refus.Add "ly:set-option with a non-literal option"
        | Ouvrante :: Atome f :: reste ->
            if fonctionsAutorisees.Contains f then parcourir reste else refus.Add("function refused: " + f)
        | Ouvrante :: reste ->
            refus.Add "appel dont la fonction n'est pas un nom"
            parcourir reste
        | _ :: reste -> parcourir reste   // atome ou chaîne hors position d'appel : une valeur
    parcourir jetons
    List.ofSeq refus

let tousLesRefus = ResizeArray<string>()

let examiner (chemin: string) =
    let nom = Path.GetFileName chemin
    let texte = File.ReadAllText chemin
    let ligneDe (pos: int) = texte.Substring(0, min pos texte.Length).Split('\n').Length
    let refuser pos (msg: string) = tousLesRefus.Add(sprintf "%s:%d  %s" nom (ligneDe pos) msg)
    let mutable i = 0
    while i < texte.Length do
        let c = texte[i]
        if c = '%' then
            if i + 1 < texte.Length && texte[i + 1] = '{' then
                let fin = texte.IndexOf("%}", i + 2)
                i <- if fin < 0 then texte.Length else fin + 2
            else
                while i < texte.Length && texte[i] <> '\n' do i <- i + 1
        elif c = '"' then
            let mutable j = i + 1
            while j < texte.Length && texte[j] <> '"' do j <- j + (if texte[j] = '\\' then 2 else 1)
            i <- j + 1
        elif c = '\\' && String.CompareOrdinal(texte, i, "\\include", 0, 8) = 0 then
            let m = Regex.Match(texte.Substring i, @"^\\include\s+""([^""]+)""")
            if m.Success then
                let cible = m.Groups[1].Value
                let local = not (cible.Contains "/") && not (cible.Contains "..")
                if not ((local && File.Exists(Path.Combine(Path.GetDirectoryName chemin, cible))) || inclusionsLilyPond.Contains cible) then
                    refuser i ("include refused: " + cible)
                i <- i + m.Length
            else
                refuser i "include without a literal string"
                i <- i + 8
        elif c = '#' || c = '$' then
            let suite = if i + 1 < texte.Length then texte[i + 1] else ' '
            if c = '#' && suite = '#' then i <- i + 2                  // ##t ##f : booléens
            elif suite = '{' then
                refuser i "#{ #} block not accepted"
                i <- i + 2
            elif suite = '(' then
                let jetons, fin, fini = lireExpression texte (i + 1)
                if not fini then refuser i "unclosed Scheme expression"
                for r in verifier jetons do refuser i r
                i <- fin
            elif suite = '\'' then
                // donnée citée : 'sym ou '(…), sautée sans vérification
                if i + 2 < texte.Length && texte[i + 2] = '(' then
                    let _, fin, _ = lireExpression texte (i + 2)
                    i <- fin
                else i <- i + 2
            elif suite = '"' then i <- i + 1                           // #"chaîne" : branche des chaînes
            elif c = '#' && (Char.IsDigit suite || suite = '-' || suite = '+' || suite = '.') then i <- i + 2
            elif c = '#' && (suite = 't' || suite = 'f') && (i + 2 >= texte.Length || not (Char.IsLetterOrDigit texte[i + 2])) then i <- i + 2
            else
                let m = Regex.Match(texte.Substring(i + 1), @"^[^\s(){}""]+")
                let mot = if m.Success then m.Value else ""
                if c = '#' && (constantes.IsMatch mot || graveur.IsMatch mot) then i <- i + 1 + mot.Length
                else
                    refuser i (sprintf "unknown expression: %c%s" c mot)
                    i <- i + 1 + max 1 mot.Length
        else i <- i + 1

let dossier = fsi.CommandLineArgs[1]
// les fichiers inclus (.lyi, .ily) aussi : ils peuvent porter du Scheme
let fichiers = Directory.GetFiles(dossier) |> Array.filter (fun f -> f.EndsWith ".ly" || f.EndsWith ".lyi" || f.EndsWith ".ily") |> Array.sort
fichiers |> Array.iter examiner
if tousLesRefus.Count = 0 then
    printfn "accepted: %d LilyPond files checked" fichiers.Length
    exit 0
else
    tousLesRefus |> Seq.iter (printfn "%s")
    printfn "REFUSED: %d issue(s) in %d files" tousLesRefus.Count fichiers.Length
    exit 1
