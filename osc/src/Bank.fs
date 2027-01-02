/// Mettre un morceau de côté, le reprendre, ou changer son orchestration par défaut, depuis le dock. Cela s'écrit dans la banque de ce poste, celle qui est un dépôt git
/// (la copie du serveur n'en est pas un), comme bank hold ; puis l'œuvre est recopiée chez le cerveau, par SSH, pour que le chat et la
/// musique de fond le voient. Le commit dans la banque reste à faire à la main.
module TwitchOsc.Bank

open System
open System.IO
open System.Net.Http
open System.Text.Json
open System.Threading
open System.Threading.Tasks
open Banque
open TwitchOsc.Config

/// Même titre que dans la liste du dock (Music.Bank) : sans l'œuvre qui le précède.
let private titreCourt (m: Doctor.Mouvement) =
    match m.Titre.LastIndexOf " — " with
    | i when i > 0 -> m.Titre.Substring(i + 3)
    | _ -> m.Titre

let private citer (s: string) = "'" + s.Replace("'", "'\\''") + "'"

type Service(config: Config, racine: string) =
    let verrou = obj ()

    /// Recopie une œuvre chez le cerveau. Peut être refaite sans risque.
    let copier (oeuvre: string) =
        let verifier = function
            | 0, _, _ -> ()
            | _, _, erreurs -> failwithf "saved here, but not copied to the server (%s): click again to retry" (Relay.erreurDe erreurs)
        verifier (Relay.ssh config (sprintf "cd %s && mkdir -p %s" (citer config.Music.BrainBank) (citer oeuvre)))
        // les mêmes fichiers que la copie de la banque (server/README.md) : jamais d'audio ni de git
        let exclus = [ ".git*"; ".DS_Store"; "*.wav"; "*.flac"; "*.sf2"; "*.ogg"; "*.doc" ] |> List.map (sprintf "--exclude=%s")
        verifier (
            Relay.executer "rsync"
                ([ "-rltc"; "--bwlimit=500"; "-e"; "ssh -x -o BatchMode=yes -o ConnectTimeout=10" ] @ exclus
                 @ [ Path.Combine(racine, oeuvre) + "/"; sprintf "%s:%s/%s/" config.RelaySsh config.Music.BrainBank oeuvre ]))

    /// Met de côté (ou reprend) un mouvement désigné par son œuvre et son titre, tels que la liste les donne.
    /// Pas par son numéro : il pourrait différer entre ce poste et le cerveau.
    member _.Hold(oeuvre: string, titre: string, deCote: bool) =
        lock verrou (fun () ->
            let trouves =
                Doctor.mouvementsDe racine
                |> List.filter (fun m -> Lieux.sansHaut m.Oeuvre.Nom = Lieux.sansHaut oeuvre && titreCourt m = titre)
            match trouves with
            | [ m ] ->
                Hold.appliquer deCote [ m ] |> ignore
                if config.Music.Brain <> "" then
                    if config.RelaySsh = "" then failwith "saved here, but not copied to the server: RELAY_SSH is not set (osc/.env)"
                    copier m.Oeuvre.Nom
            | [] -> failwithf "%s is not in the bank of this machine" titre
            | _ -> failwithf "%s: several movements have this title, use bank hold" titre)

    /// Une version du cerveau devient l'orchestration par défaut du morceau, ici puis chez lui. Ici d'abord : le Pd de ce poste relit le descriptif dès
    /// que le cerveau change de version. S'il refuse ou se tait, le descriptif d'ici redevient ce qu'il était. Rend sa réponse, telle quelle.
    member _.MakeDefault(cerveau: HttpClient, id: int) : string =
        lock verrou (fun () ->
            let options = JsonSerializerOptions(JsonSerializerDefaults.Web)
            let appeler (secondes: float) (envoi: CancellationToken -> Task<HttpResponseMessage>) =
                use limite = new CancellationTokenSource(TimeSpan.FromSeconds secondes)
                use r = (envoi limite.Token).GetAwaiter().GetResult()
                r.IsSuccessStatusCode, r.Content.ReadAsStringAsync(limite.Token).GetAwaiter().GetResult()
            let lire (chemin: string) = appeler 5.0 (fun t -> cerveau.GetAsync(chemin, t))
            let pourquoi (e: exn) = match e with :? OperationCanceledException -> "no answer in time" | e -> e.GetBaseException().Message
            let erreurDe (corps: string) = try JsonDocument.Parse(corps).RootElement.GetProperty("error").GetString() with _ -> "the server does not know this request: is it up to date?"
            let version =
                match (try lire (sprintf "api/music/arrangements/default-draft?id=%d" id) with e -> failwithf "the server does not answer (%s): nothing changed" (pourquoi e)) with
                | true, corps -> JsonSerializer.Deserialize<Arrangements.Draft>(corps, options)
                | false, corps -> failwith (erreurDe corps)
            let m =
                Doctor.mouvementsDe racine |> List.tryFind (fun m -> Path.GetFileName m.Mid = version.Movement)
                |> Option.defaultWith (fun () -> failwithf "%s is not in the bank of this machine" version.Movement)
            let avant = Hold.trace m
            if avant <> version.Sheet then failwith "this piece is not the same on this machine and on the server: nothing changed. Copy the bank to the server first"
            let fichiers = [ Lieux.descriptif m.Mid; Path.Combine(m.Oeuvre.Dossier, "fingerprints.json") ] |> List.filter File.Exists |> List.map (fun f -> f, File.ReadAllBytes f)
            let remettre () = for f, octets in fichiers do File.WriteAllBytes(f, octets)
            try
                Hold.sansRejouer racine m (fun () -> Instrumentation.enregistrerVersion racine (Lieux.joue m.Mid) version.Sounds version.Mix)
                Hold.signer m version.Authors
            with _ -> remettre (); reraise ()
            let apres, ecrits = Hold.trace m, fichiers |> List.map (fun (f, _) -> f, File.ReadAllBytes f)
            let feuille () =
                match (try lire ("api/music/arrangements/sheet?movement=" + Uri.EscapeDataString version.Movement) with _ -> false, "") with
                | true, corps -> Some(JsonDocument.Parse(corps).RootElement.GetProperty("sheet").GetString())
                | _ -> None
            let demande () =
                // passé cette heure, ce poste a renoncé : une demande restée en route ne doit plus rien changer là-bas
                let corps = JsonSerializer.Serialize({| id = id; sheet = avant; until = DateTimeOffset.UtcNow.AddSeconds(14.0).ToUnixTimeMilliseconds() |}, options)
                appeler 15.0 (fun t -> cerveau.PostAsync("api/music/arrangements/make-default", new StringContent(corps, Text.Encoding.UTF8, "application/json"), t))
            match (try Ok(demande ()) with e -> Error(pourquoi e)) with
            | Ok(true, reponse) ->
                if feuille () |> Option.exists ((<>) apres) then failwith "the default changed here and on the server, but the two sheets differ: compare the two banks"
                reponse
            | Ok(false, corps) -> remettre (); failwith (erreurDe corps)
            | Error message ->
                // pas de réponse : l'a-t-il fait quand même ? Il peut être en train d'écrire : seule la bonne trace arrête la recherche
                let rec chercher n = match feuille () with Some f when f = apres -> Some f | _ when n > 1 -> Thread.Sleep 2000; chercher (n - 1) | f -> f
                match chercher 4 with
                | Some f when f = apres -> snd (lire (sprintf "api/music/voices?movement=%s&arrangement=0" (Uri.EscapeDataString version.Movement)))
                | Some f when f = avant -> remettre (); failwithf "the server does not answer (%s): nothing changed" message
                | _ ->
                    remettre ()
                    // il l'a peut-être fait juste avant la coupure : on le lui demandera quand il reviendra
                    Task.Run(fun () ->
                        let rec suivre essais =
                            Thread.Sleep 5000
                            match feuille () with
                            | Some f when f = apres ->
                                lock verrou (fun () ->
                                    if Hold.trace m = avant then
                                        for f, octets in ecrits do File.WriteAllBytes(f, octets)
                                        printfn "bank: %s changed on the server before the cut, now here too" version.Movement)
                            | Some f when f = avant -> ()
                            | _ when essais > 1 -> suivre (essais - 1)
                            | _ -> eprintfn "bank: no news from the server about %s: compare the two banks" version.Movement
                        suivre 360) |> ignore
                    failwithf "the server does not answer (%s): nothing changed here. If it did it before the cut, this machine will follow when it is back" message)

/// Le service, si la banque de ce poste est celle où l'on travaille (un dépôt git) ; sinon None.
let start (config: Config) =
    try
        let racine = Lieux.racine (if config.Music.Bank = "" then None else Some config.Music.Bank)
        if Directory.Exists(Path.Combine(racine, ".git")) then Some(Service(config, racine)) else None
    with _ -> None
