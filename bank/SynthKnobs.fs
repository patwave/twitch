/// Les synthés décrits par des données (bank/synths.toml, embarqué) : quels boutons, quels paramètres du plugin ils bougent, et les
/// mots des deux pages. En ajouter un ne demande pas de code.
module SynthKnobs

open System.IO
open System.Reflection
open Tomlyn
open Tomlyn.Model

/// Params : nom et numéro VST. Min : -100 ou 0. Reach : part du chemin vers le bout faite à 100. Pick : positions au lieu d'un curseur.
/// Group : boutons montrés ensemble (envelope), "" pour les autres. Less, More, Zero : ce que dit la valeur ; "" : la page a ses mots.
type Bouton =
    { Key: string; Params: (string * int) list; Min: int; Max: int; Invert: bool; Reach: float; Pick: string list; PickFr: string list
      Group: string; Name: string; Title: string; Less: string; More: string; Zero: string
      NameFr: string; TitleFr: string; LessFr: string; MoreFr: string; ZeroFr: string }
type Synthe =
    { Id: string; Plugin: string; NameFr: string; SaidFr: string; Software: string; Link: string
      Image: string; Width: int; Height: int; Knobs: Bouton list; SoundsFr: Map<string, string> }

let lire (toml: string) : Synthe list =
    let texte (t: TomlTable) cle = match t.TryGetValue cle with | true, (:? string as s) -> s | _ -> ""
    let entier (t: TomlTable) cle defaut = match t.TryGetValue cle with | true, (:? int64 as n) -> int n | _ -> defaut
    let liste (t: TomlTable) cle = match t.TryGetValue cle with | true, (:? TomlArray as a) -> a |> Seq.map string |> List.ofSeq | _ -> []
    let parametre (p: obj) =
        let p = p :?> TomlArray
        string p[0], int (p[1] :?> int64)
    [ for t in (Toml.ToModel toml).["synth"] :?> TomlTableArray do
        { Id = texte t "id"; Plugin = texte t "plugin"; NameFr = texte t "name_fr"; SaidFr = texte t "said_fr"
          Software = texte t "software"; Link = texte t "link"; Image = texte t "image"; Width = entier t "width" 0; Height = entier t "height" 0
          Knobs =
            [ for k in t["knob"] :?> TomlTableArray do
                let pick = liste k "pick"
                { Key = texte k "key"
                  Params = k["params"] :?> TomlArray |> Seq.map parametre |> List.ofSeq
                  Min = (if pick.IsEmpty then entier k "min" -100 else 0); Max = (if pick.IsEmpty then entier k "max" 100 else pick.Length)
                  Invert = (match k.TryGetValue "invert" with | true, (:? bool as b) -> b | _ -> false)
                  Reach = (match k.TryGetValue "reach" with | true, (:? float as x) -> x | _ -> 1.0)
                  Pick = pick; PickFr = liste k "pick_fr"
                  Group = texte k "group"; Name = texte k "name"; Title = texte k "title"; Less = texte k "less"; More = texte k "more"; Zero = texte k "zero"
                  NameFr = texte k "name_fr"; TitleFr = texte k "title_fr"; LessFr = texte k "less_fr"; MoreFr = texte k "more_fr"; ZeroFr = texte k "zero_fr" } ]
          SoundsFr =
            (match t.TryGetValue "sounds" with
             | true, (:? TomlTable as s) -> s |> Seq.map (fun (KeyValue(nom, v)) -> nom, texte (v :?> TomlTable) "name_fr") |> Map.ofSeq
             | _ -> Map.empty) } ]

let tous: Synthe list =
    use flux = Assembly.GetExecutingAssembly().GetManifestResourceStream "synths.toml"
    use lecteur = new StreamReader(flux)
    lire (lecteur.ReadToEnd())

let duPlugin (plugin: string) = tous |> List.tryFind (fun s -> s.Plugin = plugin)

/// Les clés que l'un d'eux connaît, avec leur plus petite et leur plus grande valeur, tous synthés confondus.
let private bornes =
    tous |> List.collect (fun s -> s.Knobs) |> List.groupBy (fun k -> k.Key)
    |> List.map (fun (cle, l) -> cle, (l |> List.map (fun k -> k.Min) |> List.min, l |> List.map (fun k -> k.Max) |> List.max)) |> Map.ofList
let cles = bornes |> Map.toList |> List.map fst

/// Des réglages qu'on peut garder : clés connues, valeurs dans leurs bornes, rien à 0. Absents d'un fichier écrit avant eux : aucun.
let propres (reglages: Map<string, int>) : Map<string, int> =
    if isNull (box reglages) then Map.empty
    else
        reglages |> Map.toList
        |> List.choose (fun (cle, v) -> bornes.TryFind cle |> Option.map (fun (bas, haut) -> cle, max bas (min haut v)))
        |> List.filter (fun (_, v) -> v <> 0) |> Map.ofList
