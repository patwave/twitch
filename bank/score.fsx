// Grave la partition d'un mouvement, telle qu'elle produit le MIDI de la banque, pour la valider à l'œil.
//
//   dotnet fsi bank/score.fsx <dossier de l'œuvre> <mouvement.mid> [--marker <m>] [--bars <a-b>] [--no-open]
//
// Source Mutopia → corrections.patch → score.patch (s'il existe) → LilyPond dans le bac à sable, en PDF,
// avec le numéro de chaque mesure (les mêmes que bank play et bank tempo). --marker (A, 3, A-C, 2-3) ou
// --bars ne gravent que ces mesures. Rien n'est écrit dans la banque : le PDF va dans le dossier
// temporaire du système, puis s'ouvre (Aperçu). Liste aussi, mesure par mesure, ce que score.patch
// change dans la partition (indications, respirations, mesures, nuances), d'après les événements
// exportés par events.ly avec et sans lui.
#r "nuget: Tomlyn, 0.19.0"
#load "Midi.fs" "Interpretation.fs"
open System
open System.Diagnostics
open System.IO
open System.Text.Json
open Interpretation

let outils = __SOURCE_DIRECTORY__
let args = fsi.CommandLineArgs |> Array.skip 1
let oeuvre = Path.GetFullPath args[0]
let mid = Path.GetFileName args[1]
let option nom = args |> Array.tryFindIndex ((=) nom) |> Option.map (fun i -> args[i + 1])
let ouvrir = not (args |> Array.contains "--no-open")
// --svg <dossier> : le mouvement entier en SVG pour la vue de bank play (une page par fichier), chaque note,
// silence et barre marqué de son numéro de mesure (data-bar) ; rien d'autre n'est affiché ni ouvert.
let svg = option "--svg" |> Option.map Path.GetFullPath

let echouer (message: string) =
    eprintfn "FAILED: %s" message
    exit 1

let lancerEnv (dossier: string) (env: (string * string) list) (programme: string) (arguments: string list) =
    let psi = ProcessStartInfo(programme, WorkingDirectory = dossier, RedirectStandardOutput = true, RedirectStandardError = true)
    arguments |> List.iter psi.ArgumentList.Add
    for (k, v) in env do psi.Environment[k] <- v
    use p = Process.Start psi
    let sortie = p.StandardOutput.ReadToEndAsync()
    let erreurs = p.StandardError.ReadToEndAsync()
    p.WaitForExit()
    p.ExitCode, sortie.Result + erreurs.Result
let lancer dossier programme arguments = lancerEnv dossier [] programme arguments

// Cible de build.json
let construction = JsonDocument.Parse(File.ReadAllText(Path.Combine(oeuvre, "build.json"))).RootElement
let cible =
    construction.GetProperty("targets").EnumerateArray()
    |> Seq.tryFind (fun c -> c.GetProperty("mid").GetString() = mid)
    |> Option.defaultWith (fun () -> echouer (sprintf "%s: not a target of build.json" mid))
let ly = cible.GetProperty("ly").GetString()
let nom = Path.GetFileNameWithoutExtension mid

// ── Mesures ─────────────────────────────────────────────────────────────────────────────────────

/// Segments de mesure : (début en rondes, longueur de mesure en rondes, numéro de la première mesure). Une
/// levée (événement partial) fait commencer le premier segment avant 0 : elle est la mesure 0, comme sur
/// la gravure et dans Midi.position.
let segments (evs: Evenement list) =
    let changements =
        evs |> List.filter (fun e -> e.Type = "time" && not e.Grace)
        |> List.map (fun e ->
            let v = e.Valeurs |> List.filter ((<>) "/")
            e.Rondes, float (int v[0]) / float (int v[1]))
        |> List.distinctBy fst |> List.sortBy fst
    let changements = if changements.IsEmpty || fst changements.Head > 0.0 then (0.0, 1.0) :: changements else changements
    let levee = evs |> List.tryFind (fun e -> e.Type = "partial") |> Option.map (fun e -> float e.Valeurs[0]) |> Option.defaultValue 0.0
    let (t0, l0) = changements.Head
    let premier = if levee > 0.0 then (levee - l0, l0, 0) else (t0, l0, 1)
    changements.Tail
    |> List.fold (fun acc (t, l) ->
        let (d, lp, n) = List.head acc
        (t, l, n + int (round ((t - d) / lp))) :: acc) [ premier ]
    |> List.rev

/// Numéro de mesure et position dans la mesure (0 à 1) d'un moment.
let mesureur (evs: Evenement list) =
    let segs = segments evs
    fun (m: float) ->
        let (d, l, n) = segs |> List.filter (fun (d, _, _) -> d <= m + 1e-9) |> List.tryLast |> Option.defaultValue segs.Head
        let k = floor ((m - d) / l + 1e-9)
        n + int k, (m - d - k * l) / l

/// Moment (en rondes) du début d'une mesure : l'inverse de mesureur.
let debutMesure (evs: Evenement list) (n: int) =
    let segs = segments evs
    let (d, l, n0) = segs |> List.filter (fun (_, _, k) -> k <= n) |> List.tryLast |> Option.defaultValue segs.Head
    max 0.0 (d + float (n - n0) * l)

/// Durée LilyPond d'un nombre de rondes : 1*a/b (les moments sont des fractions simples).
let duree (rondes: float) =
    let d = 46080L
    let a = int64 (round (rondes * float d))
    let rec pgcd x y = if y = 0L then x else pgcd y (x % y)
    let g = pgcd a d
    sprintf "1*%d/%d" (a / g) (d / g)

let evenementsBanque = Path.Combine(oeuvre, nom + ".events.tsv")
if not (File.Exists evenementsBanque) then echouer (sprintf "%s missing: run bank run first" (Path.GetFileName evenementsBanque))
let evs = lireEvenements evenementsBanque
let mesureDe = mesureur evs
let derniere = evs |> List.map (fun e -> fst (mesureDe e.Rondes)) |> List.max

// Plage demandée : --bars a-b (des mesures entières), ou --marker (nom ou rang, ou suite A-C) : du repère au
// suivant, exactement (un repère tombe où commence la phrase, parfois en cours de mesure : couper à la barre
// couperait une phrase en deux). Mesures de la plage, et moments du repère et du suivant.
let plageComplete =
    match option "--bars", option "--marker" with
    | Some b, _ ->
        match b.Split('-') with
        | [| a |] -> Some(int a, int a, None, None)
        | [| a; z |] -> Some(int a, int z, None, None)
        | _ -> echouer (sprintf "--bars %s: expected a-b" b)
    | None, Some spec ->
        let reperes =
            evs |> List.filter (fun e -> e.Type = "mark") |> List.map (fun e -> e.Rondes, String.Join(" ", e.Valeurs))
            |> List.distinctBy fst |> List.sortBy fst |> Array.ofList
        let indice (s: string) =
            match Int32.TryParse s with
            | true, n when n >= 1 && n <= reperes.Length -> n - 1
            | _ ->
                match reperes |> Array.tryFindIndex (fun (_, r) -> r = s) with
                | Some i -> i
                | None -> echouer (sprintf "--marker %s: marks are %s" s (String.Join(", ", reperes |> Array.map snd)))
        let i, j = match spec.Split('-') with [| a |] -> indice a, indice a | [| a; z |] -> indice a, indice z | _ -> echouer "--marker: A or A-C"
        let debut = fst (mesureDe (fst reperes[i]))
        let fin =
            if j + 1 < reperes.Length then
                let (m, pos) = mesureDe (fst reperes[j + 1])
                if pos < 1e-6 then m - 1 else m
            else derniere
        Some(debut, fin, Some(fst reperes[i]), (if j + 1 < reperes.Length then Some(fst reperes[j + 1]) else None))
    | None, None -> None
let plage = plageComplete |> Option.map (fun (a, z, _, _) -> a, z)

// ── Gravure ─────────────────────────────────────────────────────────────────────────────────────

let tmp =
    let d = Path.Combine(Path.GetTempPath(), "bank-score-" + Guid.NewGuid().ToString("N"))
    Directory.CreateDirectory d |> ignore
    let _, reel = lancer d "realpath" [ d ]
    reel.Trim()
let sortie = Path.Combine(tmp, "out")
Directory.CreateDirectory sortie |> ignore
for f in Directory.GetFiles(Path.Combine(oeuvre, "source")) do File.Copy(f, Path.Combine(tmp, Path.GetFileName f))
let appliquer (patch: string) =
    let code, journal = lancer tmp "patch" [ "-s"; "-p1"; "-i"; patch ]
    if code <> 0 then echouer (sprintf "%s does not apply:\n%s" (Path.GetFileName patch) journal)
appliquer (Path.Combine(oeuvre, "corrections.patch"))

/// LilyPond dans le bac à sable ; TMPDIR dans la sortie : la conversion en PDF y passe.
let lilypond (dossierSortie: string) (options: string list) =
    Directory.CreateDirectory dossierSortie |> ignore
    let code, journal =
        lancerEnv tmp [ ("TMPDIR", dossierSortie + "/") ] "sandbox-exec"
            ([ "-f"; Path.Combine(outils, "lilypond.sb"); "-D"; "SORTIE=" + sortie; "lilypond" ]
             @ options @ [ "-o"; Path.Combine(dossierSortie, nom); ly ])
    if code <> 0 then echouer (sprintf "%s: LilyPond failed\n%s" ly journal)
    journal

// Corrections de la partition : événements sans puis avec score.patch
let cheminPartition = Path.Combine(oeuvre, "score.patch")
let corrigee = File.Exists cheminPartition
if corrigee then
    lilypond (Path.Combine(sortie, "conversion")) [ "-dno-print-pages"; "-dinclude-settings=" + Path.Combine(outils, "events.ly") ] |> ignore
    appliquer cheminPartition
    let code, journal = lancer tmp "dotnet" [ "fsi"; Path.Combine(outils, "lyscan.fsx"); tmp ]
    if code <> 0 then echouer ("allow list: corrected source refused\n" + journal)

// Réglages de la gravure : numéro à chaque mesure (fichier injecté, la source n'est pas touchée).
let reglages = Path.Combine(sortie, "view.ly")
// Un extrait neutralise \noBreak (mise en page seule) : la gravure ne peut pas commencer sur une coupure
// interdite (Été I : le sonnet en pose une au début de C). Et l'armure, que LilyPond ne regrave pas après un
// saut : à la reprise, la portée croit que l'armure vient de changer (lastKeyAlterations vidé avant que
// Key_engraver ne regarde, d'où son ordre dans la portée).
let extrait = """noBreak = {}
#(define (view-key ctx)
   (let ((skipping #t))
     (make-engraver
      ((process-music tr)
       (let ((s (ly:context-property ctx 'skipTypesetting #f)))
         (if (and skipping (not s))
             (ly:context-set-property! ctx 'lastKeyAlterations '()))
         (set! skipping s))))))
"""
let armure = """  \context { \Staff \remove Key_engraver \consists #view-key \consists Key_engraver }
"""
let enExtrait = plage |> Option.exists (fun (a, _) -> a > 1)
// Vue de bank play : numéro de mesure (data-bar) et ligne (data-line) sur chaque note, silence et barre ; la levée,
// que LilyPond range dans la mesure 1 avec une position négative, est la mesure 0 comme partout dans bank.
let attributs = """#(define (bar-attr kind)
  (lambda (grob)
   (let* ((item (if (ly:spanner? grob) (ly:spanner-bound grob LEFT) grob))
          (col (and (ly:item? item) (ly:item-get-column item)))
          (loc (and col (ly:grob-property col 'rhythmic-location #f)))
          ;; ligne (système) : un identifiant par ligne, pour regrouper ses éléments
          (sys (ly:grob-system grob)))
     (if (pair? loc)
         `((data-kind . ,kind) (data-line . ,(if sys (number->string (object-address sys)) "")) (data-bar . ,(number->string (if (negative? (ly:moment-main (cdr loc))) (- (car loc) 1) (car loc)))))
         '()))))
"""
let attributsScore = """    \override NoteHead.output-attributes = #(bar-attr "note")
    \override Rest.output-attributes = #(bar-attr "note")
    \override MultiMeasureRest.output-attributes = #(bar-attr "note")
    \override BarLine.output-attributes = #(bar-attr "bar")
"""
File.WriteAllText(reglages, """\version "2.24.0"
""" + (if plage.IsSome then extrait else "") + (if svg.IsSome then attributs else "") + """\layout {
  \context { \Score
    barNumberVisibility = #all-bar-numbers-visible
    \override BarNumber.break-visibility = ##(#f #t #t)
""" + (if svg.IsSome then attributsScore else "") + """
  }
""" + (if enExtrait then armure else "") + """}
""")
// Plage : une voix sans notes, ajoutée au wrapper (fichier généré par prepare.fsx, pas la source Mutopia),
// coupe la gravure avant la première mesure et après la dernière, comme showFirstLength de LilyPond.
match plageComplete with
| None -> ()
| Some(a, z, m0, m1) ->
    let wrapper = Path.Combine(tmp, ly)
    let texte = File.ReadAllText wrapper
    let ouverture = "\\score {<<"
    let i = texte.IndexOf ouverture
    if i < 0 then echouer (sprintf "%s: no \\score {<< to insert the range" ly)
    // --marker : du repère au suivant (jusqu'à la fin pour la dernière partie) ; --bars : mesures entières
    let t0 = m0 |> Option.defaultValue (debutMesure evs a)
    let t1 = match m0 with Some _ -> m1 | None -> Some(debutMesure evs (z + 1))
    let voix =
        sprintf "\n  { %s\\set Score.skipTypesetting = ##f %s}\n"
            (if t0 > 0.0 then sprintf "\\set Score.skipTypesetting = ##t \\skip %s " (duree t0) else "")
            (match t1 with Some t -> sprintf "\\skip %s \\set Score.skipTypesetting = ##t " (duree (t - t0)) | None -> "")
    File.WriteAllText(wrapper, texte.Insert(i + ouverture.Length, voix))
if svg.IsSome && plage.IsSome then echouer "--svg engraves the whole movement: no --marker or --bars"
// Un bloc \score qui n'a qu'un \midi ne grave rien (Satie : la source grave dans un bloc à part, que prepare.fsx
// écarte) : il reçoit un \layout vide, avant son \midi.
do
    let wrapper = Path.Combine(tmp, ly)
    let texte = File.ReadAllText wrapper
    // \layout et \midi peuvent venir d'un fichier inclus dans le bloc (\include "paper.ly", "midi.ly" : Grieg,
    // Pachelbel) : un \include compte comme son contenu.
    let inclus (m: Text.RegularExpressions.Match) =
        let f = Path.Combine(Path.GetDirectoryName wrapper, m.Groups[1].Value)
        if File.Exists f then File.ReadAllText f else ""
    let includes = Text.RegularExpressions.Regex.Matches(texte, "\\\\include\\s+\"([^\"]+)\"") |> Seq.toList
    // Le \midi, écrit ici ou dans un fichier inclus ; le \layout qui compte est celui du même bloc \score (un
    // \layout global en tête de fichier ne grave rien : Schumann, Kinderszenen n° 4).
    let m = Text.RegularExpressions.Regex.Match(texte, @"\\midi\s*\{")
    let position =
        if m.Success then Some m.Index
        else includes |> List.tryFind (fun i -> Text.RegularExpressions.Regex.IsMatch(inclus i, @"\\midi\s*\{")) |> Option.map (fun i -> i.Index)
    match position with
    | None -> if not (texte.Contains "\\layout") then echouer (sprintf "%s: neither \\layout nor \\midi" ly)
    | Some p ->
        let debut = max 0 (texte.LastIndexOf("\\score", p))
        let bloc = texte.Substring(debut, p - debut)
        let aUnLayout = bloc.Contains "\\layout" || includes |> List.exists (fun i -> i.Index >= debut && i.Index < p && (inclus i).Contains "\\layout")
        if not aUnLayout then File.WriteAllText(wrapper, texte.Insert(p, "\\layout { }\n  "))
let journal = lilypond sortie ((if svg.IsSome then [ "-dbackend=svg" ] else []) @ [ "-dinclude-settings=" + reglages ])
match svg with
| Some dossier ->
    Directory.CreateDirectory dossier |> ignore
    let pages = Directory.GetFiles(sortie, nom + "*.svg") |> Array.sort
    if pages.Length = 0 then echouer (sprintf "%s: no SVG produced\n%s" ly journal)
    for f in pages do File.Copy(f, Path.Combine(dossier, Path.GetFileName f), true)
    Directory.Delete(tmp, true)
    printfn "%d SVG page(s) in %s" pages.Length dossier
    exit 0
| None -> ()
let pdf = Path.Combine(sortie, nom + ".pdf")
if not (File.Exists pdf) then echouer (sprintf "%s: no PDF produced\n%s" ly journal)

// Le PDF, dans un dossier stable du dossier temporaire (le précédent est remplacé)
let dossierPdf = Path.Combine(Path.GetTempPath(), "bank-score")
Directory.CreateDirectory dossierPdf |> ignore
let suffixe = match plage with Some(a, z) -> sprintf "-bars-%d-%d" a z | None -> ""
let final = Path.Combine(dossierPdf, nom + suffixe + ".pdf")
File.Copy(pdf, final, true)

// ── Ce que score.patch change ───────────────────────────────────────────────────────────────────

if corrigee then
    let types = set [ "text"; "breathe"; "dynamic"; "mark"; "time"; "tempo"; "bar" ]
    let cles (chemin: string) =
        let es = lireEvenements chemin
        let mesure = mesureur es
        es |> List.filter (fun e -> types.Contains e.Type && not e.Grace)
        |> List.map (fun e ->
            let m, pos = mesure e.Rondes
            m, Math.Round(pos, 4), e.Portee, e.Type, String.Join(" ", e.Valeurs))
        |> List.distinct
    let avant = cles (Path.Combine(sortie, "conversion", nom + ".events.tsv")) |> Set.ofList
    let apres = cles evenementsBanque |> Set.ofList   // la banque : la source corrigée (bank run)
    let lignes =
        [ for e in Set.difference apres avant -> e, "+"
          for e in Set.difference avant apres -> e, "-" ]
        |> List.filter (fun ((m, _, _, _, _), _) -> match plage with Some(a, z) -> m >= a && m <= z | None -> true)
        |> List.sortBy (fun ((m, pos, p, t, v), s) -> m, pos, s, p, t, v)
    if lignes.IsEmpty then printfn "score.patch: nothing changed in these bars (markings, breaths, time, dynamics)"
    else
        printfn "score.patch (+ added, - removed), markings, breaths, time and dynamics:"
        // une ligne par changement ; une même chose sur plusieurs portées tient sur une ligne
        lignes
        |> List.groupBy (fun ((m, pos, _, t, v), s) -> m, pos, t, v, s)
        |> List.iter (fun ((m, pos, t, v, s), l) ->
            let portees = l |> List.map (fun ((_, _, p, _, _), _) -> p) |> List.distinct
            let ou = if pos < 1e-6 then sprintf "bar %d" m else sprintf "bar %d (+%.2f)" m pos
            let quoi = if t = "breathe" then "\\breathe" else sprintf "%s %s" t (v.Replace(" / ", "/"))
            printfn "  %s %-16s %-40s %s" s ou quoi (String.Join(" ", portees)))
else printfn "no score.patch: the score is the Mutopia edition (converted)"

Directory.Delete(tmp, true)
printfn "%s" final
if ouvrir then lancer dossierPdf "open" [ final ] |> ignore
