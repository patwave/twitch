/// bank : une seule commande pour la banque musicale, à la manière de franz.
module Banque.Program

open System
open System.IO
open Banque.Lieux

let aide = """bank — the stream's music bank

  bank list [words…]            movements numbered in catalog order (composer, catalog, movement),
                                with title, duration, state; with words: those
                                containing all of them (title, composer, tags, description, sonnet,
                                passages…), and under each one the passages where they are
  bank info <what>              what the description says: work, key, tempo, bars, description,
                                tags, mood, program, voices, passages (marks, bars, intent)
                                <what>: as for play
  bank play <what> [options]    play through Pd (pd/stream.pd open): numbers (4 5 7-9), works
                                (Winter) or keywords; the played version if it exists
                                --score          the score instead of the played version
                                --marker <m>     only part m: a mark (A) or its rank (1), up to the
                                                 next mark; or a range of parts (A-C, 2-3)
                                --bars <a-b>     only these bars, numbered as in bank score and the
                                                 passages of bank info (a-b, a, or a- to the end)
                                --passage <n>    only passage n of bank info (its rank, or its mark),
                                                 or a range (2-4); one movement only
                                --duration <s>   stop each movement after s seconds
                                --no-view        no score in the browser (otherwise shown at
                                                 http://127.0.0.1:9180, current bar highlighted;
                                                 --view-port <n> to change the port)
                                --volume <0-100> --speed <%>   --port 9000 --reply 9011 --host
                                --threshold <dB> --ratio <n>   compression of the mix (default -3 dB, 20)
                                keys while playing:
                                  space pause, n next, q quit, + / - speed (10 %)
                                  v / V main volume, c / C compression threshold (1 dB),
                                  r / R compression ratio (1 2 3 4 6 8 12 20; 1 = none)
                                  ← / → choose a voice, ↑ / ↓ its volume (0-127), < / > its sound,
                                  m mute it (or 1-9: mute a channel)
                                  s save sounds, volumes and speed (tempo_scale) in the description
                                  h show these keys
  bank program [<program>]      check a stream program (programs/<name>.toml): fixed moments, candidates
                                of each open moment, estimated length; without a name: the programs
  bank status [works]           what is up to date, out of date or edited by hand (fingerprints)
  bank run [works] [--force]    rebuild and interpret again what changed, and only that
  bank pd [--pd <app>] [opts…]  open pd/stream.pd in Pd; Pd: --pd, $PD, else Pd-vst.app (loads
                                PACE-protected plugins), else the newest Pd*.app; an app is
                                opened as an app (so OBS can capture its sound alone), a binary
                                runs in the foreground; other options go to Pd (-audiodev 2…)
  bank vst-clean                remove vstplugin~'s search caches (found and ignored plugins)
  bank doctor                   descriptions, sounds, events, played versions, duration vs target
  bank validate <what>          mark movements as validated (numbers, works or keywords, as for
                                play); a work moves to validated/ once all its movements are
  bank unvalidate <what>        back to to-validate (the work moves back to to-validate/)
  bank dump <what> [--score]    MIDI probe: tracks, channels, programs, controllers, meta events
                                <what>: as for play, or MIDI files
  bank markers <what> [--score] [--tempo]
                                time signatures, tempos and marks, in bars; total bars; rubato
                                (tempo changes less than a bar apart) on one line, --tempo lists all
                                <what>: as for play, or MIDI files
  bank tempo <what>             the computed tempo map and where each value comes from (marking and
                                its range in interpretation.toml, tempo_scale, [[tempo]]), the tempo
                                of each part, and how to change it
  bank score <what> [options]   engrave the score as it makes the bank MIDI (Mutopia source, its
                                corrections and score.patch), with every bar numbered, open the PDF,
                                and list what score.patch changes (markings, breaths, time, dynamics)
                                --marker <m>     only part m, as for play (A, 3, A-C)
                                --bars <a-b>     only these bars
                                --no-open        do not open the PDF
  bank cmp <a> <b> [--score]    compare two MIDI files note by note (a movement or a file each)
                                --ignore-durations   compare onsets only
  bank acquire <mutopia path> <work folder>
                                fetch a Mutopia work: sources, published MIDI, provenance
  bank prepare <work> <prefix>  from the Mutopia source to MIDI, with corrections.patch
                                (bank prepare Winter winter)

  bank <command> help           help for one command (or: bank help <command>)

  General option: --bank <folder> (otherwise $BANK, the current folder, or ../stream-midi)
"""

let couleur (code: string) (s: string) = if Console.IsOutputRedirected then s else sprintf "\u001b[%sm%s\u001b[0m" code s
let vert, jaune, rouge, gris, gras = couleur "32", couleur "33", couleur "31", couleur "90", couleur "1"

let afficherEtat (e: Empreintes.Etat) =
    match e with
    | Empreintes.AJour -> vert "up to date"
    | Empreintes.Jamais -> gris "never fingerprinted"
    | Empreintes.Perime p -> jaune ("out of date: " + p)
    | Empreintes.Retouche fs -> rouge ("edited by hand: " + String.Join(", ", fs))

/// Une ligne par passage : repère, mesures, intention, tags.
let ligneDePassage (pa: Doctor.Passage) =
    let mesures =
        match pa.Debut, pa.Fin with
        | Some a, Some b -> sprintf "bars %d-%d" a b
        | Some a, None -> sprintf "from bar %d" a
        | _ -> ""
    let tags = if pa.Tags.IsEmpty then "" else "  " + gris (String.Join(", ", pa.Tags))
    sprintf "passage %-2d %-3s %-12s %s%s" pa.Rang pa.Marque mesures pa.Intention tags

/// Coupe un texte en lignes de largeur l, chacune précédée de marge.
let replier (marge: string) l (texte: string) =
    let mots = texte.Split([| ' '; '\n'; '\r'; '\t' |], StringSplitOptions.RemoveEmptyEntries)
    let lignes = ResizeArray<string>()
    let courante = Text.StringBuilder()
    for w in mots do
        if courante.Length > 0 && courante.Length + 1 + w.Length > l then
            lignes.Add(courante.ToString())
            courante.Clear() |> ignore
        if courante.Length > 0 then courante.Append(' ') |> ignore
        courante.Append(w) |> ignore
    if courante.Length > 0 then lignes.Add(courante.ToString())
    lignes |> Seq.map (fun x -> marge + x) |> String.concat "\n"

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
            | false, _ -> gris "score"
            | true, Empreintes.AJour -> vert "played"
            | true, Empreintes.Jamais -> vert "played"
            | true, Empreintes.Retouche _ -> jaune "edited"
            | true, Empreintes.Perime _ -> jaune "redo"
        let titre = match m.Titre.LastIndexOf " — " with i when i > 0 -> m.Titre.Substring(i + 3) | _ -> m.Titre
        printfn "  %3d  %-58s %10s  %-10s %s" m.Numero titre (Etapes.formatDuree m.Duree) marque (gris m.Statut)
        for pa in Doctor.passagesTrouves mots m do
            printfn "         %s" (ligneDePassage pa)
    let total = ms |> List.sumBy (fun m -> m.Duree)
    printfn "\n%d movement(s), %s%s" ms.Length (Etapes.formatDuree total)
        (if mots.IsEmpty then "" else sprintf " (of %d)" tous.Length)

// ── désigner des mouvements ─────────────────────────────────────────────────────────────────────

/// Mouvements désignés par des numéros (4 5 7-9), des œuvres (Winter) ou des mots-clés.
let designer racine (quoi: string list) =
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
                                  | None -> failwithf "no movement #%d (bank list)" n)
        else
            // nom exact d'un mouvement (autumn-2-adagio-molto) : lui seul, avant la recherche par mots, qui le
            // trouverait aussi dans le descriptif du mouvement précédent (next = "autumn-2-adagio-molto")
            let nomDe (m: Doctor.Mouvement) = Path.GetFileNameWithoutExtension m.Mid
            let parNom = quoi |> List.map (fun a -> tous |> List.tryFind (fun m -> nomDe m = a))
            if parNom |> List.forall Option.isSome then parNom |> List.choose id else
            let parOeuvre = try Some(choisir racine quoi) with _ -> None
            match parOeuvre with
            | Some os -> tous |> List.filter (fun m -> os |> List.exists (fun o -> o.Dossier = m.Oeuvre.Dossier))
            | None -> Doctor.chercher quoi tous
    if choisis.IsEmpty then failwith "nothing matches (bank list <words> to search)"
    choisis

/// Le fichier d'un mouvement : la version jouée si elle existe, sauf avec --score.
let fichierDe partition (m: Doctor.Mouvement) =
    if not partition && File.Exists(joue m.Mid) then joue m.Mid else m.Mid

/// Arguments d'un script qui prend des MIDI : les chemins existants passent tels quels, le reste
/// (numéros, œuvres, mots-clés) désigne des mouvements, comme pour play. --score : la partition.
let midisDe racine (args: string list) =
    let partition = args |> List.contains "--score"
    let args = args |> List.filter ((<>) "--score")
    let options = args |> List.filter (fun a -> a.StartsWith "--")
    let chemins, quoi = args |> List.filter (fun a -> not (a.StartsWith "--")) |> List.partition (fun a -> File.Exists a || Directory.Exists a)
    let designes = if quoi.IsEmpty then [] else designer racine quoi |> List.map (fichierDe partition)
    chemins @ designes, options

// ── info ────────────────────────────────────────────────────────────────────────────────────────

/// Ce que dit le descriptif d'un mouvement, lisiblement : le sens du morceau et de ses passages.
let info racine (quoi: string list) =
    if quoi.IsEmpty then failwith "info needs movements: numbers, works or keywords (bank list)"
    for m in designer racine quoi do
        printfn "\n%s" (gras (sprintf "%d  %s" m.Numero m.Titre))
        let marge = String(' ', 16)
        let champ nom v = if v <> "" then printfn "  %-13s %s" nom v
        let bloc nom (v: string) =
            if v.Trim() <> "" then
                printfn "  %s" nom
                printfn "%s" (replier marge 80 v)
        champ "work" m.Oeuvre.Nom
        champ "duration" (sprintf "%s, %s%s" (Etapes.formatDuree m.Duree) m.Statut
                              (if File.Exists(joue m.Mid) then ", played" else ", score only"))
        match m.Descriptif with
        | None -> printfn "  %s" (jaune "no description (.toml)")
        | Some t ->
            let s = Doctor.texteDe t
            champ "composer" (String.Join(", ", [ s "composer"; s "catalog" ] |> List.filter ((<>) "")))
            champ "key" (s "key")
            champ "time" (s "time_signature")
            champ "tempo" (s "tempo_marking")
            champ "bars" (Doctor.entierDe t "bars" |> Option.map string |> Option.defaultValue "")
            let tags = Doctor.motsDe t "tags"
            champ "tags" (String.Join(", ", tags))
            match Doctor.tableDe t "mood" with
            | Some h ->
                let v k = Doctor.nombreDe h k |> Option.map (sprintf "%.2f") |> Option.defaultValue "?"
                champ "mood" (sprintf "energy %s, valence %s" (v "energy") (v "valence"))
            | None -> ()
            bloc "description" (s "description")
            match Doctor.tableDe t "program" with
            | Some pr ->
                bloc "program" (Doctor.texteDe pr "text")
                if Doctor.texteDe pr "translation" <> "" then printfn "%s" (gris (replier marge 80 (Doctor.texteDe pr "translation")))
            | None -> ()
            let voix = Doctor.tablesDe t "voices"
            if not voix.IsEmpty then
                printfn "  voices"
                for v in voix do
                    let f = Doctor.texteDe v
                    let details = String.Join(", ", [ f "role"; f "sound" ] |> List.filter ((<>) ""))
                    printfn "%s%s%s" marge (f "instrument") (if details = "" then "" else gris (" (" + details + ")"))
            let passages = Doctor.passagesDe m
            if passages.IsEmpty then printfn "  %-13s %s" "passages" (gris "none described")
            else
                printfn "  passages"
                for pa in passages do
                    printfn "%s%s" marge (ligneDePassage pa)
                    if pa.Sonnet <> "" then printfn "%s" (replier (marge + "    ") 76 ("« " + pa.Sonnet + " »"))
                    if pa.Traduction <> "" then printfn "%s" (gris (replier (marge + "    ") 76 pa.Traduction))
            match Doctor.tableDe t "to_listen" with
            | Some e when not (Doctor.motsDe e "points").IsEmpty ->
                printfn "  to listen"
                for pt in Doctor.motsDe e "points" do printfn "%s" (replier (marge + "- ") 78 pt)
            | _ -> ()
            match Doctor.tableDe t "segue" with
            | Some sg -> champ "segue" (Doctor.texteDe sg "transition")
            | None -> ()

// ── jouer ───────────────────────────────────────────────────────────────────────────────────────

let optionsJouer = set [ "--duration"; "--volume"; "--threshold"; "--ratio"; "--speed"; "--port"; "--reply"; "--host"; "--marker"; "--bars"; "--passage"; "--view-port" ]

let jouer racine (args: string list) =
    let rec separer quoi (opts: Map<string, string>) = function
        | o :: v :: r when optionsJouer.Contains o -> separer quoi (opts.Add(o, v)) r
        | ("--score" | "--no-view" as o) :: r -> separer quoi (opts.Add(o, "")) r
        | a :: r -> separer (quoi @ [ a ]) opts r
        | [] -> quoi, opts
    let quoi, opts = separer [] Map.empty args
    if quoi.IsEmpty then failwith "bank play <numbers | works | keywords>: what to play?"
    let choisis = designer racine quoi
    for m in choisis do printfn "  %3d  %s" m.Numero m.Titre
    let opts =
        match opts.TryFind "--passage" with
        | None -> opts
        | Some spec ->
            if opts.ContainsKey "--bars" || opts.ContainsKey "--marker" then failwith "--passage, --bars or --marker: only one"
            match choisis with
            | [ m ] ->
                let mesures, quoi = Doctor.passageEnMesures m spec
                printfn "       %s" (gris quoi)
                opts.Remove("--passage").Add("--bars", mesures)
            | ms -> failwithf "--passage needs exactly one movement (%d chosen)" ms.Length
    Play.run racine (choisis |> List.map (fun m -> m.Mid)) opts
    exit 0

// ── status et run ───────────────────────────────────────────────────────────────────────────────

/// Œuvres désignées, dans l'ordre du catalogue (celui de bank list).
let oeuvresDansLOrdre racine noms =
    let rang = Doctor.mouvementsDe racine |> List.map (fun m -> m.Oeuvre.Dossier, m.Numero) |> List.groupBy fst
               |> List.map (fun (d, l) -> d, l |> List.map snd |> List.min) |> Map.ofList
    choisir racine noms |> List.sortBy (fun o -> rang.TryFind o.Dossier |> Option.defaultValue System.Int32.MaxValue)

/// Œuvres et mouvements désignés pour run et status : tout sans argument ; sinon comme pour play (numéros,
/// noms de mouvements, œuvres, chemins, mots-clés), dans l'ordre du catalogue. Une œuvre désignée en entier
/// garde tous ses mouvements, même ceux qui n'ont pas encore de descriptif.
let ciblesDe racine (noms: string list) =
    if noms.IsEmpty then oeuvresDansLOrdre racine [] |> List.map (fun o -> o, mouvements o)
    else
        let parOeuvre = try Some(oeuvresDansLOrdre racine noms) with _ -> None
        match parOeuvre with
        | Some os when not (noms |> List.forall (fun a -> fst (System.Int32.TryParse(a.Split('-')[0])))) ->
            os |> List.map (fun o -> o, mouvements o)
        | _ ->
            designer racine noms
            |> List.sortBy (fun m -> m.Numero)
            |> List.groupBy (fun m -> m.Oeuvre.Dossier)
            |> List.map (fun (_, ms) -> ms.Head.Oeuvre, ms |> List.map (fun m -> m.Mid))

let status racine noms =
    for o, mouvementsChoisis in ciblesDe racine noms do
        let traces = Empreintes.lire o.Dossier
        printfn "%s\n  build               %s" (gras o.Nom) (afficherEtat (Etapes.etatConstruire racine o traces))
        for m in mouvementsChoisis do
            printfn "  %-36s %s" (Path.GetFileNameWithoutExtension m) (afficherEtat (Etapes.etatInterpreter racine m traces))

let run racine (args: string list) =
    let force = args |> List.contains "--force"
    let noms = args |> List.filter (fun a -> a <> "--force")
    let mutable faits = 0
    for o, mouvementsChoisis in ciblesDe racine noms do
        let traces = Empreintes.lire o.Dossier
        match Etapes.etatConstruire racine o traces with
        | Empreintes.Retouche fs when not force ->
            printfn "%s: %s edited by hand since the build; nothing overwritten (--force to rebuild)" o.Nom (String.Join(", ", fs))
        | Empreintes.AJour when not force -> ()
        | e ->
            printfn "%s %s: build (%s)" (gras "▶") o.Nom (afficherEtat e)
            Etapes.construire racine o
            faits <- faits + 1
        let traces = Empreintes.lire o.Dossier
        for m in mouvementsChoisis do
            match Etapes.etatInterpreter racine m traces with
            | Empreintes.Retouche fs when not force ->
                printfn "%s: edited by hand; nothing overwritten (--force to interpret again)" (String.Join(", ", fs))
            | Empreintes.AJour when not force -> ()
            | e ->
                printfn "%s %s: interpret (%s)" (gras "▶") (Path.GetFileNameWithoutExtension m) (afficherEtat e)
                Etapes.interpreter racine o m
                faits <- faits + 1
    printfn "%s" (if faits = 0 then vert "everything is up to date" else sprintf "%d step(s) redone" faits)

// ── validate / unvalidate ───────────────────────────────────────────────────────────────────────

/// Remplace la ligne `status = "…"` d'un descriptif, sans toucher au reste du fichier.
let private ecrireStatut (toml: string) (statut: string) =
    let texte = File.ReadAllText toml
    let re = Text.RegularExpressions.Regex("(?m)^status\\s*=\\s*\"[^\"]*\"")
    if not (re.IsMatch texte) then failwithf "%s: no status line" (Path.GetFileName toml)
    File.WriteAllText(toml, re.Replace(texte, sprintf "status = \"%s\"" statut, 1))

/// Déplace une œuvre (git mv si la banque est un dépôt git, pour garder l'historique) et retire les
/// dossiers de compositeur restés vides.
let private deplacer racine (source: string) (dest: string) =
    Directory.CreateDirectory(Path.GetDirectoryName dest) |> ignore
    if Directory.Exists(Path.Combine(racine, ".git")) then
        let psi = Diagnostics.ProcessStartInfo("git", WorkingDirectory = racine)
        [ "mv"; source; dest ] |> List.iter psi.ArgumentList.Add
        use p = Diagnostics.Process.Start psi
        p.WaitForExit()
        if p.ExitCode <> 0 then failwithf "git mv %s %s failed" source dest
    else Directory.Move(source, dest)
    let parent = Path.GetDirectoryName source
    let hauts = set [ Path.Combine(racine, "to-validate"); Path.Combine(racine, "validated") ]
    if not (hauts.Contains parent) && Directory.Exists parent
       && Directory.EnumerateFileSystemEntries(parent) |> Seq.forall (fun f -> Path.GetFileName f = ".DS_Store") then
        Directory.Delete(parent, true)

/// Passe les mouvements désignés au statut voulu ("validated" ou "to-validate"), puis range chaque
/// œuvre concernée : dans validated/ quand tous ses mouvements sont validés, sinon dans to-validate/.
let valider racine (statut: string) (quoi: string list) =
    if quoi.IsEmpty then failwith "what? numbers, works or keywords, as for play"
    let choisis = designer racine quoi
    if statut = "validated" then
        let noms = choisis |> List.map (fun m -> Path.GetFileNameWithoutExtension m.Mid) |> Set.ofList
        let oeuvresNoms = choisis |> List.map (fun m -> m.Oeuvre.Nom) |> Set.ofList
        let graves =
            Doctor.diagnostiquer racine choisis
            |> List.filter (fun c -> c.Grave && (noms.Contains c.Ou || oeuvresNoms.Contains c.Ou))
        if not graves.IsEmpty then
            for c in graves do eprintfn "  %s %-34s %s" (rouge "✗") c.Ou c.Quoi
            failwith "not validated: fix these first (bank run, bank doctor)"
    for m in choisis do
        if m.Statut = statut then printfn "  %3d  %s: already %s" m.Numero m.Titre statut
        else
            // le statut ne change aucune note : une version jouée à jour le reste, empreintes réécrites
            let avant = Etapes.etatInterpreter racine m.Mid (Empreintes.lire m.Oeuvre.Dossier)
            ecrireStatut (descriptif m.Mid) statut
            if avant = Empreintes.AJour then
                Empreintes.lire m.Oeuvre.Dossier
                |> fun t -> Empreintes.tracer t (Etapes.cleInterpreter m.Mid) (Etapes.entreesInterpreter racine m.Mid) [ joue m.Mid ]
                |> Empreintes.ecrire m.Oeuvre.Dossier
            printfn "  %3d  %s → %s" m.Numero m.Titre (if statut = "validated" then vert statut else jaune statut)
    let tous = Doctor.mouvementsDe racine
    for o in choisis |> List.map (fun m -> m.Oeuvre) |> List.distinct do
        let ms = tous |> List.filter (fun m -> m.Oeuvre.Dossier = o.Dossier)
        let cible = if ms |> List.forall (fun m -> m.Statut = "validated") then "validated" else "to-validate"
        let haut = o.Nom.Split('/').[0]
        if haut <> cible && (haut = "validated" || haut = "to-validate") then
            let reste = o.Nom.Substring(haut.Length + 1)
            deplacer racine o.Dossier (Path.Combine(racine, cible, reste))
            printfn "  %s → %s" o.Nom (gras (cible + "/" + reste))
    let tous = Doctor.mouvementsDe racine
    let valide = tous |> List.filter (fun m -> m.Statut = "validated") |> List.sumBy (fun m -> m.Duree)
    printfn "\nvalidated: %s of %s target; commit in the bank when you are done" (Etapes.formatDuree valide) (Etapes.formatDuree (2.0 * 3600.0))

// ── doctor ──────────────────────────────────────────────────────────────────────────────────────

let objectif = 2.0 * 3600.0   // deux heures de musique validée avant le premier stream

let doctor racine =
    let ms = Doctor.mouvementsDe racine
    let constats = Doctor.diagnostiquer racine ms
    for c in constats |> List.sortBy (fun c -> not c.Grave, c.Ou) do
        printfn "  %s %-34s %s" (if c.Grave then rouge "✗" else jaune "·") c.Ou c.Quoi
    let valide = ms |> List.filter (fun m -> m.Statut = "validated") |> List.sumBy (fun m -> m.Duree)
    let total = ms |> List.sumBy (fun m -> m.Duree)
    printfn "\nvalidated: %s of %s target (%.0f %%); to validate: %s"
        (Etapes.formatDuree valide) (Etapes.formatDuree objectif) (100.0 * valide / objectif) (Etapes.formatDuree (total - valide))
    let graves = constats |> List.filter (fun c -> c.Grave) |> List.length
    printfn "%s" (if graves = 0 then vert "nothing serious" else rouge (sprintf "%d problem(s)" graves))
    if graves > 0 then exit 1

// ── entrée ──────────────────────────────────────────────────────────────────────────────────────

let scripts = Map [ "acquire", "acquire.fsx"; "prepare", "prepare.fsx"; "dump", "mididump.fsx"
                    "markers", "markers.fsx"; "cmp", "midicmp.fsx" ]

let estAide a = a = "help" || a = "--help" || a = "-h"

/// Aide d'une commande : son bloc dans l'aide générale (en anglais, comme toute la sortie).
let aideDe (cmd: string) =
    let cmd = if cmd = "ls" then "list" else cmd
    let lignes = aide.Split('\n')
    let bloc =
        match lignes |> Array.tryFindIndex (fun l ->
                l.StartsWith "  bank " && (l.Substring(7).Split(' ').[0].Split('|') |> Array.contains cmd)) with
        | Some i -> Array.append [| lignes[i] |] (lignes |> Array.skip (i + 1) |> Array.takeWhile (fun l -> l.StartsWith "                "))
        | None -> [||]
    bloc |> Array.iter (printfn "%s")
    bloc.Length > 0

[<EntryPoint>]
let main argv =
    // nombres toujours écrits et lus avec un point, quelle que soit la langue du poste
    Globalization.CultureInfo.DefaultThreadCurrentCulture <- Globalization.CultureInfo.InvariantCulture
    Globalization.CultureInfo.CurrentCulture <- Globalization.CultureInfo.InvariantCulture
    let args = List.ofArray argv
    let rec extraire acc = function
        | "--bank" :: d :: r -> Some d, (List.rev acc) @ r
        | a :: r -> extraire (a :: acc) r
        | [] -> None, List.rev acc
    let banqueOpt, args = extraire [] args
    try
        match args with
        | [] | [ "help" ] | [ "--help" ] | [ "-h" ] -> printf "%s" aide; 0
        | [ h; cmd ] when estAide h -> if aideDe cmd then 0 else (eprintfn "unknown command: %s\n\n%s" cmd aide; 2)
        | cmd :: reste when reste |> List.exists estAide && aideDe cmd -> 0
        | [ cmd ] when scripts.ContainsKey cmd -> aideDe cmd |> ignore; 2
        | ("dump" | "markers" as cmd) :: reste ->
            let midis, options = midisDe (racine banqueOpt) reste
            Etapes.lancer (script scripts[cmd] :: midis @ options)
        | "cmp" :: reste ->
            // deux MIDI, chacun un chemin ou un seul mouvement désigné
            let partition = reste |> List.contains "--score"
            let un a =
                if File.Exists a then a
                else match designer (racine banqueOpt) [ a ] with
                     | [ m ] -> fichierDe partition m
                     | ms -> failwithf "%s matches %d movements: cmp needs exactly one" a ms.Length
            let args = reste |> List.filter ((<>) "--score") |> List.map (fun a -> if a.StartsWith "--" then a else un a)
            Etapes.lancer (script scripts["cmp"] :: args)
        | "prepare" :: oeuvre :: reste when not (Directory.Exists oeuvre) ->
            match choisir (racine banqueOpt) [ oeuvre ] with
            | [ o ] -> Etapes.lancer (script scripts["prepare"] :: o.Dossier :: reste)
            | os -> failwithf "%s matches %d works: prepare needs exactly one" oeuvre os.Length
        | [ "score" ] -> aideDe "score" |> ignore; 2
        | "score" :: reste ->
            // gravure par score.fsx, mouvement par mouvement ; les options passent telles quelles
            let rec separer quoi opts = function
                | ("--marker" | "--bars" as o) :: v :: r -> separer quoi (opts @ [ o; v ]) r
                | "--no-open" :: r -> separer quoi (opts @ [ "--no-open" ]) r
                | a :: r -> separer (quoi @ [ a ]) opts r
                | [] -> quoi, opts
            let quoi, opts = separer [] [] reste
            designer (racine banqueOpt) quoi
            |> List.map (fun m ->
                printfn "  %3d  %s" m.Numero m.Titre
                Etapes.lancer ([ script "score.fsx"; m.Oeuvre.Dossier; Path.GetFileName m.Mid ] @ opts))
            |> List.fold max 0
        | [ "tempo" ] -> aideDe "tempo" |> ignore; 2
        | "tempo" :: reste ->
            // carte calculée par tempo.fsx sur la partition, sans rien écrire
            designer (racine banqueOpt) reste
            |> List.map (fun m ->
                let d = descriptif m.Mid
                Etapes.lancer ([ script "tempo.fsx"; m.Mid; "--show"; "--events"; evenements m.Mid ]
                               @ (if File.Exists d then [ "--description"; d ] else [])))
            |> List.fold max 0
        | "pd" :: reste -> Pd.lancer outils reste
        | [ "vst-clean" ] -> Pd.nettoyerVst ()
        | cmd :: reste when scripts.ContainsKey cmd -> Etapes.lancer (script scripts[cmd] :: reste)
        | cmd :: reste ->
            let racine = racine banqueOpt
            match cmd with
            | "list" | "ls" -> liste racine reste; 0
            | "info" -> info racine reste; 0
            | "play" -> jouer racine reste; 0
            | "status" -> status racine reste; 0
            | "run" -> run racine reste; 0
            | "doctor" -> doctor racine; 0
            | "program" ->
                match reste with
                | [] ->
                    let d = Trame.dossier racine
                    let ts = if Directory.Exists d then Directory.GetFiles(d, "*.toml") |> Array.sort else [||]
                    if ts.Length = 0 then printfn "no programs in %s" d
                    for t in ts do printfn "  %s" (Path.GetFileNameWithoutExtension t)
                    0
                | [ nom ] -> if Trame.verifier racine nom > 0 then 1 else 0
                | _ -> eprintfn "bank program [<program>]"; 2
            | "validate" -> valider racine "validated" reste; 0
            | "unvalidate" -> valider racine "to-validate" reste; 0
            | _ -> eprintfn "unknown command: %s\n\n%s" cmd aide; 2
    with e ->
        eprintfn "%s" (rouge e.Message)
        1
