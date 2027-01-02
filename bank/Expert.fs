/// Tous les réglages des synthés, pour le mode expert de l'atelier (bank/expert.tsv, embarqué) : la page les montre en tiroirs, SynthTone.fs les écrit
/// dans le preset. Un réglage changé remplace celui du preset ; les réglages simples (Tone) s'y ajoutent ensuite, en écarts.
module Expert

open System
open System.IO
open System.Reflection
open System.Text.Json.Nodes

/// Une valeur se garde en entier : de 0 à 1000, la place du bouton, pour un réglage continu ; un pas pour Whole ; la position pour Pick et Route ; 0 ou 1 pour Switch.
/// Route : ce qu'un LFO du Moog bouge, qui n'est pas un paramètre mais un branchement.
type Kind = Line | Log | Square | Fifth | Fade | Whole | Pick | Switch | Route

/// Names : les choix. Ids : leurs noms dans l'état de CA-72 ; vide : l'état garde leur numéro.
type Setting =
    { Group: string; Drawer: string; Key: string; Number: int; Name: string; Kind: Kind; Min: float; Max: float; Unit: string
      Names: string list; Ids: string list; Tip: string }
type Synth = { Id: string; Plugin: string; Settings: Setting list }

/// Groupe d'un réglage connu (il peut bouger sous une note) mais que la page ne montre pas.
let hidden = "-"
let steps = 1000

let read (lines: seq<string>) : Synth list * Map<string, string list> =
    let rows = lines |> Seq.filter (fun l -> l <> "" && not (l.StartsWith "#")) |> Seq.map (fun l -> l.Split '\t') |> List.ofSeq
    let lists = rows |> List.choose (function [| "list"; name; items |] -> Some(name, List.ofArray (items.Split '|')) | _ -> None) |> Map.ofList
    let number (s: string) = Double.Parse(s, Globalization.CultureInfo.InvariantCulture)
    let setting (c: string[]) =
        let kind =
            match c[6] with
            | "line" -> Line | "log" -> Log | "square" -> Square | "fifth" -> Fifth | "fade" -> Fade
            | "whole" -> Whole | "pick" -> Pick | "switch" -> Switch | "route" -> Route
            | k -> failwithf "expert.tsv: %s: unknown kind %s" c[3] k
        let choices =
            if kind <> Pick && kind <> Route then []
            elif c[7].StartsWith "@" then lists[c[7].Substring 1]
            else List.ofArray (c[7].Split '|')
        let named = choices |> List.exists (fun x -> x.Contains '=')
        let bounds = if kind = Switch then [| 0.0; 1.0 |] elif choices <> [] then [| 0.0; float (choices.Length - 1) |] else c[7].Split ".." |> Array.map number
        { Group = c[1]; Drawer = c[2]; Key = c[3]; Number = int c[4]; Name = c[5]; Kind = kind; Min = bounds[0]; Max = bounds[1]; Unit = c[8]
          Names = (if named then choices |> List.map (fun x -> x.Substring(x.IndexOf '=' + 1)) else choices)
          Ids = (if named then choices |> List.map (fun x -> x.Substring(0, x.IndexOf '=')) else [])
          Tip = c[9] }
    [ for r in rows do
        match r with
        | [| "synth"; id; plugin |] -> { Id = id; Plugin = plugin; Settings = rows |> List.filter (fun c -> c[0] = id && c.Length = 10) |> List.map setting }
        | _ -> () ], lists

let private loaded =
    lazy (
        match Assembly.GetExecutingAssembly().GetManifestResourceStream "expert.tsv" with
        | null -> read (File.ReadLines(Path.Combine(__SOURCE_DIRECTORY__, "expert.tsv")))   // dans un script, rien n'est embarqué
        | stream ->
            use reader = new StreamReader(stream)
            read (reader.ReadToEnd().Split '\n'))
let all () = fst loaded.Value
let ofPlugin (plugin: string) = all () |> List.tryFind (fun s -> s.Plugin = plugin)
let private byKey = lazy (all () |> List.map (fun s -> s.Plugin, s.Settings |> List.map (fun x -> x.Key, x) |> Map.ofList) |> Map.ofList)
let settingsOf (plugin: string) = byKey.Value.TryFind plugin |> Option.defaultValue Map.empty

/// Ce que l'ordinateur du stream supporte, huit synthés à la fois (mesuré le 2027-01-02, six notes tenues) : l'Analogwright à seize voix de huit copies
/// demande 23 % d'un cœur de Mac, contre 6 % pour un son courant. « Four times » (fine) est caché pour la même raison, dans expert.tsv.
let private most = Map.ofList [ "count", 8; "copies", 4 ]
/// L'unisson de CA-72 joue toutes ses voix sur chaque note : 71 % d'un cœur à dix voix doublées, 30 % à quatre.
let private mostInUnison = 4

let bounds (s: Setting) =
    match s.Kind with
    | Line | Log | Square | Fifth | Fade -> 0, steps
    | _ -> int s.Min, min (int s.Max) (most.TryFind s.Key |> Option.defaultValue Int32.MaxValue)

/// Les clés connues et leurs bornes, tous synthés confondus : deux synthés peuvent avoir la même.
let private known =
    lazy (all () |> List.collect (fun s -> s.Settings) |> List.filter (fun x -> x.Group <> hidden) |> List.groupBy (fun x -> x.Key)
          |> List.map (fun (key, l) -> key, (l |> List.map (bounds >> fst) |> List.min, l |> List.map (bounds >> snd) |> List.max)) |> Map.ofList)
/// Des réglages qu'on peut garder : clés connues, valeurs dans leurs bornes. Absents d'un fichier écrit avant eux : aucun.
let clean (values: Map<string, int>) : Map<string, int> =
    if isNull (box values) then Map.empty
    else values |> Map.toList |> List.choose (fun (key, v) -> known.Value.TryFind key |> Option.map (fun (low, high) -> key, max low (min high v))) |> Map.ofList

/// La valeur d'un réglage continu, pour une place de 0 à 1, comme l'écrit CA-72 ; et l'inverse.
let private plain (s: Setting) (t: float) =
    match s.Kind with
    | Fifth -> s.Min + (s.Max - s.Min) * t ** 5.0
    | Fade -> s.Max * (2.0 * t - 1.0) ** 3.0
    | _ -> s.Min + (s.Max - s.Min) * t
let private place (s: Setting) (v: float) =
    match s.Kind with
    | Fifth -> ((v - s.Min) / (s.Max - s.Min)) ** 0.2
    | Fade -> 0.5 + 0.5 * Math.Cbrt(v / s.Max)
    | _ -> (v - s.Min) / (s.Max - s.Min)
    |> max 0.0 |> min 1.0

let private isMoog (plugin: string) = plugin = "CA-72.vst3"
let private share (s: Setting) (n: int) = if s.Max > s.Min then (float n - s.Min) / (s.Max - s.Min) else 0.0

/// Place d'un paramètre (0 à 1, comme la demande « param_set »), d'après ce que l'état en garde : { "f32": … }, { "i32": … }, { "bool": … } ou { "string": … }.
let position (plugin: string) (s: Setting) (stored: JsonNode) : float =
    match s.Kind with
    | Switch -> if stored["bool"].GetValue<bool>() then 1.0 else 0.0
    | Pick when s.Ids <> [] -> share s (s.Ids |> List.findIndex ((=) (stored["string"].GetValue<string>())))
    | Pick -> share s (stored["i32"].GetValue<int>())
    | Whole when isMoog plugin -> share s (stored["i32"].GetValue<int>())
    | _ ->
        let v = stored["f32"].GetValue<float>()
        if isMoog plugin then place s v else v   // les plugins de Wright gardent déjà la place

/// Les branchements des LFO de CA-72, dans son état.
let private routes (state: JsonObject) = (JsonNode.Parse((state["fields"]).["lfo"].GetValue<string>())).AsObject()
let private isLfo (s: Setting) (source: JsonNode) = source["source"].GetValue<string>() = s.Key.Substring(0, 4)

/// Valeur du preset pour ce réglage.
let valueIn (plugin: string) (state: JsonObject) (s: Setting) : int =
    if s.Kind = Route then 0
    else
        let t = position plugin s ((state["params"]).[s.Key])
        match s.Kind with
        | Line | Log | Square | Fifth | Fade -> int (round (t * float steps))
        | _ -> int (round (s.Min + t * (s.Max - s.Min)))

/// De combien un LFO à fond bouge ce qu'on lui donne, en part de la course du bouton.
let private reach (target: string) = match target with "tune" -> 0.4 | "volume" -> 0.5 | "osc2_frequency" | "osc3_frequency" -> 0.3 | _ -> 0.5

/// Écrit ces réglages dans l'état d'un preset.
let apply (plugin: string) (state: JsonObject) (values: Map<string, int>) =
    let settings = settingsOf plugin
    let p = state["params"].AsObject()
    for KeyValue(key, v) in values do
        match settings.TryFind key with
        | Some s when s.Group <> hidden ->
            let low, high = bounds s
            let v = max low (min high v)
            match s.Kind with
            | Route ->
                if v > 0 then
                    let all = routes state
                    let sources = all["sources"].AsArray()
                    sources |> Seq.filter (isLfo s) |> List.ofSeq |> List.iter (fun x -> sources.Remove x |> ignore)
                    if v > 1 then
                        let target = s.Ids[v]
                        let source = JsonObject()
                        source["source"] <- JsonValue.Create(s.Key.Substring(0, 4))
                        source["to"] <- JsonArray(JsonArray(JsonValue.Create target, JsonValue.Create(reach target)))
                        source["sharp"] <- JsonValue.Create false
                        sources.Add source
                    (state["fields"]).["lfo"] <- JsonValue.Create(all.ToJsonString())
            | Switch -> (p[key]).["bool"] <- JsonValue.Create((v = 1))
            | Pick when s.Ids <> [] -> (p[key]).["string"] <- JsonValue.Create(s.Ids[v])
            | Pick -> (p[key]).["i32"] <- JsonValue.Create v
            | Whole when isMoog plugin -> (p[key]).["i32"] <- JsonValue.Create v
            | Whole -> (p[key]).["f32"] <- JsonValue.Create(share s v)
            | _ ->
                let t = float v / float steps
                (p[key]).["f32"] <- JsonValue.Create(if isMoog plugin then plain s t else t)
        | _ -> ()
    if isMoog plugin && values.TryFind "unison" = Some 1 && (p["voices"]).["i32"].GetValue<int>() > mostInUnison then (p["voices"]).["i32"] <- JsonValue.Create mostInUnison

/// Les noms que ce preset change : les jeux d'un orgue (sa table « stops » donne leur numéro dans la liste « ranks »).
let namesIn (state: JsonObject) : Map<string, string> =
    try
        let stops = ((JsonNode.Parse((state["fields"]).["tables"].GetValue<string>())).["stops"]).GetValue<string>().Split(' ') |> Array.map (float >> int)
        let ranks = (snd loaded.Value)["ranks"] |> Array.ofList
        [ for d, division in List.indexed [ "great"; "swell"; "choir"; "pedal" ] do
            for i in 0 .. 13 do
                match stops[14 * d + i] with
                | n when n >= 0 && n < ranks.Length -> sprintf "%s%d" division (i + 1), ranks[n]
                | _ -> () ] |> Map.ofList
    with _ -> Map.empty
