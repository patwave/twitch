/// L'heure qui vient : les morceaux dans l'ordre où le serveur les jouera, leur début approximatif et leurs passages. Calcul seul : Music.fs donne
/// la suite, la page des spectateurs (Page.fs) et la présentation (stage.html) la montrent.
///
/// Les débuts sont approximatifs : applaudissements, voix et demandes décalent la suite. Les changements prévus sont attachés à une mesure d'un
/// morceau, jamais à l'heure : un décalage ne les perd pas.
module TwitchOsc.Schedule

/// Un passage du morceau. At : secondes depuis ce qu'on entendra de lui, à son tempo écrit.
type Passage = { Bar: int; Label: string; At: float }
/// Une courbe que la version suit d'elle-même. Height : de -1 à 1, 0 pour le réglage normal.
type Point = { At: float; Height: float }
type Curve = { Name: string; Points: Point list }
/// Un son que la version prend d'elle-même à une mesure. Name : son nom français s'il vient d'un synthé, "" sinon (la page connaît les autres).
type OwnSound = { Bar: int; At: float; Voice: string; Sound: string; Name: string }
/// Un changement demandé pour une mesure du morceau en cours.
type Change = { Id: int; Bar: int; Label: string; By: string; At: float }
/// Une ligne du script, gardée jusqu'à ce qu'elle soit jouée. What : le changement (Music.plannedText) ; Now : pour le morceau qu'on entend, sinon
/// pour la prochaine fois que ce morceau commencera ; une relance du serveur la remet en attente du morceau, qui reprend au début.
type Line = { Id: int; Movement: string; Bar: int; What: string; Label: string; By: string; Now: bool; Since: System.DateTime }
/// Un morceau à venir. Why : ce qui l'a fait venir, asked, chain (un autre choix de la demande qui joue), arrangement, chat ou background ; Words : les mots qui l'ont trouvé ; By : qui l'a
/// demandé ; Credits : les auteurs de la version ; Seconds : sa durée à son tempo ; Speed : ce tempo, en %. Id : la demande, 0 sinon ; Version :
/// l'arrangement, 0 sinon ; Bars : les mesures qu'on en jouera (`span`) ; First, Last : celles où l'on peut prévoir un changement, 0 : aucune ;
/// Lines : ceux qui l'attendent ; Curves, Sounds : ce que la version change d'elle-même ; Ready : l'atelier le propose.
type Piece =
    { Movement: string; Title: string; Composer: string; Why: string; Words: string; By: string; Credits: string list
      Seconds: float; Speed: int; Passages: Passage list
      Id: int; Version: int; Bars: string; First: int; Last: int; Lines: Change list
      Curves: Curve list; Sounds: OwnSound list; Ready: bool }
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

/// Les mesures de cette partie où un changement a encore de la musique devant lui, `margin` secondes.
let openBars (first: float, last: float) (margin: float) (starts: (int * float) list) =
    starts |> List.filter (fun (_, s) -> s >= first - 0.05 && s < last - margin)

/// Les lignes qui attendent un morceau vont à la première fois qu'il passe.
let withLines (linesOf: Piece -> Change list) (pieces: Piece seq) : Piece seq =
    let seen = System.Collections.Generic.HashSet<string>()
    pieces |> Seq.map (fun p -> if seen.Add p.Movement then { p with Lines = linesOf p } else { p with First = 0; Last = 0 })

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
