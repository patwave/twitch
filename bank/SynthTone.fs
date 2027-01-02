/// Réglages de son d'un synthé, en écarts autour de son preset : un petit nombre de gestes d'oreille au lieu des 157 paramètres de CA-72.
/// Le preset du catalogue ne change pas : on en écrit une copie réglée dans le dossier temporaire, que Pd lit comme n'importe quel preset.
/// Noms et plages des paramètres : CA-72 0.3.2, crates/ca72-plugin/src/params.rs et lfo.rs.
module SynthTone

open System
open System.IO
open System.Security.Cryptography
open System.Text
open System.Text.Json
open System.Text.Json.Nodes
open Instrumentation

/// Le synthé qu'on sait régler : "moog" (CA-72, une note à la fois), "wurlitzer" (OpenWurli 0.10.0) et ceux de bank/synths.toml,
/// polyphoniques ; "" : aucun. Tous viennent de nih-plug ou d'un dérivé : leurs presets s'écrivent pareil.
let private modeleDe (plugin: string) =
    match plugin with
    | "CA-72.vst3" -> "moog"
    | "openwurli.vst3" -> "wurlitzer"
    | _ -> SynthKnobs.duPlugin plugin |> Option.map (fun s -> s.Id) |> Option.orElse (Expert.ofPlugin plugin |> Option.map (fun s -> s.Id)) |> Option.defaultValue ""
let modele (r: RenduSfont) = modeleDe r.Vst
let supporte (r: RenduSfont) = modele r <> ""
/// Une seule note à la fois.
let monophonique (r: RenduSfont) = modele r = "moog"
/// Étendue du Wurlitzer (64 touches) : hors de là, il se tait.
let etendueDe (r: RenduSfont) = if modele r = "wurlitzer" then Some(33, 96) else None

let private borner a b (x: float) = max a (min b x)
let vitesseLfo (n: int) = 0.2 * 60.0 ** (float n / 100.0)   // 0,2 à 12 Hz
let rampeLfo (n: int) = 5.0 * (float n / 100.0) ** 2.0      // 0 à 5 s

/// Vélocité (0 à 1) à laquelle le son est celui du preset : au-dessous plus doux et plus sombre, au-dessus plus fort et plus brillant.
let private forceMoyenne = 0.6

/// Gain du bouton VOLUME (0 à 10) : potentiomètre logarithmique de 5 k sur une charge de 10 k (engine.rs, output_gain).
let private gainVolume (v: float) =
    let t = (81.0 ** (v / 10.0) - 1.0) / 80.0
    let bas = 5e3 * t * 10e3 / (5e3 * t + 10e3)
    bas / (5e3 * (1.0 - t) + bas)

/// Les quatre réglages du Wurlitzer (crates/openwurli-plugin/src/params.rs), en écarts autour du preset ; le trémolo s'y ajoute.
let private reglerWurlitzer (etat: JsonObject) (t: Tone) =
    let p = etat["params"].AsObject()
    let lire (nom: string) = (p[nom]).["f32"].GetValue<float>()
    let ecrire (nom: string) (v: float) = (p[nom]).["f32"] <- JsonValue.Create(borner 0.0 1.0 v)
    let autour v n = if n >= 0 then v + (1.0 - v) * float n / 100.0 else v * (1.0 + float n / 100.0)
    ecrire "volume" (max 0.25 (autour (lire "volume") t.Amp))   // plus bas, il se tait presque
    ecrire "speaker" (autour (lire "speaker") t.Speaker)
    ecrire "trem_depth" (autour (lire "trem_depth") t.Tremolo)
    (p["mlp"]).["bool"] <- JsonValue.Create((p["mlp"]).["bool"].GetValue<bool>() || t.Correction > 0)

/// Les réglages d'un synthé décrit (bank/synths.toml), en écarts autour du preset.
let private reglerDecrit (s: SynthKnobs.Synthe) (etat: JsonObject) (t: Tone) =
    let p = etat["params"].AsObject()
    for k in s.Knobs do
        match t.Knobs.TryFind k.Key with
        | Some n when n <> 0 ->
            for nom, _ in k.Params do
                if not k.Pick.IsEmpty then (p[nom]).["i32"] <- JsonValue.Create(min n k.Pick.Length - 1)
                else
                    let v, n = (p[nom]).["f32"].GetValue<float>(), float (if k.Invert then -n else n) / 100.0 * k.Reach
                    (p[nom]).["f32"] <- JsonValue.Create(borner 0.0 1.0 (if n > 0.0 then v + (1.0 - v) * n else v * (1.0 + n)))
        | _ -> ()

let private reglerMoog (etat: JsonObject) (t: Tone) =
    let p = etat["params"].AsObject()
    let lire (nom: string) = (p[nom]).["f32"].GetValue<float>()
    let ecrire (nom: string) (v: float) = (p[nom]).["f32"] <- JsonValue.Create v
    let choisir (nom: string) (v: string) = (p[nom]).["string"] <- JsonValue.Create v
    let basculer (nom: string) (v: bool) = (p[nom]).["bool"] <- JsonValue.Create v
    let part (n: int) = float n / 100.0

    ecrire "cutoff" (borner -5.0 5.0 (lire "cutoff" + (if t.Brightness > 0 then 3.0 else 2.0) * part t.Brightness))   // en octaves ; plus bas, on n'entend presque plus rien
    for nom in [ "loudness_attack"; "filter_attack" ] do
        let v = lire nom
        ecrire nom (if t.Attack >= 0 then borner 0.0 10.0 (v + 6.0 * part t.Attack) else v * (1.0 + part t.Attack))
    for nom in [ "loudness_decay"; "filter_decay" ] do ecrire nom (borner 0.0 10.0 (lire nom + 4.0 * part t.Length))
    let tenue = lire "loudness_sustain"
    ecrire "loudness_sustain" (if t.Length >= 0 then tenue + (10.0 - tenue) * 0.5 * part t.Length else tenue * (1.0 + part t.Length))
    // en partant du glissé du preset : quelques-uns en ont un, qu'on doit pouvoir réduire. Éteint par le bouton, pas par l'interrupteur, qui couperait la note
    let glisse = if ((p["glide_on"]).["bool"]).GetValue<bool>() then lire "glide" else 0.0
    if t.Glide > 0 then
        basculer "glide_on" true
        ecrire "glide" (glisse + (max 7.0 glisse - glisse) * part t.Glide)
    elif t.Glide < 0 then ecrire "glide" (glisse * (1.0 + part t.Glide))

    // branchements : source → boutons qu'elle bouge, avec leur profondeur (part de la course du bouton)
    let branches = (JsonNode.Parse((etat["fields"]).["lfo"].GetValue<string>())).AsObject()
    let sources = branches["sources"].AsArray()
    let source (nom: string) = sources |> Seq.tryFind (fun s -> s["source"].GetValue<string>() = nom)
    let brancher (nom: string) (cibles: (string * float) list) =
        source nom |> Option.iter (fun s -> sources.Remove s |> ignore)
        let vers = JsonArray()
        for cible, profondeur in cibles do vers.Add(JsonArray(JsonValue.Create cible, JsonValue.Create(Math.Round(profondeur, 5))))
        if cibles <> [] then
            let s = JsonObject()
            s["source"] <- JsonValue.Create nom
            s["to"] <- vers
            s["sharp"] <- JsonValue.Create false
            sources.Add s

    // un volume au bout de sa course ne monterait plus : on le baisse, et LEVEL rend exactement ce qu'il perd
    let degagerVolume () =
        let plein = lire "volume"
        if plein > 7.0 then
            ecrire "volume" 7.0
            ecrire "level" (borner -30.0 12.0 (lire "level" + 20.0 * log10 (gainVolume plein / gainVolume 7.0)))

    let nuances = part t.Dynamics
    match source "velocity" with
    | Some s ->
        // le preset a déjà les siennes : 50 les garde telles quelles
        let siennes = [ for c in s["to"].AsArray() -> c[0].GetValue<string>(), c[1].GetValue<float>() ]
        let voulues = [ for cible, profondeur in siennes -> cible, borner -1.0 1.0 (profondeur * nuances * 2.0) ]
        // le son d'une note de force moyenne ne bouge pas : le bouton reprend ce que la vélocité ne lui donne plus
        for (cible, avant), (_, apres) in List.zip siennes voulues do
            if avant <> apres && List.contains cible [ "cutoff"; "volume"; "filter_decay"; "loudness_decay" ] then
                let bas, haut = if cible = "cutoff" then -5.0, 5.0 else 0.0, 10.0
                ecrire cible (borner bas haut (lire cible + (avant - apres) * 10.0 * forceMoyenne))
        brancher "velocity" (voulues |> List.filter (fun (_, p) -> p <> 0.0))
    | None when t.Dynamics > 0 ->
        degagerVolume ()
        let volume = lire "volume"
        let parVolume, parFiltre = nuances * volume / 10.0, nuances * 0.4
        ecrire "volume" (volume - parVolume * 10.0 * forceMoyenne)
        ecrire "cutoff" (borner -5.0 5.0 (lire "cutoff" - parFiltre * 10.0 * forceMoyenne))
        brancher "velocity" [ "volume", parVolume; "cutoff", parFiltre ]
    | None -> ()

    if t.LfoDepth > 0 then
        // la profondeur du branchement est fixe et la force passe par LEVEL, un bouton : elle peut bouger sous une note tenue
        // un LFO dont le preset ne se sert pas ; tous pris : le dernier
        let n = [ 4; 3; 2; 1 ] |> List.tryFind (fun n -> (source (sprintf "lfo%d" n)).IsNone) |> Option.defaultValue 4
        let param s = sprintf "lfo%d_%s" n s
        choisir (param "waveform") "triangle"
        choisir (param "mode") "retrig"
        choisir (param "polarity") "bi"
        for nom, v in [ "on", true; "mono", true; "timed", false; "reverse", false ] do basculer (param nom) v
        ecrire (param "level") (100.0 * part t.LfoDepth ** 1.5)   // plus fin près de zéro
        ecrire (param "phase") 0.0
        ecrire (param "rate") (vitesseLfo t.LfoRate)
        ecrire (param "fade") (rampeLfo t.LfoRamp)
        if t.LfoTarget = "volume" then degagerVolume ()
        brancher (sprintf "lfo%d" n)
            [ match t.LfoTarget with
              | "brightness" -> "cutoff", 0.3
              | "volume" -> "volume", 0.4
              | _ -> "tune", 0.2 ]   // TUNE va de -2,5 à 2,5 demi-tons : un demi-ton au plus de chaque côté
    (etat["fields"]).["lfo"] <- JsonValue.Create(branches.ToJsonString())

let private regler (plugin: string) (etat: JsonObject) (t: Tone) =
    // d'abord le mode expert, qui change le preset ; puis les réglages simples, en écarts autour de lui
    Expert.apply plugin etat t.Expert
    match SynthKnobs.duPlugin plugin with
    | Some s -> reglerDecrit s etat t
    | None -> match modeleDe plugin with "wurlitzer" -> reglerWurlitzer etat t | "moog" -> reglerMoog etat t | _ -> ()

/// Une copie faite par une version précédente de ce code ne resservira pas.
let private versionDuCode = typeof<Tone>.Module.ModuleVersionId

let private lireEtat (octets: byte[]) =
    // offset de la liste des morceaux en 40 ; offset et taille du premier, l'état JSON, en 12 et 20 de la liste
    let liste = int (BitConverter.ToInt64(octets, 40))
    let debut, taille = int (BitConverter.ToInt64(octets, liste + 12)), int (BitConverter.ToInt64(octets, liste + 20))
    (JsonNode.Parse(Encoding.UTF8.GetString(octets, debut, taille))).AsObject()

let private octetsDe = System.Collections.Concurrent.ConcurrentDictionary<string * DateTime, byte[]>()
/// L'état de ce preset avec ces réglages.
let private etatRegle (plugin: string) (chemin: string) (tone: Tone option) =
    let etat = lireEtat (octetsDe.GetOrAdd((chemin, File.GetLastWriteTimeUtc chemin), fun _ -> File.ReadAllBytes chemin))
    regler plugin etat (defaultArg tone toneNeutre)
    etat

/// Ces réglages, prêts pour une courbe : le glissé et la vibration demandent un interrupteur ou un branchement, qui couperait la note s'il changeait
/// en route. Il est donc mis dès le départ, à une force qu'on n'entend pas.
let armer (plugin: string) (chemin: string) (courbes: Set<string>) (t: Tone) =
    if modeleDe plugin <> "moog" then t
    else
        let t = if courbes.Contains "lfoDepth" then { t with LfoDepth = max 1 t.LfoDepth } else t
        if not (courbes.Contains "glide") then t
        else
            let glisse = try ((etatRegle plugin chemin None).["params"].["glide_on"]).["bool"].GetValue<bool>() with _ -> false
            if glisse then t else { t with Glide = max 1 t.Glide }

/// Ce que le mode expert montre de ce preset : la valeur de chacun de ses réglages, et les noms qui lui sont propres.
let expertDe (plugin: string) (chemin: string) =
    let etat = lireEtat (octetsDe.GetOrAdd((chemin, File.GetLastWriteTimeUtc chemin), fun _ -> File.ReadAllBytes chemin))
    Map.map (fun _ s -> Expert.valueIn plugin etat s) (Expert.settingsOf plugin), Expert.namesIn etat

/// Boutons du Wurlitzer qu'on peut tourner sous une note : numéro du paramètre (OpenWurli 0.10.0). Ceux des autres synthés : bank/expert.tsv et synths.toml.
let private boutonsWurlitzer = Map.ofList [ "volume", 0; "trem_depth", 1; "speaker", 2 ]

/// Passe d'un réglage à l'autre par les seuls boutons (numéro, position), sans couper la note tenue. None : il faut relire le preset,
/// ce qui la coupe (branchement ou interrupteur changé).
/// Tout se calcule en mémoire : une courbe passe par ici à chaque pas, sans écrire de fichier.
let gestes (plugin: string) (chemin: string) (avant: Tone option) (apres: Tone option) : (int * float) list option =
    try
        let a, b = etatRegle plugin chemin avant, etatRegle plugin chemin apres
        if a["fields"].ToJsonString() <> b["fields"].ToJsonString() then None
        else
            let changes = [ for KeyValue(nom, v) in b["params"].AsObject() do if v.ToJsonString() <> (a["params"].[nom]).ToJsonString() then nom, v ]
            let experts = Expert.settingsOf plugin
            let simples =
                match SynthKnobs.duPlugin plugin with
                | Some s -> [ for k in s.Knobs do for nom, numero in k.Params -> nom, (numero, k.Pick.Length) ] |> Map.ofList
                | None when modeleDe plugin = "wurlitzer" -> boutonsWurlitzer |> Map.map (fun _ numero -> numero, 0)
                | None -> Map.empty
            let geste (nom: string, v: JsonNode) =
                match experts.TryFind nom, simples.TryFind nom with
                | Some s, _ -> Some(s.Number, Expert.position plugin s v)
                | None, Some(numero, 0) -> Some(numero, v["f32"].GetValue<float>())
                | None, Some(numero, positions) -> Some(numero, float (v["i32"].GetValue<int>()) / float (positions - 1))
                | None, None -> None
            let trouves = changes |> List.choose geste
            if trouves.Length = changes.Length then Some trouves else None
    with _ -> None

/// Ce que Pd doit savoir pour ouvrir le filtre sous une note : numéro du bouton, sa position dans ce preset réglé, et de combien il monte au plus.
/// À fond, deux octaves et demie.
let mouvement (plugin: string) (chemin: string) (t: Tone) : (int * float * float) option =
    try
        let cutoff = (Expert.settingsOf plugin)["cutoff"]
        Some(cutoff.Number, Expert.position plugin cutoff ((etatRegle plugin chemin (Some t)).["params"].["cutoff"]), 0.25 * float t.Movement / 100.0)
    with _ -> None

/// Contrôleur qui porte la forme de l'ouverture dans les notes jouées (pd/vst.pd le lit) ; l'ampleur est à part, pour pouvoir la changer en direct.
let controleurMouvement = 27uy

/// Le filtre s'ouvre pendant une note longue et se referme avant sa fin, comme un archet ou un souffle. Rien sous 0,6 s, tout à partir de 2 s ;
/// plus grand pour une note forte, et quand la suivante, liée ou presque, est plus forte (crescendo), moindre quand elle l'est moins.
let respirer (canaux: Set<int>) (f: Midi.Fichier) : Midi.Fichier =
    if canaux.IsEmpty then f else
    let secondes = Midi.secondes f.Division (Midi.carteTempo f)
    let doux a b x = (let u = max 0.0 (min 1.0 ((x - a) / (b - a))) in u * u * (3.0 - 2.0 * u))
    let pistes =
        f.Pistes |> List.map (fun p ->
            let ns = Midi.notes p |> fst |> List.filter (fun n -> canaux.Contains n.Canal)
            if ns.IsEmpty then p else
            let controles =
                [ for canal, notes in ns |> List.groupBy (fun n -> n.Canal) do
                    let poser tick v = { Midi.Tick = tick; Midi.Ev = Midi.Canal(0xB0 ||| canal, [| controleurMouvement; byte v |]) }
                    poser 0 0
                    let notes = notes |> List.sortBy (fun n -> n.Debut) |> Array.ofList
                    for i in 0 .. notes.Length - 1 do
                        let n = notes[i]
                        let suivante = if i + 1 < notes.Length then Some notes[i + 1] else None
                        // le Moog ne tient qu'une note : la suivante coupe celle-ci
                        let fin = match suivante with Some s when s.Debut > n.Debut -> min n.Fin s.Debut | _ -> n.Fin
                        let duree = secondes fin - secondes n.Debut
                        let elan =
                            match suivante with
                            | Some s when secondes s.Debut - secondes fin < 0.3 -> max 0.6 (min 1.4 (1.0 + float (s.Velocite - n.Velocite) / 40.0))
                            | _ -> 1.0
                        let ampleur = min 1.0 (doux 0.6 2.0 duree * (0.4 + 0.6 * float n.Velocite / 127.0) * elan)
                        if ampleur > 0.02 && fin > n.Debut then
                            let pas = max 2 (int (duree / 0.04))
                            let mutable avant = 0
                            for k in 1 .. pas do
                                // au plus haut un peu après le milieu
                                let v = int (round (127.0 * ampleur * sin (Math.PI * (float k / float pas) ** 1.3) ** 1.5))
                                if v <> avant || k = pas then
                                    avant <- v
                                    poser (n.Debut + int (float (fin - n.Debut - 1) * float k / float pas)) (if k = pas then 0 else v) ]
            { p with Evenements = p.Evenements @ controles |> List.sortBy (fun h -> h.Tick) })
    { f with Pistes = pistes }

/// Chemin de ce preset avec ces réglages (None : ceux du preset, avec les nuances par défaut). Un preset illisible est joué tel quel.
let preset (plugin: string) (chemin: string) (tone: Tone option) =
    let t = defaultArg tone toneNeutre
    try
        let octets = File.ReadAllBytes chemin
        let empreinte = Convert.ToHexString(SHA256.HashData(Array.append octets (Encoding.UTF8.GetBytes(sprintf "%O %A" versionDuCode t))))
        let dossier = Path.Combine(Path.GetTempPath(), "bank-tones")
        let sortie = Path.Combine(dossier, sprintf "%s-%s.vstpreset" (Path.GetFileNameWithoutExtension chemin) (empreinte.Substring(0, 16)))
        if not (File.Exists sortie) then
            let etat = lireEtat octets
            regler plugin etat t
            let texte = etat.ToJsonString(JsonSerializerOptions(Encoder = Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping))
            let donnees = Encoding.UTF8.GetBytes texte
            Directory.CreateDirectory dossier |> ignore
            let brouillon = sortie + "." + Guid.NewGuid().ToString "N"
            (use w = new BinaryWriter(File.Create brouillon)
             w.Write octets[0..39]
             w.Write(int64 (48 + donnees.Length))
             w.Write donnees
             w.Write(Encoding.ASCII.GetBytes "List")
             w.Write 1
             w.Write(Encoding.ASCII.GetBytes "Comp")
             w.Write 48L
             w.Write(int64 donnees.Length))
            File.Move(brouillon, sortie, true)
        sortie
    with e ->
        eprintfn "   %s: settings not applied: %s" (Path.GetFileName chemin) e.Message
        chemin
