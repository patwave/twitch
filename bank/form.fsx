// Forme d'un mouvement, d'après son events.tsv, pour découper les passages d'un descriptif.
//
//   dotnet fsi bank/form.fsx <mouvement>.events.tsv
//
// Une ligne par mesure (numérotée comme bank score) : « = n » si ses notes sont celles de la mesure n
// (reprise du matériau), la note la plus aiguë, puis les indications (tempo, texte, nuances, mesure, barres).
open System
open System.IO
let tsv = fsi.CommandLineArgs[1]
let lignes = File.ReadAllLines tsv |> Array.map (fun l -> l.Split '\t')
let t (c: string[]) = let s = c[0] in float (if s.IndexOf('-', 1) > 0 then s.Substring(0, s.IndexOf('-', 1)) else s)
let mesures = lignes |> Array.filter (fun c -> c[3] = "measure") |> Array.map (fun c -> t c, int c[4]) |> Array.distinct |> Array.sortBy fst
let mesureDe x = mesures |> Array.filter (fun (d, _) -> d <= x + 1e-9) |> Array.tryLast |> Option.map snd |> Option.defaultValue 0
let debut = dict [ for d, n in mesures -> n, d ]
let notes = lignes |> Array.filter (fun c -> c[3] = "note")
let contenu = notes |> Array.groupBy (fun c -> mesureDe (t c)) |> Array.map (fun (m, ns) ->
                m, ns |> Array.map (fun c -> sprintf "%s:%.4f:%s" c[1] (t c - (match debut.TryGetValue m with | true, d -> d | _ -> 0.0)) c[4]) |> Array.sort |> String.concat " ") |> dict
let aigu = notes |> Array.groupBy (fun c -> mesureDe (t c)) |> Array.map (fun (m, ns) -> m, ns |> Array.map (fun c -> int c[4]) |> Array.max) |> dict
let indic = lignes |> Array.filter (fun c -> c[3] <> "note" && c[3] <> "measure" && c[3] <> "slur" && c[3] <> "tie" && c[3] <> "script" && c[3] <> "cresc" && c[3] <> "decresc")
            |> Array.groupBy (fun c -> mesureDe (t c)) |> dict
let vus = Collections.Generic.Dictionary<string, int>()
for _, m in mesures do
    let rep =
        match contenu.TryGetValue m with
        | true, k when vus.ContainsKey k -> sprintf "= %d" vus[k]
        | true, k -> vus[k] <- m; ""
        | _ -> "(silence)"
    let ind = match indic.TryGetValue m with
              | true, cs -> cs |> Array.map (fun c -> c[3] + " " + String.Join(" ", c[4..])) |> Array.distinct |> String.concat " | "
              | _ -> ""
    let h = match aigu.TryGetValue m with | true, p -> string p | _ -> ""
    printfn "%4d %-6s %3s  %s" m rep h ind
