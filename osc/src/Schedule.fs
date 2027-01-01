/// L'heure qui vient : les morceaux dans l'ordre où le serveur les jouera, leur début approximatif et leurs passages. Calcul seul : Music.fs donne
/// la suite, la page des spectateurs (Page.fs) et la présentation (stage.html) la montrent.
///
/// Les débuts sont approximatifs : applaudissements, voix et demandes décalent la suite. Les changements prévus sont attachés à une mesure d'un
/// morceau, jamais à l'heure : un décalage ne les perd pas.
module TwitchOsc.Schedule

/// Un passage du morceau. At : secondes depuis ce qu'on entendra de lui, à son tempo écrit.
type Passage = { Bar: int; Label: string; At: float }
/// Un changement demandé pour une mesure du morceau en cours (« !tempo 70 mesure 40 »).
type Change = { Bar: int; Label: string; By: string; At: float }
/// Un morceau à venir. Why : ce qui l'a fait venir, asked, arrangement, chat ou background ; Words : les mots qui l'ont trouvé ; By : qui l'a
/// demandé ; Credits : les auteurs de la version ; Seconds : sa durée à son tempo ; Speed : ce tempo, en %.
type Piece =
    { Movement: string; Title: string; Composer: string; Why: string; Words: string; By: string; Credits: string list
      Seconds: float; Speed: int; Passages: Passage list }
/// Un morceau, et dans combien de secondes il commence.
type Entry = { Start: float; Piece: Piece }

let hour = 3600.0

/// Place ces morceaux bout à bout, `gap` secondes entre deux, à partir de `start` ; ceux qui commencent après une heure sont laissés.
let place (start: float) (gap: float) (pieces: Piece seq) : Entry list =
    let mutable at = start
    [ use e = pieces.GetEnumerator()
      while at < hour && e.MoveNext() do
          yield { Start = at; Piece = e.Current }
          at <- at + e.Current.Seconds + gap ]

/// La partie d'un morceau qu'on entendra, d'après ses mesures (numéro, début en secondes) : « 76-81 », « 76- » (jusqu'au bout) ou "" (tout).
let span (bars: string) (starts: (int * float) list) (length: float) =
    let at n = starts |> List.tryFind (fun (b, _) -> b = n) |> Option.map snd
    match bars.Split '-' with
    | [| a; b |] when a <> "" ->
        let first = at (int a) |> Option.defaultValue 0.0
        first, (if b = "" then length else at (int b + 1) |> Option.defaultValue length)
    | _ -> 0.0, length

/// Les passages qui commencent dans cette partie, et celui où elle commence.
let passagesIn (first: float, last: float) (starts: (int * float) list) (passages: (int * string) list) : Passage list =
    let placed =
        passages
        |> List.choose (fun (bar, label) -> starts |> List.tryFind (fun (b, _) -> b = bar) |> Option.map (fun (_, s) -> { Bar = bar; Label = label; At = s - first }))
        |> List.filter (fun p -> p.At + first < last - 0.05)
        |> List.sortBy _.At
    match placed |> List.filter (fun p -> p.At <= 0.05) |> List.tryLast with
    | Some opening -> { opening with At = 0.0 } :: (placed |> List.filter (fun p -> p.At > 0.05))
    | None -> placed
