/// Les pièces audio : un fichier son, ou un clip, joué entre deux œuvres par la page de présentation (wwwroot/stage.html), pas par Pd.
///
/// - Une fiche par pièce dans la banque : originals/<dossier>/piece.toml (titre, auteur, droits, son, clip).
/// - Chaque page ouverte demande deux fois par seconde ce qu'elle doit jouer, et dit où elle en est. Une seule joue : celle d'OBS d'abord.
/// - La musique attend la fin (Music.fs, Pret). Si la page ne répond plus, elle repart toute seule.
module TwitchOsc.Pieces

open System
open System.IO
open System.Text.Json
open Tomlyn.Model
open TwitchOsc.Config

/// Id : le nom de son dossier. Clip : la vidéo, qui porte aussi le son ; vide, la page montre le titre.
type Piece = { Id: string; Folder: string; Title: string; Composer: string; Rights: string; Sound: string; Clip: string }

type Settings = { Volume: int }

/// Ce qu'une page montre et joue. Play : numéro de la lecture ; Mine : c'est à cette page de jouer le son.
type Order = { Play: int; Mine: bool; Title: string; Composer: string; Url: string; Video: bool; Volume: int }

type private Page = { Obs: bool; Seen: DateTime }
type private Current = { Play: int; Piece: Piece; Asked: DateTime; Player: string; Started: bool; Heard: DateTime; Position: float }

let load (bank: string) : Piece list =
    let root = Path.Combine(bank, "originals")
    if not (Directory.Exists root) then []
    else
        [ for folder in Directory.GetDirectories root |> Array.sort do
            let file = Path.Combine(folder, "piece.toml")
            if File.Exists file then
                try
                    let t = Tomlyn.Toml.ToModel(File.ReadAllText file)
                    let text key = match t.TryGetValue key with | true, (:? string as s) -> s | _ -> ""
                    // le clip n'est pas dans git : absent de ce poste, il reste le son
                    let present name = if name <> "" && Path.GetFileName name = name && File.Exists(Path.Combine(folder, name)) then name else ""
                    let piece =
                        { Id = Path.GetFileName folder; Folder = folder; Title = text "title"; Composer = text "composer"; Rights = text "rights"
                          Sound = present (text "sound"); Clip = present (text "clip") }
                    if piece.Sound = "" && piece.Clip = "" then eprintfn "pieces: %s has no sound file here" piece.Id
                    else piece
                with e -> eprintfn "pieces: %s: %s" (Path.GetFileName folder) e.Message ]

let mediaType (file: string) =
    match (Path.GetExtension file).ToLowerInvariant() with
    | ".mp3" -> "audio/mpeg"
    | ".flac" -> "audio/flac"
    | ".wav" -> "audio/wav"
    | ".ogg" | ".opus" -> "audio/ogg"
    | ".m4a" | ".aac" -> "audio/mp4"
    | ".mp4" | ".m4v" | ".mov" -> "video/mp4"
    | ".webm" -> "video/webm"
    | _ -> "application/octet-stream"

type Service(config: Config) =
    let file = Path.Combine(config.StateDir, "pieces.json")
    let bank = lazy (Banque.Lieux.racine (if config.Music.Bank = "" then None else Some config.Music.Bank))
    let sync = obj ()
    let mutable settings = try JsonSerializer.Deserialize<Settings>(File.ReadAllText file) with _ -> { Volume = 70 }
    let mutable pages: Map<string, Page> = Map.empty
    let mutable waiting: Piece option = None
    let mutable current: Current option = None
    let mutable plays = 0
    let mutable complete = false        // la dernière pièce est allée au bout
    let mutable error = ""

    let seconds (since: DateTime) = (DateTime.UtcNow - since).TotalSeconds
    let alive () = pages |> Map.filter (fun _ p -> seconds p.Seen < 4.0)
    let finish toTheEnd why =
        current |> Option.iter (fun c ->
            printfn "pieces: %s %s" c.Piece.Id (if toTheEnd then "finished" else why)
            current <- None
            complete <- toTheEnd
            if why <> "" && why <> "stopped" then error <- sprintf "%s: %s" c.Piece.Title why)
    /// La musique n'attend pas une page absente, ni une page qui n'avance plus.
    let check () =
        current |> Option.iter (fun c ->
            if not c.Started then (if seconds c.Asked > 15.0 then finish false "the stage page did not play it")
            elif seconds c.Heard > 10.0 then finish false "the stage page stopped answering")
    let start piece =
        error <- ""
        complete <- false
        plays <- plays + 1
        current <- Some { Play = plays; Piece = piece; Asked = DateTime.UtcNow; Player = ""; Started = false; Heard = DateTime.UtcNow; Position = 0.0 }
        printfn "pieces: %s" piece.Id
    let find id = load bank.Value |> List.tryFind (fun p -> p.Id = id)

    /// La musique attend que ce soit faux.
    member _.Busy = lock sync (fun () -> check (); current.IsSome)
    /// La pièce demandée pour la prochaine pause.
    member _.Waiting = waiting
    /// La dernière pièce est allée au bout (les applaudissements suivent).
    member _.Complete = complete

    member _.State =
        lock sync (fun () ->
            check ()
            {| pieces = load bank.Value |> List.map (fun p -> {| id = p.Id; title = p.Title; composer = p.Composer; clip = p.Clip <> "" |})
               volume = settings.Volume; page = not (alive ()).IsEmpty; error = error
               waiting = waiting |> Option.map (fun p -> p.Id) |> Option.defaultValue ""
               playing = current |> Option.map (fun c -> c.Piece.Id) |> Option.defaultValue ""
               position = current |> Option.map (fun c -> c.Position) |> Option.defaultValue 0.0 |})

    /// Demande une pièce : tout de suite si la musique est arrêtée, sinon à la prochaine pause entre deux œuvres.
    member _.Ask(id: string, now: bool) =
        lock sync (fun () ->
            check ()
            let piece = find id |> Option.defaultWith (fun () -> failwithf "no such piece in the bank (originals): %s" id)
            if (alive ()).IsEmpty then failwith "stage.html is not open in OBS"
            if current.IsSome then failwith "a piece is already playing"
            error <- ""
            if now then (waiting <- None; start piece) else waiting <- Some piece)

    /// La pause est là : joue la pièce demandée, si une page est ouverte.
    member _.PlayWaiting() =
        lock sync (fun () ->
            match waiting with
            | Some piece when current.IsNone ->
                waiting <- None
                if (alive ()).IsEmpty then error <- "stage.html is not open in OBS" else start piece
            | _ -> ())

    /// Coupe la pièce (la page baisse le son en une seconde et demie) et oublie celle qui attend.
    member _.Stop() =
        lock sync (fun () ->
            waiting <- None
            finish false "stopped")

    member _.SetVolume(v: int) =
        lock sync (fun () ->
            settings <- { Volume = v |> max 0 |> min 100 }
            Directory.CreateDirectory config.StateDir |> ignore
            File.WriteAllText(file, JsonSerializer.Serialize settings))

    /// Une page dit où elle en est, et apprend ce qu'elle doit montrer. `status` : "", playing, ended ou failed.
    member _.Report(page: string, obs: bool, play: int, status: string, position: float, message: string) : Order option =
        lock sync (fun () ->
            pages <- (alive ()).Add(page, { Obs = obs; Seen = DateTime.UtcNow })
            check ()
            // une seule page joue : celle d'OBS s'il y en a une
            match current with
            | Some c when not c.Started && not (pages.ContainsKey c.Player && (pages[c.Player].Obs || pages |> Map.forall (fun _ p -> not p.Obs))) ->
                let chosen = pages |> Map.toList |> List.sortBy (fun (_, p) -> not p.Obs) |> List.head |> fst
                current <- Some { c with Player = chosen }
            | _ -> ()
            match current with
            | Some c when c.Player = page && c.Play = play ->
                match status with
                | "ended" -> finish true ""
                | "failed" -> finish false (if message = "" then "the page could not play it" else message)
                | "playing" ->
                    // une lecture figée ne compte pas comme une réponse
                    let moved = position <> c.Position
                    current <- Some { c with Started = c.Started || moved; Position = position; Heard = (if moved then DateTime.UtcNow else c.Heard) }
                | _ -> ()
            | _ -> ()
            current |> Option.map (fun c ->
                let video = c.Piece.Clip <> ""
                { Play = c.Play; Mine = (c.Player = page); Title = c.Piece.Title; Composer = c.Piece.Composer; Video = video
                  Url = sprintf "/api/pieces/media/%s" (Uri.EscapeDataString c.Piece.Id); Volume = settings.Volume }))

    /// Le fichier d'une pièce : son clip, sinon son son.
    member _.Media(id: string) = find id |> Option.map (fun p -> Path.Combine(p.Folder, (if p.Clip <> "" then p.Clip else p.Sound)))
