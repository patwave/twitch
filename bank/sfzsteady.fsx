// Ajoute à un instrument SFZ un jeu pour les notes rapides. Les coups d'archet alternent entre l'échantillon de la note et ses voisins
// transposés (sfzstroke.fsx) : sur des doubles croches, ces changements de timbre s'entendent comme des accidents. À l'inverse, une
// seule prise fait mitraillette. Au-dessus de 64, le contrôleur 25 garde l'échantillon de la note, donc son timbre, mais le fait partir
// tour à tour de trois endroits, après une attaque molle s'il y en a une, tous ramenés au même niveau d'une note à l'autre. Avec --spiccato, les deux prises du vrai spiccato de l'instrument s'y ajoutent,
// comme un tiré et un poussé (les pupitres en ont déjà un sous chaque coup d'archet, --onset de sfzstroke.fsx).
//
// Les notes liées partent aussi d'un endroit plus stable de leur échantillon : une bosse de vibrato ou de fin d'attaque, répétée à chaque
// triple, creusait 6 dB entre les notes et le trait sonnait détaché.
//
//   dotnet fsi bank/sfzsteady.fsx <instrument.sfz> <label> [--spiccato <label>] [--spiccato-db -3]
//
// Niveaux mesurés sur les 120 premières millisecondes de chaque départ. Réécrit l'instrument sur place (sans effet s'il l'a déjà) ; à
// lancer en dernier. C'est `steady_below_ms` d'une voix du descriptif qui envoie le contrôleur (Player.fs).
open System
open System.IO

let args = fsi.CommandLineArgs |> Array.skip 1
let option nom = args |> Array.tryFindIndex ((=) nom) |> Option.map (fun i -> if i + 1 < args.Length then args[i + 1] else failwithf "%s: value missing" nom)
if args.Length < 2 || args[0].StartsWith "--" || args[1].StartsWith "--" then
    eprintfn "usage: dotnet fsi bank/sfzsteady.fsx <instrument.sfz> <label> [--spiccato <label>] [--spiccato-db -3]"
    exit 1
let inv = Globalization.CultureInfo.InvariantCulture
let source = Path.GetFullPath args[0]
let dossier = Path.GetDirectoryName source
let label = args[1]
let spiccatoDb = option "--spiccato-db" |> Option.map (fun s -> Double.Parse(s, inv)) |> Option.defaultValue -3.0
/// Départs dans l'échantillon, après celui du coup d'archet (s).
let departs = [ 0.0; 0.09; 0.045 ]
let lignes = File.ReadAllLines source
if lignes |> Array.exists (fun l -> l.Trim().StartsWith "locc25=") then
    printfn "%s: already has steady takes" (Path.GetFileName source)
    exit 0

/// Blocs du fichier : un en-tête (<region>, <group>…) et ses lignes.
let blocs =
    (([]: string list list), lignes) ||> Array.fold (fun acc l ->
        match acc with
        | b :: r when not (l.TrimStart().StartsWith "<") -> (l :: b) :: r
        | _ -> [ l ] :: acc)
    |> List.rev |> List.map List.rev |> Array.ofList
let texte (nom: string) (b: string list) = b |> List.tryFindBack (fun l -> l.Trim().StartsWith(nom + "=")) |> Option.map (fun l -> l.Trim().Substring(nom.Length + 1))
let entier nom defaut b = texte nom b |> Option.map int |> Option.defaultValue defaut
let nombre nom defaut b = texte nom b |> Option.map (fun (s: string) -> Double.Parse(s, inv)) |> Option.defaultValue defaut
let sans noms (b: string list) = b |> List.filter (fun l -> not (noms |> List.exists (fun n -> l.Trim().StartsWith(n + "="))))
let tete (b: string list) = b.Head.Trim()

/// Énergie de chaque échantillon d'un WAV 16 ou 24 bits (gauche et droite), et sa fréquence.
let lireWav =
    let lus = Collections.Generic.Dictionary<string, int * float[]>()
    fun (chemin: string) ->
        match lus.TryGetValue chemin with
        | true, x -> x
        | _ ->
            let b = File.ReadAllBytes chemin
            let mutable i, canaux, freq, bits, debut, taille = 12, 0, 0, 0, 0, 0
            while i < b.Length - 8 do
                let id = Text.Encoding.ASCII.GetString(b, i, 4)
                let l = BitConverter.ToInt32(b, i + 4)
                if id = "fmt " then
                    canaux <- int (BitConverter.ToInt16(b, i + 10))
                    freq <- BitConverter.ToInt32(b, i + 12)
                    bits <- int (BitConverter.ToInt16(b, i + 22))
                elif id = "data" then
                    debut <- i + 8
                    taille <- min l (b.Length - debut)
                i <- i + 8 + l + (l &&& 1)
            let valeur k =
                match bits with
                | 16 -> float (BitConverter.ToInt16(b, k)) / 32768.0
                | 24 -> float (((int b[k] <<< 8) ||| (int b[k + 1] <<< 16) ||| (int b[k + 2] <<< 24)) >>> 8) / 8388608.0
                | _ -> failwithf "%s: %d-bit samples are not supported" (Path.GetFileName chemin) bits
            let trame = canaux * bits / 8
            let x = freq, Array.init (min (taille / trame) (freq * 4)) (fun t -> Seq.sum (seq { for c in 0 .. canaux - 1 -> let v = valeur (debut + t * trame + c * bits / 8) in v * v }))
            lus[chemin] <- x
            x
/// Niveau (dB) de `duree` secondes après un départ.
let niveauSur duree chemin (depart: int) =
    let freq, x = lireWav chemin
    let a = min depart (x.Length - 2)
    let z = min x.Length (a + max 1 (int (duree * float freq)))
    10.0 * log10 (1e-12 + Array.average x[a .. z - 1])
let niveau chemin depart = niveauSur 0.12 chemin depart
/// Départ avancé jusqu'à ce que le son soit à 3 dB de son niveau des 400 ms suivantes : une attaque molle n'a pas le temps de s'ouvrir.
let departFranc chemin (depart: int) =
    let freq, _ = lireWav chemin
    let etabli = niveauSur 0.4 chemin (depart + freq / 10)
    seq { 0.0 .. 0.005 .. 0.25 } |> Seq.map (fun t -> depart + int (t * float freq)) |> Seq.tryFind (fun d -> niveauSur 0.02 chemin d >= etabli - 3.0)
    |> Option.map (fun d -> max depart (d - freq / 200)) |> Option.defaultValue depart

/// Même touche, même couche de nuance : les prises qui alternent.
let place b = [ "lokey"; "hikey"; "lovel"; "hivel" ] |> List.map (fun k -> texte k b)
/// Distance de l'échantillon aux touches qu'il joue : la plus petite est celle de la note, les autres sont transposées.
let ecart b = abs (2 * entier "pitch_keycenter" 0 b - entier "lokey" 0 b - entier "hikey" 127 b)
/// Pour chaque bloc : préfixe des échantillons, rang de son groupe, étiquette de l'articulation.
let contexte =
    let mutable prefixe, groupe, etiquette = "", -1, ""
    blocs |> Array.mapi (fun i b ->
        texte "default_path" b |> Option.iter (fun p -> prefixe <- p)
        if tete b = "<group>" || (tete b).StartsWith "<group>" then
            groupe <- i
            etiquette <- texte "sw_label" b |> Option.defaultValue ""
        prefixe, groupe, etiquette)
let chemin i = let p, _, _ = contexte[i] in Path.Combine(dossier, (p + (texte "sample" blocs[i]).Value).Replace('\\', '/'))
let regions (nom: string) = [ for i in 0 .. blocs.Length - 1 do let _, _, e = contexte[i] in if e.Contains nom && (tete blocs[i]).StartsWith "<region>" && (texte "sample" blocs[i]).IsSome then i ]

let alternees = regions label |> List.filter (fun i -> entier "seq_length" 1 blocs[i] > 1 && entier "locc102" 0 blocs[i] = 0)
if alternees.IsEmpty then
    eprintfn "%s: no alternating region on '%s'" (Path.GetFileName source) label
    exit 1
let fixes = alternees |> List.groupBy (fun i -> place blocs[i]) |> List.map (fun (_, l) -> l |> List.minBy (fun i -> ecart blocs[i])) |> Set.ofList
let rangs = Set.ofList alternees
let nuance b = texte "lovel" b, texte "hivel" b
/// Niveau commun des notes d'une même couche de nuance.
let cibles =
    fixes |> List.ofSeq |> List.groupBy (fun i -> nuance blocs[i])
    |> List.map (fun (n, l) -> n, l |> List.averageBy (fun i -> niveau (chemin i) (entier "offset" 0 blocs[i]) + nombre "volume" 0.0 blocs[i])) |> Map.ofList
/// Notes liées de l'articulation (contrôleur 20 au-dessus de 31).
let liees = regions label |> List.filter (fun i -> entier "locc20" 0 blocs[i] >= 32 && entier "locc102" 0 blocs[i] = 0) |> Set.ofList
/// Départ le plus stable d'une note liée, dans la seconde qui suit le sien : le moins d'écart de niveau sur 180 ms ; même niveau moyen.
let stable i =
    let b = blocs[i]
    let c = chemin i
    let premier = entier "offset" 0 b
    let freq, x = lireWav c
    let ecart d =
        let l = [ for k in 0 .. 8 -> niveauSur 0.02 c (d + k * freq / 50) ]
        List.max l - List.min l
    let depart = [ for k in 0 .. 50 -> premier + k * freq / 50 ] |> List.filter (fun d -> d + freq / 4 < x.Length) |> function [] -> premier | l -> List.minBy ecart l
    b.Head :: "locc25=64" :: sprintf "volume=%s" ((nombre "volume" 0.0 b + niveauSur 0.4 c premier - niveauSur 0.18 c depart).ToString("0.0", inv))
    :: sprintf "offset=%d" depart :: (b.Tail |> sans [ "volume"; "offset" ])
/// Les départs d'une prise, au niveau du premier.
let variantes i =
    let b = blocs[i]
    let c = chemin i
    let premier = departFranc c (entier "offset" 0 b)
    let freq, _ = lireWav c
    departs |> List.mapi (fun k d ->
        let depart = premier + int (d * float freq)
        let volume = cibles[nuance b] - niveau c depart
        b.Head :: "locc25=64" :: sprintf "seq_length=%d" departs.Length :: sprintf "seq_position=%d" (k + 1)
        :: sprintf "volume=%s" (volume.ToString("0.0", inv)) :: sprintf "offset=%d" depart
        :: (if depart > 0 then [ "ampeg_attack=0.012" ] else [])
        @ (b.Tail |> sans ([ "seq_length"; "seq_position"; "volume"; "offset" ] @ (if depart > 0 then [ "ampeg_attack" ] else []))))
    |> List.concat
let resultat =
    [ for i in 0 .. blocs.Length - 1 do
        if liees.Contains i then
            yield! blocs[i].Head :: "hicc25=63" :: blocs[i].Tail
            yield! stable i
        elif not (rangs.Contains i) then yield! blocs[i]
        else
            yield! blocs[i].Head :: "hicc25=63" :: blocs[i].Tail
            if fixes.Contains i then yield! variantes i ]
/// Le vrai spiccato sous les notes rapides : mêmes touches que le son tenu, à spiccatoDb de son niveau.
let spiccatos =
    match option "--spiccato" with
    | None -> []
    | Some nom ->
        let courts = regions nom
        if courts.IsEmpty then failwithf "no region on '%s'" nom
        let _, groupeTenu, _ = contexte[alternees.Head]
        let commut = texte "sw_last" blocs[groupeTenu] |> Option.get
        courts |> List.groupBy (fun i -> let p, g, _ = contexte[i] in p, g)
        |> List.collect (fun ((prefixe, g), l) ->
            let groupe = blocs[g]
            [ yield ""; yield "<control>"; yield sprintf "default_path=%s" prefixe; yield ""; yield "<group>"
              yield! groupe |> List.filter (fun x -> [ "sw_lokey="; "sw_hikey="; "sw_default="; "seq_length="; "seq_position=" ] |> List.exists (fun k -> x.Trim().StartsWith k))
              yield sprintf "sw_last=%s" commut
              yield! [ "locc25=64"; "hicc20=31"; "hicc21=63"; "hicc102=63"; "pitch_random=4"; "amp_random=1"; "ampeg_release=0.25"; "ampeg_release_oncc68=-0.2"; "" ]
              for i in l do
                  let b = blocs[i]
                  let touche = entier "pitch_keycenter" 60 b
                  let tenue = fixes |> Seq.minBy (fun j -> abs (entier "pitch_keycenter" 60 blocs[j] - touche))
                  let cible = cibles[nuance blocs[tenue]] + spiccatoDb
                  yield "<region>"
                  yield sprintf "volume=%s" ((cible - niveau (chemin i) (entier "offset" 0 b)).ToString("0.0", inv))
                  yield! b.Tail |> sans [ "volume" ] |> List.filter (fun x -> x.Trim() <> "" && not (x.Trim().StartsWith "//"))
                  yield "" ])
File.WriteAllLines(source, resultat @ spiccatos)
printfn "%s: %d alternating regions on '%s', %d takes with %d starts and %d steady slurs for controller 25%s" (Path.GetFileName source) alternees.Length label fixes.Count departs.Length liees.Count (if spiccatos.IsEmpty then "" else ", spiccato added")
