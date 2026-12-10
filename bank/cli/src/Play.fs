/// Lecture par le moteur Pd (pd/stream.pd, déjà ouvert), avec l'instrumentation des descriptifs.
/// Le F# commande, Pd joue : rien ici n'émet de son.
///
/// Joue la version interprétée d'un mouvement (<mouvement>.played.mid) quand elle existe ; --score
/// joue le MIDI de la partition. --marker ne joue qu'une partie : du repère donné (nom ou rang,
/// 1 = le premier) au suivant, ou une suite de parties (A-C) ; voir Excerpt.fs.
///
/// Au démarrage, /lecteur/ping doit recevoir /lecteur/pret : sinon stream.pd n'est pas ouvert.
/// Pour chaque MIDI : /lecteur/charger, une /lecteur/voix par voix, /lecteur/lecture 1, puis attente
/// de /lecteur/fin (renvoyé par Pd sur --reply) avant le suivant. --duration arrête chaque morceau au
/// bout de <s> secondes (essais). Clavier : espace pause, n suivant, q arrêt, 1-9 coupe/rétablit un
/// canal, + / - vitesse, flèches haut / bas volume.
module Play

open System
open System.IO
open System.Net
open System.Net.Sockets
open System.Text
open Instrumentation
open TwitchOsc.Osc

/// Joue les mouvements `partitions` (leurs <mouvement>.mid) de la banque `racine`. Options : --host,
/// --port, --reply, --duration, --speed, --volume, --marker (avec valeur), --score (sans).
let run (racine: string) (partitions: string list) (opts: Map<string, string>) =
    let opt cle defaut = opts.TryFind cle |> Option.defaultValue defaut
    let brut = opts.ContainsKey "--score"
    let midis =
        partitions |> List.map (fun mid ->
            let j = Path.ChangeExtension(mid, ".played.mid")
            if not brut && not (mid.EndsWith ".played.mid") && File.Exists j then j else mid)

    // --marker : vérifié sur chaque fichier avant de parler à Pd, pour échouer tout de suite et proprement.
    match opts.TryFind "--marker" with
    | Some spec ->
        for m in midis do
            try Excerpt.span m (Midi.lire m) spec |> ignore
            with e ->
                eprintfn "%s: %s" (Path.GetFileName m) e.Message
                exit 2
    | None -> ()

    let pd = Sender(opt "--host" "127.0.0.1", int (opt "--port" "9000"))
    let duree = opts.TryFind "--duration" |> Option.map float

    // Retour de Pd : /lecteur/pret et /lecteur/fin, sans argument ; on ne décode que l'adresse.
    let retour =
        try new UdpClient(IPEndPoint(IPAddress.Loopback, int (opt "--reply" "9001")))
        with :? SocketException ->
            eprintfn "port %s already in use: another bank play is still running (stop it with q or Ctrl-C)" (opt "--reply" "9001")
            exit 1
    let finRecue = new Threading.AutoResetEvent(false)
    let pretRecu = new Threading.AutoResetEvent(false)
    let ecoute =
        Threading.Thread((fun () ->
            try
                while true do
                    let mutable distant = IPEndPoint(IPAddress.Any, 0)
                    let paquet = retour.Receive(&distant)
                    let adresse = Encoding.ASCII.GetString(paquet, 0, max 0 (Array.IndexOf(paquet, 0uy)))
                    if adresse = "/lecteur/fin" then finRecue.Set() |> ignore
                    if adresse = "/lecteur/pret" then pretRecu.Set() |> ignore
            with _ -> ()), IsBackground = true)
    ecoute.Start()

    pd.Send("/lecteur/ping", [])
    if not (pretRecu.WaitOne 2000) then
        eprintfn "stream.pd is not answering on port %s: open it in Pd (pd/stream.pd)" (opt "--port" "9000")
        exit 1
    let mutable volume = int (opt "--volume" "60")
    pd.Send("/sortie/volume", [ I volume ])

    Console.CancelKeyPress.Add(fun _ -> pd.Send("/lecteur/lecture", [ I 0 ]))
    let interactif = not Console.IsInputRedirected

    /// Joue un MIDI ; rend false si l'utilisateur a demandé l'arrêt.
    let jouer (midi: string) =
        let voix = voixPour racine midi
        // --marker : Pd joue un extrait temporaire, du repère demandé au suivant
        let fichier =
            match opts.TryFind "--marker" with
            | None ->
                printfn "\n▶ %s" (Path.GetFileName midi)
                midi
            | Some spec ->
                let f = Midi.lire midi
                let start, finish, first, last = Excerpt.span midi f spec
                let extrait = Path.Combine(Path.GetTempPath(), sprintf "bank-excerpt-%s.mid" (Guid.NewGuid().ToString "N"))
                Midi.ecrire extrait (Excerpt.cut f start finish)
                printfn "\n▶ %s, %s" (Path.GetFileName midi) (if first = last then "mark " + first else sprintf "marks %s to %s" first last)
                extrait
        pd.Send("/lecteur/charger", [ S fichier ])
        for v in voix do
            printfn "   channel %2d  %-40s %-18s GM %d %s" v.Canal v.Nom v.Son v.Rendu.Programme (nomGM v.Rendu)
            pd.Send("/lecteur/voix", [ I v.Canal; I (v.Rendu.Programme - 1); I v.Rendu.Banque; S v.Nom ])  // Pd : programme compté à partir de 0
            pd.Send("/lecteur/coupe", [ I v.Canal; I 0 ])
        pd.Send("/lecteur/vitesse", [ I (int (opt "--speed" "100")) ])
        finRecue.Reset() |> ignore
        pd.Send("/lecteur/lecture", [ I 1 ])
        let debut = DateTime.Now
        let coupes = Collections.Generic.HashSet<int>()
        let mutable enPause = false
        let mutable vitesse = int (opt "--speed" "100")
        let mutable resultat = None
        while resultat.IsNone do
            if finRecue.WaitOne 100 then resultat <- Some true
            elif duree |> Option.exists (fun d -> (DateTime.Now - debut).TotalSeconds >= d) then
                pd.Send("/lecteur/lecture", [ I 0 ])
                resultat <- Some true
            elif interactif && Console.KeyAvailable then
                let touche = Console.ReadKey(true)
                match touche.Key with
                | ConsoleKey.UpArrow | ConsoleKey.DownArrow ->
                    volume <- max 0 (min 100 (volume + (if touche.Key = ConsoleKey.UpArrow then 5 else -5)))
                    pd.Send("/sortie/volume", [ I volume ])
                    printfn "   volume %d" volume
                | _ ->
                match touche.KeyChar with
                | ' ' ->
                    enPause <- not enPause
                    pd.Send("/lecteur/pause", [ I (if enPause then 1 else 0) ])
                    printfn "   %s" (if enPause then "paused" else "resumed")
                | 'n' ->
                    pd.Send("/lecteur/lecture", [ I 0 ])
                    resultat <- Some true
                | 'q' ->
                    pd.Send("/lecteur/lecture", [ I 0 ])
                    resultat <- Some false
                | '+' | '-' as t ->
                    vitesse <- max 10 (vitesse + (if t = '+' then 10 else -10))
                    pd.Send("/lecteur/vitesse", [ I vitesse ])
                    printfn "   speed %d %%" vitesse
                | c when c >= '1' && c <= '9' ->
                    let canal = int c - int '0'
                    let coupe = coupes.Add canal || (coupes.Remove canal |> ignore; false)
                    pd.Send("/lecteur/coupe", [ I canal; I (if coupe then 1 else 0) ])
                    printfn "   channel %d %s" canal (if coupe then "muted" else "unmuted")
                | _ -> ()
        if fichier <> midi then (try File.Delete fichier with _ -> ())
        resultat.Value

    if interactif then printfn "space pause · n next · q quit · 1-9 mute a channel · + / - speed · ↑ / ↓ volume"
    let rec suite = function
        | m :: reste -> if jouer m then suite reste
        | [] -> ()
    suite midis
