// Réponse impulsionnelle d'une salle pour la convolution du lecteur (`else/conv~` dans pd/lecteur.pd).
//
//   dotnet fsi bank/hall-ir.fsx <sortie> <mesure.wav> [<mesure.wav> …] [--latency 256]
//
// Mélange les mesures données (par exemple deux sources sur scène vers une même place : l'orchestre
// n'est pas un point), puis pour chaque fréquence d'échantillonnage (44100, 48000) écrit
// <sortie>-<fréquence>.wav, stéréo, en flottants 32 bits :
// - le son direct est retiré : les voix sèches du lecteur le portent déjà. La réponse commence
//   `--latency` échantillons après le pic du son direct, la latence de `conv~` (taille de partition,
//   256 par défaut), pour que les réflexions arrivent à leur place après le son sec ; fondu de 1 ms ;
// - l'énergie de chaque canal est ramenée à 1 : la salle rend un bruit à son niveau d'entrée, et
//   l'envoi vers la salle se règle dans le lecteur.
// Le rééchantillonnage passe par sox.
open System
open System.IO
open System.Diagnostics

let args = fsi.CommandLineArgs |> Array.skip 1
let option nom defaut = args |> Array.tryFindIndex ((=) nom) |> Option.map (fun i -> args[i + 1]) |> Option.defaultValue defaut
let latence = int (option "--latency" "256")
let positionnels =
    args |> Array.indexed
    |> Array.filter (fun (i, a) -> not (a.StartsWith "--") && not (i > 0 && args[i - 1].StartsWith "--"))
    |> Array.map snd
let sortie, mesures = Path.GetFullPath positionnels[0], positionnels[1..] |> Array.map Path.GetFullPath
if mesures.Length = 0 then failwith "usage: hall-ir.fsx <output> <measurement.wav> [...]"

let lancer (exe: string) (a: string list) =
    let psi = ProcessStartInfo(exe, a, RedirectStandardError = true, UseShellExecute = false)
    use p = Process.Start psi
    let err = p.StandardError.ReadToEnd()
    p.WaitForExit()
    if p.ExitCode <> 0 then failwithf "%s failed: %s" exe err

/// WAV flottant 32 bits stéréo écrit par sox : rend (fréquence, canal gauche, canal droit).
let lireStereo (chemin: string) =
    let b = File.ReadAllBytes chemin
    let mutable i = 12
    let mutable sr, canaux, data, n = 0, 0, 0, 0
    while i < b.Length - 8 do
        let id = Text.Encoding.ASCII.GetString(b, i, 4)
        let taille = BitConverter.ToInt32(b, i + 4)
        if id = "fmt " then canaux <- int (BitConverter.ToInt16(b, i + 10)); sr <- BitConverter.ToInt32(b, i + 12)
        if id = "data" then data <- i + 8; n <- min taille (b.Length - i - 8)
        i <- i + 8 + taille + (taille &&& 1)
    let trames = n / (4 * canaux)
    let canal c = Array.init trames (fun k -> float (BitConverter.ToSingle(b, data + (k * canaux + c) * 4)))
    sr, canal 0, canal (min 1 (canaux - 1))

let ecrireStereo (chemin: string) (sr: int) (g: float[]) (d: float[]) =
    use w = new BinaryWriter(File.Create chemin)
    let n = g.Length
    let ascii (s: string) = w.Write(Text.Encoding.ASCII.GetBytes s)
    ascii "RIFF"; w.Write(36 + n * 8); ascii "WAVE"
    ascii "fmt "; w.Write 16; w.Write 3s; w.Write 2s; w.Write sr; w.Write(sr * 8); w.Write 8s; w.Write 32s
    ascii "data"; w.Write(n * 8)
    for k in 0 .. n - 1 do w.Write(float32 g[k]); w.Write(float32 d[k])

for sr in [ 44100; 48000 ] do
    let tmp = Path.Combine(Path.GetTempPath(), sprintf "hall-ir-%s.wav" (Guid.NewGuid().ToString "N"))
    let entrees = if mesures.Length = 1 then [ mesures[0] ] else "-m" :: List.ofArray mesures
    lancer "sox" (entrees @ [ "-e"; "floating-point"; "-b"; "32"; tmp; "rate"; "-v"; string sr ])
    let _, g, d = lireStereo tmp
    File.Delete tmp
    // pic du son direct : le plus fort des deux canaux
    let pic = Array.init g.Length (fun k -> max (abs g[k]) (abs d[k])) |> Array.indexed |> Array.maxBy snd |> fst
    let debut = pic + latence
    let fondu = sr / 1000
    let couper (x: float[]) = Array.init (x.Length - debut) (fun k -> x[debut + k] * (if k < fondu then float k / float fondu else 1.0))
    let g2, d2 = couper g, couper d
    let energie (x: float[]) = sqrt (Array.sumBy (fun v -> v * v) x)
    let echelle = 1.0 / sqrt ((energie g2 ** 2.0 + energie d2 ** 2.0) / 2.0)
    let chemin = sprintf "%s-%d.wav" sortie sr
    Directory.CreateDirectory(Path.GetDirectoryName chemin) |> ignore
    ecrireStereo chemin sr (g2 |> Array.map ((*) echelle)) (d2 |> Array.map ((*) echelle))
    printfn "%s: %.2f s, direct sound at %.1f ms removed" (Path.GetFileName chemin) (float g2.Length / float sr) (1000.0 * float pic / float sr)
