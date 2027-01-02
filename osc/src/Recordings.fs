/// Les arrangements à télécharger (DOWNLOADS=true) : Pd écrit la platine qui joue l'arrangement (/lecteur/record, [pd record] de lecteur.pd),
/// sa résonance comprise et sans le morceau suivant ; une fois le morceau joué en entier, ffmpeg en fait un MP3, gardé une semaine.
///
/// - Seul un arrangement joué du début à la fin, tel qu'il est enregistré, se garde : une pause, un passage, un changement en route, un
///   morceau passé ou Pd relancé, et l'enregistrement est jeté.
/// - Tout ce qu'on entend doit pouvoir se redistribuer : les plugins fermés l'interdisent (BANK_VST ne doit nommer que des libres), et un son dont l'origine n'est pas dans
///   `sources` aussi.
/// - Le fichier porte ses crédits : compositeur, arrangeurs, saisie de la partition et sa licence, sons, salle.
module TwitchOsc.Recordings

open System
open System.Diagnostics
open System.IO
open System.Threading
open Banque
open Instrumentation

/// Les sons libres du lecteur, par fichier ou dossier sous soundfonts/ : le crédit de chacun.
let private sources =
    [ "VSCO-2-CE", "VSCO 2 Community Edition (CC0)"
      "SalamanderGrandPiano", "Salamander Grand Piano V3, Alexander Holm (CC BY 3.0)"
      "FluidR3", "Fluid R3, Frank Wen"
      "GeneralUser", "GeneralUser GS, S. Christian Collins"
      // la GPL couvre le synthé, pas la musique qu'on en tire
      "plugin CA-72.vst3", "CA-72, Idle Foundry (GPL 3)"
      "plugin openwurli.vst3", "OpenWurli, hal0zer0 (GPL 3)"
      "plugin pipewright.vst3", "Pipewright, Wright Instruments, Dielli Rexhaj (MIT)"
      "plugin ensemblewright.vst3", "Ensemblewright, Wright Instruments, Dielli Rexhaj (MIT)"
      "plugin wheelwright.vst3", "Wheelwright, Wright Instruments, Dielli Rexhaj (MIT)"
      "plugin hammerwright.vst3", "Hammerwright, Wright Instruments, Dielli Rexhaj (MIT)"
      "plugin analogwright.vst3", "Analogwright, Wright Instruments, Dielli Rexhaj (MIT)"
      "plugin beatwright.vst3", "Beatwright, Wright Instruments, Dielli Rexhaj (MIT)"
      "plugin drumwright.vst3", "Drumwright, Wright Instruments, Dielli Rexhaj (MIT)"
      "plugin circuitdrums.vst3", "Circuitdrums, on the plugin shell of Wright Instruments, Dielli Rexhaj (MIT)" ]

/// Ce qu'on écrit dans le fichier. License : celle de la saisie quand elle s'impose à ce qu'on en tire (CC BY-SA), sinon "".
type Tags = { Title: string; Composer: string; Arrangers: string list; License: string; Credits: string }

/// Les crédits d'un arrangement ; Error : pourquoi il ne peut pas se distribuer.
let tagsFor (root: string) (m: Doctor.Mouvement) (sounds: Map<string, string>) (arrangers: string list) : Result<Tags, string> =
    let rights = match m.Descriptif with Some t -> (match t.TryGetValue "rights" with | true, (:? Tomlyn.Model.TomlTable as r) -> Some r | _ -> None) | None -> None
    let champ cle = rights |> Option.map (fun r -> Doctor.texteDe r cle) |> Option.defaultValue ""
    let licence = champ "sequence_license"
    // « Source : …, saisie … — licence ; piano : … » : les sons de la banque, qui suivent, ne sont pas forcément ceux qu'on entend
    let source = (champ "credit").Split(" ; ")[0]
    if licence = "" || source = "" then Error "no license or credit in the descriptor"
    else
        let fichiers = voixAvec sounds root (Lieux.joue m.Mid) |> List.map (fun v -> if v.Rendu.Vst <> "" then "plugin " + v.Rendu.Vst elif v.Rendu.Sfz <> "" then v.Rendu.Sfz else v.Rendu.Soundfont) |> List.distinct
        let origine (f: string) = sources |> List.tryFind (fun (debut, _) -> f.StartsWith(debut, StringComparison.Ordinal))
        match fichiers |> List.tryFind (fun f -> (origine f).IsNone) with
        | Some f -> Error(sprintf "%s: no known free source" f)
        | None ->
            let sons = fichiers |> List.choose origine |> List.map snd |> List.distinct |> String.concat ", "
            let noms = String.concat ", " arrangers
            Ok { Title = m.Titre; Composer = m.Compositeur; Arrangers = arrangers
                 License = (if licence.Contains "-SA" then licence else "")
                 Credits =
                    String.Join(" | ",
                        [ $"Arrangement : {noms}"
                          source
                          $"Sons : {sons}"
                          "Salle : Detmold University of Music, Amengual Garí et al. 2020 (CC BY 4.0)"
                          "Joué par patwave" ]
                        @ (if licence.Contains "-SA" then [ $"À partager sous la même licence : {licence}" ] else [ "À partager en gardant ces crédits" ])) }

/// Un WAV fini d'écrire : Pd ne met la taille des données dans l'en-tête qu'en fermant le fichier.
let isClosed (path: string) =
    try
        use f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite)
        use r = new BinaryReader(f)
        f.Seek(12L, SeekOrigin.Begin) |> ignore
        let rec chercher () =
            if f.Position + 8L > f.Length then false
            else
                let nom, taille = String(r.ReadChars 4), int64 (r.ReadUInt32())
                if nom = "data" then taille > 0L && f.Position + taille <= f.Length
                else
                    f.Seek(taille + taille % 2L, SeekOrigin.Current) |> ignore
                    chercher ()
        chercher ()
    with _ -> false

/// ffmpeg sur un seul fil, à cette priorité (19 : la plus basse). Rend ce qu'il a écrit sur la sortie d'erreur.
let ffmpegAt (niceness: int) (args: string list) =
    let info = ProcessStartInfo("nice", RedirectStandardError = true, RedirectStandardInput = true)
    for a in [ "-n"; string niceness; "ffmpeg"; "-hide_banner"; "-nostdin"; "-nostats"; "-y"; "-threads"; "1"; "-filter_threads"; "1" ] @ args do info.ArgumentList.Add a
    use p = Process.Start info
    let lu = p.StandardError.ReadToEndAsync()
    if not (p.WaitForExit 300000) then
        p.Kill true
        failwith "ffmpeg took more than 5 minutes"
    if p.ExitCode <> 0 then failwithf "ffmpeg: %s" ((lu.Result.Trim().Split '\n') |> Array.last)
    lu.Result

/// Au plus bas de la priorité : la musique passe avant.
let ffmpeg args = ffmpegAt 19 args

/// Le MP3 : au même gain du début à la fin (les nuances restent), la crête à −1 dB.
let encode (wav: string) (mp3: string) (t: Tags) =
    let mesure = ffmpeg [ "-i"; wav; "-af"; "volumedetect"; "-f"; "null"; "-" ]
    let crete = Text.RegularExpressions.Regex.Match(mesure, @"max_volume: (-?[\d.]+) dB")
    if not crete.Success then failwith "ffmpeg gave no level"
    let crete = Double.Parse(crete.Groups[1].Value, Globalization.CultureInfo.InvariantCulture)
    if crete < -60.0 then failwith "the recording is silent"
    let gain = (-1.0 - crete).ToString("0.0", Globalization.CultureInfo.InvariantCulture)
    let tag cle valeur = if valeur = "" then [] else [ "-metadata"; $"{cle}={valeur}" ]
    let noms = String.concat ", " t.Arrangers
    ffmpeg
        ([ "-i"; wav; "-map_metadata"; "-1"; "-af"; $"volume={gain}dB"; "-c:a"; "libmp3lame"; "-q:a"; "2"; "-id3v2_version"; "3" ]
         @ tag "title" $"{t.Title} (version de {noms})" @ tag "artist" t.Composer @ tag "album_artist" "patwave"
         @ tag "copyright" t.License @ tag "comment" t.Credits @ [ "-f"; "mp3"; mp3 ])
    |> ignore

type private Take = { Id: int; Path: string; Tags: Tags }

/// Les enregistrements, dans `folder` : A<numéro>.mp3, gardés `keep`. `still` : cet arrangement existe-t-il encore ? `fini` : le WAV, avant de l'encoder.
type Library(folder: string, keep: TimeSpan, still: int -> bool, fini: string -> unit) =
    let verrou = obj ()
    let mutable enCours: Take option = None
    let encodage = new SemaphoreSlim(1)   // un seul à la fois
    let mp3 id = Path.Combine(folder, sprintf "A%d.mp3" id)
    let supprimer (f: string) = try File.Delete f with e -> eprintfn "downloads: %s" e.Message
    let placeMax = 1_000_000_000L         // tous les MP3 ensemble
    let placeLibre = 2_000_000_000L       // en dessous, on n'enregistre plus
    let numero (f: FileInfo) = match Int32.TryParse((Path.GetFileNameWithoutExtension f.Name).TrimStart 'A') with | true, n -> n | _ -> 0
    let gardes () = DirectoryInfo(folder).GetFiles "A*.mp3" |> List.ofArray |> List.sortByDescending (fun f -> f.LastWriteTimeUtc)
    let trier () =
        lock verrou (fun () ->
            let mutable place = 0L
            for f in gardes () do
                place <- place + f.Length
                if DateTime.UtcNow - f.LastWriteTimeUtc > keep || place > placeMax || not (still (numero f)) then supprimer f.FullName)
    do
        Directory.CreateDirectory folder |> ignore
        // restes d'un arrêt en plein enregistrement
        for f in Directory.GetFiles(folder, "take-*") do supprimer f
        trier ()

    let terminer (t: Take) =
        encodage.Wait()
        try
            try
                // la résonance de la salle, puis Pd ferme le fichier
                let fin = DateTime.UtcNow.AddSeconds 60.0
                while not (isClosed t.Path) && DateTime.UtcNow < fin do Thread.Sleep 500
                if not (isClosed t.Path) then failwith "Pd did not finish the file"
                fini t.Path
                let partiel = t.Path + ".mp3"
                try
                    encode t.Path partiel t.Tags
                    lock verrou (fun () -> if still t.Id then File.Move(partiel, mp3 t.Id, true))
                    printfn "downloads: A%d ready (%.1f MB)" t.Id (float (FileInfo(mp3 t.Id)).Length / 1e6)
                finally
                    supprimer partiel
            with e -> eprintfn "downloads: A%d: %s" t.Id e.Message
        finally
            supprimer t.Path
            encodage.Release() |> ignore
        trier ()

    // les fichiers trop vieux, chaque heure
    do Thread((fun () -> while true do (Thread.Sleep 3600000; try trier () with e -> eprintfn "downloads: %s" e.Message)), IsBackground = true, Name = "downloads").Start()

    /// Un arrangement va partir : le fichier que Pd doit écrire, "" pour ne rien enregistrer.
    member this.Begin(id: int, tags: Tags) =
        this.Drop "another movement started"
        if DriveInfo(Path.GetFullPath folder).AvailableFreeSpace < placeLibre then
            eprintfn "downloads: disk almost full, A%d is not recorded" id
            ""
        else
            // absolu : Pd ne tourne pas dans ce dossier
            let chemin = Path.GetFullPath(Path.Combine(folder, sprintf "take-%s.wav" (Guid.NewGuid().ToString "N")))
            lock verrou (fun () -> enCours <- Some { Id = id; Path = chemin; Tags = tags })
            chemin

    /// L'enregistrement en cours ne sera pas gardé. Pd peut l'écrire encore : il ferme son fichier en changeant de morceau.
    member _.Drop(why: string) =
        lock verrou (fun () ->
            enCours |> Option.iter (fun t ->
                printfn "downloads: A%d not kept, %s" t.Id why
                supprimer t.Path)
            enCours <- None)

    /// L'arrangement a été joué en entier : le MP3 se fait à part, une fois la résonance éteinte.
    member _.Complete() =
        match lock verrou (fun () -> let t = enCours in enCours <- None; t) with
        | Some t -> Thread((fun () -> terminer t), IsBackground = true, Name = "download").Start()
        | None -> ()

    /// Ce qui se télécharge : numéro, jusqu'à quand, taille ; le plus récent d'abord.
    member _.List() =
        gardes () |> List.filter (fun f -> DateTime.UtcNow - f.LastWriteTimeUtc < keep && still (numero f))
        |> List.map (fun f -> {| id = numero f; until = f.LastWriteTimeUtc + keep; size = f.Length |})

    member this.File(id: int) = if this.List() |> List.exists (fun f -> f.id = id) then Some(mp3 id) else None

    /// L'arrangement est supprimé : son fichier aussi.
    member _.Remove(id: int) = lock verrou (fun () -> if File.Exists(mp3 id) then supprimer (mp3 id))
