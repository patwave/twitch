/// Volume d'ensemble de chaque version, réglé tout seul : ni saturation, ni morceau trop faible à côté des autres.
///
/// - Une version jouée du début à la fin est mesurée (Pd écrit sa platine, /lecteur/record, puis ffmpeg la lit : EBU R128) ; à partir de la
///   lecture suivante elle part à un volume fixe (/lecteur/gain), qui ne bouge pas pendant le morceau : ses nuances restent.
/// - Un morceau calme reste un peu plus doux : le calme se lit dans la partition (force écrite des notes), pas dans le son.
/// - Le passage le plus fort garde une marge ; cette règle passe avant les autres.
/// - La signature d'une version tient à tout ce qui change son niveau (notes, sons, volumes, salle) : changer un son la fait mesurer de nouveau.
///   En attendant, elle part au volume d'une version déjà mesurée du même morceau, l'originale d'abord.
/// Les mesures tiennent dans <état>/levels.json, hors de la banque.
module TwitchOsc.Levels

open System
open System.Collections.Generic
open System.Globalization
open System.IO
open System.Text.Json
open System.Text.RegularExpressions
open System.Threading
open Banque

/// Niveaux relevés après le gain de 10 dB de pd/sortie.pd : moyenne et 400 ms les plus fortes (LUFS), crête (dB). Strength : force écrite.
type Measure = { Movement: string; Original: bool; Strength: float; Mean: float; Loudest: float; Peak: float }

let private outputGain = 10.0        // celui de pd/sortie.pd
let private calmest, strongest = -9.0, 10.0      // forces écrites extrêmes de la banque (2026-12-29)
let private calmTarget, strongTarget = -24.0, -19.0   // LUFS
// les 400 ms les plus fortes : au piano la moyenne paraît basse (les notes s'éteignent) alors que chaque attaque est forte
let private calmLoudest, strongLoudest = -20.0, -12.0
let private peakAllowed = 0.0        // le limiteur (seuil −3 dB) ne reprend que des pointes brèves
let private mostCut, mostBoost = 15.0, 10.0

/// Force écrite d'un fichier joué, en dB : l'énergie des notes qui sonnent ensemble, en moyenne sur le morceau.
let strength (played: string) =
    let f = Midi.lire played
    let tempo = Midi.carteTempo f
    let seconds t = Midi.secondes f.Division tempo t
    let notes = f.Pistes |> List.collect (Midi.notes >> fst)
    if notes.IsEmpty then calmest
    else
        let energy = Array.zeroCreate (int (notes |> List.map (fun n -> seconds n.Fin) |> List.max) + 1)
        for n in notes do
            for s in int (seconds n.Debut) .. int (seconds n.Fin) do energy[s] <- energy[s] + (float n.Velocite / 127.0) ** 4.0
        10.0 * log10 (Array.average energy + 1e-9)

/// Le volume d'une version mesurée, en dB.
let gainFor (m: Measure) =
    let force = (max calmest (min strongest m.Strength) - calmest) / (strongest - calmest)
    let between low high = low + (high - low) * force
    between calmTarget strongTarget - m.Mean |> min (between calmLoudest strongLoudest - m.Loudest) |> min (peakAllowed - m.Peak) |> max -mostCut |> min mostBoost

let private number (s: string) = Double.Parse(s, CultureInfo.InvariantCulture)

/// Mesure un WAV écrit par Pd.
let measure (wav: string) =
    let log = Recordings.ffmpeg [ "-i"; wav; "-af"; sprintf "volume=%gdB:precision=double,ebur128=peak=sample" outputGain; "-f"; "null"; "-" ]
    let summary = log.Substring(log.LastIndexOf "Summary:")
    let read pattern =
        let m = Regex.Match(summary, pattern)
        if m.Success then number m.Groups[1].Value else failwith "ffmpeg gave no level"
    let loudest = Regex.Matches(log, @" M:\s*(-?[\d.]+)") |> Seq.map (fun m -> number m.Groups[1].Value) |> Seq.max
    let mean = read @"I:\s+(-?[\d.]+) LUFS"
    if mean < -60.0 then failwith "the recording is silent"
    mean, loudest, read @"Peak:\s+(-?[\d.]+) dBFS"

type private Take = { Signature: string; Movement: string; Original: bool; Played: string; Path: string }

/// Les mesures de ce poste, dans `folder` (levels.json) ; les prises s'écrivent dans `folder`/takes le temps de les lire.
type Book(folder: string) =
    let file = Path.Combine(folder, "levels.json")
    let takes = Path.Combine(folder, "takes")
    let sync = obj ()
    let measures =
        try
            if File.Exists file then JsonSerializer.Deserialize<Dictionary<string, Measure>>(File.ReadAllText file) else Dictionary()
        with e ->
            eprintfn "levels: %s: %s" file e.Message
            Dictionary()
    let one = new SemaphoreSlim(1)
    let freeSpace = 2_000_000_000L
    let mutable current: Take option = None
    let shared = Dictionary<string, Take>()   // prises d'un téléchargement (Recordings.fs), à mesurer aussi
    let delete (f: string) = try File.Delete f with e -> eprintfn "levels: %s" e.Message
    do
        Directory.CreateDirectory takes |> ignore
        for f in Directory.GetFiles(takes, "*.wav") do delete f   // restes d'un arrêt en pleine lecture

    let save () =
        let partial = file + ".new"
        File.WriteAllText(partial, JsonSerializer.Serialize(measures, JsonSerializerOptions(WriteIndented = true)))
        File.Move(partial, file, true)

    let store (t: Take) =
        let mean, loudest, peak = measure t.Path
        let m = { Movement = t.Movement; Original = t.Original; Strength = strength t.Played; Mean = mean; Loudest = loudest; Peak = peak }
        lock sync (fun () ->
            measures[t.Signature] <- m
            save ())
        printfn "levels: %s measured, mean %.1f, loudest %.1f, peak %.1f: %+.1f dB from now on" t.Movement mean loudest peak (gainFor m)

    let finish (t: Take) =
        one.Wait()
        try
            try
                // la résonance de la salle, puis Pd ferme le fichier
                let limit = DateTime.UtcNow.AddSeconds 60.0
                while not (Recordings.isClosed t.Path) && DateTime.UtcNow < limit do Thread.Sleep 500
                if not (Recordings.isClosed t.Path) then failwith "Pd did not finish the file"
                store t
            with e -> eprintfn "levels: %s: %s" t.Movement e.Message
        finally
            delete t.Path
            one.Release() |> ignore

    /// Volume de départ d'une version, en dB : le sien, sinon celui d'une version mesurée du même morceau, sinon 0.
    member _.Gain(movement: string, signature: string) =
        lock sync (fun () ->
            match measures.TryGetValue signature with
            | true, m -> gainFor m
            | _ ->
                measures.Values |> Seq.filter (fun m -> m.Movement = movement) |> Seq.sortByDescending (fun m -> m.Original) |> Seq.tryHead
                |> Option.map gainFor |> Option.defaultValue 0.0)

    /// Une version part de son début : le fichier que Pd doit écrire, "" si elle est déjà mesurée. `played` : le MIDI joué.
    member this.Begin(movement: string, signature: string, original: bool, played: string) =
        this.Drop()
        if lock sync (fun () -> measures.ContainsKey signature) then ""
        elif DriveInfo(Path.GetFullPath folder).AvailableFreeSpace < freeSpace then
            eprintfn "levels: disk almost full, %s is not measured" movement
            ""
        else
            // absolu : Pd ne tourne pas dans ce dossier
            let path = Path.GetFullPath(Path.Combine(takes, sprintf "%s.wav" (Guid.NewGuid().ToString "N")))
            lock sync (fun () -> current <- Some { Signature = signature; Movement = movement; Original = original; Played = played; Path = path })
            path

    /// Pd écrit déjà cette version pour un téléchargement : la même prise servira (Shared, une fois le fichier fermé).
    member _.Share(movement: string, signature: string, original: bool, played: string, path: string) =
        lock sync (fun () ->
            shared.Clear()
            if not (measures.ContainsKey signature) then shared[path] <- { Signature = signature; Movement = movement; Original = original; Played = played; Path = path })
    member _.Shared(path: string) =
        match lock sync (fun () -> match shared.TryGetValue path with | true, t -> shared.Remove path |> ignore; Some t | _ -> None) with
        | Some t -> (try store t with e -> eprintfn "levels: %s: %s" t.Movement e.Message)
        | None -> ()

    /// La lecture en cours ne se mesure pas : pause, réglage en route, morceau passé. Pd peut écrire encore : il ferme son fichier en changeant de morceau.
    member _.Drop() =
        lock sync (fun () ->
            current |> Option.iter (fun t -> delete t.Path)
            current <- None)

    /// Jouée en entier : la mesure se fait à part, une fois la résonance éteinte.
    member _.Complete() =
        match lock sync (fun () -> let t = current in current <- None; t) with
        | Some t -> Thread((fun () -> finish t), IsBackground = true, Name = "level").Start()
        | None -> ()
