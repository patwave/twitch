/// !change : un instrument remplacé par un autre dans les morceaux à venir, choisi dans le chat. Ici, ce qu'on peut remplacer, par quoi, et
/// ce que cela donne pour un morceau (voix → son). Rien n'est écrit dans la banque ; un arrangement garde les sons de son auteur.
module TwitchOsc.Swaps

open System
open Instrumentation

/// Un son proposé : son nom pour les spectateurs, et sa clé dans instrumentation.toml.
type Choice = { Name: string; Sound: string }

/// Un instrument des partitions. Of : « du violon » ; Words : ses noms, au singulier et sans accents.
type Instrument = { Id: string; Name: string; Of: string; Words: string list; Choices: Choice list }

let private c name sound = { Name = name; Sound = sound }

let private machine = c "machine à cordes" "ensemble-strings"
let private choeur = c "chœur" "ensemble-choir"
let private orgue = c "orgue" "organ-flutes"
let private hammond = c "orgue Hammond" "hammond-soft"
let private moog = c "Moog" "moog-lead"
let private violon = c "violon" "solo-violin-vsco-varied"
let private violoncelle = c "violoncelle" "cello-section"
let private flute = c "flûte" "flute"
let private hautbois = c "hautbois" "oboe"
let private clarinette = c "clarinette" "clarinet"
let private cor = c "cor" "french-horn"
let private electrique = c "piano électrique" "wurlitzer"
let private clavecin = c "clavecin" "keys-harpsichord"

let private violons =
    [ machine; c "violons synthé" "ensemble-violins"; c "cordes analogiques" "analog-strings"; moog; orgue; choeur; clavecin; flute ]

/// « violon solo » avant « violon » : le premier qui convient l'emporte.
let instruments =
    [ { Id = "solo-violin"; Name = "violon solo"; Of = "du violon solo"; Words = [ "violon solo"; "violon principal" ]; Choices = violons }
      { Id = "violin"; Name = "violon"; Of = "du violon"; Words = [ "violon" ]; Choices = violons }
      { Id = "viola"; Name = "alto"; Of = "de l'alto"; Words = [ "alto" ]
        Choices = [ machine; c "cordes analogiques" "analog-strings"; moog; orgue; choeur; clavecin; clarinette; cor ] }
      { Id = "cello"; Name = "violoncelle"; Of = "du violoncelle"; Words = [ "violoncelle" ]
        Choices = [ machine; c "cordes graves synthé" "ensemble-low"; c "Moog" "moog-bass"; orgue; hammond; clavecin; c "basson" "bassoon" ] }
      { Id = "double-bass"; Name = "contrebasse"; Of = "de la contrebasse"; Words = [ "contrebasse" ]
        Choices = [ c "cordes graves synthé" "ensemble-low"; c "Moog" "moog-bass"; c "basse analogique" "analog-bass"; c "pédale d'orgue" "organ-pedal"; clavecin ] }
      { Id = "piano"; Name = "piano"; Of = "du piano"; Words = [ "piano" ]
        Choices =
          [ c "grand piano" "keys-grand"; c "piano droit" "keys-upright"; c "piano feutré" "keys-felt"; c "piano de saloon" "keys-saloon"
            c "pianoforte ancien" "keys-fortepiano"; c "piano carré" "keys-square"; electrique
            clavecin; c "deux clavecins" "keys-harpsichords"; c "clavicorde" "keys-clavichord"; c "harpe" "keys-harp"; c "cymbalum" "keys-cimbalom"
            c "célesta" "keys-celesta"
            c "orgue doux" "organ-flutes"; c "orgue principal" "organ-principal"; c "grand orgue" "organ-plenum"; c "orgue cromorne" "organ-cromorne"
            c "orgue hautbois" "organ-oboe"; c "pédale d'orgue" "organ-pedal"
            c "Hammond doux" "hammond-soft"; c "Hammond jazz" "hammond-jazz"; c "Hammond rond" "hammond-full"; c "Hammond gospel" "hammond-gospel"
            c "Hammond rock" "hammond-rock"; c "Hammond théâtre" "hammond-theatre"; c "Hammond sixties" "hammond-combo"; c "Hammond à fond" "hammond-everything"
            c "clavier analogique" "analog-keys"; c "clavinet" "analog-clav"; c "synthé pincé" "analog-pluck" ] }
      { Id = "flute"; Name = "flûte"; Of = "de la flûte"; Words = [ "flute" ]; Choices = [ violon; hautbois; clarinette; moog; orgue; choeur; clavecin ] }
      { Id = "oboe"; Name = "hautbois"; Of = "du hautbois"; Words = [ "hautbois" ]; Choices = [ violon; flute; clarinette; moog; orgue; choeur; clavecin ] }
      { Id = "clarinet"; Name = "clarinette"; Of = "de la clarinette"; Words = [ "clarinette" ]; Choices = [ violon; flute; hautbois; orgue; choeur; clavecin ] }
      { Id = "bassoon"; Name = "basson"; Of = "du basson"; Words = [ "basson" ]; Choices = [ violoncelle; orgue; hammond; clavecin ] }
      { Id = "horn"; Name = "cor"; Of = "du cor"; Words = [ "cor" ]
        Choices = [ violoncelle; c "cors synthé" "analog-horns"; c "cuivres synthé" "ensemble-brass"; c "Moog" "moog-lead"; orgue; choeur ] }
      { Id = "trumpet"; Name = "trompette"; Of = "de la trompette"; Words = [ "trompette" ]
        Choices = [ hautbois; c "cuivres analogiques" "analog-brass"; c "cuivres synthé" "ensemble-brass"; orgue; clavecin ] } ]

/// Mots d'un texte : minuscules, sans accents, au singulier ; « œ » en « oe ».
let words (s: string) =
    let nu =
        s.Normalize(Text.NormalizationForm.FormD)
        |> String.filter (fun c -> Globalization.CharUnicodeInfo.GetUnicodeCategory c <> Globalization.UnicodeCategory.NonSpacingMark)
    nu.ToLowerInvariant().Replace("œ", "oe")
    |> String.map (fun c -> if Char.IsLetterOrDigit c then c else ' ')
    |> _.Split(' ', StringSplitOptions.RemoveEmptyEntries)
    |> List.ofArray
    |> List.map (fun w -> if w.Length > 3 && w <> "hautbois" then w.TrimEnd 's' else w)

let private contient (texte: string list) (nom: string) =
    let cherche = words nom
    texte |> List.windowed cherche.Length |> List.contains cherche

/// L'instrument d'une voix, d'après le nom que lui donne le morceau : « chant (joué au hautbois) » est un hautbois.
let ofVoice (v: Voix) =
    let nom = words v.Nom
    let nom = match nom |> List.tryFindIndex (fun w -> w = "joue" || w = "jouee") with Some i -> List.skip i nom | None -> nom
    let nom = if v.Solo.IsSome && nom |> List.contains "violon" then [ "violon"; "solo" ] else nom
    instruments |> List.tryFind (fun i -> i.Words |> List.exists (contient nom))

/// Ce qu'on demande : l'instrument, puis le son.
type Request =
    | Unknown                                  // pas d'instrument reconnu
    | Everything                               // « normal » : tout comme avant
    | Options of Instrument                    // l'instrument seul : que propose-t-on ?
    | Restore of Instrument
    | Swap of Instrument * Choice
    | NoSuchChoice of Instrument

let private liaisons = set [ "par"; "en"; "le"; "la"; "l"; "un"; "une"; "de"; "du"; "des"; "d"; "les"; "avec"; "au"; "a" ]

let read (args: string) =
    let mots = words args |> List.filter (liaisons.Contains >> not)
    let retour = [ "normal"; "normale"; "normaux" ]
    let debut = instruments |> List.collect (fun i -> i.Words |> List.map (fun w -> i, words w)) |> List.tryFind (fun (_, w) -> mots.Length >= w.Length && List.take w.Length mots = w)
    match debut with
    | None when mots |> List.exists (fun m -> List.contains m retour) -> Everything
    | None -> Unknown
    | Some(i, w) ->
        match List.skip w.Length mots with
        | [] -> Options i
        | m :: _ when List.contains m retour -> Restore i
        | m :: _ when fst (Int32.TryParse m) ->
            let n = Int32.Parse m
            if n >= 1 && n <= i.Choices.Length then Swap(i, i.Choices[n - 1]) else NoSuchChoice i
        | reste ->
            // le nom entier d'abord (« orgue » n'est pas « orgue Hammond »), sinon le premier qui a ces mots
            let nom (x: Choice) = words x.Name |> List.filter (liaisons.Contains >> not)
            i.Choices |> List.tryFind (fun x -> nom x = reste)
            |> Option.orElse (i.Choices |> List.tryFind (fun x -> reste |> List.forall (fun m -> List.contains m (nom x))))
            |> function Some x -> Swap(i, x) | None -> NoSuchChoice i

/// Un son peut-il jouer ces notes : toutes dans son étendue, et une à la fois s'il ne sait pas faire d'accord ?
let canPlay (racine: string) (r: RenduSfont) (notes: Midi.Note list) =
    let dedans =
        match (if r.Sfz = "" then SynthTone.etendueDe r else etendue racine r) with
        | Some(bas, haut) -> notes |> List.forall (fun n -> n.Hauteur >= bas && n.Hauteur <= haut)
        | None -> true
    dedans && (not (SynthTone.monophonique r) || Midi.monophonique notes)

/// Les sons à changer dans ce fichier joué (voix → son). `chosen` : instrument → son. Une voix que le son ne sait pas jouer garde le sien,
/// et les deux mains d'un piano changent ensemble ou pas du tout.
let forPiece (racine: string) (chosen: Map<string, string>) (fichier: string) : Map<string, string> =
    if chosen.IsEmpty then Map.empty
    else
        let catalogue = lireCatalogue racine
        let notes = (Midi.lire fichier).Pistes |> List.map (fun p -> p.Nom, fst (Midi.notes p)) |> Map.ofList
        let voix = voixPour racine fichier |> List.map (fun v -> v, ofVoice v)
        let joue (v: Voix) r = canPlay racine r (notes.TryFind v.Piste |> Option.defaultValue [])
        let possible (v: Voix) (i: Instrument option) r =
            if i |> Option.exists (fun i -> i.Id = "piano") then voix |> List.forall (fun (x, j) -> j <> i || joue x r) else joue v r
        Map.ofList
            [ for v, i in voix do
                let son =
                    i |> Option.bind (fun i ->
                        // le soliste suit les autres violons tant qu'on ne l'a pas changé lui-même
                        chosen.TryFind i.Id |> Option.orElse (if i.Id = "solo-violin" then chosen.TryFind "violin" else None))
                match son |> Option.bind (fun s -> catalogue.TryFind s |> Option.map (fun r -> s, r)) with
                | Some(s, r) when s <> v.Son && possible v i r -> nomVoix v, s
                | _ -> () ]

/// Les instruments d'un morceau, et parmi leurs choix ceux qui y changeraient quelque chose.
let choicesFor (racine: string) (fichier: string) : (Instrument * Choice list) list =
    let siens = voixPour racine fichier |> List.choose ofVoice |> List.map (fun i -> i.Id) |> set
    instruments
    |> List.filter (fun i -> siens.Contains i.Id)
    |> List.map (fun i -> i, i.Choices |> List.filter (fun c -> not (forPiece racine (Map.ofList [ i.Id, c.Sound ]) fichier).IsEmpty))
    |> List.filter (fun (_, l) -> not l.IsEmpty)

/// Les sons d'un arrangement que le chat a le droit de changer (!open) : `base'` ceux de son auteur, `chosen` ce que le chat a choisi, instrument →
/// son, None pour le son d'origine du morceau. Une voix que le son choisi ne sait pas jouer garde le sien.
let forOpen (racine: string) (chosen: Map<string, string option>) (base': Map<string, string>) (fichier: string) : Map<string, string> =
    let joues = forPiece racine (chosen |> Map.toList |> List.choose (fun (i, s) -> s |> Option.map (fun s -> i, s)) |> Map.ofList) fichier
    (base', voixPour racine fichier)
    ||> List.fold (fun sons v ->
        let nom = nomVoix v
        let choix =
            ofVoice v |> Option.bind (fun i ->
                chosen.TryFind i.Id |> Option.orElse (if i.Id = "solo-violin" then chosen.TryFind "violin" else None))
        match choix with
        | None -> sons
        | Some None -> sons.Remove nom
        | Some(Some s) when s = v.Son -> sons.Remove nom
        | Some(Some s) when joues.TryFind nom = Some s -> sons.Add(nom, s)
        | Some(Some _) -> sons)

/// Les instruments d'un morceau, par leur nom pour les spectateurs.
let ofPiece (racine: string) (fichier: string) =
    let siens = voixPour racine fichier |> List.choose ofVoice |> List.map (fun i -> i.Id) |> set
    instruments |> List.filter (fun i -> siens.Contains i.Id) |> List.map (fun i -> i.Name)
