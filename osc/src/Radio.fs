/// La radio : une voix entre deux œuvres. D'abord un commentaire ou un petit fait, une pause sur deux ; puis une annonce, si l'œuvre qui
/// arrive en a une. De temps en temps, le jeu du « top » remplace le commentaire (Latency.fs).
///
/// - Les phrases sont enregistrées d'avance dans la banque (voices/voices.toml et ses MP3) : rien n'est fabriqué pendant le stream.
/// - Une phrase ne revient qu'après toutes les autres ; une annonce, pas avant trois heures.
/// - ffmpeg prépare un WAV au bon volume dans <état>/radio ; Pd le joue avec le lecteur des applaudissements (/applause/play, pd/stream.pd).
/// Quand parler, c'est Music.fs qui le décide. Réglages et phrases déjà dites : <état>/radio.json.
module TwitchOsc.Radio

open System
open System.IO
open System.Text.Json
open System.Threading
open Tomlyn.Model
open TwitchOsc.Config

/// Une phrase enregistrée. Before : les morceaux que cette annonce peut précéder (« Bach/Air ») ; vide pour les autres phrases.
/// Top : dans le jeu du « top », l'instant du mot, en secondes depuis le début du fichier.
type Phrase = { File: string; Before: string list; Top: float option }

/// Said : les commentaires et petits faits dits depuis le début du tour. Announced : l'heure de la dernière diffusion de chaque annonce.
type State = { On: bool; Volume: int; Said: string list; Announced: Map<string, DateTime> }

let private betweenAnnouncements = TimeSpan.FromHours 3.0
let private lead = 400.0         // entre l'annonce d'une phrase aux suiveurs et son départ (ms)
let private pause = 800          // entre deux phrases, et avant la musique (ms)
/// Niveau du fichier au volume 50 : les voix de la banque sont à −20 LUFS, et pd/sortie.pd ajoute 10 dB.
let private baseGain = -13.0

/// Le son de la voix, choisi à l'oreille : sèche et seule au milieu, elle ressemblait à une publicité. Moins de graves et d'aigus, trois reprises
/// d'écho (à gauche, à droite, au milieu, chacune plus faible et plus sourde), et un peu de la salle d'un des morceaux (entrée 1), sans le son direct de sa
/// réponse. Le dernier gain rend le niveau perdu par les filtres.
let private sound (withHall: bool) (gain: float) =
    let level = String.Format(Globalization.CultureInfo.InvariantCulture, "volume={0:0.0}dB", gain + 3.6)
    let voice =
        "[0:a]aresample=48000,aformat=channel_layouts=mono,highpass=f=150,lowshelf=f=280:g=-5,equalizer=f=3500:t=q:w=1:g=-3,highshelf=f=7000:g=-5,"
        + "apad=pad_dur=1.2,pan=stereo|c0=c0|c1=c0,asplit=4[dry][a][b][c];"
        + "[a]lowpass=f=3000,adelay=300|300,volume=-18dB,pan=stereo|c0=c0|c1=0.35*c1[left];"
        + "[b]lowpass=f=2200,adelay=600|600,volume=-25dB,pan=stereo|c0=0.35*c0|c1=c1[right];"
        + "[c]lowpass=f=1600,adelay=900|900,volume=-32dB[middle];"
        + "[dry][left][right][middle]amix=inputs=4:duration=first:normalize=0"
    if not withHall then voice + "," + level + "[out]"
    else
        voice + ",asplit[near][far];"
        + "[1:a]aresample=48000,atrim=start=0.012,asetpts=PTS-STARTPTS,afade=t=in:d=0.004[hall];"
        + "[far][hall]afir=gtype=none:irnorm=-1,adelay=12|12,volume=-21.9dB[room];"
        + "[near][room]amix=inputs=2:duration=first:normalize=0," + level + "[out]"

let load (voices: string) : Phrase list =
    let file = Path.Combine(voices, "voices.toml")
    if not (File.Exists file) then []
    else
        match Tomlyn.Toml.ToModel(File.ReadAllText file).TryGetValue "phrases" with
        | true, (:? TomlTableArray as phrases) ->
            [ for p in phrases do
                let before =
                    match p.TryGetValue "before" with
                    | true, (:? TomlArray as l) -> [ for x in l -> string x ]
                    | _ -> []
                let top = match p.TryGetValue "top" with | true, (:? float as s) -> Some s | _ -> None
                { File = string p["file"]; Before = before; Top = top } ]
            |> List.filter (fun p -> File.Exists(Path.Combine(voices, p.File)))
        | _ -> []

let private isIn (folders: string list) (p: Phrase) = folders |> List.exists (fun f -> p.File.StartsWith(f + "/"))
/// Les autres dossiers (theatrical, neutral, trials) sont gardés au cas où, mais jamais lus.
let isRemark p = isIn [ "comments"; "asides"; "asides-cheerful" ] p
let isAnnouncement p = isIn [ "announcements" ] p
let isTop p = p.Top.IsSome && isIn [ "games" ] p

/// Un commentaire ou un petit fait au hasard, parmi ceux qui restent à dire ; et ce qui est dit après lui.
let pickRemark (rnd: Random) (said: string list) (phrases: Phrase list) =
    match phrases |> List.filter isRemark with
    | [] -> None
    | all ->
        let left, said =
            match all |> List.filter (fun p -> not (List.contains p.File said)) with
            // le tour est fini : tout peut revenir, sauf la dernière dite
            | [] -> (match all |> List.filter (fun p -> Some p.File <> List.tryHead said) with [] -> all | l -> l), []
            | l -> l, said
        let p = left[rnd.Next left.Length]
        Some(p, p.File :: said)

/// L'annonce de ce morceau (« Vivaldi/Spring/spring-1-allegro »), sauf si on l'a entendue il y a moins de trois heures.
let pickAnnouncement (now: DateTime) (announced: Map<string, DateTime>) (piece: string) (phrases: Phrase list) =
    phrases
    |> List.filter isAnnouncement
    |> List.tryFind (fun p -> p.Before |> List.exists (fun b -> piece = b || piece.StartsWith(b + "/")))
    |> Option.filter (fun p ->
        match announced.TryFind p.File with
        | Some at -> now - at >= betweenAnnouncements
        | None -> true)

type Service(config: Config, osc: Osc.Sender) =
    let folder = Path.GetFullPath(Path.Combine(config.StateDir, "radio"))   // absolu : Pd ne tourne pas dans ce dossier
    let file = Path.Combine(config.StateDir, "radio.json")
    let voices = lazy (Path.Combine(Banque.Lieux.racine (if config.Music.Bank = "" then None else Some config.Music.Bank), "voices"))
    let sync = obj ()
    let mutable state =
        try JsonSerializer.Deserialize<State>(File.ReadAllText file) with _ -> { On = true; Volume = 50; Said = []; Announced = Map.empty }
    let mutable turn = 0            // prise de parole en cours ; une nouvelle, ou un arrêt, annule la précédente
    let mutable talking = false     // de la demande au silence qui suit la dernière phrase
    let mutable sounding = false    // Pd joue une phrase en ce moment
    let mutable files = 0
    /// Fait dire la même chose aux suiveurs (Music.fs) : fichier, volume, heure ; et les fait taire.
    let mutable cue: string -> int -> DateTime -> unit = fun _ _ _ -> ()
    let mutable hush: unit -> unit = ignore
    /// Le jeu du « top » : s'il faut y jouer, et à qui dire l'heure du mot.
    let mutable topDue: unit -> bool = fun () -> false
    let mutable topAt: DateTime -> unit = ignore

    let change f =
        lock sync (fun () ->
            state <- f state
            Directory.CreateDirectory config.StateDir |> ignore
            File.WriteAllText(file, JsonSerializer.Serialize state))

    /// Un WAV stéréo à 48 kHz (readsf~ ne convertit pas), au volume réglé, l'écho compris. Rend son chemin et sa durée (ms).
    let prepare (p: Phrase) (volume: int) =
        Directory.CreateDirectory folder |> ignore
        // deux fichiers en alternance : Pd peut encore lire le précédent
        let path = Path.Combine(folder, sprintf "%d.wav" (Interlocked.Increment &files % 2))
        let gain = baseGain + 40.0 * log10 (float volume / 50.0)
        // sans ce fichier dans la banque, la voix parle sans salle
        let hall = Path.Combine(voices.Value, "..", "soundfonts", "halls", "detmold-sommertheater-48000.wav")
        let withHall = File.Exists hall
        // priorité ordinaire : au plus bas, 0,15 s de calcul en prenait 7 sur Oracle chargé ; le son, en temps réel, passe devant
        Recordings.ffmpegAt 0
            ([ "-i"; Path.Combine(voices.Value, p.File) ] @ (if withHall then [ "-i"; hall ] else [])
             @ [ "-filter_complex"; sound withHall gain; "-map"; "[out]"; "-map_metadata"; "-1"; "-c:a"; "pcm_s16le"; "-bitexact"; path ])
        |> ignore
        path, int (FileInfo(path).Length / 192L)

    /// Dit ces phrases l'une après l'autre, à partir de cette heure. `said` : appelé quand une phrase commence.
    let say (phrases: Phrase list) (volume: int) (start: DateTime) (said: Phrase -> unit) =
        let mine =
            lock sync (fun () ->
                turn <- turn + 1
                talking <- true
                turn)
        let current () = turn = mine
        let rec waitUntil (at: DateTime) = if current () && DateTime.UtcNow < at then (Thread.Sleep 20; waitUntil at)
        Thread((fun () ->
            try
                try
                    let mutable at = start
                    // toutes d'avance : l'une ne fait pas attendre l'autre
                    let ready = [ for p in phrases do if current () then yield p, prepare p volume ]
                    for p, (path, length) in ready do
                        if current () then
                            // un suiveur doit l'apprendre un peu avant
                            at <- max at (DateTime.UtcNow.AddMilliseconds lead)
                            cue p.File volume at
                            waitUntil at
                            let started =
                                lock sync (fun () ->
                                    if current () then
                                        osc.Send("/applause/play", [ Osc.S path ])
                                        sounding <- true
                                    current ())
                            if started then
                                printfn "radio: %s" p.File
                                said p
                                // Pd ouvre le fichier 100 ms avant de le jouer
                                waitUntil (DateTime.UtcNow.AddMilliseconds(float (length + 100)))
                                lock sync (fun () -> if current () then sounding <- false)
                                at <- DateTime.UtcNow.AddMilliseconds(float pause)
                    waitUntil at
                with e -> eprintfn "radio: %s" e.Message
            finally
                lock sync (fun () -> if current () then (talking <- false; sounding <- false))), IsBackground = true, Name = "radio").Start()

    /// Cette phrase commence : Pd ouvre le fichier 100 ms avant de le jouer.
    let announceTop (p: Phrase) = p.Top |> Option.iter (fun s -> topAt (DateTime.UtcNow.AddSeconds(0.1 + s)))

    let remember (p: Phrase) =
        if isAnnouncement p then change (fun s -> { s with Announced = s.Announced.Add(p.File, DateTime.UtcNow) })

    /// Branche les suiveurs : ils disent la même phrase, à la même heure.
    member _.Follow(say, stop) =
        cue <- say
        hush <- stop

    /// Branche le jeu du « top » (Latency.fs).
    member _.PlayTop(due, at) =
        topDue <- due
        topAt <- at

    /// Suiveur : dit cette phrase, choisie par le cerveau, à l'heure de ce poste.
    member _.Play(file: string, volume: int, at: DateTime) =
        match load voices.Value |> List.tryFind (fun p -> p.File = file) with
        | Some p -> say [ p ] volume at ignore
        | None -> eprintfn "radio: %s is not in this bank" file

    /// La musique attend que ce soit faux.
    member _.Talking = talking

    member _.State = {| on = state.On; volume = state.Volume |}

    member this.Set(on: bool option, volume: int option) =
        change (fun s -> { s with On = defaultArg on s.On; Volume = defaultArg volume s.Volume |> max 0 |> min 100 })
        if not state.On || state.Volume = 0 then this.Stop()

    /// Une œuvre vient de finir et le silence revient à `start`. `next` : le morceau qui arrive, s'il peut être annoncé.
    member _.Between(start: DateTime, next: string option) =
        if state.On && state.Volume > 0 then
            // la musique ne dépend pas de la voix
            try
                let phrases = load voices.Value
                let game =
                    match (if topDue () then List.filter isTop phrases else []) with
                    | [] -> None
                    | l -> Some l[Random.Shared.Next l.Length]
                let remark = if game.IsNone && Random.Shared.Next 2 = 0 then pickRemark Random.Shared state.Said phrases else None
                let announcement = next |> Option.bind (fun piece -> pickAnnouncement DateTime.UtcNow state.Announced piece phrases)
                match List.choose id [ game; Option.map fst remark; announcement ] with
                | [] -> ()
                | toSay ->
                    say toSay state.Volume start (fun p ->
                        match remark with
                        | Some(r, said) when r = p -> change (fun s -> { s with Said = said })
                        | _ when isTop p -> announceTop p
                        | _ -> remember p)
            with e -> eprintfn "radio: %s" e.Message

    /// Essai du dock, à tout moment ; il ne compte pas comme une phrase dite.
    member _.Test(kind: string) =
        if state.Volume = 0 then failwith "the voice volume is 0"
        let folders =
            match kind with
            | "comment" -> [ "comments" ]
            | "aside" -> [ "asides"; "asides-cheerful" ]
            | "announcement" -> [ "announcements" ]
            | "top" -> [ "games" ]
            | _ -> failwith "kind is comment, aside, announcement or top"
        match load voices.Value |> List.filter (isIn folders) with
        | [] -> failwith "no such phrase in the bank (voices/voices.toml)"
        | l -> say [ l[Random.Shared.Next l.Length] ] state.Volume DateTime.UtcNow announceTop

    /// Coupe la voix seule : ni la musique, ni les applaudissements.
    member _.Stop() =
        hush ()
        lock sync (fun () ->
            turn <- turn + 1
            talking <- false
            if sounding then osc.Send("/applause/stop", [])
            sounding <- false)
