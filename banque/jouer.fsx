// Fait jouer des MIDI de la banque par le moteur Pd (pd/stream.pd, déjà ouvert), avec l'instrumentation
// de leurs descriptifs. Le F# commande, Pd joue : ce script n'émet aucun son lui-même.
//
//   dotnet fsi banque/jouer.fsx <fichier.mid | dossier d'œuvre dans la banque> [...]
//          [--hote 127.0.0.1] [--port 9000] [--retour 9001] [--duree <s>] [--vitesse <%>] [--volume <0-100>]
//          [--partition]
//
// Joue la version interprétée d'un mouvement (<mouvement>.joue.mid, voir interpreter.fsx) quand elle
// existe ; --partition joue le MIDI brut de la partition.
//
// Au démarrage, /lecteur/ping doit recevoir /lecteur/pret : sinon stream.pd n'est pas ouvert.
// Pour chaque MIDI : /lecteur/charger, une /lecteur/voix par voix, /lecteur/lecture 1, puis attend
// /lecteur/fin (renvoyé par Pd sur --retour) pour passer au suivant. --duree arrête chaque morceau au
// bout de <s> secondes (essais). Clavier : espace pause, n suivant, q arrêt, 1-9 coupe/rétablit un
// canal, + / - vitesse, flèches haut / bas volume.
#load "Instrumentation.fsx"
#load "../osc/src/Osc.fs"
open System
open System.IO
open System.Net
open System.Net.Sockets
open System.Text
open Instrumentation
open TwitchOsc.Osc

/// Racine de la banque : premier dossier, en remontant depuis `depart`, qui contient banque.json.
let rec racineBanque (depart: string) =
    if File.Exists(Path.Combine(depart, "banque.json")) then depart
    else
        match Directory.GetParent depart with
        | null -> failwithf "banque.json introuvable au-dessus de %s : donner un chemin dans la banque" depart
        | parent -> racineBanque parent.FullName

let rec options (o: Map<string, string>) chemins (reste: string list) =
    match reste with
    | ("--hote" | "--port" | "--retour" | "--duree" | "--vitesse" | "--volume" as cle) :: v :: suite -> options (o.Add(cle, v)) chemins suite
    | "--partition" :: suite -> options (o.Add("--partition", "")) chemins suite
    | a :: suite -> options o (a :: chemins) suite
    | [] -> o, List.rev chemins
let opts, chemins = options Map.empty [] (fsi.CommandLineArgs |> Array.skip 1 |> List.ofArray)
let opt cle defaut = opts.TryFind cle |> Option.defaultValue defaut
if chemins.IsEmpty then
    eprintfn "usage : dotnet fsi banque/jouer.fsx <fichier.mid | dossier d'œuvre> [...] [--port 9000] [--retour 9001] [--duree s]"
    exit 1

// Version interprétée (<mouvement>.joue.mid, interpreter.fsx) quand elle existe, sinon la partition.
// --partition force le MIDI brut de la partition.
let brut = opts.ContainsKey "--partition"
let interpretee (mid: string) =
    let j = Path.ChangeExtension(mid, ".joue.mid")
    if not brut && not (mid.EndsWith ".joue.mid") && File.Exists j then j else mid
let midis =
    chemins |> List.collect (fun c ->
        let c = Path.GetFullPath c
        if Directory.Exists c then
            Directory.GetFiles(c, "*.mid") |> Array.filter (fun f -> not (f.EndsWith ".joue.mid"))
            |> Array.sort |> Array.map interpretee |> List.ofArray
        elif File.Exists c then [ interpretee c ]
        else
            eprintfn "introuvable : %s" c
            exit 1)

let pd = Sender(opt "--hote" "127.0.0.1", int (opt "--port" "9000"))
let duree = opts.TryFind "--duree" |> Option.map float

// Retour de Pd : /lecteur/pret et /lecteur/fin, sans argument ; on ne décode que l'adresse.
let retour =
    try new UdpClient(IPEndPoint(IPAddress.Loopback, int (opt "--retour" "9001")))
    with :? SocketException ->
        eprintfn "port %s déjà utilisé : un autre jouer.fsx tourne encore (l'arrêter avec q ou Ctrl-C)" (opt "--retour" "9001")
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
    eprintfn "stream.pd ne répond pas sur le port %s : l'ouvrir dans Pd (pd/stream.pd)" (opt "--port" "9000")
    exit 1
let mutable volume = int (opt "--volume" "60")
pd.Send("/sortie/volume", [ I volume ])

Console.CancelKeyPress.Add(fun _ -> pd.Send("/lecteur/lecture", [ I 0 ]))
let interactif = not Console.IsInputRedirected

/// Joue un MIDI ; rend false si l'utilisateur a demandé l'arrêt.
let jouer (midi: string) =
    let voix = voixPour (racineBanque (Path.GetDirectoryName midi)) midi
    printfn "\n▶ %s" (Path.GetFileName midi)
    pd.Send("/lecteur/charger", [ S midi ])
    for v in voix do
        printfn "   canal %2d  %-40s %s (programme %d)" v.Canal v.Nom v.Son v.Rendu.Programme
        pd.Send("/lecteur/voix", [ I v.Canal; I v.Rendu.Programme; I v.Rendu.Banque; S v.Nom ])
        pd.Send("/lecteur/coupe", [ I v.Canal; I 0 ])
    pd.Send("/lecteur/vitesse", [ I (int (opt "--vitesse" "100")) ])
    finRecue.Reset() |> ignore
    pd.Send("/lecteur/lecture", [ I 1 ])
    let debut = DateTime.Now
    let coupes = Collections.Generic.HashSet<int>()
    let mutable enPause = false
    let mutable vitesse = int (opt "--vitesse" "100")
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
                printfn "   %s" (if enPause then "pause" else "reprise")
            | 'n' ->
                pd.Send("/lecteur/lecture", [ I 0 ])
                resultat <- Some true
            | 'q' ->
                pd.Send("/lecteur/lecture", [ I 0 ])
                resultat <- Some false
            | '+' | '-' as t ->
                vitesse <- max 10 (vitesse + (if t = '+' then 10 else -10))
                pd.Send("/lecteur/vitesse", [ I vitesse ])
                printfn "   vitesse %d %%" vitesse
            | c when c >= '1' && c <= '9' ->
                let canal = int c - int '0'
                let coupe = coupes.Add canal || (coupes.Remove canal |> ignore; false)
                pd.Send("/lecteur/coupe", [ I canal; I (if coupe then 1 else 0) ])
                printfn "   canal %d %s" canal (if coupe then "coupé" else "rétabli")
            | _ -> ()
    resultat.Value

if interactif then printfn "espace pause · n suivant · q arrêt · 1-9 coupe un canal · + / - vitesse · ↑ / ↓ volume"
let rec suite = function
    | m :: reste -> if jouer m then suite reste
    | [] -> ()
suite midis
