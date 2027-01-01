/// La mémoire de la musique de fond : ce qu'on a joué et ce qui reste du tour, gardés d'une relance du serveur à l'autre (<état>/rotation.json).
/// Sans elle, une relance tirait un nouveau tour au sort, et les morceaux qu'on venait d'entendre revenaient.
module TwitchOsc.Rotation

open System.IO
open System.Text.Json

/// Plays : rang de la dernière lecture de chaque fichier joué. Left : les partitions qui restent du tour, celle qu'on entend en tête.
/// Resumed : la partition par laquelle la dernière relance a repris.
type Saved = { Plays: Map<string, int64>; Left: string list; Resumed: string }

let private empty = { Plays = Map.empty; Left = []; Resumed = "" }

/// Écrit d'un coup : une coupure pendant l'écriture laisse l'ancien fichier entier.
let writeJson (file: string) value =
    try
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath file)) |> ignore
        File.WriteAllText(file + ".tmp", JsonSerializer.Serialize value)
        File.Move(file + ".tmp", file, true)
    with e -> eprintfn "%s: not saved: %s" (Path.GetFileNameWithoutExtension file) e.Message

type Book(file: string) =
    let mutable saved =
        try
            let s = JsonSerializer.Deserialize<Saved>(File.ReadAllText file)
            if isNull (box s) || isNull (box s.Plays) || isNull (box s.Left) || isNull s.Resumed then empty else s
        with _ -> empty
    let mutable resuming = ""   // le morceau coupé, tant qu'on ne l'a pas repris
    let write (s: Saved) =
        saved <- s
        writeJson file s

    member _.Plays = saved.Plays

    /// Un morceau commence. `left` : ce qui reste du tour ; None : ce n'est pas la musique de fond, le tour attend.
    member _.Started(plays: Map<string, int64>, left: string list option) =
        let left = defaultArg left saved.Left
        // parti d'un autre morceau que celui de la reprise : elle a réussi
        write { Plays = plays; Left = left; Resumed = (if List.tryHead left = Some saved.Resumed then saved.Resumed else "") }

    /// Un morceau se prépare, le précédent est fini ou abandonné : ce qui reste du tour, sans lui.
    /// `asked` : c'est un morceau demandé, le tour attend.
    member _.Next(left: string list, asked: bool) =
        let again = not asked && resuming <> "" && List.tryHead left = Some resuming
        if not asked then resuming <- ""
        write { saved with Left = left; Resumed = (if again then List.head left else saved.Resumed) }

    /// Ce qui reste à jouer après une relance, en commençant par le morceau coupé. Coupé deux fois de suite, il est sauté : c'est peut-être
    /// lui qui arrête le serveur.
    member _.Resume() =
        let left = match saved.Left with head :: rest when head = saved.Resumed -> rest | l -> l
        resuming <- List.tryHead left |> Option.defaultValue ""
        write { saved with Left = left; Resumed = "" }
        left
