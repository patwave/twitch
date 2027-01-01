/// Le retard du stream, tel que le chat l'entend. La voix de la radio dit « top » (Radio.fs), chacun écrit « top » dès qu'il l'entend : le temps
/// écoulé est son retard à lui, le temps de réagir et de taper compris.
///
/// - Le jeu passe entre deux œuvres, si quelqu'un a écrit dans le chat depuis peu, et pas plus d'une fois par heure.
/// - Trop rapide pour avoir entendu le stream : pas compté. Seule la première réponse de chacun compte.
/// - Le retard de tous est la médiane des réponses : une personne distraite ne le change pas. Sans réponse, la dernière mesure reste.
/// Gardé dans <état>/latency.json ; le retard de chacun, un jour au plus.
module TwitchOsc.Latency

open System
open System.IO
open System.Text.Json
open System.Threading
open TwitchOsc.Config

/// Seconds : le retard mesuré. At : quand.
type Measure = { Seconds: float; At: DateTime }
type State = { Room: Measure option; People: Map<string, Measure> }

let private tooFast = 2.0                            // s : le stream ne peut pas arriver si vite
let private longest = 60.0                           // s : au-delà, on n'attend plus personne
let private quiet = 15.0                             // s sans nouvelle réponse : tout le monde a répondu
let private betweenGames = TimeSpan.FromHours 1.0
let private present = TimeSpan.FromMinutes 10.0      // quelqu'un qui a écrit depuis moins longtemps est encore là
let private remembered = TimeSpan.FromDays 1.0

/// « top », « TOP ! », « toooop » ; certains clients ajoutent un caractère invisible.
let isTop (message: string) =
    let word = (message.Trim().Split ' ')[0] |> String.filter Char.IsLetter
    Text.RegularExpressions.Regex.IsMatch(word, "^to+p+$", Text.RegularExpressions.RegexOptions.IgnoreCase)

let median (values: float list) =
    let v = values |> List.sort |> Array.ofList
    (v[(v.Length - 1) / 2] + v[v.Length / 2]) / 2.0

/// Ce que le bot dit du résultat : (nom, secondes), dans l'ordre d'arrivée.
let message (answers: (string * float) list) =
    let s (x: float) = int (Math.Round x)
    match answers with
    | [] -> ""
    | [ name, x ] -> $"@{name} vous m'entendez avec environ {s x} secondes de retard. Merci !"
    | (first, x) :: _ ->
        $"Vous m'entendez avec environ {s (median (List.map snd answers))} secondes de retard ({answers.Length} réponses). Le premier top : {first}, {s x} s. Merci !"

type Service(config: Config, say: string -> unit) =
    let file = Path.Combine(config.StateDir, "latency.json")
    let sync = obj ()
    let mutable state = try JsonSerializer.Deserialize<State>(File.ReadAllText file) with _ -> { Room = None; People = Map.empty }
    let mutable lastGame = match state.Room with Some m -> m.At | None -> DateTime.MinValue
    let mutable lastMessage = DateTime.MinValue
    let mutable top: DateTime option = None            // l'heure du « top » du jeu en cours
    let mutable answers: (string * float) list = []    // dans l'ordre d'arrivée

    let finish () =
        let result =
            lock sync (fun () ->
                let result = answers
                top <- None
                answers <- []
                if not result.IsEmpty then
                    let now = DateTime.UtcNow
                    let kept = state.People |> Map.filter (fun _ m -> now - m.At < remembered)
                    state <-
                        { Room = Some { Seconds = median (List.map snd result); At = now }
                          People = result |> List.fold (fun people (name: string, x) -> Map.add (name.ToLowerInvariant()) { Seconds = x; At = now } people) kept }
                    Directory.CreateDirectory config.StateDir |> ignore
                    File.WriteAllText(file, JsonSerializer.Serialize state)
                result)
        printfn "latency: %d answers%s" result.Length (if result.IsEmpty then "" else sprintf ", %.1f s" (median (List.map snd result)))
        if not result.IsEmpty then say (message result)

    /// C'est le moment de jouer : quelqu'un est là, et le dernier jeu est assez loin.
    member _.Due =
        let now = DateTime.UtcNow
        lock sync (fun () -> top.IsNone && now - lastMessage < present && now - lastGame >= betweenGames)

    /// La voix dit « top » à cette heure (UTC) : on attend les réponses, puis le bot donne le résultat.
    member _.Begin(at: DateTime) =
        let started =
            lock sync (fun () ->
                if top.IsSome then false
                else
                    top <- Some at
                    answers <- []
                    lastGame <- DateTime.UtcNow
                    true)
        if started then
            Thread((fun () ->
                let over () =
                    lock sync (fun () ->
                        let elapsed = (DateTime.UtcNow - at).TotalSeconds
                        elapsed > longest || (match List.tryLast answers with Some(_, x) -> elapsed > x + quiet | None -> false))
                while not (over ()) do Thread.Sleep 200
                try finish () with e -> eprintfn "latency: %s" e.Message), IsBackground = true, Name = "latency").Start()

    /// Un message du chat, commandes non comprises ; vrai si c'est une réponse au jeu.
    member _.Hear(name: string, text: string) =
        let now = DateTime.UtcNow
        lock sync (fun () ->
            // la chaîne entend la musique sans passer par le stream
            if String.Equals(name, config.Chat.Channel, StringComparison.OrdinalIgnoreCase) then top.IsSome && isTop text
            else
                lastMessage <- now
                match top with
                | Some at when isTop text ->
                    let seconds = (now - at).TotalSeconds
                    if seconds >= tooFast && not (answers |> List.exists (fun (n, _) -> n = name)) then answers <- answers @ [ name, seconds ]
                    true
                | _ -> false)

    /// Le retard mesuré en dernier, pour tous.
    member _.Room = state.Room

    /// Le retard de cette personne, sinon celui de tous.
    member _.Of(name: string) =
        match state.People.TryFind(name.ToLowerInvariant()) with
        | Some m when DateTime.UtcNow - m.At < remembered -> Some m
        | _ -> state.Room
