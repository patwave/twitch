/// Observateur du serveur de musique sur Oracle (MUSIC_MONITOR=true) : charge du processeur (machine, cœur par
/// cœur, ce conteneur, Pd) et décrochages du son. Pour le dock : voir d'où vient un glitch au moment où on
/// l'entend.
///
/// Décrochages : un client JACK (ffmpeg, nommé « watch ») écoute la sortie de Pd comme le fait l'envoi au
/// relais. Un décrochage est un silence exact qui coupe le son net (le dernier échantillon avant le silence
/// n'est pas proche de zéro) : quand Pd ne rend pas son bloc à temps (chargement des sons d'un mouvement,
/// processeur pris), JACK envoie des zéros. Une fin naturelle (réverbération éteinte) arrive à zéro en douceur
/// et n'est pas comptée. Le débit reçu (échantillons par seconde) dit si l'horloge de JACK elle-même a calé.
module TwitchOsc.Monitor

open System
open System.Collections.Generic
open System.Diagnostics
open System.IO
open System.Threading

type Dropout = { At: DateTime; Ms: float }

type Snapshot =
    { Enabled: bool
      /// processeur de la machine, en % de toute la machine
      Cpu: float
      /// chaque cœur, en %
      Cores: float list
      /// ce conteneur (Pd, ffmpeg, cerveau), en % d'un cœur
      Container: float
      /// Pd seul, en % d'un cœur : son calcul du son tient dans un seul fil, 100 % = décrochages
      Pd: float
      /// échantillons par seconde reçus de JACK (48000 attendu), sur les 10 dernières secondes
      Rate: float
      Dropouts: int
      Recent: Dropout list
      /// une valeur toutes les 2 s, les plus anciennes d'abord (2 min)
      CpuHistory: float list
      PdHistory: float list
      Error: string }

let private off = { Enabled = false; Cpu = 0.0; Cores = []; Container = 0.0; Pd = 0.0; Rate = 0.0; Dropouts = 0; Recent = []; CpuHistory = []; PdHistory = []; Error = "" }

/// Temps processeur de chaque ligne cpu de /proc/stat : (occupé, total), en ticks.
let private lireStat () =
    File.ReadAllLines "/proc/stat"
    |> Array.filter (fun l -> l.StartsWith "cpu")
    |> Array.map (fun l ->
        let c = l.Split(' ', StringSplitOptions.RemoveEmptyEntries)
        let v = c[1..] |> Array.map int64
        // user nice system idle iowait irq softirq steal
        let idle = v[3] + (if v.Length > 4 then v[4] else 0L)
        let total = v |> Array.truncate 8 |> Array.sum
        c[0], (total - idle, total))

/// Temps processeur de ce conteneur (cgroup v2), en microsecondes.
let private lireConteneur () =
    try
        File.ReadAllLines "/sys/fs/cgroup/cpu.stat"
        |> Array.tryPick (fun l -> if l.StartsWith "usage_usec " then Some(int64 (l.Substring 11)) else None)
    with _ -> None

/// Temps processeur du processus pd (utime + stime, en ticks de 1/100 s).
let private lirePd () =
    try
        Directory.GetDirectories "/proc"
        |> Array.tryPick (fun d ->
            let comm = Path.Combine(d, "comm")
            if Char.IsDigit(Path.GetFileName(d)[0]) && File.Exists comm && File.ReadAllText(comm).Trim() = "pd" then
                let s = File.ReadAllText(Path.Combine(d, "stat"))
                // après « (comm) », les champs 14 et 15 du fichier (utime, stime) sont les 12e et 13e
                let c = s.Substring(s.LastIndexOf ')' + 2).Split(' ')
                Some(int64 c[11] + int64 c[12])
            else None)
    with _ -> None

type Service() =
    let verrou = obj ()
    let mutable etat = { off with Enabled = true }
    let recents = Queue<Dropout>()
    let cpuHist = Queue<float>()
    let pdHist = Queue<float>()
    let mutable decrochages = 0
    let mutable recus = 0L   // échantillons stéréo reçus de JACK
    let mutable erreur = ""

    let ajouter (q: Queue<'T>) (n: int) (v: 'T) =
        q.Enqueue v
        while q.Count > n do q.Dequeue() |> ignore

    /// Mesure du processeur, toutes les 2 s.
    let mesurer () =
        let mutable avant = lireStat ()
        let mutable conteneurAvant = lireConteneur ()
        let mutable pdAvant = lirePd ()
        let mutable recusAvant = Queue<int64 * DateTime>()
        let intervalle = 2.0
        while true do
            Thread.Sleep(int (intervalle * 1000.0))
            let apres = lireStat ()
            let pourcent (o1, t1) (o0, t0) = if t1 > t0 then 100.0 * float (o1 - o0) / float (t1 - t0) else 0.0
            let parCpu = Array.map2 (fun (n, a) (_, b) -> n, pourcent a b) apres avant
            let total = parCpu |> Array.tryFind (fun (n, _) -> n = "cpu") |> Option.map snd |> Option.defaultValue 0.0
            let coeurs = parCpu |> Array.filter (fun (n, _) -> n <> "cpu") |> Array.map snd |> List.ofArray
            let conteneur = lireConteneur ()
            let cont =
                match conteneur, conteneurAvant with
                | Some a, Some b -> float (a - b) / 1e6 / intervalle * 100.0
                | _ -> 0.0
            let pd = lirePd ()
            let pdPct =
                match pd, pdAvant with
                | Some a, Some b when a >= b -> float (a - b) / 100.0 / intervalle * 100.0
                | _ -> 0.0
            avant <- apres
            conteneurAvant <- conteneur
            pdAvant <- pd
            // débit de JACK sur 10 s
            let maintenant = DateTime.UtcNow
            recusAvant.Enqueue((Interlocked.Read &recus, maintenant))
            while recusAvant.Count > 6 do recusAvant.Dequeue() |> ignore
            let (r0, t0) = recusAvant.Peek()
            let debit = if maintenant > t0 then float (Interlocked.Read &recus - r0) / (maintenant - t0).TotalSeconds else 0.0
            lock verrou (fun () ->
                ajouter cpuHist 60 total
                ajouter pdHist 60 pdPct
                etat <-
                    { etat with
                        Cpu = total
                        Cores = coeurs
                        Container = cont
                        Pd = pdPct
                        Rate = debit
                        Dropouts = decrochages
                        Recent = List.ofSeq recents |> List.rev
                        CpuHistory = List.ofSeq cpuHist
                        PdHistory = List.ofSeq pdHist
                        Error = erreur })

    /// Écoute la sortie de Pd par JACK et compte les décrochages ; relance ffmpeg s'il s'arrête.
    let ecouter () =
        let lancer (fichier: string) (args: string list) =
            let psi = ProcessStartInfo(fichier, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true)
            for a in args do psi.ArgumentList.Add a
            Process.Start psi
        while true do
            try
                use ff = lancer "ffmpeg" [ "-nostdin"; "-hide_banner"; "-loglevel"; "error"; "-f"; "jack"; "-channels"; "2"; "-i"; "watch"; "-f"; "s16le"; "-" ]
                ff.StandardError.ReadToEndAsync() |> ignore
                // les ports de ffmpeg apparaissent après son démarrage : on relie dès que possible
                let relier () =
                    for (a, b) in [ "pd:output_1", "watch:input_1"; "pd:output_2", "watch:input_2" ] do
                        use p = lancer "jack_connect" [ a; b ]
                        p.WaitForExit()
                Thread((fun () -> Thread.Sleep 1500; (try relier () with _ -> ())), IsBackground = true).Start()
                let flux = ff.StandardOutput.BaseStream
                let tampon = Array.zeroCreate<byte> 16384
                let mutable reste = Array.empty<byte>
                let mutable zeros = 0             // trames à zéro d'affilée
                let mutable dernier = 0           // amplitude de la dernière trame non nulle
                let mutable debutBrusque = false  // le silence en cours a commencé net
                let mutable lu = 1
                lock verrou (fun () -> erreur <- "")
                while lu > 0 do
                    lu <- flux.Read(tampon, 0, tampon.Length)
                    let donnees = if reste.Length = 0 then tampon[.. lu - 1] else Array.append reste tampon[.. lu - 1]
                    let trames = donnees.Length / 4
                    reste <- donnees[trames * 4 ..]
                    for k in 0 .. trames - 1 do
                        let g = int (BitConverter.ToInt16(donnees, 4 * k))
                        let d = int (BitConverter.ToInt16(donnees, 4 * k + 2))
                        if g = 0 && d = 0 then
                            if zeros = 0 then debutBrusque <- dernier > 64
                            zeros <- zeros + 1
                        else
                            // fin d'un silence : décrochage s'il a coupé net et duré au moins 256 trames (5 ms)
                            if zeros >= 256 && debutBrusque then
                                let d = { At = DateTime.UtcNow.AddSeconds(-(float zeros / 48000.0)); Ms = float zeros / 48.0 }
                                lock verrou (fun () ->
                                    decrochages <- decrochages + 1
                                    ajouter recents 20 d)
                                eprintfn "monitor: dropout of %.0f ms at %s" d.Ms (d.At.ToString "HH:mm:ss.fff")
                            zeros <- 0
                            dernier <- max (abs g) (abs d)
                    Interlocked.Add(&recus, int64 trames) |> ignore
                ff.WaitForExit()
                lock verrou (fun () -> erreur <- "audio watch stopped, restarting")
            with e -> lock verrou (fun () -> erreur <- "audio watch: " + e.Message)
            Thread.Sleep 3000

    member _.Start() =
        Thread(mesurer, IsBackground = true, Name = "monitor-cpu").Start()
        Thread(ecouter, IsBackground = true, Name = "monitor-audio").Start()

    member _.Snapshot() = lock verrou (fun () -> etat)

/// L'observateur, si MUSIC_MONITOR=true (sur le serveur) ; sinon un état « désactivé ».
let start (actif: bool) =
    if actif && File.Exists "/proc/stat" then
        let s = Service()
        s.Start()
        printfn "monitor: CPU and audio dropouts (JACK client watch)"
        Some s
    else None

let snapshot (s: Service option) = match s with Some s -> s.Snapshot() | None -> off
