// Une seule prise par note rapide, pour un instrument seul : le son tenu et le spiccato superposés s'entendent comme deux violons.
//   dotnet fsi bank/sfzsingle.fsx <instrument.sfz> <sortie.sfz> [--short-db 4.7] [--long-db 0.4] [--skip E4_v1]
//
// bank/sfzsteady.fsx et bank/sfzstroke.fsx donnent aux notes rapides (contrôleur 25) deux prises à la fois : l'archet tenu et le spiccato.
// Mesuré sur le violon seul de VSCO 2 CE : niveaux voisins, 15 à 40 ms de décalage, jusqu'à 30 cents d'écart. Bon pour un pupitre, pas
// pour un soliste. Ici le contrôleur 25 choisit : 101 à 127 le spiccato seul, 64 à 100 l'archet seul. Le spiccato s'éteint en 80 à
// 280 ms : au-delà de 130 ms par note, il laisse des trous. Les notes liées (contrôleur 20 à 32 et plus) n'ont que leur archet.
// Le relâchement des notes rapides à l'archet passe de 0,8 à 0,15 s. C'est Player.fs (fixerPrises) qui envoie la valeur.
// --short-db, --long-db : niveau rendu à la prise qui reste (mesuré dans le lecteur, soliste seul, Hiver I m. 12-18 et Automne III m. 76-84).
// Violon seul de VSCO, prises jugées « marquées » à l'écoute, répétées toutes les 78 ms (elles pincent, l'archet s'entend par à-coups) :
//   --skip G2_v1 --skip G2_v2 --skip A2_v1 --skip A2_v2 --skip E3_v2 --skip G3_v1 --skip A3_v1 --skip E4_v1 --skip E4_v2
// Un peu marquées, gardées : G3_v2, C4_v1. Le défaut s'entendait en pizzicatos sur mi bémol et fa (Hiver I, m. 52-55).
// Dans ce registre, l'aigu (au-delà de 5 kHz) y retombe d'au moins 10,7 dB entre deux coups ; plus haut, ce signe ne vaut plus.
open System.IO
open System.Globalization
open System.Text.RegularExpressions

let args = fsi.CommandLineArgs |> Array.skip 1 |> List.ofArray
let nombre (s: string) = System.Double.Parse(s, CultureInfo.InvariantCulture)
/// Spiccatos écartés (`--skip E4_v1`, note et nuance) : leurs notes passent aux prises voisines, transposées.
let ecartes = System.Collections.Generic.List<string>()
let rec lire court long fichiers = function
    | "--skip" :: v :: r -> ecartes.Add v; lire court long fichiers r
    | "--short-db" :: v :: r -> lire (nombre v) long fichiers r
    | "--long-db" :: v :: r -> lire court (nombre v) fichiers r
    | f :: r -> lire court long (fichiers @ [ f ]) r
    | [] -> court, long, fichiers
let court, long, fichiers = lire 4.7 0.4 [] args
match fichiers with
| [ source; cible ] when Path.GetFullPath source <> Path.GetFullPath cible ->
    // un bloc par en-tête (<group>, <region>...) ou changement de dossier
    let blocs = ResizeArray<ResizeArray<string>>([ ResizeArray() ])
    for ligne in File.ReadAllLines source do
        if Regex.IsMatch(ligne, @"^\s*(<|default_path)") then blocs.Add(ResizeArray())
        blocs[blocs.Count - 1].Add ligne
    for nom in ecartes do
        let texte (b: ResizeArray<string>) = String.concat "\n" b
        let borne (cle: string) (b: ResizeArray<string>) = Regex.Match(texte b, sprintf @"(?m)^%s=(\d+)" cle) |> fun m -> if m.Success then int m.Groups[1].Value else -1
        let nuance = nom.Substring(nom.IndexOf '_')
        let retires = blocs |> Seq.filter (fun b -> (texte b).Contains(sprintf "_spic_%s_" nom)) |> List.ofSeq
        if retires.IsEmpty then eprintfn "--skip %s: no such short bow sample" nom; exit 1
        for m in retires do
            let rr = Regex.Match(texte m, @"_rr\d+").Value
            let bas, haut = borne "lokey" m, borne "hikey" m
            // la note la plus basse au voisin du dessous, le reste à celui du dessus : une prise transposée vers le grave tient plus longtemps
            let milieu = bas
            let voisin cle valeur = blocs |> Seq.tryFind (fun b -> (texte b).Contains "_spic_" && (texte b).Contains(nuance + rr) && borne cle b = valeur)
            let etendre cle (b: ResizeArray<string>) (valeur: int) = b[b.FindIndex(fun l -> l.StartsWith(cle + "="))] <- sprintf "%s=%d" cle valeur
            match voisin "hikey" (bas - 1), voisin "lokey" (haut + 1) with
            | Some b, Some h -> etendre "hikey" b milieu; etendre "lokey" h (milieu + 1)
            | Some b, None -> etendre "hikey" b haut
            | None, Some h -> etendre "lokey" h bas   // bout de la tessiture
            | None, None -> eprintfn "--skip %s: no neighbour left" nom; exit 1
            blocs.Remove m |> ignore
    let mutable groupe, dossier = "", ""
    /// Départ du spiccato : chaque prise atteint la moitié de sa crête 20 ms après la note. D'origine, 15 à 55 ms selon la prise : sur une note
    /// répétée toutes les 78 ms, un coup sur deux arrivait en retard et le soliste boitait (Hiver I, m. 53-55).
    /// Rend aussi le niveau (dB, volume de la région compris) des 80 ms entendues d'une note répétée.
    let prise (t: string) = dossier + Regex.Match(t, @"(?m)^sample=(.*?)\s*$").Groups[1].Value
    let mesurer (t: string) =
        let b = File.ReadAllBytes(Path.Combine(Path.GetDirectoryName(Path.GetFullPath source), (prise t).Replace('\\', '/')))
        let mutable i, canaux, taux, octets, debut, taille = 12, 1, 44100, 2, 0, 0
        while i + 8 <= b.Length do
            let id, n = System.Text.Encoding.ASCII.GetString(b, i, 4), System.BitConverter.ToInt32(b, i + 4)
            if id = "fmt " then canaux <- int (System.BitConverter.ToInt16(b, i + 10)); taux <- System.BitConverter.ToInt32(b, i + 12); octets <- int (System.BitConverter.ToInt16(b, i + 22)) / 8
            if id = "data" then debut <- i + 8; taille <- min n (b.Length - i - 8)
            i <- i + 8 + n + n % 2
        // les canaux ensemble : le do attaque plus tard à droite qu'à gauche
        let ech k = Seq.averageBy (fun c ->
            let p = debut + (k * canaux + c) * octets
            if octets = 2 then float (System.BitConverter.ToInt16(b, p)) else float (((int b[p] <<< 8) ||| (int b[p + 1] <<< 16) ||| (int b[p + 2] <<< 24)) >>> 8)) (seq { 0 .. canaux - 1 })
        let bloc = taux / 500   // 2 ms
        let e = [| for k in 0 .. min 150 (taille / (canaux * octets) / bloc - 1) - 1 -> sqrt (Seq.averageBy (fun j -> let x = ech (k * bloc + j) in x * x) (seq { 0 .. bloc - 1 })) |]
        // lissé sur 10 ms : la période d'une note grave ne doit pas passer pour l'attaque
        let e = Array.init e.Length (fun k -> Array.average e[max 0 (k - 2) .. min (e.Length - 1) (k + 2)])
        let montee = Array.findIndex (fun x -> x >= Array.max e / 2.0) e
        let avance = montee * bloc - taux / 50
        let volume = Regex.Match(t, @"(?m)\bvolume=(-?[\d.]+)") |> fun m -> if m.Success then nombre m.Groups[1].Value else 0.0
        let premier = max 0 avance
        let niveau = volume + 10.0 * log10 (1e-9 + Seq.averageBy (fun k -> let x = ech (premier + k) in x * x) (seq { 0 .. min (taux * 80 / 1000) (taille / (canaux * octets) - premier) - 1 }))
        (if avance <= 0 then "" else sprintf "\noffset=%d ampeg_attack=0.003" avance), niveau
    /// Les prises alternées d'une même note, au même niveau : jusqu'à 5 dB d'écart d'origine, un coup sur deux ressortait (même passage).
    let mesures = System.Collections.Generic.Dictionary<string, string * float>()
    let paire (nom: string) = Regex.Replace(nom, @"_rr\d+", "")
    let suivreDossier (t: string) =
        let chemin = Regex.Match(t, @"^\s*default_path=(.*)$", RegexOptions.Multiline)
        if chemin.Success then dossier <- chemin.Groups[1].Value.Trim()
    for b in blocs do
        let t = String.concat "\n" b
        suivreDossier t
        if t.TrimStart().StartsWith "<region>" && t.Contains "_spic_" then mesures[prise t] <- mesurer t
    let moyennes = mesures |> Seq.groupBy (fun m -> paire m.Key) |> Seq.map (fun (k, l) -> k, l |> Seq.averageBy (fun m -> snd m.Value)) |> dict
    let mutable nCourts, nLongs, nLies = 0, 0, 0
    /// Relâchement d'une note rapide : à 0,8 s, elle sonnait encore sous les suivantes et l'on entendait deux violons (Automne III, m. 86).
    let relache = "ampeg_release=0.15 ampeg_release_oncc68=-0.1"
    let regler (db: float) (cc: string) (t: string) =
        let r = Regex(@"(?m)\bvolume=(-?[\d.]+)")
        let ecrire (v: float) = "volume=" + v.ToString("0.0", CultureInfo.InvariantCulture)
        let t = if r.IsMatch t then r.Replace(t, (fun (m: Match) -> ecrire (nombre m.Groups[1].Value + db)), 1) else t.TrimEnd() + "\n" + ecrire db
        Regex.Replace(t, @"\blocc25=64\b", "").TrimEnd() + "\n" + cc
    /// Une seule nuance enregistrée à la fois : de 51 à 74 de vélocité, VSCO fond la prise douce et la prise forte. Jouées ensemble, elles se
    /// renforcent ou s'annulent selon le coup : jusqu'à 6 dB d'écart, un coup sur deux (même passage). La douce va donc jusqu'à 70, la forte ensuite.
    let uneNuance (t: string) =
        let t = Regex.Replace(t, @"(?m)^xf(in|out)_(lo|hi)vel=\S+\s*\n?", "")
        Regex.Replace(Regex.Replace(t, @"(?m)^hivel=74\s*$", "hivel=70"), @"(?m)^lovel=51\s*$", "lovel=71")
    let sortie =
        blocs |> Seq.map (fun b ->
            let t = String.concat "\n" b
            suivreDossier t
            if t.TrimStart().StartsWith "<group>" then groupe <- t
            let tout = groupe + "\n" + t
            if not (t.TrimStart().StartsWith "<region>" && tout.Contains "locc25=64") then t
            // sous une liaison, pas de spiccato : sans son archet, la note serait muette
            elif not (t.Contains "_spic_" || tout.Contains "hicc20=31") then nLies <- nLies + 1; t.TrimEnd() + "\n" + relache
            elif t.Contains "_spic_" then
                nCourts <- nCourts + 1
                let depart, niveau = mesures[prise t]
                regler (court + moyennes[paire (prise t)] - niveau) "locc25=101" (uneNuance t) + depart
            else nLongs <- nLongs + 1; regler long ("locc25=64 hicc25=100\n" + relache) t)
        |> List.ofSeq
    if nCourts = 0 || nLongs = 0 then eprintfn "no layered fast notes in %s" (Path.GetFileName source); exit 1
    File.WriteAllText(cible, String.concat "\n" sortie + "\n")
    printfn "%s: %d short bow region(s), %d normal bow region(s), %d slurred region(s)" (Path.GetFileName cible) nCourts nLongs nLies
| _ -> eprintfn "usage: dotnet fsi bank/sfzsingle.fsx <instrument.sfz> <output.sfz> [--short-db 4.7] [--long-db 0.4] [--skip E4_v1]"; exit 1
