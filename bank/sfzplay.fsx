/// Version d'un SFZ à keyswitches qui sait entrer en fondu (contrôleur 23), pour l'intention « Onset » (Player.fs, `play` du catalogue).
/// Le contrôleur 23 vaut le fondu en 1/127 de seconde : l'attaque s'allonge d'autant et l'échantillon part d'autant plus loin, si bien que
/// le fondu remplace l'attaque enregistrée au lieu de s'y ajouter. À 0, le son est exactement celui du fichier de départ.
///   dotnet fsi bank/sfzplay.fsx <entrée.sfz> <sortie.sfz>
open System
open System.IO

match fsi.CommandLineArgs |> List.ofArray |> List.tail with
| [ entree; sortie ] ->
    if Path.GetFullPath entree = Path.GetFullPath sortie then failwith "write to another file: the source is shared"
    let lignes = File.ReadAllLines entree
    if lignes |> Array.exists (fun l -> l.Contains "oncc23") then failwithf "%s already follows controller 23" entree
    // une seconde d'échantillon à 44,1 kHz (VSCO) pour une seconde de fondu
    let ajout = [| "ampeg_attack_oncc23=1"; "offset_oncc23=44100" |]
    let res = lignes |> Array.collect (fun l -> if l.TrimStart().StartsWith "ampeg_attack_oncc102=" then Array.append [| l |] ajout else [| l |])
    let n = (res.Length - lignes.Length) / ajout.Length
    if n = 0 then failwith "no group with ampeg_attack_oncc102 found"
    File.WriteAllLines(sortie, Array.append [| "// entrée en fondu, contrôleur 23 (bank/sfzplay.fsx)" |] res)
    printfn "%s: %d group(s) follow controller 23" (Path.GetFileName sortie) n
| _ -> eprintfn "usage: dotnet fsi sfzplay.fsx <in.sfz> <out.sfz>"; exit 2
