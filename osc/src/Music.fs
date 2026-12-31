/// Serveur de musique : joue la banque par Pd avec le moteur de bank play (bank/lib/Player.fs), piloté par
/// l'API HTTP (et le dock d'OBS, wwwroot/music.html). Une seule lecture à la fois, dans son propre fil ; les
/// commandes (pause, suivant, arrêt, volume) passent par une file que le lecteur lit toutes les 100 ms.
/// La partition est servie par la vue de bank play (View.fs) sur SCORE_PORT, sans ouvrir de navigateur.
module TwitchOsc.Music

open System
open System.Collections.Concurrent
open System.IO
open System.Threading
open Banque
open TwitchOsc.Config

/// Un mouvement de la banque, numéroté comme par bank list.
type Movement =
    { Number: int
      File: string   // fichier de partition, sans dossier : le nom du mouvement pour Voices et ChooseSound
      Work: string
      Title: string
      Composer: string
      Group: string   // l'œuvre, pour l'arborescence ; "" : un seul morceau
      Short: string   // titre sans le nom de l'œuvre
      Duration: float
      Status: string   // validated, to-validate
      Played: bool }   // une version interprétée existe

/// Ce que montre le dock.
type State =
    { Playing: bool
      Movement: string   // fichier joué, "" à l'arrêt
      Title: string
      Composer: string   // compositeur du mouvement joué (descriptif), "" s'il manque
      Rank: int
      Total: int
      Bar: int
      Paused: bool
      Volume: int
      /// Tempo de la lecture, en % de celui du morceau : pour écouter ou s'entraîner, jamais enregistré
      Speed: int
      /// Thème de la présentation (wwwroot/stage.html) : dark ou light
      Theme: string
      /// Les auteurs peuvent régler leur arrangement pendant qu'il passe ; et celui qui le fait en ce moment ("" : personne)
      LiveTuning: bool
      LiveAuthor: string
      Error: string
      Background: bool
      /// Fondu en cours : le suivant se charge, ou le précédent résonne encore. Play et Next sont ignorés.
      Mixing: bool
      /// Arrangement entendu (0 : le morceau de la banque) et sa signature courte (Arrangements.fs)
      Arrangement: int
      Signature: string
      /// Passage du descriptif où l'on est (son rang, à partir de 1) ; 0 : aucun
      Passage: int
      /// Un seul passage se joue : ses mesures (« 76-81 ») ; "" : tout le morceau
      Bars: string
      /// Passage en boucle : son mouvement (fichier de partition) et son rang ; "" et 0 : aucun
      LoopMovement: string
      LoopRank: int
      /// Une seule voix à entendre : son mouvement (fichier de partition) et son nom ; "" : toutes. Pour l'écoute, jamais enregistré
      SoloMovement: string
      SoloVoice: string
      /// Temps (s) : où l'on en est au moment de cet état, et ce qui se joue en tout (le morceau, ou le passage seul)
      Position: float
      Duration: float
      /// Croît à chaque changement des arrangements ou de la playlist : le dock les relit
      Arrangements: int64 }

let themes = [ "dark"; "light" ]

/// Un arrangement, pour le dock.
type ArrangementView =
    { Id: int
      Movement: string
      Title: string
      Signature: string
      Credits: string list
      Authors: string list
      From: int
      Changes: Arrangements.Change list
      Keywords: string list
      Created: DateTime
      Plays: int
      /// Tempo gardé avec lui, en %
      Speed: int
      Queued: bool }

/// Intentions de jeu d'une voix (`play` du descriptif), en % de la note, telles que le son choisi les joue sans réglage ; leurs limites en ms.
type Playing = { SlurOnset: int; SlurGap: int; RepeatGap: int; RiseMs: int; FallMs: int; Max: int }

/// Une voix d'un mouvement, pour choisir son son dans le dock. Lowest / Highest : ses notes extrêmes.
type Voice =
    { Voice: string    // sa piste, <piste>/solo, ou l'une d'elles suivie de @<mesures> pour un passage réglé à part
      Of: string       // passage réglé à part : la voix d'où viennent ses notes ; "" sinon
      Bars: string     // et ses mesures
      Passages: string list   // ceux du morceau où elle a des notes, donc qu'on peut régler à part
      Removable: bool  // passage ajouté par cette version (pas écrit dans le morceau) : on peut le retirer
      Name: string
      Family: string
      Sound: string    // celui du descriptif
      Playing: string  // celui qu'on entend ; "" si le mouvement ne joue pas
      Chosen: string   // celui de la version montrée ; "" : celui du descriptif
      Mix: Instrumentation.Dosage     // celui de la version montrée, en écarts
      Heard: Instrumentation.Dosage   // celui qu'on entend ; neutre si le mouvement ne joue pas
      Bottom: int      // le plus petit et le plus grand écart de niveau possibles (dB) : la plage fixe du curseur, moins Kept
      Top: int
      Kept: int        // morceau pas encore validé : ce que le descriptif a déjà gardé, en dB par rapport au son (0 sinon)
      Balance: int     // niveau de départ de la voix, en dB par rapport à son son, que le morceau soit validé ou non
      Reverb: int      // envoi vers la salle (0-127) et place (-100 à 100) d'origine
      Pan: int
      Synth: string    // le synthé dont on sait régler le son (SynthTone.modele) ; "" : aucun
      Tone: Instrumentation.Tone option   // les réglages que le morceau garde pour ce son ; None : ceux du preset
      Play: Playing option   // None : cette voix, ou ce son, n'a pas d'intentions à régler
      Mono: bool       // une seule note à la fois : un synthé monophonique peut la jouer
      Lowest: int
      Highest: int }

/// Une voix d'une orchestration copiée : son instrument, son son, et ses réglages entiers (pas des écarts).
type VoixCopiee = { Instrument: string; Sound: string; Mix: Instrumentation.Dosage }

/// L'instrument d'une voix, pour la retrouver dans un autre mouvement : sans accents, ni pluriel, ni parenthèse (« cors (en ré) », « Violon I »).
let instrumentDe (v: Voice) =
    let nom = Text.RegularExpressions.Regex.Replace(v.Name.Normalize Text.NormalizationForm.FormD, @"\p{Mn}|\([^)]*\)", "").ToLowerInvariant()
    let mots = nom.Split(' ', StringSplitOptions.RemoveEmptyEntries) |> Array.map (fun m -> if m.Length > 3 then m.TrimEnd 's' else m)
    String.Join(' ', mots) + (if v.Voice.EndsWith "/solo" then " solo" else "")

/// Les réglages entiers d'une voix dans la version montrée, et non ses écarts avec le morceau.
let reglagesEntiers (v: Voice) : Instrumentation.Dosage =
    { Level = v.Balance + v.Mix.Level; Reverb = v.Reverb + v.Mix.Reverb; Pan = v.Pan + v.Mix.Pan
      SlurOnset = v.Play |> Option.map (fun p -> defaultArg v.Mix.SlurOnset p.SlurOnset)
      SlurGap = v.Play |> Option.map (fun p -> defaultArg v.Mix.SlurGap p.SlurGap)
      RepeatGap = v.Play |> Option.map (fun p -> defaultArg v.Mix.RepeatGap p.RepeatGap)
      Tone = v.Mix.Tone |> Option.orElse v.Tone |> Option.orElse (Some Instrumentation.toneNeutre) }

/// Un mixage ramené à ce que la voix peut faire ; une valeur égale à celle du morceau ou du son n'est plus un changement.
let dosagePossible (v: Voice) (dosage: Instrumentation.Dosage) : Instrumentation.Dosage =
    let borner a b x = max a (min b x)
    { Level = borner v.Bottom v.Top dosage.Level
      Reverb = borner 0 127 (v.Reverb + dosage.Reverb) - v.Reverb
      Pan = borner -100 100 (v.Pan + dosage.Pan) - v.Pan
      SlurOnset = v.Play |> Option.bind (fun p -> dosage.SlurOnset |> Option.map (borner 0 p.Max) |> Option.filter ((<>) p.SlurOnset))
      SlurGap = v.Play |> Option.bind (fun p -> dosage.SlurGap |> Option.map (borner 0 p.Max) |> Option.filter ((<>) p.SlurGap))
      RepeatGap = v.Play |> Option.bind (fun p -> dosage.RepeatGap |> Option.map (borner 0 p.Max) |> Option.filter ((<>) p.RepeatGap))
      Tone = (if v.Synth <> "" then dosage.Tone |> Option.bind (Instrumentation.toneContre v.Tone) else None) }

/// Un passage du descriptif : ses mesures (celles de la partition gravée), ce qu'il raconte.
type PassageView = { Rank: int; Mark: string; First: int; Last: int; Tags: string list; Intent: string; Verse: string; Translation: string }

/// Un passage trouvé par ses mots, avec les mesures qui se joueraient (prolongé s'il est trop court).
type FoundView = { Movement: string; Title: string; Rank: int; Bars: string; Seconds: float; Intent: string; Tags: string list }

/// Demande en attente : un passage seul (Bars « 76-81 »), un passage puis la suite du morceau (« 76- »), un morceau entier (Bars vide)
/// ou un arrangement. Elle passe entre deux mouvements, avant la playlist des arrangements. Words : les mots qui l'ont trouvée ;
/// Then : les autres choix, qui s'enchaînent ensuite jusqu'à une autre demande.
type Asked =
    { Id: int; Movement: string; Title: string; Rank: int; Bars: string; Label: string; By: string; Arrangement: int; Words: string; Then: Asked list; At: DateTime }

/// Un son du catalogue. Kind et Group le rangent dans le dock : les synthés par synthé et catégorie, les sons échantillonnés (sfz, soundfont,
/// piano Ravel) par famille. Mono : une seule note à la fois (le Moog). Synth : celui dont on sait régler le son, "" sinon. Lowest / Highest : son étendue (-1 : inconnue) ; hors de là, une note est muette.
type Sound = { Sound: string; Family: string; Kind: string; Group: string; Tags: string list; Mono: bool; Synth: string; Lowest: int; Highest: int }

/// Un arrangement est à ce compte s'il l'a envoyé ; ceux du dock (sans compte) sont à la chaîne. La signature n'entre pas en compte :
/// au dock, c'est un texte libre.
/// Ce qu'un auteur fait entendre de son arrangement en le réglant en direct ; Depart : pendant quelle lecture.
type private Direct = { Mix: Map<string, Instrumentation.Dosage>; Speed: int; Depart: int64; At: DateTime }

/// Les réglages venus de la page, ramenés à ce que la voix peut faire.
let private dosageBorne (v: Instrumentation.Voix) (d: Instrumentation.Dosage) : Instrumentation.Dosage =
    let borner a b x = max a (min b x)
    { Level = borner Instrumentation.ecartMin (Instrumentation.niveauPossible v) d.Level
      Reverb = borner 0 127 (v.Rendu.Salle + borner -127 127 d.Reverb) - v.Rendu.Salle
      Pan = borner -100 100 (v.Place + borner -200 200 d.Pan) - v.Place
      SlurOnset = None; SlurGap = None; RepeatGap = None
      // un synthé seulement : ailleurs, ces réglages ne voudraient rien dire
      Tone = (if SynthTone.supporte v.Rendu then d.Tone |> Option.bind (Instrumentation.toneContre v.Tone) else None) }

let private estASoi (compte: string) (chaine: bool) (a: Arrangements.Arrangement) =
    compte <> "" && not (Arrangements.estEssai a.Id) && (a.Owner = compte || chaine && a.Owner = "")

/// Ordre de la musique de fond : les œuvres au hasard, chacune avec ses mouvements à la suite et dans l'ordre.
/// Les œuvres jouées le plus récemment (au plus la moitié) passent à la fin, pour ne pas revenir aussitôt quand la
/// musique de fond reprend après une demande. `oeuvre` : à quelle œuvre appartient un mouvement ; `dernier` : rang
/// de sa dernière lecture, 0 s'il n'a pas été joué.
let melanger (hasard: Random) (oeuvre: 'a -> string) (dernier: 'a -> int64) (mouvements: 'a list) : 'a list =
    let oeuvres = mouvements |> List.groupBy oeuvre |> List.map snd
    let lecture ms = ms |> List.map dernier |> List.max
    let recentes, autres =
        oeuvres
        |> List.sortByDescending lecture
        |> List.indexed
        |> List.partition (fun (i, ms) -> lecture ms > 0L && i < oeuvres.Length / 2)
    let battre l = l |> List.map snd |> Array.ofList |> (fun a -> hasard.Shuffle a; List.ofArray a)
    battre autres @ battre recentes |> List.concat

type Service(config: Config, racine: string, applause: Applause.Service, radio: Radio.Service, pieces: Pieces.Service) =
    let hub = Session.Hub(config, racine)
    do
        radio.Follow((fun file volume at -> hub.Cue("voice", file, 0, volume, at)), fun () -> hub.Hush "voice")
        applause.Follow((fun people volume at -> hub.Cue("applause", "", people, volume, at)), fun () -> hub.Hush "applause")
    let commandes = ConcurrentQueue<Player.Commande>()
    let verrou = obj ()
    let mutable lecture: Thread option = None
    let mutable titres: Map<string, string * string> = Map.empty   // fichier joué → (titre, compositeur)
    // rang de la dernière lecture de chaque fichier joué, pour l'ordre de la musique de fond
    let lectures = ConcurrentDictionary<string, int64>()
    let mutable nbLectures = 0L
    let mutable volume = 85
    let fichierTheme = Path.Combine(config.StateDir, "theme")
    /// Présent : les auteurs ne règlent pas leur arrangement en direct.
    let fichierDirectBloque = Path.Combine(config.StateDir, "live-tuning-off")
    let themeGarde = try (match (File.ReadAllText fichierTheme).Trim() with t when List.contains t themes -> t | _ -> "dark") with _ -> "dark"
    let mutable arretDemande = false   // arrêt voulu : une boucle ne repart pas
    let mutable enBoucle = false
    let mutable suite: string list = []   // partitions de la passe en cours, pour l'état partagé
    let mutable etat =
        { Playing = false; Movement = ""; Title = ""; Composer = ""; Rank = 0; Total = 0; LoopMovement = ""; LoopRank = 0; SoloMovement = ""; SoloVoice = ""; Bar = -1; Paused = false; Volume = volume; Speed = 100; Theme = themeGarde; LiveTuning = not (File.Exists fichierDirectBloque); LiveAuthor = ""; Error = ""; Background = false; Mixing = false; Arrangement = 0; Signature = ""; Passage = 0; Bars = ""; Position = 0.0; Duration = 0.0; Arrangements = 0L }
    let mutable version = 0L
    /// Tempo demandé (partition, %) : gardé tant que ce mouvement se rejoue (boucle), oublié au départ d'un autre.
    let mutable tempo = "", 100
    let verrouTempos = obj ()
    let changer f =
        lock verrou (fun () ->
            etat <- f etat
            version <- version + 1L)

    // arrangements signés (Arrangements.fs) et leur playlist : ils passent entre deux mouvements de la suite
    let arrangements = Arrangements.Registre(Path.Combine(config.StateDir, "arrangements.json"))
    let mutable prepare: Arrangements.Arrangement option = None   // ce que le lecteur prépare (None : le morceau de la banque)
    let mutable entendu: Arrangements.Arrangement option = None   // ce qu'on entend
    let cle (partition: string) = Path.GetFileName partition
    /// Le fichier de partition d'un fichier joué, comme le dock le connaît.
    let partitionDe (fichier: string) = (cle fichier).Replace(".played.mid", ".mid")
    /// Tempo gardé avec un arrangement (relu : son auteur a pu le changer pendant qu'il passait).
    let tempoGarde (a: Arrangements.Arrangement option) = a |> Option.map (fun a -> (arrangements.Find a.Id |> Option.defaultValue a).Speed) |> Option.defaultValue 100
    /// Tempo d'une partition dans cette version : celui demandé au dock, sinon celui de l'arrangement.
    let tempoDe partition a = match tempo with | m, v when m = partition -> v | _ -> tempoGarde a
    // réglage en direct : ce que l'auteur fait entendre de son arrangement, par numéro, tant qu'il ne l'a ni gardé ni rendu
    let mutable directs: Map<int, Direct> = Map.empty
    let mutable departs = 0L             // croît à chaque départ d'un morceau ou changement de version
    let mutable departDuDock = -1L       // le dock a bougé un réglage depuis ce départ : l'auteur n'y touche plus
    let mutable voixDirect: (int * Map<string, Instrumentation.Voix>) option = None   // voix de l'arrangement réglé, lues une fois
    // le lecteur prend un ordre toutes les 100 ms environ, moins vite qu'un curseur ne bouge : du direct, seule la dernière position attend
    let mutable mixageAttend: Map<string, Instrumentation.Dosage> option = None
    let mutable tempoAttend: int option = None
    let faireEntendre (mix: Map<string, Instrumentation.Dosage>) (vitesse: int) =
        lock verrou (fun () ->
            mixageAttend <- Some mix
            tempoAttend <- Some vitesse)
        hub.Doser mix
    let oublierAttente () =
        mixageAttend <- None
        tempoAttend <- None
    /// Le prochain ordre venu d'un réglage en direct, quand il n'y en a pas d'autre.
    let lireDirect () =
        lock verrou (fun () ->
            match mixageAttend, tempoAttend with
            | Some mix, _ ->
                mixageAttend <- None
                Some(Player.Doser(etat.Movement, mix))
            | None, Some v ->
                tempoAttend <- None
                if v = etat.Speed then None else Some(Player.Vitesse v)
            | _ -> None)
    /// Un autre morceau ou une autre version : ce qu'on entend est de nouveau ce qui est enregistré.
    let nouveauDepart () =
        lock verrou (fun () ->
            departs <- departs + 1L
            oublierAttente ()
            if etat.LiveAuthor <> "" then changer (fun e -> { e with LiveAuthor = "" }))
    let dockPrendLaMain () =
        lock verrou (fun () ->
            departDuDock <- departs
            oublierAttente ()
            if etat.LiveAuthor <> "" then changer (fun e -> { e with LiveAuthor = "" }))
    // le lecteur annonce le fichier joué : la version interprétée si elle existe
    let joue (m: Doctor.Mouvement) = if File.Exists(Lieux.joue m.Mid) then Lieux.joue m.Mid else m.Mid
    let mutable relaisVers: Arrangements.Arrangement option option = None   // changement demandé en route
    let niveaux = Levels.Book config.StateDir
    // les arrangements à télécharger (DOWNLOADS=true) ; un plugin fermé interdit de distribuer ce qu'il joue
    let enregistrements =
        if not config.Downloads then None
        elif Instrumentation.tousLesPlugins () then
            eprintfn "downloads: off, they need BANK_VST to name the free plugins, or false (what a closed plugin plays cannot be redistributed)"
            None
        else
            let l = Recordings.Library(Path.Combine(config.StateDir, "downloads"), TimeSpan.FromDays 7.0, (fun id -> (arrangements.Find id).IsSome), niveaux.Shared)
            printfn "downloads: arrangements are recorded as they play, kept 7 days"
            Some l
    let jeter (pourquoi: string) =
        niveaux.Drop()
        enregistrements |> Option.iter (fun l -> l.Drop pourquoi)
    let mutable passagesJoues = "", ([]: (int * int * float) list)   // fichier joué, puis rang, tick et position (s) de ses passages
    /// Passages d'un fichier joué, par ordre d'entrée : rang, tick, position dans le fichier. Les mesures d'un passage sont celles de
    /// la partition gravée, pas toujours celles que compte le MIDI (cadences) : on passe par Excerpt.barStarts.
    let situer (m: Doctor.Mouvement) =
        let fichier = joue m
        if fst passagesJoues = fichier then snd passagesJoues
        else
            let l =
                try
                    let f = Midi.lire fichier
                    let debuts, carte = Excerpt.barStarts fichier f, Midi.carteTempo f
                    Doctor.passagesDe m
                    |> List.choose (fun p -> p.Debut |> Option.bind debuts.TryFind |> Option.map (fun t -> p.Rang, t, Midi.secondes f.Division carte t))
                    |> List.sortBy (fun (_, t, _) -> t)
                with e -> eprintfn "music: passages of %s: %s" (cle fichier) e.Message; []
            passagesJoues <- fichier, l
            l
    let mutable mouvementJoue: Doctor.Mouvement option = None
    let passageA (position: float) =
        match mouvementJoue with
        | None -> 0
        | Some m -> situer m |> List.filter (fun (_, _, s) -> s <= position + 0.05) |> List.tryLast |> Option.map (fun (r, _, _) -> r) |> Option.defaultValue 0
    /// Le morceau qu'on entendait est fini ; `suivant` : l'arrangement qui prend sa place.
    let terminer (suivant: Arrangements.Arrangement option) =
        entendu |> Option.iter (fun a -> arrangements.Finished(a.Id, a.Sounds, a.Mix, (match suivant with Some s -> s.Id | None -> 0)))
        entendu <- None
    // demandes (passages, morceaux) : en mémoire seulement, contrairement aux arrangements
    let mutable demandes: Asked list = []
    let mutable numeroDemande = 0
    let mutable fil: Asked list = []   // les autres choix de la dernière demande par mots, joués tant que rien d'autre n'est demandé
    let mutable filDepuis = DateTime.MinValue   // quand cette demande a été faite
    // ce dont parle le chat : passe après les demandes et la playlist, quand joue la musique de fond
    let conversation = Conversation.Suivi(Path.Combine(config.StateDir, "conversation.json"), fun () -> DateTime.UtcNow)
    let mutable vocabulaire: (DateTime * Listening.Vocabulaire * Listening.Vocabulaire) option = None   // relu chaque minute, la banque peut changer
    /// Les derniers morceaux joués (fichiers de partition).
    let derniersJoues () =
        let l = lectures |> Seq.sortByDescending (fun p -> p.Value) |> Seq.truncate 8 |> Seq.map (fun p -> p.Key) |> set
        Doctor.mouvementsDe racine |> List.filter (fun m -> l.Contains(Path.GetFileName(joue m))) |> List.map (fun m -> cle m.Mid)
    // partition, ou « A<numéro> » d'un arrangement → dernière lecture : ce qui reste à jouer quand on refuse quelque chose
    let joueLe = ConcurrentDictionary<string, DateTime>()
    let noterJoue (a: Arrangements.Arrangement option) = a |> Option.iter (fun a -> joueLe[sprintf "A%d" a.Id] <- DateTime.UtcNow)
    let mutable insere = false         // le lecteur prépare un morceau hors de la suite
    let mutable bornes = ""            // mesures du morceau qu'il prépare
    let mutable bornesEntendues = ""   // celles de ce qu'on entend
    let mutable origine, longueur = 0.0, 0.0   // position (s) où commence ce qu'on entend, et sa durée
    let mutable aVenir = 0.0, 0.0      // les mêmes, pour ce qui se prépare
    let mutable finEntendue = DateTime.MinValue   // quand le dernier morceau est allé au bout
    let mutable aApplaudir: Doctor.Mouvement option = None   // ce morceau, joué en entier, jusqu'à ce qu'on sache ce qui le suit
    let mutable finApplaudie = DateTime.MinValue   // quand les applaudissements se taisent
    let mutable entreDeuxOeuvres = false   // une pièce audio peut se jouer dans cette pause
    let mutable enSuite = 0   // mouvements de la même œuvre joués en entier, à la suite, avant aApplaudir
    let mutable voulu, vouluEntendu = false, false   // ce qui se prépare, et ce qu'on entend, vient d'une demande ou de la conversation
    /// Une demande par mots n'attend pas la fin de ce qu'on entend, si c'est la musique de fond ou un passage trouvé par des mots.
    let cede () = bornesEntendues.EndsWith '-' || (etat.Background && entendu.IsNone && bornesEntendues = "")
    /// Ce qu'on entend dure au moins ce temps (s) : la musique de fond, ou ce que quelqu'un a demandé.
    let dureeGardee () = if vouluEntendu then 60.0 else Meaning.dureeMin
    /// Le changement se fait à la fin du passage ; s'il tarde plus que cela (s), à la prochaine mesure.
    let attenteMax = 15.0
    let mutable saut = false           // relais demandé : aller à un passage
    let recents = Collections.Generic.Queue<string * int>()   // derniers passages joués : on évite d'y revenir
    let etendues' = ConcurrentDictionary<string * int, int * int * float>()
    let mesuresDe (m: Doctor.Mouvement) (p: Doctor.Passage) = etendues'.GetOrAdd((joue m, p.Rang), fun _ -> Meaning.etendue (joue m) m p)
    /// Passage rejoué sans fin, dans cette version (0 : le morceau de la banque) : passe avant tout, jusqu'à ce qu'on l'arrête ou
    /// qu'on lance autre chose. La version se lit à chaque tour : ce qu'on change s'entend au tour suivant.
    let mutable passageEnBoucle: {| Movement: string; Rank: int; Arrangement: int |} option = None
    let mutable suiteDAbord = false   // un morceau demandé exprès passe avant la playlist
    let sonsPrepares () = prepare |> Option.map (fun a -> a.Sounds) |> Option.defaultValue Map.empty
    let dosagesPrepares () = prepare |> Option.map (fun a -> a.Mix) |> Option.defaultValue Map.empty
    let arrangementsChanges () = changer (fun e -> { e with Arrangements = e.Arrangements + 1L })
    let boucler b =
        if passageEnBoucle <> b then
            passageEnBoucle <- b
            changer (fun e -> { e with LoopMovement = (match b with Some b -> b.Movement | None -> ""); LoopRank = (match b with Some b -> b.Rank | None -> 0) })
    /// Une sélection en boucle : la version choisie de chaque morceau (0 : le morceau de la banque), oubliée au lancement d'une autre.
    let mutable versionsEnBoucle: Map<string, int> = Map.empty
    // l'orchestration copiée au dock (titre de son mouvement et voix), à coller dans un autre ; perdue à l'arrêt du serveur
    let mutable orchestrationCopiee: (string * VoixCopiee list) option = None
    /// La version que le prochain tour joue : celle qu'on a réglée ou choisie, sinon l'essai pas encore gardé.
    let versionEnBoucle (movement: string) =
        if not enBoucle || etat.Background then None
        else
            match versionsEnBoucle.TryFind movement with
            | Some id -> arrangements.Find id
            | None -> arrangements.Trial |> Option.filter (fun a -> a.Movement = movement)
    /// La version qu'on règle est celle de la boucle, si c'est le même morceau.
    let suivreBoucle (movement: string) (arrangement: int) =
        versionsEnBoucle <- versionsEnBoucle.Add(movement, arrangement)
        match passageEnBoucle with
        | Some b when b.Movement = movement -> boucler (Some {| b with Arrangement = arrangement |})
        | _ -> ()
    let passagesJoues = ConcurrentDictionary<string * DateTime * DateTime, Map<string, string list>>()   // relus si le MIDI ou le descriptif change
    let etendues = ConcurrentDictionary<string, int * int>()   // fichier SFZ → étendue, lue une fois

    // Double GO : deux platines seulement, donc un lancement pendant un fondu couperait la résonance du morceau qui
    // s'éteint. Du GO (ou de la fin d'un morceau) au départ du suivant, plus le temps qu'il lui faut pour s'éteindre.
    let resonance = 3000
    let mutable fondu = 0   // numéro du fondu : une fin différée ne clôt que le sien
    let commencerFondu () =
        lock verrou (fun () ->
            fondu <- fondu + 1
            if not etat.Mixing then changer (fun e -> { e with Mixing = true }))
    let finirFondu (delai: int) =
        let n = fondu
        Tasks.Task.Delay(delai).ContinueWith(fun (_: Tasks.Task) ->
            lock verrou (fun () -> if fondu = n && etat.Mixing then changer (fun e -> { e with Mixing = false }))) |> ignore
    /// Un GO : vrai s'il est accepté (le fondu commence), faux pendant un fondu.
    let go (quoi: string) =
        lock verrou (fun () ->
            if etat.Mixing then
                printfn "music: %s ignored, still mixing" quoi
                false
            else
                commencerFondu ()
                true)

    /// Un relais refusé par le lecteur (fin du morceau trop proche) ne finit jamais son fondu : au bout de 20 s, on rend la main.
    let rendreLaMain () = finirFondu 20000

    let touche (c: char) (k: ConsoleKey) = Player.Touche(ConsoleKeyInfo(c, k, false, false, false))

    let options () =
        Map [ "--host", config.OscHost
              "--port", string config.OscPort
              "--reply", string config.Music.PdReplyPort
              "--view-port", string config.Music.ScorePort
              "--volume", string volume
              "--no-open", "" ]

    /// Arrête la lecture en cours et attend la fin de son fil.
    let arreter () =
        match lecture with
        | Some t when t.IsAlive ->
            arretDemande <- true
            commandes.Enqueue Player.Remplacer   // il joue jusqu'au départ du suivant
            t.Join() |> ignore
        | _ -> ()


    let sonsDe (arrangement: int) = arrangements.Find arrangement |> Option.map (fun a -> a.Sounds) |> Option.defaultValue Map.empty

    /// La musique de fond, quand rien d'autre n'est demandé : les mouvements dont la partition est gravée (la
    /// vue a de quoi montrer), sinon les validés, mélangés (melanger).
    /// Ce qu'on refuse en ce moment vient en dernier.
    let parDefaut () =
        let tous = Doctor.mouvementsDe racine
        match tous |> List.filter (fun m -> Player.estGrave m.Mid) with
        | [] -> tous |> List.filter (fun m -> m.Statut = "validated")
        | graves -> graves
        |> melanger Random.Shared (fun m -> m.Oeuvre.Dossier) (fun m ->
            match lectures.TryGetValue(Path.GetFileName(joue m)) with
            | true, n -> n
            | _ -> 0L)
        |> List.partition (fun m -> conversation.Permis(m, Map.empty))
        ||> List.append

    /// Le tour de musique de fond qui suivra celui-ci, tiré au sort dès qu'on veut savoir ce qui vient.
    let mutable tour: Doctor.Mouvement list = []
    let voirTour () = lock verrou (fun () -> (if tour.IsEmpty then tour <- parDefaut ()); tour)
    let prendreTour () = lock verrou (fun () -> (let t = voirTour () in tour <- []; t))
    /// Ce que la liste jouera si personne ne demande rien.
    let prochainDeFond () =
        if not etat.Playing || (etat.Background && conversation.RefuseDepuis.IsSome) then None
        else
            match suite |> List.tryItem etat.Rank with
            | Some m -> Some m
            | None when enBoucle && not etat.Background -> List.tryHead suite
            | None -> voirTour () |> List.tryHead |> Option.map (fun m -> m.Mid)

    /// Joue ces mouvements, une fois ou en boucle ; remplace la lecture en cours. La musique ne s'arrête jamais
    /// d'elle-même : une erreur devient un silence de SILENCE_SECONDS puis la suite repart au mouvement suivant,
    /// et une sélection jouée une fois enchaîne sur la musique de fond (en boucle). Seul Stop fait taire.
    /// `playlist` : un arrangement en attente passe avant le premier de ces mouvements.
    let lancer (choisis: Doctor.Mouvement list) (boucle: bool) (fond: bool) (playlist: bool) =
        arreter ()
        suiteDAbord <- not playlist
        fil <- []
        arretDemande <- false
        enBoucle <- boucle
        versionsEnBoucle <- Map.empty
        commandes.Clear()
        let nommer (liste: Doctor.Mouvement list) =
            titres <- liste |> List.map (fun m -> Path.GetFileName(joue m), (m.Titre, m.Compositeur)) |> Map.ofList
        nommer choisis
        changer (fun e -> { e with Playing = true; Error = ""; Total = choisis.Length; Rank = 0; Background = fond })
        let mutable rang = 0   // rang du mouvement en cours dans la passe en cours (1 = premier)
        let publier (p: Player.Etat) =
            volume <- p.Volume
            hub.Etat(p, suite, etat.Background)
            if p.Pause then jeter "paused"
            // au départ d'un morceau, p est déjà le sien (prepare) ; ensuite, celui qu'on entend
            elif p.Mouvement <> "" && p.Vitesse <> tempoGarde (if p.Mesure = -1 && not p.Enchaine then prepare else entendu) then jeter "played at another speed"
            // joué jusqu'au bout, et toujours tel qu'il est enregistré ?
            elif p.Enchaine then
                if p.Position >= origine + longueur - 1.0 then niveaux.Complete()
                match enregistrements, entendu with
                | Some l, Some a when p.Position >= origine + longueur - 1.0
                                      && (match arrangements.Find a.Id with Some x -> x.Sounds = a.Sounds && x.Mix = a.Mix && x.Speed = a.Speed | None -> false) -> l.Complete()
                | _ -> jeter "cut short or changed"
            // départ d'un morceau : l'ancien vient d'être relâché
            if p.Enchaine then
                // allé au bout, et pas remplacé en route : on respire avant le suivant (Pret)
                if p.Position >= origine + longueur - 1.0 && DateTime.UtcNow - finEntendue > TimeSpan.FromSeconds 10.0 then
                    finEntendue <- DateTime.UtcNow
                    // un passage ou une voix seule ne s'applaudissent pas
                    aApplaudir <- if bornesEntendues = "" && etat.SoloVoice = "" then mouvementJoue else None
                commencerFondu ()
            elif p.Mouvement <> "" && p.Mesure = -1 then
                finirFondu resonance
                terminer prepare
                entendu <- prepare
                vouluEntendu <- voulu
                nouveauDepart ()
                noterJoue entendu
                // mixage réglé pendant qu'il se préparait
                match entendu |> Option.bind (fun a -> arrangements.Find a.Id) with
                | Some a when entendu.Value.Mix <> a.Mix ->
                    entendu <- Some { entendu.Value with Mix = a.Mix }
                    commandes.Enqueue(Player.Doser(p.Mouvement, a.Mix))
                    hub.Doser a.Mix
                | _ -> ()
                // une voix seule ne passe pas au morceau suivant ; demandée pendant qu'il se préparait, elle prend effet ici
                if etat.SoloVoice <> "" && etat.SoloMovement <> partitionDe p.Mouvement then changer (fun e -> { e with SoloMovement = ""; SoloVoice = "" })
                commandes.Enqueue(Player.Isoler(p.Mouvement, etat.SoloVoice))
                // le tempo aussi ; demandé pendant qu'il se préparait, il prend effet ici
                let voulue = tempoDe (partitionDe p.Mouvement) entendu
                if snd tempo = 100 then tempo <- "", 100
                // un tempo demandé juste à la fin du précédent attend encore dans la file : celui-ci passe après et l'annule
                if voulue <> p.Vitesse || commandes |> Seq.exists (function Player.Vitesse _ -> true | _ -> false) then commandes.Enqueue(Player.Vitesse voulue)
                bornesEntendues <- bornes
                origine <- fst aVenir
                longueur <- snd aVenir
                changer (fun e ->
                    { e with
                        Arrangement = entendu |> Option.map (fun a -> a.Id) |> Option.defaultValue 0
                        Signature = entendu |> Option.map arrangements.Signature |> Option.defaultValue ""
                        Arrangements = e.Arrangements + 1L })
            // d'autres mots sont arrivés : la musique de fond, ou un passage trouvé par des mots, leur cède la place à la fin d'un passage,
            // sinon à la première mesure quand ils attendent depuis trop longtemps
            if p.Mouvement <> "" && p.Mouvement = etat.Movement && p.Mesure <> etat.Bar && not p.Enchaine && not p.Pause && not etat.Mixing
               && p.Position - origine >= dureeGardee () && cede () then
                let depuis =
                    match demandes with
                    | d :: _ -> if d.Words <> "" then Some d.At else None
                    // la conversation ne prend la place que de la musique de fond, pas de ce que quelqu'un a voulu
                    | [] when not vouluEntendu && arrangements.Queue.IsEmpty -> conversation.Attend(mouvementJoue, derniersJoues ())
                    | [] -> None
                match depuis with
                | Some d when passageA p.Position <> etat.Passage || (DateTime.UtcNow - d).TotalSeconds >= attenteMax ->
                    commencerFondu ()
                    commandes.Enqueue(touche 'n' ConsoleKey.N)
                | _ -> ()
            rang <- p.Rang
            if p.Mouvement <> "" && p.Mouvement <> etat.Movement then
                mouvementJoue <- Doctor.mouvementsDe racine |> List.tryFind (fun m -> cle (joue m) = p.Mouvement)
                mouvementJoue |> Option.iter (fun m -> joueLe[cle m.Mid] <- DateTime.UtcNow)
                nbLectures <- nbLectures + 1L
                lectures[p.Mouvement] <- nbLectures
            changer (fun e ->
                { e with
                    Movement = p.Mouvement
                    Title = titres.TryFind p.Mouvement |> Option.map fst |> Option.defaultValue ""
                    Composer = titres.TryFind p.Mouvement |> Option.map snd |> Option.defaultValue ""
                    Rank = p.Rang
                    Total = p.Total
                    Bar = p.Mesure
                    Passage = (if p.Mouvement = "" then 0 else passageA p.Position)
                    Bars = (if p.Mouvement = "" then "" else bornesEntendues)
                    Position = (if p.Mouvement = "" then 0.0 else max 0.0 (p.Position + (if p.Pause then 0.0 else (DateTime.UtcNow - p.Instant).TotalSeconds * float p.Vitesse / 100.0) - origine))
                    Duration = (if p.Mouvement = "" then 0.0 else longueur)
                    Paused = p.Pause
                    Volume = p.Volume
                    Speed = p.Vitesse
                    Error = if p.Mouvement <> "" then "" else e.Error })
        // un bouton qu'on tourne envoie ses positions plus vite que le lecteur ne les prend : une plus récente attend, celle-ci ne sert plus
        let rec lire () =
            match commandes.TryDequeue() with
            | true, c ->
                match c, commandes.TryPeek() with
                | Player.Doser(ce, _), (true, Player.Doser(suivant, _)) when ce = suivant -> lire ()
                | Player.Volume _, (true, Player.Volume _) | Player.Vitesse _, (true, Player.Vitesse _) -> lire ()
                | _ -> Some c
            | _ -> lireDirect ()
        let seance: Player.Seance =
            { Relais = (fun sons ->
                jeter "changed while playing"
                relaisVers |> Option.iter (fun a ->
                    entendu <- a
                    noterJoue a
                    a |> Option.iter (fun a -> arrangements.Dequeue a.Id)
                    relaisVers <- None
                    nouveauDepart ()
                    mouvementJoue |> Option.iter (fun m ->
                        let voulue = tempoDe (cle m.Mid) a
                        if voulue <> etat.Speed then commandes.Enqueue(Player.Vitesse voulue))
                    hub.Doser(a |> Option.map (fun a -> a.Mix) |> Option.defaultValue Map.empty)
                    changer (fun e ->
                        { e with
                            Arrangement = a |> Option.map (fun a -> a.Id) |> Option.defaultValue 0
                            Signature = a |> Option.map arrangements.Signature |> Option.defaultValue ""
                            Arrangements = e.Arrangements + 1L }))
                // aller ailleurs lève la limite du passage seul : la musique continue de là
                if saut then
                    saut <- false
                    bornesEntendues <- ""
                    origine <- 0.0
                    mouvementJoue |> Option.iter (fun m -> longueur <- m.Duree)
                hub.Relais(sons, bornesEntendues)
                finirFondu resonance)
              Inserer = (fun () ->
                let trouver nom = Doctor.mouvementsDe racine |> List.tryFind (fun m -> cle m.Mid = nom)
                let annoncer (m: Doctor.Mouvement) = titres <- titres.Add(Path.GetFileName(joue m), (m.Titre, m.Compositeur))
                bornes <- ""
                voulu <- false
                let demandeDe (c: Conversation.Prepared) : Asked =
                    let mesures =
                        match trouver c.Movement with
                        | Some m when c.Rank > 0 ->
                            Doctor.passagesDe m |> List.tryFind (fun p -> p.Rang = c.Rank) |> Option.map (fun p -> let a, _, _ = mesuresDe m p in sprintf "%d-" a) |> Option.defaultValue ""
                        | _ -> ""
                    { Id = 0; Movement = c.Movement; Title = c.Title; Rank = c.Rank; Bars = mesures; Label = c.Label; By = ""; Arrangement = c.Arrangement; Words = c.Words; Then = []; At = DateTime.UtcNow }
                // un arrangement dont le morceau n'est plus dans la banque est passé
                let rec prendre () =
                    if arretDemande then None
                    elif passageEnBoucle.IsSome then
                        let b = passageEnBoucle.Value
                        match trouver b.Movement |> Option.bind (fun m -> Doctor.passagesDe m |> List.tryFind (fun p -> p.Rang = b.Rank && p.Debut.IsSome && p.Fin.IsSome) |> Option.map (fun p -> m, p)) with
                        | Some(m, p) ->
                            annoncer m
                            let premiere, derniere, _ = mesuresDe m p
                            bornes <- sprintf "%d-%d" premiere derniere
                            voulu <- true
                            Some(arrangements.Find b.Arrangement, m.Mid)
                        | None ->
                            boucler None
                            prendre ()
                    elif suiteDAbord then
                        suiteDAbord <- false
                        None
                    elif arrangements.FirstIsSubmitted then
                        match arrangements.Take() with
                        | Some a -> jouerArrangement a
                        | None -> prendre ()
                    elif not demandes.IsEmpty then
                        let d = lock verrou (fun () -> (let d = demandes.Head in demandes <- demandes.Tail; d))
                        // une autre demande par mots remplace le fil ; un passage ou un morceau choisi à la main s'y glisse
                        if d.Words <> "" then
                            fil <- d.Then
                            filDepuis <- d.At
                        jouerDemande d
                    else
                        match arrangements.Take() with
                        | None ->
                            // le chat a parlé d'autre chose depuis la demande : cela passe avant ses autres choix
                            let dit =
                                if not etat.Background then None
                                else conversation.Take(mouvementJoue, derniersJoues (), (if fil.IsEmpty then DateTime.MinValue else filDepuis))
                            fil <- fil |> List.filter (fun d -> trouver d.Movement |> Option.exists (fun m -> conversation.Permis(m, sonsDe d.Arrangement)))
                            match dit, fil with
                            | Some c, _ ->
                                fil <- fil |> List.filter (fun d -> d.Movement <> c.Movement)
                                jouerDemande (demandeDe c)
                            | None, d :: reste ->
                                fil <- reste
                                jouerDemande d
                            | None, [] ->
                                // la musique de fond évite ce qu'on refuse ; quand il ne reste rien d'autre à jouer, le refus le plus ancien est levé
                                let rec permis () =
                                  match (if etat.Background then conversation.RefuseDepuis else None) with
                                  | None -> None
                                  | Some depuis ->
                                    let joueDepuis (nom: string) = match joueLe.TryGetValue nom with | true, q -> q >= depuis | _ -> false
                                    let actuel = mouvementJoue |> Option.map (fun m -> cle m.Mid)
                                    let originaux =
                                        parDefaut () |> List.filter (fun m -> conversation.Permis(m, Map.empty) && not (joueDepuis (cle m.Mid)) && Some(cle m.Mid) <> actuel)
                                        |> List.map (fun m -> None, m)
                                    // les arrangements sans ce qu'on refuse dans l'original passent d'abord, un par morceau ; les autres du même morceau, à la fin
                                    let nouveaux, autres =
                                        arrangements.All() |> List.choose (fun a -> trouver a.Movement |> Option.map (fun m -> Some a, m))
                                        |> List.filter (fun (a, m) ->
                                            not (conversation.Permis(m, Map.empty)) && conversation.Permis(m, a.Value.Sounds)
                                            && not (joueDepuis (sprintf "A%d" a.Value.Id)) && (entendu |> Option.map (fun e -> e.Id)) <> Some a.Value.Id)
                                        |> List.partition (fun (_, m) -> not (joueDepuis (cle m.Mid)) && Some(cle m.Mid) <> actuel)
                                    match nouveaux @ originaux @ autres with
                                    | [] ->
                                        printfn "music: nothing else left to play, allowed again: %s" (conversation.LeverAncien())
                                        permis ()
                                    | (a, m) :: _ ->
                                        annoncer m
                                        Some(a, m.Mid)
                                permis ()
                        | Some a -> jouerArrangement a
                and jouerArrangement (a: Arrangements.Arrangement) =
                    match trouver a.Movement with
                    | Some m ->
                        annoncer m
                        Some(Some a, m.Mid)
                    | None ->
                        eprintfn "music: A%d skipped, %s is not in the bank" a.Id a.Movement
                        prendre ()
                and jouerDemande (d: Asked) =
                    match trouver d.Movement, (if d.Arrangement > 0 then arrangements.Find d.Arrangement else None) with
                    | Some _, None when d.Arrangement > 0 -> prendre ()   // supprimé depuis
                    | Some m, a ->
                        annoncer m
                        bornes <- d.Bars
                        voulu <- true
                        if d.Rank > 0 then
                            recents.Enqueue((d.Movement, d.Rank))
                            while recents.Count > 10 do recents.Dequeue() |> ignore
                        Some(a, m.Mid)
                    | None, _ -> prendre ()
                let pris = prendre ()
                prepare <- pris |> Option.bind fst
                insere <- pris.IsSome
                pris |> Option.map snd)
              Ensuite = (fun () ->
                // le même ordre qu'Inserer, sans rien retirer ; la musique de fond, sauf pendant un refus (le tirage se fait au départ)
                let trouver nom = Doctor.mouvementsDe racine |> List.tryFind (fun m -> cle m.Mid = nom)
                let avec (nom: string) (arrangement: int) = trouver nom |> Option.map (fun m -> joue m, sonsDe arrangement)
                match passageEnBoucle, demandes, arrangements.Queue with
                | Some b, _, _ -> avec b.Movement b.Arrangement
                | None, d :: _, _ when not arrangements.FirstIsSubmitted -> avec d.Movement d.Arrangement
                | None, _, id :: _ -> arrangements.Find id |> Option.bind (fun a -> avec a.Movement a.Id)
                | None, _, [] ->
                    match (if etat.Background then conversation.Next(mouvementJoue, derniersJoues ()) else []), fil with
                    | c :: _, _ -> avec c.Movement c.Arrangement
                    | [], d :: _ -> avec d.Movement d.Arrangement
                    | [], [] ->
                        prochainDeFond () |> Option.bind (fun mid ->
                            let nom = cle mid
                            avec nom (versionEnBoucle nom |> Option.map (fun a -> a.Id) |> Option.defaultValue 0)))
              // demandé en premier : un morceau de la suite prend ici sa version
              Sons = fun partition ->
                if not insere then prepare <- versionEnBoucle (partitionDe partition)
                sonsPrepares ()
              Dosages = fun _ -> dosagesPrepares ()
              Seule = fun partition -> if etat.SoloMovement = partitionDe partition then etat.SoloVoice else ""
              Vitesse = fun partition -> Some(tempoDe (partitionDe partition) prepare)
              Bornes = fun _ -> bornes
              Annoncer = fun partition ->
                // ce qu'on entend encore garde sa durée jusqu'au départ (publier)
                let m = Doctor.mouvementsDe racine |> List.tryFind (fun m -> cle m.Mid = cle partition)
                // on applaudit et on parle à la fin d'une œuvre, pas entre ses mouvements
                entreDeuxOeuvres <- (match aApplaudir, m with Some fini, Some m -> Doctor.dossiers m <> Doctor.dossiers fini || m.Mid = fini.Mid | _ -> false)
                (match aApplaudir with
                 | Some fini when m |> Option.forall (fun m -> Doctor.dossiers m <> Doctor.dossiers fini) ->
                    // toujours après plusieurs mouvements, une fois sur trois après un morceau seul
                    let applaudie = enSuite > 0 || Random.Shared.Next 3 = 0
                    finApplaudie <- if applaudie then applause.After finEntendue else finEntendue
                    enSuite <- 0
                    // une sélection en boucle sert à travailler : la radio se tait
                    if etat.Background || not enBoucle then
                        let annoncable = bornes = "" && not (etat.SoloVoice <> "" && etat.SoloMovement = partitionDe partition)
                        // la salle finit de sonner avant la voix
                        let debut = max (finApplaudie.AddSeconds 0.6) (finEntendue.AddSeconds 2.5)
                        // une pièce audio passe avant l'œuvre : c'est elle qu'on annonce
                        let annonce =
                            match pieces.Waiting with
                            | Some p -> Some("originals/" + p.Id)
                            | None -> if annoncable then m |> Option.map (Doctor.chemin racine) else None
                        radio.Between(debut, annonce)
                 | Some _ -> enSuite <- enSuite + 1
                 | None -> enSuite <- 0)
                aApplaudir <- None
                aVenir <-
                    match m, bornes.Split '-' with
                    | Some m, [| a; b |] ->
                        let f = Midi.lire (joue m)
                        let debuts, carte = Excerpt.barStarts (joue m) f, Midi.carteTempo f
                        let s t = Midi.secondes f.Division carte t
                        let debut = s debuts[int a]
                        debut, (match (if b = "" then None else debuts.TryFind(int b + 1)) with Some t -> s t | None -> m.Duree) - debut
                    | Some m, _ -> 0.0, m.Duree
                    | None, _ -> 0.0, 0.0
                hub.Annoncer(partition, sonsPrepares (), dosagesPrepares (), bornes, fst aVenir)
              Pret = (fun _ ->
                // la salle finit de sonner, puis un court silence ; le chargement des sons compte dedans
                while not arretDemande && passageEnBoucle.IsNone && (DateTime.UtcNow - finEntendue < TimeSpan.FromMilliseconds(float config.Music.GapMs) || DateTime.UtcNow < finApplaudie || radio.Talking) do Thread.Sleep 20
                // une pièce audio demandée au dock se joue ici, en entier, et s'applaudit ; une pièce lancée à l'arrêt se finit de même
                if entreDeuxOeuvres && not arretDemande && passageEnBoucle.IsNone then pieces.PlayWaiting()
                entreDeuxOeuvres <- false
                if pieces.Busy then
                    while not arretDemande && pieces.Busy do Thread.Sleep 20
                    if pieces.Complete && not arretDemande then
                        let fin = applause.After DateTime.UtcNow
                        while not arretDemande && DateTime.UtcNow < fin do Thread.Sleep 20
                // un passage mis en boucle n'attend pas : la voix se tait
                if passageEnBoucle.IsSome && radio.Talking then radio.Stop()
                hub.Pret(fun () -> arretDemande))
              Place = (fun _ _ -> hub.Place(fun () -> arretDemande))
              Gain = fun partition signature -> niveaux.Gain(partitionDe partition, signature)
              Record = fun partition signature ->
                let telechargement =
                    match enregistrements, prepare with
                    | Some l, Some a when bornes = "" && not (Arrangements.estEssai a.Id) && etat.SoloMovement <> partitionDe partition && tempoDe (partitionDe partition) prepare = tempoGarde prepare ->
                        try
                            match Doctor.mouvementsDe racine |> List.tryFind (fun m -> cle m.Mid = cle partition) |> Option.map (fun m -> Recordings.tagsFor racine m a.Sounds (arrangements.Credits a)) with
                            | Some(Ok tags) -> l.Begin(a.Id, tags)
                            | Some(Error pourquoi) -> printfn "downloads: A%d is not recorded, %s" a.Id pourquoi; ""
                            | None -> ""
                        // la musique ne dépend pas des téléchargements
                        with e -> eprintfn "downloads: %s" e.Message; ""
                    | _ -> ""
                // le volume de cette version : mesuré à sa première lecture entière
                let nom = partitionDe partition
                if bornes <> "" || etat.SoloMovement = nom && etat.SoloVoice <> "" then telechargement
                else
                    try
                        let fichier = Lieux.joue partition
                        let fichier = if File.Exists fichier then fichier else partition
                        let originale = prepare.IsNone
                        if telechargement = "" then niveaux.Begin(nom, signature, originale, fichier)
                        else
                            niveaux.Share(nom, signature, originale, fichier, telechargement)
                            telechargement
                    with e -> eprintfn "levels: %s" e.Message; telechargement }
        /// Un silence (après une erreur), interrompu par Stop ou par une nouvelle lecture.
        let silence () =
            let fin = DateTime.UtcNow.AddSeconds(float config.Music.SilenceSeconds)
            while not arretDemande && DateTime.UtcNow < fin do Thread.Sleep 200
        let t =
            Thread((fun () ->
                let mutable liste = choisis
                let mutable restants = liste |> List.map (fun m -> m.Mid)
                while not arretDemande do
                    rang <- 0
                    suite <- restants
                    let opts = options ()   // volume courant
                    let erreur =
                        try
                            Player.runAvec seance racine restants opts false lire publier
                            ""
                        with
                        | Player.ErreurLecture(message, _) -> message
                        | e -> e.Message
                    if not arretDemande then
                        // après une erreur : un silence, puis le mouvement suivant (celui qui a échoué est sauté)
                        if erreur <> "" then
                            eprintfn "music: %s (silence, then the next movement)" erreur
                            jeter "playback failed"
                            hub.Fin()
                            terminer None
                            finirFondu 0
                            changer (fun e -> { e with Movement = ""; Title = ""; Composer = ""; Bar = -1; Paused = false; Error = erreur })
                            silence ()
                        let suite = if erreur = "" then [] else restants |> List.skip (min restants.Length (if insere then rang else max 1 rang))
                        restants <-
                            if not suite.IsEmpty then suite
                            elif enBoucle then
                                // la musique de fond change d'ordre à chaque tour ; une sélection en boucle garde le sien
                                if etat.Background then
                                    liste <- prendreTour ()
                                    nommer liste
                                    changer (fun e -> { e with Total = liste.Length })
                                liste |> List.map (fun m -> m.Mid)
                            else
                                // sélection finie : la musique de fond prend le relais, en boucle
                                liste <- prendreTour ()
                                enBoucle <- true
                                nommer liste
                                changer (fun e -> { e with Background = true; Total = liste.Length })
                                liste |> List.map (fun m -> m.Mid)
                        if restants.IsEmpty then
                            changer (fun e -> { e with Error = "nothing to play in the bank" })
                            silence ()
                hub.Fin()
                terminer None
                Player.endormir config.OscHost config.OscPort
                finirFondu resonance
                changer (fun e -> { e with Playing = false; Arrangements = e.Arrangements + 1L; Movement = ""; Title = ""; Bar = -1; Paused = false; Background = false; Arrangement = 0; Signature = ""; Passage = 0; Bars = ""; Position = 0.0; Duration = 0.0 })),
                   IsBackground = true, Name = "music")
        lecture <- Some t
        t.Start()

    member _.Root = racine

    /// Les suiveurs (le Mac) : départ commun, même mesure.
    member _.Hub = hub

    /// Les mouvements de la banque, dans l'ordre de bank list.
    member _.Bank() =
        Doctor.mouvementsDe racine |> Doctor.ranger
        |> List.map (fun r ->
            let m = r.Mouvement
            let titre = match m.Titre.LastIndexOf " — " with i when i > 0 -> m.Titre.Substring(i + 3) | _ -> m.Titre
            { Number = m.Numero
              File = cle m.Mid
              Work = m.Oeuvre.Nom
              Title = titre
              Composer = r.Compositeur
              Group = r.Groupe
              Short = r.Court
              Duration = m.Duree
              Status = m.Statut
              Played = File.Exists(Lieux.joue m.Mid) })

    /// Ce que la banque sait nommer : les morceaux validés, qu'on peut demander, et tous les morceaux, qu'on peut refuser (la musique de
    /// fond en joue qui ne sont pas encore validés).
    member private _.Vocabulaires() =
        match vocabulaire with
        | Some(quand, valides, tous) when DateTime.UtcNow - quand < TimeSpan.FromMinutes 1.0 -> valides, tous
        | _ ->
            let mouvements = Doctor.mouvementsDe racine
            let valides = Listening.Vocabulaire(mouvements |> List.filter (fun m -> m.Statut = "validated"))
            let tous = Listening.Vocabulaire mouvements
            vocabulaire <- Some(DateTime.UtcNow, valides, tous)
            valides, tous
    member private this.Vocabulaire() = fst (this.Vocabulaires())
    /// Sépare ce qu'une phrase demande de ce qu'elle refuse, parmi tous les morceaux.
    member private this.Separer(phrase: string) = (snd (this.Vocabulaires())).Separer phrase

    /// La demande, réduite aux mots qui trouvent quelque chose.
    member private this.Comprendre(demande: string, mouvements: Doctor.Mouvement list) =
        this.Vocabulaire().Comprendre(demande, fun s ->
            (match Meaning.chercher mouvements s with Meaning.Rien -> false | _ -> true) || not (this.ArrangementsPour(s, mouvements)).IsEmpty)

    /// Une demande, sans l'ajouter à la file.
    member private _.Fabriquer(m: Doctor.Mouvement, p: Doctor.Passage option, bars: string, par: string, mots: string) =
        lock verrou (fun () ->
            numeroDemande <- numeroDemande + 1
            { Id = numeroDemande; Movement = cle m.Mid; Title = m.Titre; Rank = (match p with Some p -> p.Rang | None -> 0); Bars = bars
              Label = (match p with Some p -> p.Intention | None -> ""); By = par; Arrangement = 0; Words = mots; Then = []; At = DateTime.UtcNow })

    /// Met une demande dans la file ; `tete` : la première.
    member private _.Ajouter(d: Asked, tete: bool) =
        lock verrou (fun () -> demandes <- if tete then d :: demandes else demandes @ [ d ])

    /// Ce que trouve une demande : ses mots gardés, les morceaux ou passages, les arrangements, sans ce qu'elle refuse (« triste sans piano ») ;
    /// et ce refus. « vivaldi sans violon » trouve aussi les arrangements de Vivaldi qui n'en ont plus.
    member private this.Chercher(demande: string, mouvements: Doctor.Mouvement list) =
        let voulu, refus = this.Separer demande
        let mots = this.Comprendre(voulu.Trim(), mouvements)
        let garderAvec sons m p = match refus with None -> Some(m, p) | Some r -> Listening.Vocabulaire.Garder(r, sons, m, p)
        let garder = garderAvec Map.empty
        let large = Meaning.chercher mouvements mots
        let trouve =
            match large with
            | Meaning.Rien -> Meaning.Rien
            | Meaning.Morceaux l -> (match l |> List.choose (fun m -> garder m []) with [] -> Meaning.Rien | l -> Meaning.Morceaux(List.map fst l))
            | Meaning.Passages l -> (match l |> List.choose (fun (m, p) -> garder m [ p ]) with [] -> Meaning.Rien | l -> Meaning.Passages(l |> List.map (fun (m, p) -> m, p.Head)))
        let ecartes =
            match large with
            | Meaning.Morceaux l when refus.IsSome -> l |> List.filter (fun m -> (garder m []).IsNone) |> List.map (fun m -> m.Mid)
            | _ -> []
        let arr =
            this.ArrangementsPour(mots, mouvements)
            @ (arrangements.All() |> List.choose (fun a -> mouvements |> List.tryFind (fun m -> cle m.Mid = a.Movement && List.contains m.Mid ecartes) |> Option.map (fun m -> a, m)))
            |> List.distinctBy (fun (a, _) -> a.Id)
            |> List.filter (fun (a, m) -> (garderAvec a.Sounds m []).IsSome)
        let dits = match refus with Some r when mots <> "" -> mots + " sans " + String.Join(" ", r.Dits) | _ -> mots
        {| mots = dits; trouve = trouve; arrangements = arr; refus = (if mots = "" then refus else None) |}

    /// Tout ce que ces mots trouvent, dans l'ordre où cela s'enchaînera : un passage par morceau (il continue jusqu'à la fin, les
    /// autres passages y sont souvent déjà), au hasard, ceux qu'on vient d'entendre en dernier ; les arrangements qui portent ces mots.
    /// `choisi` : le passage à jouer d'abord. Vide si rien ne correspond.
    member private this.Choix(demande: string, par: string, mouvements: Doctor.Mouvement list, choisi: (string * int) option) : Asked list =
        let cherche = this.Chercher(demande, mouvements)
        let demande = cherche.mots
        let passages, morceaux =
            match cherche.trouve with
            | Meaning.Passages l -> l, []
            | Meaning.Morceaux l -> [], l
            | Meaning.Rien -> [], []
        let deja = recents.ToArray() |> List.ofArray
        let battre l = (let a = Array.ofList l in Random.Shared.Shuffle a; List.ofArray a)
        let parMorceau =
            passages |> List.groupBy (fun (m, _) -> cle m.Mid) |> List.map (fun (mvt, l) ->
                match choisi with
                | Some(c, rang) when c = mvt && l |> List.exists (fun (_, p) -> p.Rang = rang) -> l |> List.find (fun (_, p) -> p.Rang = rang)
                | _ ->
                    let neufs = l |> List.filter (fun (_, p) -> not (List.contains (mvt, p.Rang) deja))
                    (battre (if neufs.IsEmpty then l else neufs)).Head)
        let versDemande (m: Doctor.Mouvement, p: Doctor.Passage) =
            let a, _, _ = mesuresDe m p
            this.Fabriquer(m, Some p, sprintf "%d-" a, par, demande)
        let arr = cherche.arrangements |> List.map (fun (a, m) -> ({ this.Fabriquer(m, None, "", par, demande) with Arrangement = a.Id; Label = arrangements.Signature a }: Asked))
        let entiers = morceaux |> List.map (fun m -> this.Fabriquer(m, None, "", par, demande))
        let tous = battre ((parMorceau |> List.map versDemande) @ entiers @ (if morceaux.IsEmpty then arr else []))
        let recent (d: Asked) = List.contains (d.Movement, d.Rank) deja
        // ce que quelqu'un d'autre refuse en ce moment vient en dernier : on l'a demandé exprès
        let refuse (d: Asked) = mouvements |> List.exists (fun m -> cle m.Mid = d.Movement && not (conversation.Permis(m, sonsDe d.Arrangement)))
        let estChoisi (d: Asked) = choisi = Some(d.Movement, d.Rank)
        match tous |> List.sortBy (fun d -> (if estChoisi d then 0 else 1), (if refuse d then 1 else 0), (if recent d then 1 else 0)) with
        | [] -> []
        | premier :: reste -> { premier with Then = reste } :: reste

    /// Fait place tout de suite à ce qui vient d'être mis en tête de file ; la suite reprend après.
    member private _.Passer() =
        arrangementsChanges ()
        if not etat.Playing then lancer (parDefaut ()) true true true
        else commandes.Enqueue(touche 'n' ConsoleKey.N)

    /// Arrangements où chaque mot se trouve : dans leurs mots clés, le nom de leurs auteurs ou ce qui désigne le morceau (un au moins
    /// hors de cela, sinon c'est le morceau qui est demandé).
    member private _.ArrangementsPour(demande: string, mouvements: Doctor.Mouvement list) : (Arrangements.Arrangement * Doctor.Mouvement) list =
        let mots = Meaning.mots demande
        if mots.IsEmpty then []
        else
            arrangements.All() |> List.choose (fun a ->
                mouvements |> List.tryFind (fun m -> cle m.Mid = a.Movement) |> Option.filter (fun m ->
                    let propre = Doctor.normaliser (String.Join(" ", a.Keywords @ arrangements.Credits a))
                    let morceau = Meaning.identite m
                    mots |> List.exists (Meaning.dit propre) && mots |> List.forall (fun w -> Meaning.dit propre w || Meaning.ditExact morceau w))
                |> Option.map (fun m -> a, m))

    /// Ce que ces mots trouvent, pour le dock.
    member this.Search(demande: string) =
        let tous = Doctor.mouvementsDe racine
        let cherche = this.Chercher(demande, tous)
        let demande = cherche.mots
        let morceaux, passages =
            match cherche.trouve with
            | Meaning.Morceaux l -> l, []
            | Meaning.Passages l -> [], l
            | Meaning.Rien -> [], []
        {| movements = morceaux |> List.map (fun m -> cle m.Mid)
           arrangements = cherche.arrangements |> List.map (fun (a, _) -> a.Id)
           refused = (match cherche.refus with Some r -> String.Join(" ", r.Dits) | None -> "")   // rien d'autre qu'un refus
           total = passages.Length
           understood = demande   // les mots gardés
           passages =
            passages |> List.truncate 60 |> List.map (fun (m, p) ->
                let a, b, d = mesuresDe m p
                { Movement = cle m.Mid; Title = m.Titre; Rank = p.Rang; Bars = sprintf "%d-%d" a b; Seconds = d; Intent = p.Intention; Tags = p.Tags }) |}

    /// Joue `what` : numéros (28-39 1 12), morceaux, ou mots de sens. Ceux-ci choisissent un passage, qui continue jusqu'à la fin du
    /// morceau ; puis les autres choix, jusqu'à une autre demande. Rien trouvé : une erreur, et la musique continue.
    member this.Play(what: string, loop: bool) =
        let quoi = what.Split([| ' '; ',' |], StringSplitOptions.RemoveEmptyEntries) |> List.ofArray
        if quoi.IsEmpty then failwith "what to play? (numbers, titles or keywords)"
        if quoi |> List.forall (String.forall (fun c -> Char.IsDigit c || c = '-')) then
            let choisis = Selection.designer racine quoi   // designer lève une erreur lisible si rien ne correspond
            if go "play" then (boucler None; lancer choisis loop false false)
        else
            let tous = Doctor.mouvementsDe racine
            let cherche = this.Chercher(what, tous)
            match cherche.trouve with
            | _ when cherche.refus.IsSome -> conversation.Refuser("the dock", cherche.refus.Value); arrangementsChanges ()
            | Meaning.Morceaux l -> if go "play" then (boucler None; lancer l loop false false)
            | _ ->
                match this.Choix(what, "", tous, None) with
                | [] -> failwithf "nothing matches \"%s\", the music goes on" what
                | premier :: _ ->
                    if go "play" then
                        boucler None
                        this.Ajouter(premier, true)
                        suiteDAbord <- false
                        this.Passer()

    /// La dernière demande par mots s'entendra bientôt : rien devant elle, et ce qui joue lui cède la place.
    member _.Soon() = lock verrou (fun () -> passageEnBoucle.IsNone && etat.Playing && not etat.Paused && demandes.Length <= 1 && not arrangements.FirstIsSubmitted && cede ())

    /// Demande du chat, par des mots : prend la place de la musique de fond ou d'un autre passage demandé, à la fin du passage qu'on entend ou
    /// peu après (publier) ; passe après un arrangement ou un morceau choisi au dock. Rend ce qui viendra, en français (titre, ce que raconte le passage, mots gardés s'il a fallu en laisser) ; None : rien ne correspond, la musique enchaîne
    /// normalement. Morceaux validés seulement.
    member this.Ask(demande: string, par: string) =
        let valides = Doctor.mouvementsDe racine |> List.filter (fun m -> m.Statut = "validated")
        match this.Choix(demande, par, valides, None) with
        | [] -> None
        | premier :: _ ->
            this.Ajouter(premier, false)
            // les mots laissés de côté, que la banque ne connaît pas du tout
            if premier.Words <> demande then this.Miss demande
            if not etat.Playing && go "play" then this.Passer() else arrangementsChanges ()
            Some(premier.Title, premier.Label, (if premier.Words = demande then "" else premier.Words))

    /// « !play pas de vivaldi » : plus de cela pendant un temps. Rend les mots refusés ; None : ce n'est pas un refus.
    member this.Refuse(demande: string, par: string) =
        let valides = Doctor.mouvementsDe racine |> List.filter (fun m -> m.Statut = "validated")
        match (this.Chercher(demande, valides)).refus with
        | None -> None
        | Some r ->
            conversation.Refuser(par, r)
            arrangementsChanges ()
            Some(String.Join(", ", r.Dits), int Conversation.dureeRefus.TotalMinutes)

    /// Un passage précis : tout de suite, ou dans la playlist. `mots` : ceux qui l'ont trouvé ; le morceau continue alors jusqu'à sa
    /// fin, et les autres choix s'enchaînent. Sans mots : ce passage seul.
    member this.PlayPassage(movement: string, rank: int, maintenant: bool, mots: string) =
        match Doctor.mouvementsDe racine |> List.tryFind (fun m -> cle m.Mid = movement) with
        | None -> failwithf "no movement %s in the bank" movement
        | Some m ->
            match Doctor.passagesDe m |> List.tryFind (fun p -> p.Rang = rank && p.Debut.IsSome && p.Fin.IsSome) with
            | None -> failwithf "no passage %d in %s" rank movement
            | Some p ->
                let demande () =
                    let choix = if mots = "" then [] else this.Choix(mots, "", Doctor.mouvementsDe racine, Some(movement, rank))
                    match choix with
                    | d :: _ when d.Movement = movement && d.Rank = rank -> d
                    | _ ->
                        let a, b, _ = mesuresDe m p
                        this.Fabriquer(m, Some p, sprintf "%d-%d" a b, "", "")
                if not maintenant then
                    this.Ajouter(demande (), false)
                    arrangementsChanges ()
                elif go "passage" then
                    boucler None
                    this.Ajouter(demande (), true)
                    suiteDAbord <- false
                    this.Passer()

    /// Rejoue ce passage sans fin, dans cette version (0 : le morceau de la banque), à partir de maintenant. Déjà en boucle : seule la version
    /// change, au tour suivant. rank 0 : la boucle s'arrête, le passage se finit et la musique reprend son cours.
    member this.LoopPassage(movement: string, rank: int, arrangement: int) =
        if rank = 0 then boucler None
        else
            let connu =
                Doctor.mouvementsDe racine |> List.exists (fun m ->
                    cle m.Mid = movement && Doctor.passagesDe m |> List.exists (fun p -> p.Rang = rank && p.Debut.IsSome && p.Fin.IsSome))
            if not connu then failwithf "no passage %d in %s" rank movement
            if arrangement <> 0 && not (arrangements.Find arrangement |> Option.exists (fun a -> a.Movement = movement)) then failwith "this version no longer exists"
            match passageEnBoucle with
            | Some b when b.Movement = movement && b.Rank = rank -> suivreBoucle movement arrangement
            | _ ->
                if go "loop" then
                    boucler (Some {| Movement = movement; Rank = rank; Arrangement = arrangement |})
                    suiteDAbord <- false
                    this.Passer()

    member _.Unask(id: int) =
        // 0 : le fil, la musique reprend ensuite son cours
        lock verrou (fun () -> if id = 0 then fil <- [] else demandes <- demandes |> List.filter (fun d -> d.Id <> id))
        arrangementsChanges ()

    /// Mots clés d'un arrangement, pour le retrouver par la recherche.
    member _.SetKeywords(id: int, texte: string) = arrangements.SetKeywords(id, texte); arrangementsChanges ()

    /// Joue en boucle la musique de fond : les mouvements dont la partition est gravée (sinon les validés).
    /// Déjà en cours : rien n'est relancé (un second clic recommençait la boucle depuis le début).
    member _.PlayEngraved() =
        if passageEnBoucle.IsSome || not (etat.Playing && etat.Background) then
            let liste = parDefaut ()
            if liste.IsEmpty then failwith "nothing to play in the bank"
            if go "play" then (boucler None; lancer liste true true true)

    /// Les arrangements qu'on peut jouer, le plus récent d'abord, et la playlist (numéros, le prochain d'abord).
    member _.Arrangements() =
        let noms = Doctor.mouvementsDe racine |> List.map (fun m -> cle m.Mid, m.Titre) |> Map.ofList
        let file = arrangements.Queue
        let vues =
            arrangements.All() |> List.choose (fun a ->
                noms.TryFind a.Movement |> Option.map (fun titre ->
                    { Id = a.Id; Movement = a.Movement; Title = titre; Signature = arrangements.Signature a; Credits = arrangements.Credits a; Authors = a.Authors
                      From = a.From; Changes = a.Changes; Keywords = a.Keywords; Created = a.Created; Plays = a.Plays; Speed = a.Speed; Queued = List.contains a.Id file }))
        {| items = vues
           // l'essai en cours, à part : null s'il n'y en a pas
           trial = (arrangements.Trial |> Option.map (fun e -> box {| id = e.Id; movement = e.Movement; from = e.From |}) |> Option.toObj)
           queue = file; submitted = arrangements.FirstIsSubmitted; asked = demandes |> List.map (fun d -> { d with Then = [] }); chain = fil
           // ce que la boucle jouera si le chat ne demande rien ; inconnu pendant un refus (le tirage se fait à chaque morceau)
           background = (prochainDeFond () |> Option.bind (fun m -> noms.TryFind(cle m)) |> Option.defaultValue "")
           conversation = {| on = conversation.On; next = conversation.Next(mouvementJoue, derniersJoues ()); refused = conversation.Refused; unknown = conversation.Unknown |} |}

    /// Ce qu'on refuse, et la réponse au chat ; "" si c'était déjà refusé.
    member private _.Ecarter(qui: string, r: Listening.Refus) =
        let mots, dits = String.Join(" ", r.Dits), String.Join(", ", r.Dits)
        let deja = conversation.Refused |> List.exists (fun e -> e.Words = mots)
        conversation.Refuser(qui, r)
        arrangementsChanges ()
        if deja then "" else $"c'est noté, à éviter pendant {int Conversation.dureeRefus.TotalMinutes} minutes : {dits}."

    /// Ce que le bot dit d'un sujet nouveau : le stream a jusqu'à 30 s de retard, sans réponse on croirait que rien ne se passe.
    member private _.Annonce(s: Listening.Sujet) =
        let mots = String.Join(" ", s.Mots)
        match conversation.Next(mouvementJoue, derniersJoues ()) with
        | c :: _ when c.Words = mots ->
            let bientot =
                lock verrou (fun () -> etat.Playing && not etat.Paused && cede () && not vouluEntendu && demandes.IsEmpty && arrangements.Queue.IsEmpty)
                && (conversation.Attend(mouvementJoue, derniersJoues ())).IsSome
            if bientot then $"« {mots} », c'est noté, à entendre d'ici une minute environ : {c.Title}." else $"« {mots} », c'est noté pour la suite : {c.Title}."
        | _ -> $"« {mots} », c'est noté pour la suite."

    /// Un message du chat, hors commande : ce qu'il évoque prépare la suite. Morceaux validés seulement. Rend la réponse du bot, sans le nom ;
    /// "" : rien à dire (rien compris, ou on en parlait déjà).
    member this.Listen(qui: string, message: string) : string =
        if not conversation.On then ""
        else
            let v = this.Vocabulaire()
            let arranges = arrangements.All()
            let refuse = snd (this.Separer message)
            let version (m: Doctor.Mouvement) (a: Arrangements.Arrangement) : Conversation.Candidat =
                { Mouvement = m; Passages = []; Arrangement = a.Id; Signature = arrangements.Signature a; Sons = a.Sounds }
            let entendu = v.Ecouter(message, arranges |> List.collect (fun a -> arrangements.Credits a) |> List.distinct)
            // les mots clés des arrangements valent un mot de sens : après un titre, une version ou un compositeur
            let motsCles = v.MotsCles(message, arranges |> List.collect (fun a -> a.Keywords))
            let parMotsCles: Conversation.Candidat list =
                if motsCles.IsEmpty then []
                else
                    let valides = Doctor.mouvementsDe racine |> List.filter (fun m -> m.Statut = "validated")
                    let combien (a: Arrangements.Arrangement) = motsCles |> List.filter (fun k -> List.contains k a.Keywords) |> List.length
                    let plus = arranges |> List.map combien |> List.max
                    arranges |> List.filter (fun a -> combien a = plus) |> List.choose (fun a ->
                        valides |> List.tryFind (fun m -> cle m.Mid = a.Movement)
                        |> Option.filter (fun m -> match refuse with Some r -> (Listening.Vocabulaire.Garder(r, a.Sounds, m, [])).IsSome | None -> true)
                        |> Option.map (fun m -> version m a))
            let entendu =
                match entendu with
                | _ when parMotsCles.IsEmpty -> entendu
                | Listening.Envie s when s.Nature = Listening.Sens -> Listening.Envie { s with Mots = List.distinct (s.Mots @ motsCles) }
                | Listening.Envie _ -> entendu
                | _ -> Listening.Envie { Nature = Listening.Sens; Mots = motsCles; Choix = []; Auteur = "" }
            match entendu, refuse with
            | Listening.Rejet _, Some r
            | (Listening.Rien | Listening.Inconnu _), Some r -> this.Ecarter(qui, r)
            | entendu, _ ->
            match entendu with
            | Listening.Rien -> ""
            | Listening.Inconnu mots -> conversation.Noter mots; arrangementsChanges (); ""
            | Listening.Rejet r -> this.Ecarter(qui, r)
            | Listening.Envie s ->
                let candidats: Conversation.Candidat list =
                    if s.Nature = Listening.Version then
                        let valides = Doctor.mouvementsDe racine |> List.filter (fun m -> m.Statut = "validated")
                        arranges |> List.filter (fun a -> List.contains s.Auteur a.Authors) |> List.choose (fun a ->
                            valides |> List.tryFind (fun m -> cle m.Mid = a.Movement && (s.Choix.IsEmpty || s.Choix |> List.exists (fun (x, _) -> x.Mid = m.Mid)))
                            |> Option.filter (fun m -> match refuse with Some r -> (Listening.Vocabulaire.Garder(r, a.Sounds, m, [])).IsSome | None -> true)
                            |> Option.map (fun m -> version m a))
                    else
                        (if s.Nature = Listening.Sens then parMotsCles else [])
                        @ (s.Choix |> List.collect (fun (m, p) ->
                            // l'original est refusé en ce moment : ses arrangements qui n'ont pas ce qu'on refuse
                            let autres =
                                if conversation.Permis(m, Map.empty) then []
                                else arranges |> List.filter (fun a -> a.Movement = cle m.Mid && conversation.Permis(m, a.Sounds)) |> List.map (version m)
                            { Mouvement = m; Passages = p; Arrangement = 0; Signature = ""; Sons = Map.empty } :: autres))
                let connu = conversation.Connu s
                if not (conversation.Entendre(qui, s, candidats)) then ""
                else
                    arrangementsChanges ()
                    if connu then "" else this.Annonce s

    /// Les mots d'une demande que la banque ne connaît pas, comptés : ils pourront enrichir les synonymes.
    member this.Miss(demande: string) =
        let valides = Doctor.mouvementsDe racine |> List.filter (fun m -> m.Statut = "validated")
        conversation.Noter(
            Meaning.mots demande |> List.filter (fun w -> w.Length >= 4 && Seq.forall Char.IsLetter w && this.Comprendre(w, valides) = "" && (snd (this.Separer("sans " + w))).IsNone) |> List.truncate 5)

    member _.SwitchConversation(oui: bool) = conversation.Switch oui; arrangementsChanges ()
    /// Pas ce morceau, pendant un temps.
    member _.DropFromConversation(movement: string) =
        match Doctor.mouvementsDe racine |> List.tryFind (fun m -> cle m.Mid = movement) with
        | None -> failwithf "no movement %s in the bank" movement
        | Some m ->
            conversation.Refuser("the dock", { Dits = [ m.Titre ]; Instruments = []; Morceaux = [ m ]; Passage = fun _ -> false })
            arrangementsChanges ()
    /// Lève un refus, par ses mots.
    member _.AllowAgain(mots: string) = conversation.Lever mots; arrangementsChanges ()

    /// Garder une version de ce mouvement l'écrit dans le morceau : il n'est pas encore validé, et cette banque est celle où l'on valide.
    member private _.DansLeMorceau(m: Doctor.Mouvement) = m.Statut <> "validated" && Directory.Exists(Path.Combine(racine, ".git"))

    /// Un morceau validé de cette machine : on n'y écrit que si on le demande (PutInPiece).
    member private _.Verrouille(m: Doctor.Mouvement) = m.Statut = "validated" && Directory.Exists(Path.Combine(racine, ".git"))

    /// Les voix d'un mouvement (fichier de partition ou joué ; "" : celui qui joue) et les sons du catalogue, dans une version :
    /// 0 le morceau de la banque, sinon un arrangement ; -1 : celle qu'on entend, ou celle qu'on est en train de fabriquer.
    member this.Voices(movement: string, arrangement: int) =
        let voulu = if movement = "" then etat.Movement else movement
        match Doctor.mouvementsDe racine |> List.tryFind (fun m -> cle m.Mid = voulu || cle (joue m) = voulu) with
        | None -> failwith (if voulu = "" then "nothing is playing" else sprintf "no movement %s in the bank" voulu)
        | Some m ->
            let mvt = cle m.Mid
            let fichier = joue m
            let ici = etat.Movement = cle fichier
            let version =
                if arrangement >= 0 then
                    match arrangements.Find arrangement with
                    | Some a when a.Movement = mvt -> Some a
                    | None when arrangement = 0 -> None
                    | _ -> failwithf "no arrangement A%d of %s" arrangement mvt
                elif ici then
                    match entendu |> Option.bind (fun a -> arrangements.Find a.Id) with
                    | Some a -> Some a
                    | None -> arrangements.Trial |> Option.filter (fun a -> a.Movement = mvt)
                else arrangements.Trial |> Option.filter (fun a -> a.Movement = mvt)
            let choisis = version |> Option.map (fun a -> a.Sounds) |> Option.defaultValue Map.empty
            let entendus = if ici then Some(entendu |> Option.map (fun a -> a.Sounds) |> Option.defaultValue Map.empty) else None
            let notes = (Midi.lire fichier).Pistes |> List.map (fun p -> p.Nom, fst (Midi.notes p)) |> List.filter (fun (_, ns) -> not ns.IsEmpty) |> Map.ofList
            let mixage = version |> Option.map (fun a -> a.Mix) |> Option.defaultValue Map.empty
            let mixageEntendu = if ici then entendu |> Option.map (fun a -> a.Mix) |> Option.defaultValue Map.empty else Map.empty
            // les passages réglés à part par cette version ont leur voix, en plus de ceux écrits dans le morceau
            let enPassages = Seq.append (choisis |> Map.keys) (mixage |> Map.keys) |> Seq.filter Instrumentation.estPartie |> Seq.distinct |> List.ofSeq
            let ecrites = Instrumentation.voixPour racine fichier |> List.map Instrumentation.nomVoix |> set
            // l'équilibre de départ dépend du son choisi
            let depart =
                Instrumentation.voixAvecParties choisis enPassages racine fichier
                |> List.map (fun v -> Instrumentation.nomVoix v, v) |> Map.ofList
            let dansLeMorceau = this.DansLeMorceau m
            let joues =
                let descriptif = Path.ChangeExtension(fichier.Replace(".played.mid", ".mid"), ".toml")
                passagesJoues.GetOrAdd((fichier, File.GetLastWriteTimeUtc fichier, File.GetLastWriteTimeUtc descriptif), fun _ -> Player.passagesJoues racine fichier)
            let catalogue = Instrumentation.lireCatalogue racine
            let etiquettes = Instrumentation.lireEtiquettes racine
            let nomsPlugins = Instrumentation.lireNomsPlugins racine
            let voix =
                Instrumentation.voixAvecParties Map.empty enPassages racine fichier |> List.map (fun v ->
                    let nom = Instrumentation.nomVoix v
                    let hauteurs = notes.TryFind v.Piste |> Option.defaultValue [] |> List.map (fun n -> n.Hauteur)
                    let garde =
                        match depart.TryFind nom with
                        | Some d when dansLeMorceau && d.Rendu.Vst <> "" -> d.Gain
                        | Some d when dansLeMorceau && d.Volume > 0 && d.Rendu.Vst = "" && (catalogue.TryFind d.Son |> Option.exists (fun r -> r.Volume > 0)) ->
                            int (round (40.0 * log10 (float d.Volume / float catalogue[d.Son].Volume)))
                        | _ -> 0
                    let bas, haut = match depart.TryFind nom with Some d -> Instrumentation.ecartsDuCurseur garde d | None -> 0, 0
                    { Voice = nom
                      Of = (if Instrumentation.estPartie nom then Instrumentation.pisteDePartie nom else "")
                      Bars = (if Instrumentation.estPartie nom then Instrumentation.mesuresDePartie nom else "")
                      Passages = joues.TryFind nom |> Option.defaultValue []
                      Removable = Instrumentation.estPartie nom && not (ecrites.Contains nom)
                      Name = v.Nom; Family = v.Rendu.Famille; Sound = v.Son
                      Playing = (match entendus with Some s -> s.TryFind nom |> Option.defaultValue v.Son | None -> "")
                      Chosen = choisis.TryFind nom |> Option.defaultValue ""
                      Mix = mixage.TryFind nom |> Option.defaultValue Instrumentation.dosageNeutre
                      Heard = mixageEntendu.TryFind nom |> Option.defaultValue Instrumentation.dosageNeutre
                      Bottom = bas
                      Top = haut
                      Kept = garde
                      Balance =
                        (match depart.TryFind nom with
                         | Some d when d.Rendu.Vst <> "" -> d.Gain
                         | Some d when d.Volume > 0 && (catalogue.TryFind d.Son |> Option.exists (fun r -> r.Volume > 0)) -> int (round (40.0 * log10 (float d.Volume / float catalogue[d.Son].Volume)))
                         | _ -> 0)
                      Reverb = (match depart.TryFind nom with Some d -> d.Rendu.Salle | None -> 0)
                      Pan = (match depart.TryFind nom with Some d -> d.Place | None -> 0)
                      Synth = (catalogue.TryFind(choisis.TryFind nom |> Option.defaultValue v.Son) |> Option.map SynthTone.modele |> Option.defaultValue "")
                      Tone = depart.TryFind nom |> Option.bind (fun d -> d.Tone)
                      Play =
                        (depart.TryFind nom |> Option.bind (fun d -> d.Rendu.Intentions)
                         |> Option.map (fun j -> { SlurOnset = int j.Entree; SlurGap = int j.FinLiaison; RepeatGap = int j.Repetition; RiseMs = int j.Montee; FallMs = int j.Extinction; Max = int Instrumentation.partMax }))
                      Mono = (notes.TryFind v.Piste |> Option.map Midi.monophonique |> Option.defaultValue true)
                      Lowest = (if hauteurs.IsEmpty then -1 else List.min hauteurs)
                      Highest = (if hauteurs.IsEmpty then -1 else List.max hauteurs) })
            let sons =
                // un remplaçant (« -stand-in ») ne se choisit pas : il ne joue que si le plugin n'est pas prêt ; ni un son gardé pour un
                // autre usage que les partitions, sauf si cette version l'a déjà
                let horsPartitions = Instrumentation.lireHorsPartitions racine
                let deja = choisis.Values |> Set.ofSeq
                catalogue |> Map.toList |> List.filter (fun (nom, _) -> not (nom.EndsWith "-stand-in") && (deja.Contains nom || not (horsPartitions.ContainsKey nom))) |> List.map (fun (nom, r) ->
                    let bas, haut =
                        if r.Sfz = "" then SynthTone.etendueDe r |> Option.defaultValue (-1, -1)
                        else etendues.GetOrAdd(r.Sfz, fun _ -> Instrumentation.etendue racine r |> Option.defaultValue (-1, -1))
                    let categorie, tags = etiquettes.TryFind nom |> Option.defaultValue ("", [])
                    let synthe = r.Vst <> "" && r.Famille = "synths"
                    { Sound = nom; Family = r.Famille; Kind = (if synthe then "Synths" else "Samples")
                      Group = (if synthe then (nomsPlugins.TryFind r.Vst |> Option.defaultWith (fun () -> IO.Path.GetFileNameWithoutExtension r.Vst)) + (if categorie = "" then "" else " · " + categorie) else r.Famille)
                      Tags = tags; Mono = SynthTone.monophonique r; Synth = SynthTone.modele r; Lowest = bas; Highest = haut })
            let passages = Instrumentation.passagesDe fichier |> List.map (fun (mesures, repere) -> {| bars = mesures; mark = repere |})
            {| movement = mvt; title = m.Titre; arrangement = (match version with Some a -> a.Id | None -> 0); inPiece = dansLeMorceau; locked = this.Verrouille m; voices = voix; sounds = sons; families = Instrumentation.familles; passages = passages; synths = SynthKnobs.tous
               copied = (match orchestrationCopiee with Some(titre, _) -> titre | None -> "") |}

    /// Retient l'orchestration de cette version : pour chaque voix, son son et ses réglages tels qu'on les entend, sans les passages réglés à part.
    member this.CopyOrchestration(movement: string, arrangement: int) =
        let vues = this.Voices(movement, arrangement)
        let copie =
            [ for v in vues.voices do
                if v.Of = "" then
                    { Instrument = instrumentDe v; Sound = (if v.Chosen = "" then v.Sound else v.Chosen)
                      Mix = reglagesEntiers v } ]
        orchestrationCopiee <- Some(vues.title, copie)
        arrangementsChanges ()
        {| copied = vues.title; count = copie.Length |}

    /// Donne à chaque voix de cette version le son et les réglages du même instrument dans l'orchestration retenue : un essai, comme un son choisi.
    /// Restent comme elles étaient : les voix sans pareille là-bas, et celles à accords quand le son ne joue qu'une note à la fois.
    member this.PasteOrchestration(movement: string, arrangement: int, author: string) =
        let copie = match orchestrationCopiee with Some(_, c) -> c | None -> failwith "copy an orchestration first"
        let vues = this.Voices(movement, arrangement)
        // deux voix du même instrument (les mains d'un piano) se répondent dans l'ordre
        let numerotees (cle: 'a -> string) (l: 'a list) =
            l |> List.mapi (fun i x -> (cle x, l |> List.take i |> List.filter (fun y -> cle y = cle x) |> List.length), x)
        let sources = numerotees (fun (c: VoixCopiee) -> c.Instrument) copie |> Map.ofList
        let monos = vues.sounds |> List.filter (fun s -> s.Mono) |> List.map (fun s -> s.Sound) |> set
        let connus = vues.sounds |> List.map (fun s -> s.Sound) |> set
        let paires, restes =
            numerotees instrumentDe (vues.voices |> List.filter (fun v -> v.Of = ""))
            |> List.map (fun (cle, v) -> v, sources.TryFind cle |> Option.filter (fun c -> connus.Contains c.Sound && (v.Mono || not (monos.Contains c.Sound))))
            |> List.partition (fun (_, c) -> c.IsSome)
        // celles dont l'instrument est là-bas, mais avec un son qui ne sait pas jouer leurs accords
        let trop, restes =
            restes |> List.map (fun (v, _) -> v.Name, (numerotees instrumentDe (vues.voices |> List.filter (fun x -> x.Of = "")) |> List.find (fun (_, x) -> x.Voice = v.Voice) |> fst |> sources.TryFind))
            |> List.partition (fun (_, c) -> match c with Some c -> connus.Contains c.Sound | None -> false)
        let trop = trop |> List.map (fun (nom, c) -> {| name = nom; sound = c.Value.Sound |})
        if paires.IsEmpty then failwithf "no instrument in common with the copied orchestration"
        let numero (a: Arrangements.Arrangement option) = match a with Some a -> a.Id | None -> 0
        let avecSons =
            (vues.arrangement, paires) ||> List.fold (fun id (v, c) ->
                let son = c.Value.Sound
                numero (arrangements.Modify(vues.movement, id, v.Voice, Arrangements.Son(if son = v.Sound then "" else son), author)))
        // les écarts se comptent depuis l'équilibre de ce mouvement, qui dépend du son
        let avec = this.Voices(vues.movement, avecSons).voices |> List.map (fun v -> v.Voice, v) |> Map.ofList
        let resultat =
            (avecSons, paires) ||> List.fold (fun id (v, c) ->
                let v, m = avec[v.Voice], c.Value.Mix
                let voulu = dosagePossible v { m with Level = m.Level - v.Balance; Reverb = m.Reverb - v.Reverb; Pan = m.Pan - v.Pan }
                numero (arrangements.Modify(vues.movement, id, v.Voice, Arrangements.Mixage voulu, author)))
        suivreBoucle vues.movement resultat
        arrangementsChanges ()
        if not etat.Playing then
            Doctor.mouvementsDe racine |> List.tryFind (fun m -> cle m.Mid = vues.movement)
            |> Option.iter (fun m -> Player.ouvrirDAvance racine config.OscHost config.OscPort (match arrangements.Find resultat with Some a -> a.Sounds | None -> Map.empty) (joue m))
        {| voices = this.Voices(vues.movement, resultat); pasted = paires.Length; left = restes |> List.map fst
           chords = trop |}

    /// Change le son d'une voix ("" : celui du descriptif) en partant de cette version : un essai, que seul
    /// `KeepArrangement` enregistre (Arrangements.fs).
    member this.ChooseSound(movement: string, arrangement: int, voice: string, sound: string, author: string) =
        let vues = this.Voices(movement, arrangement)
        match vues.voices |> List.tryFind (fun v -> v.Voice = voice) with
        | None -> failwithf "no voice %s in %s" voice vues.movement
        | Some v ->
            if sound <> "" && not (vues.sounds |> List.exists (fun s -> s.Sound = sound)) then failwithf "no sound %s in the catalog" sound
            if not v.Mono && sound <> v.Sound && sound <> v.Chosen && vues.sounds |> List.exists (fun s -> s.Sound = sound && s.Mono) then
                failwithf "%s plays one note at a time, and %s plays chords" sound v.Name
            // un passage ajouté par cette version existe par son son : il le garde même si c'est celui de sa voix
            let resultat = arrangements.Modify(vues.movement, vues.arrangement, voice, Arrangements.Son(if sound = v.Sound && not (v.Removable && sound <> "") then "" else sound), author)
            // un autre son : ses propres intentions et réglages, pas celles réglées pour le précédent ; le volume reste
            let resultat =
                match resultat |> Option.bind (fun a -> a.Mix.TryFind voice |> Option.map (fun d -> a, d)) with
                | Some(a, d) when (if sound = "" then v.Sound else sound) <> (if v.Chosen = "" then v.Sound else v.Chosen) && (d.SlurOnset.IsSome || d.SlurGap.IsSome || d.RepeatGap.IsSome || d.Tone.IsSome) ->
                    arrangements.Modify(vues.movement, a.Id, voice, Arrangements.Mixage { d with SlurOnset = None; SlurGap = None; RepeatGap = None; Tone = None }, author)
                | _ -> resultat
            suivreBoucle vues.movement (match resultat with Some a -> a.Id | None -> 0)
            arrangementsChanges ()
            if not etat.Playing then
                Doctor.mouvementsDe racine |> List.tryFind (fun m -> cle m.Mid = vues.movement)
                |> Option.iter (fun m -> Player.ouvrirDAvance racine config.OscHost config.OscPort (match resultat with Some a -> a.Sounds | None -> Map.empty) (joue m))
            this.Voices(vues.movement, (match resultat with Some a -> a.Id | None -> 0))

    /// Règle à part l'un des passages du morceau sur une voix : il part avec le son qu'a la voix dans cette version, puis se règle comme elle.
    member this.AddPassage(movement: string, arrangement: int, voice: string, bars: string, author: string) =
        let vues = this.Voices(movement, arrangement)
        match vues.voices |> List.tryFind (fun v -> v.Voice = voice && v.Of = "") with
        | None -> failwithf "no voice %s in %s" voice vues.movement
        | Some v ->
            if not (vues.passages |> List.exists (fun p -> p.bars = bars)) then failwithf "bars %s are not one of the passages of %s" bars vues.movement
            if not (List.contains bars v.Passages) then failwithf "%s does not play in bars %s" v.Name bars
            let nom = Instrumentation.nomPartie voice bars
            if vues.voices |> List.exists (fun x -> x.Voice = nom) then vues
            else
                let resultat = arrangements.Modify(vues.movement, vues.arrangement, nom, Arrangements.Son(if v.Chosen <> "" then v.Chosen else v.Sound), author)
                suivreBoucle vues.movement (match resultat with Some a -> a.Id | None -> 0)
                arrangementsChanges ()
                this.Voices(vues.movement, (match resultat with Some a -> a.Id | None -> 0))

    /// Retire un passage ajouté par cette version : son son et son mixage partent, ses notes reviennent à leur voix.
    member this.RemovePassage(movement: string, arrangement: int, voice: string, author: string) =
        let vues = this.Voices(movement, arrangement)
        match vues.voices |> List.tryFind (fun v -> v.Voice = voice) with
        | Some v when v.Removable ->
            if etat.SoloMovement = vues.movement && etat.SoloVoice = voice then this.Solo(vues.movement, "")
            let apresSon = arrangements.Modify(vues.movement, vues.arrangement, voice, Arrangements.Son "", author)
            let resultat = arrangements.Modify(vues.movement, (match apresSon with Some a -> a.Id | None -> 0), voice, Arrangements.Mixage Instrumentation.dosageNeutre, author)
            suivreBoucle vues.movement (match resultat with Some a -> a.Id | None -> 0)
            arrangementsChanges ()
            this.Voices(vues.movement, (match resultat with Some a -> a.Id | None -> 0))
        | Some _ -> failwithf "%s is written in the piece: it cannot be removed here" voice
        | None -> failwithf "no voice %s in %s" voice vues.movement

    /// Joue un arrangement tout de suite ; ensuite la suite en cours reprend (la musique de fond si rien ne jouait).
    /// Cette version est-elle celle qu'on entend, hors d'un fondu ?
    member private _.Entendue(movement: string, arrangement: int) =
        etat.Playing && etat.Movement <> "" && (entendu |> Option.map (fun a -> a.Id) |> Option.defaultValue 0) = arrangement
        && (mouvementJoue |> Option.exists (fun m -> cle m.Mid = movement))

    member private _.FaireEntendre(dosages: Map<string, Instrumentation.Dosage>) =
        jeter "mix changed while playing"
        commandes.Enqueue(Player.Doser(etat.Movement, dosages))
        hub.Doser dosages

    /// Pendant qu'on tire un curseur : on entend ce mixage, sans rien enregistrer.
    member this.PreviewMix(movement: string, arrangement: int, voice: string, dosage: Instrumentation.Dosage) =
        if this.Entendue(movement, arrangement) then
            dockPrendLaMain ()
            let actuels = entendu |> Option.map (fun a -> a.Mix) |> Option.defaultValue Map.empty
            this.FaireEntendre(actuels.Add(voice, { dosage with Level = max (Instrumentation.curseurMin - Instrumentation.curseurMax) (min (Instrumentation.curseurMax - Instrumentation.curseurMin) dosage.Level); Tone = dosage.Tone |> Option.map Instrumentation.toneDansBornes }))

    /// Cette version, réglée au curseur, devient celle qu'on montre, et celle qu'on entend si `direct`.
    member private this.Adopter(mouvement: string, resultat: Arrangements.Arrangement option, direct: bool) =
        suivreBoucle mouvement (match resultat with Some a -> a.Id | None -> 0)
        if direct then
            // la version qu'on entend devient celle-ci ; ses sons restent ceux qui jouent
            let sons = entendu |> Option.map (fun a -> a.Sounds) |> Option.defaultValue Map.empty
            this.FaireEntendre(resultat |> Option.map (fun a -> a.Mix) |> Option.defaultValue Map.empty)
            // et ses intentions aussi : elles se calculent avec les notes, on les entendra au prochain départ ou en y passant
            let mixAvant = entendu |> Option.map (fun a -> a.Mix) |> Option.defaultValue Map.empty
            let mixEntendu (mix: Map<string, Instrumentation.Dosage>) =
                Set.union (mix |> Map.toList |> List.map fst |> set) (mixAvant |> Map.toList |> List.map fst |> set) |> Set.toList
                |> List.map (fun nom ->
                    let lire (m: Map<string, Instrumentation.Dosage>) = m.TryFind nom |> Option.defaultValue Instrumentation.dosageNeutre
                    let avant = lire mixAvant
                    nom, { lire mix with SlurOnset = avant.SlurOnset; SlurGap = avant.SlurGap; RepeatGap = avant.RepeatGap })
                |> List.filter (fun (_, d) -> d <> Instrumentation.dosageNeutre) |> Map.ofList
            entendu <-
                match resultat with
                | Some a -> Some { a with Sounds = sons; Mix = mixEntendu a.Mix }
                | None -> None
            resultat |> Option.iter (fun a -> arrangements.Dequeue a.Id)
            changer (fun e ->
                { e with
                    Arrangement = resultat |> Option.map (fun a -> a.Id) |> Option.defaultValue 0
                    Signature = resultat |> Option.map arrangements.Signature |> Option.defaultValue "" })
        arrangementsChanges ()
        this.Voices(mouvement, (match resultat with Some a -> a.Id | None -> 0))

    /// Toute la réverbération d'une version, de `change` en plus ou en moins (0 à 127 par voix) : les écarts entre les voix restent, sauf au bout de la course.
    /// `essai` : on l'entend, rien n'est enregistré.
    member this.ShiftReverb(movement: string, arrangement: int, change: int, author: string, essai: bool) =
        let direct = this.Entendue(movement, arrangement)
        let vues = this.Voices(movement, arrangement)
        let decale (v: Voice) (d: Instrumentation.Dosage) = { d with Reverb = max 0 (min 127 (v.Reverb + d.Reverb + change)) - v.Reverb }
        if essai then
            if direct then
                dockPrendLaMain ()
                this.FaireEntendre(vues.voices |> List.map (fun v -> v.Voice, decale v v.Heard) |> Map.ofList)
            vues
        else
            if direct then dockPrendLaMain ()
            let numero (a: Arrangements.Arrangement option) = match a with Some a -> a.Id | None -> 0
            let id =
                (vues.arrangement, vues.voices) ||> List.fold (fun id v ->
                    numero (arrangements.Modify(vues.movement, id, v.Voice, Arrangements.Mixage(decale v v.Mix), author)))
            this.Adopter(vues.movement, arrangements.Find id, direct)

    /// Règle le mixage d'une voix : un essai, comme un son, mais qu'on entend tout de suite si c'est la
    /// version qui joue.
    member this.SetMix(movement: string, arrangement: int, voice: string, dosage: Instrumentation.Dosage, author: string) =
        let direct = this.Entendue(movement, arrangement)
        if direct then dockPrendLaMain ()
        let vues = this.Voices(movement, arrangement)
        match vues.voices |> List.tryFind (fun v -> v.Voice = voice) with
        | None -> failwithf "no voice %s in %s" voice vues.movement
        | Some v ->
            let voulu = dosagePossible v dosage
            let resultat = arrangements.Modify(vues.movement, vues.arrangement, voice, Arrangements.Mixage voulu, author)
            this.Adopter(vues.movement, resultat, direct)

    /// N'entendre qu'une voix de ce mouvement ("" : toutes), jusqu'au morceau suivant. Rien n'en est gardé.
    member _.Solo(movement: string, voice: string) =
        changer (fun e -> { e with SoloMovement = (if voice = "" then "" else movement); SoloVoice = voice })
        if etat.Movement <> "" && partitionDe etat.Movement = movement then
            jeter "a voice alone"
            commandes.Enqueue(Player.Isoler(etat.Movement, voice))

    /// Tempo du mouvement joué, en % (50 à 150) de celui du morceau, jusqu'au morceau suivant. Rien n'en est gardé.
    member _.SetSpeed(v: int) =
        if etat.Movement = "" then failwith "nothing is playing: the tempo follows the movement being played"
        let v = max 50 (min 150 v)
        dockPrendLaMain ()
        tempo <- partitionDe etat.Movement, v
        commandes.Enqueue(Player.Vitesse v)

    /// Indications de tempo d'un mouvement (fichier de partition ou joué), telles qu'on les entend.
    member this.Tempos(movement: string) =
        match Doctor.mouvementsDe racine |> List.tryFind (fun m -> cle m.Mid = partitionDe movement) with
        | None -> failwithf "no movement %s in the bank" movement
        | Some m ->
            {| movement = cle m.Mid; canKeep = this.DansLeMorceau m; lastBar = TempoMarks.derniereMesure m.Mid
               marks = TempoMarks.lire racine m.Mid |> List.map (fun r -> {| bar = r.Bar; beat = r.Beat; name = r.Name; bpm = r.Bpm; unit = r.Unit; gradual = r.Gradual; own = r.Own |}) |}

    /// Écrit des tempos dans un morceau pas encore validé et refait sa version jouée ; on l'entend à sa prochaine lecture, ou au tour de boucle suivant.
    member this.KeepTempos(movement: string, changements: (int * float * float option) list) =
        lock verrouTempos (fun () ->
            match Doctor.mouvementsDe racine |> List.tryFind (fun m -> cle m.Mid = partitionDe movement) with
            | Some m when this.DansLeMorceau m ->
                // refaire une version périmée changerait aussi autre chose que le tempo
                if Etapes.etatInterpreter racine m.Mid (Empreintes.lire m.Oeuvre.Dossier) <> Empreintes.AJour then
                    failwith "this piece is not up to date: rebuild it first (bank run), listen, then set its tempos"
                TempoMarks.enregistrer racine m.Mid changements (fun () -> Etapes.interpreter racine m.Oeuvre m.Mid)
                // le tempo est maintenant dans le morceau : le curseur d'essai ne s'y ajoute pas
                if fst tempo = cle m.Mid then tempo <- "", 100
                this.Tempos movement
            | Some _ -> failwith "this piece is validated, or the bank is not on this machine: its tempos cannot be changed here"
            | None -> failwithf "no movement %s in the bank" movement)

    // ---- la page des spectateurs (Page.fs) : morceaux validés seulement, et rien de ce qui se passe dans le serveur

    member private _.Valide(movement: string) =
        match Doctor.mouvementsDe racine |> List.tryFind (fun m -> m.Statut = "validated" && cle m.Mid = movement) with
        | Some m -> m
        | None -> raise (Arrangements.Spectateur "Ce morceau n'est pas disponible.")

    member _.PageWorks() =
        let tous = arrangements.All()
        Doctor.mouvementsDe racine |> List.filter (fun m -> m.Statut = "validated") |> Doctor.ranger
        |> List.map (fun r ->
            let m = r.Mouvement
            {| movement = cle m.Mid; title = m.Titre; short = r.Court; group = r.Groupe; composer = r.Compositeur; seconds = m.Duree
               versions = tous |> List.filter (fun a -> a.Movement = cle m.Mid) |> List.truncate 30 |> List.map (fun a -> {| id = a.Id; authors = arrangements.Credits a |> List.truncate 4; keywords = a.Keywords |}) |})

    member this.PageVoices(movement: string, from: int) =
        let m = this.Valide movement
        if from <> 0 && not (arrangements.All() |> List.exists (fun a -> a.Id = from && a.Movement = cle m.Mid)) then raise (Arrangements.Spectateur "Cette version n'existe plus.")
        let v = this.Voices(movement, from)
        {| movement = movement; title = v.title; from = from; speed = tempoGarde (arrangements.Find from)
           voices = v.voices |> List.map (fun x -> {| voice = x.Voice; name = x.Name; original = x.Sound; chosen = x.Chosen; mix = {| level = x.Mix.Level; reverb = x.Mix.Reverb; pan = x.Mix.Pan; tone = x.Mix.Tone |}; tone = (if x.Chosen = "" then x.Tone else None); mono = x.Mono; lowest = x.Lowest; highest = x.Highest |})
           sounds = v.sounds |> List.map (fun s -> {| sound = s.Sound; family = s.Family; kind = s.Kind; group = s.Group; tags = s.Tags; mono = s.Mono; synth = s.Synth; lowest = s.Lowest; highest = s.Highest |})
           synths = v.synths |}

    /// Les arrangements à télécharger, le dernier joué d'abord. on : ce serveur en enregistre.
    member _.PageDownloads() =
        let mouvements = Doctor.mouvementsDe racine |> List.map (fun m -> cle m.Mid, m) |> Map.ofList
        {| on = enregistrements.IsSome
           items =
            enregistrements |> Option.map (fun l -> l.List()) |> Option.defaultValue [] |> List.truncate 50
            |> List.choose (fun f ->
                match arrangements.Find f.id with
                | Some a when mouvements.ContainsKey a.Movement ->
                    let m = mouvements[a.Movement]
                    Some {| id = f.id; title = m.Titre; composer = m.Compositeur; authors = arrangements.Credits a |> List.truncate 4; until = f.until; size = f.size |}
                | _ -> None) |}

    /// Le fichier d'un arrangement et le nom sous lequel il se garde.
    member _.PageDownload(id: int) =
        match enregistrements |> Option.bind (fun l -> l.File id), arrangements.Find id with
        | Some chemin, Some a ->
            let titre = Doctor.mouvementsDe racine |> List.tryFind (fun m -> cle m.Mid = a.Movement) |> Option.map (fun m -> m.Compositeur + " - " + m.Titre) |> Option.defaultValue "arrangement"
            chemin, (titre.Replace(" — ", " - ") |> String.map (fun c -> if Char.IsLetterOrDigit c || c = '-' || c = '.' || c = '\'' then c else ' ')) + sprintf " (n° %d).mp3" id
        | _ -> raise (Arrangements.Spectateur "Ce fichier n'est plus disponible.")

    member _.PageNow() =
        let titre, compositeur = mouvementJoue |> Option.map (fun m -> m.Titre, m.Compositeur) |> Option.defaultValue ("", "")
        let joue = etat.Playing && etat.Movement <> ""
        {| playing = joue; title = (if joue then titre else ""); composer = (if joue then compositeur else "")
           authors = (if joue then entendu |> Option.map (fun a -> if Arrangements.estEssai a.Id then [] else arrangements.Credits a) |> Option.defaultValue [] |> List.truncate 4 else []) |}

    /// Les arrangements de ce compte, le dernier d'abord. `chaine` : c'est le compte de la chaîne. ahead : combien passent avant lui ; -1 : il n'attend plus.
    member _.PageMine(owner: string, chaine: bool) =
        let titres = Doctor.mouvementsDe racine |> List.map (fun m -> cle m.Mid, m.Titre) |> Map.ofList
        let file = arrangements.Queue
        arrangements.All() |> List.filter (estASoi owner chaine) |> List.truncate 20
        |> List.map (fun a ->
            {| id = a.Id; movement = a.Movement; title = titres.TryFind a.Movement |> Option.defaultValue a.Movement; plays = a.Plays; keywords = a.Keywords; created = a.Created
               ahead = (List.tryFindIndex ((=) a.Id) file |> Option.defaultValue -1)
               playing = (etat.Playing && (entendu |> Option.map (fun e -> e.Id)) = Some a.Id) |})

    /// L'arrangement de ce compte qu'on entend, ou dont les réglages faits en direct attendent qu'il choisisse ; sinon null.
    member _.LiveMine(owner: string, chaine: bool) : obj =
        lock verrou (fun () ->
            directs <- directs |> Map.filter (fun _ d -> DateTime.UtcNow - d.At < TimeSpan.FromHours 1.0)
            let ici = match entendu, mouvementJoue with | Some a, Some m when etat.Playing && etat.Movement <> "" && m.Statut = "validated" -> a.Id | _ -> 0
            // des réglages d'un passage précédent attendent une réponse : elle vient avant d'autres réglages
            let enAttente = directs |> Map.toList |> List.map fst |> List.sortByDescending ((=) ici)
            enAttente @ [ ici ] |> List.choose arrangements.Find |> List.tryFind (fun a -> not (Arrangements.estEssai a.Id) && estASoi owner chaine a)
            |> Option.map (fun a ->
                let d = directs.TryFind a.Id
                box {| id = a.Id; movement = a.Movement
                       title = Doctor.mouvementsDe racine |> List.tryFind (fun m -> cle m.Mid = a.Movement) |> Option.map (fun m -> m.Titre) |> Option.defaultValue a.Movement
                       playing = (a.Id = ici && not etat.Mixing && (match d with Some d -> d.Depart = departs | None -> true))
                       allowed = etat.LiveTuning; taken = (departDuDock = departs); changed = d.IsSome
                       mix = (match d with Some d -> d.Mix | None -> a.Mix); speed = (match d with Some d -> d.Speed | None -> a.Speed) |})
            |> Option.toObj)

    /// L'auteur règle son arrangement pendant qu'il passe : on l'entend, rien n'est enregistré. Tout le mixage arrive à chaque fois.
    member _.LiveMix(id: int, mix: Map<string, Instrumentation.Dosage>, speed: int, author: string, owner: string, chaine: bool) =
        let a = match arrangements.Find id with Some a when not (Arrangements.estEssai id) && estASoi owner chaine a -> a | _ -> raise (Arrangements.Spectateur "Cet arrangement n'est pas à vous, ou n'existe plus.")
        let voix =
            match voixDirect, mouvementJoue with
            | Some(n, v), _ when n = id -> v
            | _, Some m when cle m.Mid = a.Movement ->
                let v = Instrumentation.voixAvec a.Sounds racine (joue m) |> List.map (fun v -> Instrumentation.nomVoix v, v) |> Map.ofList
                voixDirect <- Some(id, v)
                v
            | _ -> raise (Arrangements.Spectateur "Votre morceau n'est plus en train de passer.")
        for v in mix.Keys do if not (voix.ContainsKey v) then raise (Arrangements.Spectateur "Cette voix n'existe pas dans ce morceau.")
        // les intentions réglées au dock ne se montrent pas sur la page : elles restent
        let voulu =
            Seq.append mix.Keys a.Mix.Keys |> Seq.distinct
            |> Seq.map (fun nom ->
                let garde = a.Mix.TryFind nom |> Option.defaultValue Instrumentation.dosageNeutre
                let d = if voix.ContainsKey nom then dosageBorne voix[nom] (mix.TryFind nom |> Option.defaultValue Instrumentation.dosageNeutre) else garde
                nom, { d with SlurOnset = garde.SlurOnset; SlurGap = garde.SlurGap; RepeatGap = garde.RepeatGap })
            |> Seq.filter (fun (_, d) -> d <> Instrumentation.dosageNeutre) |> Map.ofSeq
        let speed = max 50 (min 150 speed)
        lock verrou (fun () ->
            if not etat.LiveTuning then raise (Arrangements.Spectateur "Le réglage en direct est fermé pour l'instant.")
            if departDuDock = departs then raise (Arrangements.Spectateur "La régie règle ce morceau : vous ne pouvez plus y toucher cette fois.")
            if not etat.Playing || etat.Mixing || (entendu |> Option.map (fun e -> e.Id)) <> Some id then raise (Arrangements.Spectateur "Votre morceau n'est plus en train de passer.")
            jeter "tuned live"
            directs <- directs.Add(id, { Mix = voulu; Speed = speed; Depart = departs; At = DateTime.UtcNow })
            faireEntendre voulu speed
            if etat.LiveAuthor <> author then changer (fun e -> { e with LiveAuthor = author }))

    /// L'auteur garde ce qu'il a réglé en direct (`keep`), ou revient à son arrangement comme il était.
    member this.LiveEnd(id: int, keep: bool, author: string, owner: string, chaine: bool) =
        let a = match arrangements.Find id with Some a when not (Arrangements.estEssai id) && estASoi owner chaine a -> a | _ -> raise (Arrangements.Spectateur "Cet arrangement n'est pas à vous, ou n'existe plus.")
        lock verrou (fun () ->
            match directs.TryFind id with
            | None -> raise (Arrangements.Spectateur "Il n'y a plus de réglages à garder.")
            | Some d ->
                let ici = entendu |> Option.exists (fun e -> e.Id = id)
                if keep then
                    let n = arrangements.Adjust(id, d.Mix, d.Speed, author)
                    if ici then
                        jeter "changed while playing"
                        entendu <- entendu |> Option.map (fun e -> { e with Mix = n.Mix; Speed = n.Speed })
                elif ici && d.Depart = departs && etat.LiveAuthor <> "" then this.RendreDirect a
                directs <- directs.Remove id)
        arrangementsChanges ()

    /// On entend de nouveau l'arrangement comme il est enregistré.
    member private _.RendreDirect(a: Arrangements.Arrangement) =
        faireEntendre a.Mix a.Speed
        changer (fun e -> { e with LiveAuthor = "" })

    /// Autorise ou bloque le réglage en direct ; gardé d'un démarrage à l'autre. Bloquer remet le morceau qui passe comme il est enregistré.
    member this.SetLiveTuning(on: bool) =
        lock verrou (fun () ->
            if not on && etat.LiveAuthor <> "" then entendu |> Option.bind (fun e -> arrangements.Find e.Id) |> Option.iter this.RendreDirect
            changer (fun e -> { e with LiveTuning = on }))
        try
            Directory.CreateDirectory config.StateDir |> ignore
            if on then File.Delete fichierDirectBloque else File.WriteAllText(fichierDirectBloque, "")
        with e -> eprintfn "live tuning: not saved: %s" e.Message

    /// Un arrangement entier, envoyé depuis la page. Tout est vérifié ici : la page peut envoyer n'importe quoi. Rend son titre, combien passent avant,
    /// et s'il en remplace un qui attendait. `swap` : il remplace sa version de départ, si elle est à lui.
    member this.Submit(movement: string, from: int, swap: bool, chaine: bool, sounds: Map<string, string>, mix: Map<string, Instrumentation.Dosage>, speed: int, author: string, owner: string, keywords: string) =
        let m = this.Valide movement
        let fichier = joue m
        let originales = Instrumentation.voixPour racine fichier |> List.map (fun v -> Instrumentation.nomVoix v, v) |> Map.ofList
        let connus = Instrumentation.lireCatalogue racine
        if swap && not (arrangements.Find from |> Option.exists (fun a -> not (Arrangements.estEssai from) && estASoi owner chaine a)) then
            raise (Arrangements.Spectateur "Cet arrangement n'est pas à vous, ou n'existe plus.")
        for v in Seq.append (Map.toSeq sounds |> Seq.map fst) (Map.toSeq mix |> Seq.map fst) do
            if not (originales.ContainsKey v) then raise (Arrangements.Spectateur "Cette voix n'existe pas dans ce morceau.")
        for s in sounds.Values do if not (connus.ContainsKey s) then raise (Arrangements.Spectateur "Ce son n'existe pas.")
        let sons = sounds |> Map.filter (fun v s -> originales[v].Son <> s)
        let voix = Instrumentation.voixAvec sons racine fichier |> List.map (fun v -> Instrumentation.nomVoix v, v) |> Map.ofList
        // le Moog ne joue qu'une note à la fois ; une version d'avant cette règle garde le sien
        let deja = arrangements.Find from |> Option.map (fun a -> a.Sounds) |> Option.defaultValue Map.empty
        let notes = lazy ((Midi.lire fichier).Pistes |> List.map (fun p -> p.Nom, fst (Midi.notes p)) |> Map.ofList)
        let horsPartitions = Instrumentation.lireHorsPartitions racine
        for KeyValue(nom, s) in sons do
            if horsPartitions.ContainsKey s && not (deja.Values |> Seq.contains s) then raise (Arrangements.Spectateur "Ce son n'est pas proposé pour les partitions.")
            if SynthTone.monophonique connus[s] && deja.TryFind nom <> Some s && not (notes.Value.TryFind voix[nom].Piste |> Option.forall Midi.monophonique) then
                raise (Arrangements.Spectateur(sprintf "Le Moog ne joue qu'une note à la fois : il ne peut pas jouer « %s », qui a des accords." voix[nom].Nom))
        let dosages = mix |> Map.map (fun nom d -> dosageBorne voix[nom] d) |> Map.filter (fun _ d -> d <> Instrumentation.dosageNeutre)
        let a, remplace = arrangements.Submit(cle m.Mid, from, swap, sons, dosages, max 50 (min 150 speed), author, owner, Arrangements.motsSurs keywords)
        if swap then enregistrements |> Option.iter (fun l -> l.Remove from)
        arrangementsChanges ()
        {| id = a.Id; title = m.Titre; ahead = (List.tryFindIndex ((=) a.Id) arrangements.Queue |> Option.defaultValue 0); replaced = remplace |}

    /// Les mots clés de son propre arrangement, à tout moment.
    member _.KeywordsMine(id: int, owner: string, chaine: bool, keywords: string) =
        match arrangements.Find id with
        | Some a when estASoi owner chaine a -> arrangements.SetKeywords(id, String.Join(" ", Arrangements.motsSurs keywords)); arrangementsChanges ()
        | _ -> raise (Arrangements.Spectateur "Cet arrangement n'est pas à vous, ou n'existe plus.")

    member this.RemoveMine(id: int, owner: string, chaine: bool) =
        match arrangements.Find id with
        | Some a when estASoi owner chaine a -> this.RemoveArrangement id
        | _ -> raise (Arrangements.Spectateur "Cet arrangement n'est pas à vous, ou n'existe plus.")

    member _.PlayArrangement(id: int) =
        arrangements.Enqueue(id, true)
        boucler None
        arrangementsChanges ()
        if not etat.Playing then (if go "play" then lancer (parDefaut ()) true true true)
        elif etat.Movement <> "" && go "play" then commandes.Enqueue(touche 'n' ConsoleKey.N)

    /// Les passages du mouvement (fichier de partition ou joué ; "" : celui qui joue).
    member _.Passages(movement: string) =
        let voulu = if movement = "" then etat.Movement else movement
        match Doctor.mouvementsDe racine |> List.tryFind (fun m -> cle m.Mid = voulu || cle (joue m) = voulu) with
        | None -> failwith "no such movement in the bank"
        | Some m ->
            // la dernière mesure où une note commence : au-delà, il ne reste que la fin du fichier
            let mesures =
                try
                    let f = Midi.lire (joue m)
                    let derniere = f.Pistes |> List.collect (fun p -> fst (Midi.notes p)) |> List.fold (fun a n -> max a n.Debut) 0
                    Excerpt.barStarts (joue m) f |> Map.filter (fun _ t -> t <= derniere)
                with _ -> Map.empty
            {| movement = cle m.Mid
               lastBar = (if mesures.IsEmpty then 0 else (Seq.last mesures).Key)
               passages =
                Doctor.passagesDe m |> List.map (fun p ->
                    { Rank = p.Rang; Mark = p.Marque; First = defaultArg p.Debut 0; Last = defaultArg p.Fin 0; Tags = p.Tags; Intent = p.Intention
                      Verse = p.Sonnet; Translation = p.Traduction }) |}

    /// Va au début d'un passage du morceau qui joue (son rang), à la prochaine mesure.
    member _.GoToPassage(rank: int) =
        if not etat.Playing || etat.Movement = "" then failwith "nothing is playing"
        if etat.Paused then failwith "paused: resume first"
        match mouvementJoue |> Option.map situer |> Option.defaultValue [] |> List.tryFind (fun (r, _, _) -> r = rank) with
        | None -> failwithf "no passage %d here" rank
        | Some(_, tick, _) -> if go "passage" then (boucler None; relaisVers <- None; saut <- true; commandes.Enqueue(Player.Aller tick); rendreLaMain ())

    /// Continue le morceau qui joue dans une autre version (0 : le morceau de la banque), à une mesure à venir.
    member _.SwitchArrangement(id: int) =
        if not etat.Playing || etat.Movement = "" then failwith "nothing is playing"
        if etat.Paused then failwith "paused: resume first"
        let a = if id = 0 then None else Some(match arrangements.Find id with Some a -> a | None -> failwithf "no arrangement A%d" id)
        match a, mouvementJoue with
        | Some a, Some m when a.Movement <> cle m.Mid -> failwithf "A%d is an arrangement of another movement" id
        | _ ->
            if go "switch" then
                mouvementJoue |> Option.iter (fun m -> suivreBoucle (cle m.Mid) id)
                relaisVers <- Some a
                saut <- false
                commandes.Enqueue(Player.Changer(a |> Option.map (fun a -> a.Sounds, a.Mix) |> Option.defaultValue (Map.empty, Map.empty)))
                rendreLaMain ()

    /// Écrit une version dans le descriptif du morceau. Les autres versions de ce morceau se comptent depuis lui : elles sont recalculées
    /// pour garder les sons et le mixage qu'elles avaient.
    member private this.EcrireDansLeMorceau(m: Doctor.Mouvement, version: Arrangements.Arrangement) =
        let autres =
            (arrangements.All() @ Option.toList arrangements.Trial)
            |> List.filter (fun a -> a.Movement = version.Movement && (a.Id <> version.Id || a.Owner <> ""))
        let avant = autres |> List.map (fun a -> a.Id, this.Voices(a.Movement, a.Id).voices)
        if (autres |> List.exists (fun a -> a.Id <> version.Id)) && this.Voices(version.Movement, version.Id).voices |> List.exists (fun v -> v.Removable) then
            failwith "this version sets passages apart, and this piece has other versions that would get them too: delete those first"
        Validation.sansRejouer racine m (fun () -> Instrumentation.enregistrerVersion racine (joue m) version.Sounds version.Mix)
        for id, voix in avant do
            let duMorceau = this.Voices(version.Movement, 0).voices |> List.map (fun v -> v.Voice, v.Sound) |> Map.ofList
            let sons =
                Map.ofList [ for v in voix do
                                let son = if v.Chosen = "" then v.Sound else v.Chosen
                                if v.Removable || duMorceau.TryFind v.Voice <> Some son then v.Voice, son ]
            arrangements.Rebase(id, sons, Map.empty)
            let depuis = this.Voices(version.Movement, id).voices |> List.map (fun v -> v.Voice, v) |> Map.ofList
            let mix =
                Map.ofList [ for v in voix do
                                match depuis.TryFind v.Voice with
                                | Some n ->
                                    let r = reglagesEntiers v
                                    let d = dosagePossible n { r with Level = r.Level - n.Balance; Reverb = r.Reverb - n.Reverb; Pan = r.Pan - n.Pan }
                                    if d <> Instrumentation.dosageNeutre then v.Voice, d
                                | None -> () ]
            arrangements.Rebase(id, sons, mix)
        let relire (a: Arrangements.Arrangement option) = a |> Option.map (fun a -> arrangements.Find a.Id |> Option.defaultValue a)
        entendu <- relire entendu
        prepare <- relire prepare

    /// Écrit une version dans un morceau validé, qui le reste. Faite au dock, elle n'a plus lieu d'être et s'en va ; celle d'un spectateur reste à lui.
    member this.PutInPiece(id: int) =
        let version = match arrangements.Find id with Some a -> a | None -> failwith "this version no longer exists"
        match Doctor.mouvementsDe racine |> List.tryFind (fun m -> cle m.Mid = version.Movement) with
        | Some m when this.Verrouille m ->
            if version.Speed <> 100 then failwith "this version changes the tempo: a tempo is set in the piece itself, in Practice"
            let ici = etat.Playing && (mouvementJoue |> Option.exists (fun x -> cle x.Mid = version.Movement))
            let sonnait = entendu |> Option.exists (fun a -> a.Id = id)
            let original = ici && entendu.IsNone
            this.EcrireDansLeMorceau(m, version)
            if version.Owner = "" then
                if passageEnBoucle |> Option.exists (fun b -> b.Arrangement = id) || versionsEnBoucle.TryFind version.Movement = Some id then suivreBoucle version.Movement 0
                if Arrangements.estEssai id then arrangements.DropTrial id else this.RemoveArrangement id
                if sonnait then
                    entendu <- None
                    changer (fun e -> { e with Arrangement = 0; Signature = "" })
                if prepare |> Option.exists (fun a -> a.Id = id) then prepare <- None
            arrangementsChanges ()
            // ce qui joue relit le morceau, comme après Keep
            if (original || sonnait && version.Owner = "") && not etat.Paused && not etat.Mixing then this.SwitchArrangement 0
            this.Voices(version.Movement, 0)
        | Some _ -> failwith "this piece is not validated: Keep already writes in it"
        | None -> failwithf "no movement %s in the bank" version.Movement

    /// Garde un essai : dans le morceau s'il n'est pas encore validé (sans signature, et pris avec la validation), sinon en arrangement signé.
    member this.KeepVersion(id: int, author: string) =
        let essai = match arrangements.Trial with Some e when e.Id = id -> e | _ -> failwith "nothing to keep: this trial no longer exists"
        match Doctor.mouvementsDe racine |> List.tryFind (fun m -> cle m.Mid = essai.Movement) with
        // un tempo de l'arrangement ne s'écrit pas dans le morceau : il reste un arrangement
        | Some m when essai.Speed = 100 && this.DansLeMorceau m ->
            this.EcrireDansLeMorceau(m, essai)
            let ici = etat.Playing && (mouvementJoue |> Option.exists (fun x -> cle x.Mid = essai.Movement))
            let sonnait = entendu |> Option.exists (fun a -> a.Id = id)
            if passageEnBoucle |> Option.exists (fun b -> b.Arrangement = id) || versionsEnBoucle.TryFind essai.Movement = Some id then suivreBoucle essai.Movement 0
            arrangements.DropTrial id
            // ce qu'on entend est écrit dans le morceau : sa version, sans écart. Un relais le relit, pour que les curseurs repartent de là.
            if sonnait then
                entendu <- None
                changer (fun e -> { e with Arrangement = 0; Signature = "" })
            if prepare |> Option.exists (fun a -> a.Id = id) then prepare <- None
            arrangementsChanges ()
            if ici && not etat.Paused && not etat.Mixing then this.SwitchArrangement 0
            this.Voices(essai.Movement, 0)
        | _ -> this.KeepArrangement(id, author)

    /// Garde l'essai : il devient un arrangement signé. S'il joue ou se prépare, il continue sous son numéro.
    member this.KeepArrangement(id: int, author: string) =
        let estLui (a: Arrangements.Arrangement option) = a |> Option.exists (fun a -> a.Id = id)
        let joue = etat.Playing && (estLui entendu || (etat.Mixing && estLui prepare) || relaisVers |> Option.exists estLui)
        let a = arrangements.Keep(id, author, joue)
        if passageEnBoucle |> Option.exists (fun b -> b.Arrangement = id) || versionsEnBoucle.TryFind a.Movement = Some id then suivreBoucle a.Movement a.Id
        // les sons entendus ou préparés restent ceux d'avant tant qu'on n'y est pas passé
        let renomme (x: Arrangements.Arrangement option) = x |> Option.map (fun x -> if x.Id = id then { a with Sounds = x.Sounds; Mix = x.Mix } else x)
        entendu <- renomme entendu
        prepare <- renomme prepare
        relaisVers <- relaisVers |> Option.map renomme
        if etat.Arrangement = id then changer (fun e -> { e with Arrangement = a.Id; Signature = arrangements.Signature a })
        arrangementsChanges ()
        this.Voices(a.Movement, a.Id)

    member _.QueueArrangement(id: int) = arrangements.Enqueue(id, false); arrangementsChanges ()
    member _.UnqueueArrangement(id: int) = arrangements.Dequeue id; arrangementsChanges ()
    member _.RemoveArrangement(id: int) =
        arrangements.Remove id
        enregistrements |> Option.iter (fun l -> l.Remove id)
        arrangementsChanges ()

    member _.Pause() = if etat.Playing then commandes.Enqueue(touche ' ' ConsoleKey.Spacebar)
    member _.Loop = enBoucle
    member _.Next() =
        // pendant une pièce audio, c'est elle qu'on passe
        if pieces.Busy then pieces.Stop()
        elif etat.Playing && go "next" then (boucler None; commandes.Enqueue(touche 'n' ConsoleKey.N))
    // sans attendre : le lecteur s'arrête à sa prochaine lecture de commandes (après la gravure de la partition,
    // la première fois qu'un mouvement est joué)
    member _.Stop() =
        applause.Stop()
        radio.Stop()
        pieces.Stop()
        aApplaudir <- None
        finApplaudie <- DateTime.MinValue
        boucler None
        fil <- []
        match lecture with
        | Some t when t.IsAlive ->
            arretDemande <- true
            commandes.Enqueue(touche 'q' ConsoleKey.Q)
        | _ -> ()

    /// Change les couleurs de la présentation ; gardé d'un démarrage à l'autre.
    member _.SetTheme(nom: string) =
        if not (List.contains nom themes) then failwithf "unknown theme: %s" nom
        changer (fun e -> { e with Theme = nom })
        try
            Directory.CreateDirectory config.StateDir |> ignore
            File.WriteAllText(fichierTheme, nom)
        with e -> eprintfn "theme: not saved: %s" e.Message

    member _.SetVolume(v: int) =
        volume <- max 0 (min 100 v)
        if etat.Playing then commandes.Enqueue(Player.Volume volume)
        else changer (fun e -> { e with Volume = volume })

    /// État courant et son numéro de version (change à chaque modification).
    member _.Snapshot() = lock verrou (fun () -> etat, version)

/// Le service, si la banque est trouvée ; sinon None (le pont marche sans musique).
let start (config: Config) (applause: Applause.Service) (radio: Radio.Service) (pieces: Pieces.Service) =
    try
        let racine = Lieux.racine (if config.Music.Bank = "" then None else Some config.Music.Bank)
        let service = Service(config, racine, applause, radio, pieces)
        // la vue de la partition, servie dès le départ pour la source Navigateur d'OBS
        View.demarrer false config.Music.ScorePort |> ignore
        Player.lirePartitions racine
        Player.prechauffer racine config.OscHost config.OscPort
        // ENGRAVE=false : rien ne se grave (pendant un stream, LilyPond prenait le processeur à Pd)
        View.gravure <- config.Music.Engrave
        // partitions gravées d'avance, les validées d'abord : une lecture part tout de suite et trouve la sienne
        let mouvements = Doctor.mouvementsDe racine |> List.sortBy (fun m -> if m.Statut = "validated" then 0 else 1)
        Player.graverDavance (mouvements |> List.map (fun m -> m.Mid))
        printfn "music: bank %s, Pd %s:%d (replies on %d), score on http://127.0.0.1:%d/%s"
            racine config.OscHost config.OscPort config.Music.PdReplyPort config.Music.ScorePort
            (if config.Music.Engrave then "" else " (engraving off)")
        // la musique ne s'arrête pas : elle part dès le démarrage (MUSIC_AUTOSTART=false pour attendre le dock)
        if config.Music.Autostart then
            try service.PlayEngraved() with e -> eprintfn "music: %s" e.Message
        Some service
    with e ->
        eprintfn "music off: %s" e.Message
        None
