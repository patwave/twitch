/// Les étapes de la chaîne, leurs entrées et leurs sorties, et leur exécution par les scripts F#.
///   construire (par œuvre)    : source + corrections (+ score.patch) → MIDI de partition + événements
///   interpreter (par mouvement) : MIDI + événements + interpretation.toml + descriptif → .played.mid
module Banque.Etapes

open System
open System.Diagnostics
open System.IO
open Banque.Lieux

let lancer (arguments: string list) =
    let psi = ProcessStartInfo("dotnet")
    "fsi" :: arguments |> List.iter psi.ArgumentList.Add
    use p = Process.Start psi
    p.WaitForExit()
    p.ExitCode

// ── Entrées et sorties ──────────────────────────────────────────────────────────────────────────

let entreesConstruire (racine: string) (o: Oeuvre) =
    [ yield! Directory.GetFiles(Path.Combine(o.Dossier, "source"))
      yield Path.Combine(o.Dossier, "corrections.patch")
      yield Path.Combine(o.Dossier, "build.json")
      let r = Path.Combine(o.Dossier, "edits.json")
      if File.Exists r then yield r
      let p = Path.Combine(o.Dossier, "score.patch")
      if File.Exists p then yield p
      yield Path.Combine(racine, "bank.json")
      for s in [ "build.fsx"; "events.ly"; "lyscan.fsx"; "midicmp.fsx"; "lilypond.sb" ] -> script s ]

let sortiesConstruire (o: Oeuvre) =
    mouvements o |> List.collect (fun m -> [ m; evenements m ])

let entreesInterpreter (racine: string) (mid: string) =
    [ yield mid; yield evenements mid; yield descriptif mid; yield Path.Combine(racine, "interpretation.toml")
      for s in [ "Interpret.fs"; "Tempo.fs"; "Dynamics.fs"; "Phrase.fs"; "Ornaments.fs"; "Pedal.fs"
                 "Midi.fs"; "Interpretation.fs" ] -> script s ]

let cleInterpreter (mid: string) = "interpret/" + Path.GetFileNameWithoutExtension mid

// ── États ───────────────────────────────────────────────────────────────────────────────────────

let etatConstruire racine (o: Oeuvre) traces =
    Empreintes.etat traces "build" (entreesConstruire racine o) (sortiesConstruire o)

let etatInterpreter racine mid traces =
    Empreintes.etat traces (cleInterpreter mid) (entreesInterpreter racine mid) [ joue mid ]

// ── Exécution ───────────────────────────────────────────────────────────────────────────────────

/// Reconstruit une œuvre (MIDI et événements écrits dans la banque) et note ses empreintes.
let construire racine (o: Oeuvre) =
    let code = lancer [ script "build.fsx"; o.Dossier; "--write" ]
    if code <> 0 then failwithf "%s: build failed" o.Nom
    Empreintes.lire o.Dossier
    |> fun t -> Empreintes.tracer t "build" (entreesConstruire racine o) (sortiesConstruire o)
    |> Empreintes.ecrire o.Dossier

/// Interprète un mouvement et note ses empreintes.
let interpreter racine (o: Oeuvre) (mid: string) =
    // dans le processus de la CLI (Interpret.fs compilé) : plus de dotnet fsi par étape
    try Interpret.run [| mid |]
    with e -> failwithf "%s: interpretation failed: %s" (Path.GetFileName mid) e.Message
    // tempo_scale lu au moment où la version jouée est faite, noté avec ses empreintes (voir bank play)
    let echelle = try Instrumentation.lireEchelleTempo mid with _ -> 1.0
    Empreintes.lire o.Dossier
    |> fun t -> Empreintes.tracer t (cleInterpreter mid) (entreesInterpreter racine mid) [ joue mid ]
    |> fun t -> t.Add(cleInterpreter mid, { t[cleInterpreter mid] with Echelle = Some echelle })
    |> Empreintes.ecrire o.Dossier

/// tempo_scale avec lequel la version jouée de `mid` a été faite : celui noté à l'interprétation, tant que la
/// version jouée n'a pas été touchée depuis ; pour une version faite avant cette note, celui du descriptif si
/// elle est à jour ; sinon inconnu (None).
let echelleJouee racine (mid: string) =
    let traces = Empreintes.lire (Path.GetDirectoryName mid)
    match traces.TryFind(cleInterpreter mid) with
    | None -> None
    | Some t ->
        let intacte = t.Sorties.TryFind(Path.GetFileName(joue mid)) = Some(Empreintes.fichier (joue mid))
        match t.Echelle with
        | Some x when intacte -> Some x
        | None when etatInterpreter racine mid traces = Empreintes.AJour -> Some(try Instrumentation.lireEchelleTempo mid with _ -> 1.0)
        | _ -> None

// ── Durée d'un MIDI (carte de tempo comprise) ───────────────────────────────────────────────────

let duree (chemin: string) =
    let b = File.ReadAllBytes chemin
    let be32 i = (int b[i] <<< 24) ||| (int b[i + 1] <<< 16) ||| (int b[i + 2] <<< 8) ||| int b[i + 3]
    let rec vlq i acc = let v = acc * 128 + int (b[i] &&& 0x7Fuy) in if b[i] &&& 0x80uy = 0uy then v, i + 1 else vlq (i + 1) v
    let div = (int b[12] <<< 8) ||| int b[13]
    let tempos = Collections.Generic.List<int * int>()
    let mutable dernier = 0
    let mutable p = 8 + be32 4
    while p < b.Length do
        let fin = p + 8 + be32 (p + 4)
        let mutable i = p + 8
        let mutable t = 0
        let mutable st = 0
        while i < fin do
            let d, j = vlq i 0
            t <- t + d
            i <- j
            let s = int b[i]
            if s = 0xFF then
                let l, k = vlq (i + 2) 0
                if b[i + 1] = 0x51uy then tempos.Add((t, (int b[k] <<< 16) ||| (int b[k + 1] <<< 8) ||| int b[k + 2]))
                i <- k + l
            elif s = 0xF0 || s = 0xF7 then
                let l, k = vlq (i + 1) 0
                i <- k + l
            else
                let s2, k = if s >= 0x80 then s, i + 1 else st, i
                st <- s2
                let ty = s2 &&& 0xF0
                i <- k + (if ty = 0xC0 || ty = 0xD0 then 1 else 2)
                dernier <- max dernier t
        p <- fin
    let carte = tempos |> Seq.sortBy fst |> List.ofSeq
    let carte = if carte |> List.exists (fun (t, _) -> t = 0) then carte else (0, 500_000) :: carte
    let rec go acc (t0, us) reste =
        match reste with
        | (t1, us1) :: suite when t1 <= dernier -> go (acc + float (t1 - t0) * float us) (t1, us1) suite
        | _ -> acc + float (dernier - t0) * float us
    go 0.0 carte.Head carte.Tail / 1e6 / float div

let formatDuree (s: float) =
    let s = int (round s)
    if s >= 3600 then sprintf "%d h %02d min" (s / 3600) (s % 3600 / 60) else sprintf "%d min %02d s" (s / 60) (s % 60)
