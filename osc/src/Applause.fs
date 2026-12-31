/// Applaudissements entre deux œuvres : autant de personnes qu'il y a de viewers sur le stream.
///
/// - Le nombre vient de Twitch (Helix, /streams), relu chaque minute avec un jeton d'application : ni chat ni compte nécessaires.
///   Hors direct ou à zéro viewer, personne n'applaudit.
/// - De vrais claps enregistrés, mélangés à chaque fois : chaque personne a sa hauteur, son rythme et sa place de gauche à droite.
///   Un son calculé a été essayé trois fois : même clap répété, sabots, allumettes.
/// - Le WAV est écrit dans <état>/applause, puis joué par Pd (/applause/play, pd/stream.pd).
/// Quand applaudir, c'est Music.fs qui le décide. Les réglages (marche, volume) tiennent dans <état>/applause.json.
module TwitchOsc.Applause

open System
open System.IO
open System.Text.Json
open System.Threading
open TwitchOsc.Config

type Settings = { On: bool; Volume: int }

let private rate = 48000            // celle de Pd : readsf~ ne convertit pas
let private crowd = 60              // au-delà, l'oreille n'entend plus la différence
/// Silence entre la dernière note et les premières mains (s).
let delay = 1.0

/// Durée des applaudissements (s) : 3 pour une personne, 6 à partir de quarante.
let duration people = 3.0 + 3.0 * min 1.0 (log (float (max 1 people)) / log 40.0)

/// Les vrais claps (<banque>/voices/claps/*.wav, découpés par bank/claps.fsx) : mono, 16 bits, à la fréquence de Pd.
let load (folder: string) : float[][] =
    let read (path: string) =
        let b = File.ReadAllBytes path
        // les blocs d'un WAV : nom, taille, contenu
        let rec find i = if Text.Encoding.ASCII.GetString(b, i, 4) = "data" then i + 8 else find (i + 8 + BitConverter.ToInt32(b, i + 4))
        let start = find 12
        Array.init ((b.Length - start) / 2) (fun i -> float (BitConverter.ToInt16(b, start + i * 2)) / 32768.0)
    if not (Directory.Exists folder) then [||]
    else Directory.GetFiles(folder, "*.wav") |> Array.filter (fun f -> Path.GetFileName f <> "raw.wav") |> Array.map read

/// Un clap à jouer : quand (s), à quelle vitesse, à quelle force, à quelle place (0 à gauche, 1 à droite).
type private Hit = { At: float; Speed: float; Level: float; Place: float }

/// Les claps à donner, dans l'ordre : aucun ne revient avant que presque tous les autres soient passés, même d'un tour à l'autre.
let deal (rnd: Random) (claps: int) (hits: int) =
    let waiting = Collections.Generic.List<int>(Seq.init claps id)
    [| for _ in 1 .. hits do
        // tiré dans la moitié qui a joué il y a le plus longtemps, puis remis au fond
        let i = rnd.Next((claps + 1) / 2)
        let c = waiting[i]
        waiting.RemoveAt i
        waiting.Add c
        yield c |]

/// Une salle de `people` personnes, à gauche et à droite. Un seul paquet de claps pour toute la salle : le même clap repris aussitôt par un
/// voisin s'entendrait comme un écho.
let clap (rnd: Random) (claps: float[][]) (people: int) =
    let people = max 1 (min crowd people)
    let alone = people = 1
    let seconds = duration people
    let between low high = low + (high - low) * rnd.NextDouble()
    let hits =
        [| for _ in 1 .. people do
            let period = if alone then between 0.30 0.36 else between 0.20 0.36
            let hand, place = (if alone then 1.0 else between 0.88 1.15), (if alone then 0.5 else between 0.08 0.92)
            let strength, stop = (if alone then 0.8 else between 0.35 1.0), (if alone then seconds else seconds * between 0.55 1.0)
            // l'allure dérive : deux voisins qui garderaient le même écart sonneraient aussi comme un écho
            let mutable pace = 1.0
            let mutable t = between 0.0 (if alone then 0.05 else 0.7)
            while t < stop do
                yield { At = t; Speed = hand * between 0.97 1.03; Level = strength * between 0.7 1.0 * min 1.0 ((stop - t) / 0.9 + 0.25); Place = place }
                pace <- max 0.8 (min 1.25 (pace + (if alone then between -0.04 0.04 else between -0.1 0.1)))
                t <- t + period * pace * between 0.92 1.08 |]
        |> Array.sortBy (fun h -> h.At)
    let length = int ((seconds + 0.4) * float rate)
    let left, right = Array.zeroCreate<float> length, Array.zeroCreate<float> length
    for h, c in Array.zip hits (deal rnd claps.Length hits.Length) do
        let sound = claps[c]
        let start = int (h.At * float rate)
        for i in 0 .. min (int (float (sound.Length - 1) / h.Speed)) (length - start) - 1 do
            let at = float i * h.Speed
            let k = int at
            let v = (sound[k] + (sound[k + 1] - sound[k]) * (at - float k)) * h.Level
            left[start + i] <- left[start + i] + v * sqrt (1.0 - h.Place)
            right[start + i] <- right[start + i] + v * sqrt h.Place
    left, right

/// Niveau du fichier : une foule est plus forte qu'une personne, mais moins que la somme de ses mains. Volume 50 : le réglage de départ.
let private gain people volume = 0.42 * float (max 1 (min crowd people)) ** -0.25 * (float volume / 50.0) ** 2.0

let write (path: string) (gain: float) (left: float[], right: float[]) =
    use w = new BinaryWriter(File.Create path)
    let bytes = left.Length * 4
    w.Write "RIFF"B
    w.Write(36 + bytes)
    w.Write "WAVEfmt "B
    w.Write 16
    w.Write 1s
    w.Write 2s
    w.Write rate
    w.Write(rate * 4)
    w.Write 4s
    w.Write 16s
    w.Write "data"B
    w.Write bytes
    let sample v = int16 (max -1.0 (min 1.0 (v * gain)) * 32767.0)
    for i in 0 .. left.Length - 1 do
        w.Write(sample left[i])
        w.Write(sample right[i])

type Service(config: Config, osc: Osc.Sender) =
    let folder = Path.GetFullPath(Path.Combine(config.StateDir, "applause"))   // absolu : Pd ne tourne pas dans ce dossier
    let file = Path.Combine(config.StateDir, "applause.json")
    let claps =
        lazy (
            let racine = Banque.Lieux.racine (if config.Music.Bank = "" then None else Some config.Music.Bank)
            let l = load (Path.Combine(racine, "voices", "claps"))
            if l.Length = 0 then eprintfn "applause: no claps in the bank (voices/claps), nobody can clap"
            l)
    let sync = obj ()
    let mutable settings =
        try JsonSerializer.Deserialize<Settings>(File.ReadAllText file) with _ -> { On = true; Volume = 50 }
    let mutable viewers = 0
    let mutable error = ""
    let mutable turn = 0    // applaudissements demandés ; un nouveau, ou Stop, annule celui qui attend

    /// Fait applaudir les suiveurs aussi (Music.fs) : personnes, volume, heure ; et les fait taire.
    let mutable cue: int -> int -> DateTime -> unit = fun _ _ _ -> ()
    let mutable hush: unit -> unit = ignore

    /// Prépare le fichier tout de suite et le joue à l'heure dite.
    let play people volume (at: DateTime) =
        let mine = lock sync (fun () -> turn <- turn + 1; turn)
        Thread((fun () ->
            try
                cue people volume at
                Directory.CreateDirectory folder |> ignore
                // deux fichiers en alternance : Pd peut encore lire le précédent
                let path = Path.Combine(folder, sprintf "%d.wav" (mine % 2))
                clap Random.Shared claps.Value people |> write path (gain people volume)
                let wait = at - DateTime.UtcNow
                if wait > TimeSpan.Zero then Thread.Sleep wait
                lock sync (fun () -> if turn = mine then osc.Send("/applause/play", [ Osc.S path ]))
            with e -> eprintfn "applause: %s" e.Message), IsBackground = true, Name = "applause").Start()

    /// Relit le nombre de viewers chaque minute, jusqu'à l'arrêt du serveur.
    member _.Watch(stopping: CancellationToken) =
        let t = config.Twitch
        if t.ClientId <> "" && t.ClientSecret <> "" && config.Chat.Channel <> "" then
            task {
                let mutable token = ""
                while not stopping.IsCancellationRequested do
                    try
                        if token = "" then
                            let! fresh = Helix.getAppToken t.IdUrl t.ClientId t.ClientSecret
                            token <- fresh
                        let! count = Helix.getViewers t.ApiUrl t.ClientId token config.Chat.Channel
                        if count <> viewers then printfn "applause: %d viewer(s)" count
                        viewers <- count
                        error <- ""
                    with e ->
                        let e = e.GetBaseException()
                        match e with
                        | Helix.Unauthorized _ -> token <- ""
                        | _ -> ()
                        if e.Message <> error then eprintfn "applause: viewers unknown, %s" e.Message
                        error <- e.Message
                    try do! Tasks.Task.Delay(60000, stopping) with _ -> ()
            }
            |> ignore

    member _.State = {| on = settings.On; volume = settings.Volume; viewers = viewers; error = error |}

    member _.Set(on: bool option, volume: int option) =
        settings <- { On = defaultArg on settings.On; Volume = defaultArg volume settings.Volume |> max 0 |> min 100 }
        Directory.CreateDirectory config.StateDir |> ignore
        File.WriteAllText(file, JsonSerializer.Serialize settings)

    /// Une œuvre s'est terminée à `ending` : les viewers applaudissent. Rend l'heure où le silence revient.
    member _.After(ending: DateTime) =
        if not settings.On || settings.Volume = 0 || viewers = 0 || claps.Value.Length = 0 then ending
        else
            // la préparation du morceau suivant peut avoir pris plus longtemps que ce silence
            let start = max (ending.AddSeconds delay) DateTime.UtcNow
            play viewers settings.Volume start
            start.AddSeconds(duration viewers)

    /// Essai du dock, à tout moment.
    member _.Test(people: int) =
        if claps.Value.Length = 0 then failwith "no claps in the bank (voices/claps)"
        play people settings.Volume DateTime.UtcNow

    /// Branche les suiveurs : la même salle, à la même heure.
    member _.Follow(clap, stop) =
        cue <- clap
        hush <- stop

    /// Suiveur : applaudit quand le cerveau le dit, à l'heure de ce poste.
    member _.Play(people: int, volume: int, at: DateTime) = if claps.Value.Length > 0 then play people volume at

    member _.Stop() =
        hush ()
        lock sync (fun () ->
            turn <- turn + 1
            osc.Send("/applause/stop", []))
