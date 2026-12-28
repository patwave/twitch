/// Images de la présentation préparées d'avance, pour un serveur sans navigateur (relay/) : une image par ligne de
/// partition, le bandeau du bas par passage, « À suivre » par morceau, et layout.json qui donne la place de chaque mesure.
/// Aucun temps dans layout.json : celui qui affiche suit la mesure et la fraction publiées par le serveur de musique, donc le tempo aussi.
///
/// Les images sont celles des vraies pages (bank/cli/src/View.fs en ?bare, osc/wwwroot/stage.html), ouvertes dans un Chrome sans
/// fenêtre et pilotées par son protocole de mise au point : ce sont leurs fonctions qui placent tout, rien n'est recopié ici.
/// Le serveur de musique doit tourner (il sert les deux pages) et la partition être gravée.
///
///   dotnet fsi scoreframes.fsx <output folder> <movement.mid …|all> [--sides] [--part N/TOTAL] [--themes dark] [--music URL] [--score URL] [--width 1280] [--height 720]
///   --sides : prépare aussi les images « À suivre », communes à tous les morceaux
///   --part 1/2 : seulement une moitié de la liste, pour lancer deux préparations côte à côte
///   --themes : fond noir seul par défaut ; le clair ne pèse pas moins, et le relais montre le noir quand un thème manque
/// Les images sont réduites à 16 couleurs (magick, ImageMagick) : 3,5 fois plus légères, sans différence visible sur une partition.
open System
open System.Collections.Generic
open System.Diagnostics
open System.IO
open System.Net.Http
open System.Net.WebSockets
open System.Text
open System.Text.Json
open System.Text.Json.Nodes

let args = fsi.CommandLineArgs |> Array.skip 1 |> List.ofArray
let rec option name fallback = function
    | n :: v :: _ when n = name -> v
    | _ :: rest -> option name fallback rest
    | [] -> fallback
let positional =
    let rec go = function
        | "--sides" :: rest -> go rest
        | n :: _ :: rest when (n: string).StartsWith "--" -> go rest
        | v :: rest -> v :: go rest
        | [] -> []
    go args
let output, movements =
    match positional with
    | o :: (_ :: _ as m) -> Path.GetFullPath o, m |> List.map Path.GetFileName
    | [ o ] when List.contains "--sides" args -> Path.GetFullPath o, []
    | _ -> eprintfn "usage: dotnet fsi scoreframes.fsx <output folder> <movement.mid …|all> [--sides] [--part N/TOTAL] [--themes dark,light] [--music URL] [--score URL] [--width N] [--height N]"; exit 2
let music = option "--music" "http://127.0.0.1:3000" args
let score = option "--score" "http://127.0.0.1:9180" args
let width, height = int (option "--width" "1280" args), int (option "--height" "720" args)

let http = new HttpClient()
let getJson (url: string) = JsonNode.Parse(http.GetStringAsync(url).Result)

// ── Chrome ──────────────────────────────────────────────────────────────────

let chromePath =
    [ Environment.GetEnvironmentVariable "CHROME"; "/Applications/Google Chrome.app/Contents/MacOS/Google Chrome"; "/usr/bin/google-chrome"; "/usr/bin/chromium" ]
    |> List.tryFind (fun p -> not (String.IsNullOrEmpty p) && File.Exists p)
    |> Option.defaultWith (fun () -> eprintfn "Chrome not found: set CHROME to its path"; exit 1)
let profile = Path.Combine(Path.GetTempPath(), "scoreframes-" + Guid.NewGuid().ToString "N")
Directory.CreateDirectory profile |> ignore
let chrome =
    let psi = ProcessStartInfo(chromePath, RedirectStandardError = true, RedirectStandardOutput = true)
    for a in [ "--headless=new"; "--remote-debugging-port=0"; "--user-data-dir=" + profile; "--no-first-run"; "--hide-scrollbars"; "about:blank" ] do
        psi.ArgumentList.Add a
    let p = Process.Start psi
    p.ErrorDataReceived.Add ignore; p.OutputDataReceived.Add ignore
    p.BeginErrorReadLine(); p.BeginOutputReadLine()
    p
/// Port choisi par Chrome, qu'il écrit dans son profil une fois prêt.
let port =
    let file = Path.Combine(profile, "DevToolsActivePort")
    let limit = DateTime.Now.AddSeconds 20.0
    let rec wait () =
        let lines = try File.ReadAllLines file with _ -> [||]
        if lines.Length > 0 then lines[0]
        elif DateTime.Now > limit then failwith "Chrome did not start"
        else Threading.Thread.Sleep 50; wait ()
    wait ()

/// Un onglet : `call` envoie une commande et attend sa réponse.
type Tab(url: string) =
    let socket = new ClientWebSocket()
    let mutable id = ""
    let mutable next = 0
    let buffer = Array.zeroCreate<byte> (1 <<< 16)
    do
        use answer = http.Send(new HttpRequestMessage(HttpMethod.Put, sprintf "http://127.0.0.1:%s/json/new?about:blank" port))
        let info = JsonNode.Parse(answer.Content.ReadAsStringAsync().Result)
        id <- string info["id"]
        socket.ConnectAsync(Uri(string info["webSocketDebuggerUrl"]), Threading.CancellationToken.None).Wait()
    member _.Call(command: string, parameters: (string * JsonNode) list) : JsonNode =
        next <- next + 1
        let body = JsonObject()
        body["id"] <- JsonValue.Create next
        body["method"] <- JsonValue.Create command
        let p = JsonObject()
        for name, value in parameters do p[name] <- value
        body["params"] <- p
        socket.SendAsync(ArraySegment(Encoding.UTF8.GetBytes(body.ToJsonString())), WebSocketMessageType.Text, true, Threading.CancellationToken.None).Wait()
        let rec receive () =
            use whole = new MemoryStream()
            let rec part () =
                let r = socket.ReceiveAsync(ArraySegment buffer, Threading.CancellationToken.None).Result
                whole.Write(buffer, 0, r.Count)
                if not r.EndOfMessage then part ()
            part ()
            let m = JsonNode.Parse(ReadOnlySpan(whole.ToArray()))
            if isNull m["id"] || m["id"].GetValue<int>() <> next then receive ()       // un événement, pas la réponse
            elif not (isNull m["error"]) then failwithf "%s: %s" command (m["error"].ToJsonString())
            else m["result"]
        receive ()
    member _.Close() =
        socket.Dispose()
        http.GetStringAsync(sprintf "http://127.0.0.1:%s/json/close/%s" port id).Wait()
    /// Évalue du JavaScript dans la page et rend sa valeur.
    member t.Eval(code: string) : JsonNode =
        let r = t.Call("Runtime.evaluate", [ "expression", JsonValue.Create code; "returnByValue", JsonValue.Create true; "awaitPromise", JsonValue.Create true ])
        if not (isNull r["exceptionDetails"]) then failwithf "page error: %s" (r["exceptionDetails"].ToJsonString())
        r["result"]["value"]
    member t.Open(w: int, h: int) =
        t.Call("Emulation.setDeviceMetricsOverride", [ "width", JsonValue.Create w; "height", JsonValue.Create h; "deviceScaleFactor", JsonValue.Create 1; "mobile", JsonValue.Create false ]) |> ignore
        t.Call("Page.enable", []) |> ignore
        // ni flux d'événements (la présentation montrerait ce qui joue en ce moment), ni transitions (l'image serait prise au milieu)
        t.Call("Page.addScriptToEvaluateOnNewDocument", [ "source", JsonValue.Create "window.EventSource = class { addEventListener() {} close() {} };" ]) |> ignore
        t.Call("Page.navigate", [ "url", JsonValue.Create url ]) |> ignore
    member t.WaitFor(condition: string) =
        let limit = DateTime.Now.AddSeconds 120.0
        let ready () = try (let v = t.Eval condition in not (isNull v) && v.GetValue<bool>()) with _ -> false
        while not (ready ()) do
            if DateTime.Now > limit then failwithf "page not ready: %s" condition
            Threading.Thread.Sleep 100
        t.Eval "document.head.append(Object.assign(document.createElement('style'), { textContent: '* { transition: none !important; }' })); true" |> ignore
    /// Capture un rectangle de la fenêtre (x, y, largeur, hauteur).
    member t.Capture(x: int, y: int, w: int, h: int, file: string) =
        t.Call("Page.bringToFront", []) |> ignore       // un onglet en arrière-plan ne dessine pas
        // deux images rendues : la page a fini de dessiner ce qu'on vient de lui demander
        t.Eval "new Promise(r => requestAnimationFrame(() => requestAnimationFrame(() => r(true))))" |> ignore
        let top = t.Eval("scrollY").GetValue<float>()
        let clip = JsonObject()
        for name, value in [ "x", float x; "y", float y + top; "width", float w; "height", float h; "scale", 1.0 ] do clip[name] <- JsonValue.Create value
        let r = t.Call("Page.captureScreenshot", [ "format", JsonValue.Create "png"; "clip", clip ])
        Directory.CreateDirectory(Path.GetDirectoryName(file: string)) |> ignore
        File.WriteAllBytes(file, Convert.FromBase64String(string r["data"]))

let text (s: string) = JsonSerializer.Serialize s
/// "rgba(r, g, b, a)" → [r; g; b; a]
let colour (css: string) =
    let n = css.Substring(css.IndexOf '(' + 1).TrimEnd(')').Split([| ','; ' '; '/' |], StringSplitOptions.RemoveEmptyEntries) |> Array.map (fun v -> Double.Parse(v, Globalization.CultureInfo.InvariantCulture))
    JsonArray([| for v in (if n.Length = 3 then Array.append n [| 1.0 |] else n) -> JsonValue.Create v :> JsonNode |])

let themes = (option "--themes" "dark" args).Split ',' |> List.ofArray

/// Réduit à 16 couleurs toutes les images d'un dossier.
let lighten (folder: string) =
    let psi = ProcessStartInfo("magick")
    for a in [ "mogrify"; "-dither"; "None"; "-colors"; "16"; "-define"; "png:compression-level=9"; Path.Combine(folder, "*.png") ] do psi.ArgumentList.Add a
    use p = Process.Start psi
    p.WaitForExit()
    if p.ExitCode <> 0 then failwithf "magick failed on %s" folder

// ── les pages ───────────────────────────────────────────────────────────────

/// Place de chaque mesure, dite par la page elle-même (systems, cadre, box, split). Une vue = ce que montre l'écran quand une ligne
/// est jouée. Mesure ordinaire : le curseur va d'un bord à l'autre ; mesure étalée sur plusieurs lignes : ses notes, avec leur moment.
let geometry = """(() => {
  const round = v => Math.round(v * 100) / 100, views = [], of = new Map();
  systems.forEach((s, i) => {
    cadre(i, true);
    const o = pagesDiv.getBoundingClientRect();
    let v = views.findIndex(w => Math.abs(w.top - o.top) < 1);
    if (v < 0) { v = views.length; views.push({ system: i, top: o.top, left: o.left }); }
    of.set(s.line, v);
  });
  const last = Math.max(...[...pagesDiv.querySelectorAll('[data-bar]')].map(e => +e.dataset.bar)), bars = {};
  const place = (b, more) => { const v = of.get(b.line), w = views[v]; return { view: v, l: round(b.l + w.left), r: round(b.r + w.left), t: round(b.t + w.top), b: round(b.b + w.top), ...more(w) }; };
  for (let n = 0; n <= last; n++) {
    const p = split(n);
    if (p) {
      const at = t => (t - p.from) / (p.end - p.from);
      bars[n] = p.rows.filter(r => of.has(r.line)).map((r, i, l) => place(r, w => ({ from: at(r.from),
        path: [...r.notes.map(c => [at(c.at), round(c.x + w.left)]), [i + 1 < l.length ? at(l[i + 1].from) : 1, round(r.r + w.left)]] })));
    } else {
      const b = box(n);
      if (b && of.has(b.line)) bars[n] = [place(b, w => ({ from: 0, path: [[0, round(b.l + w.left)], [1, round(b.r + w.left)]] }))];
    }
  }
  const css = (id, name) => getComputedStyle(document.getElementById(id))[name];
  return { views: views.map(v => v.system), tall: systems.filter(s => s.bottom - s.top > innerHeight - 2 * margin).length,
           bars, highlight: css('hl', 'backgroundColor'), cursor: css('cursor', 'backgroundColor') };
})()"""

let stage theme =
    let t = Tab(sprintf "%s/stage.html?theme=%s" music theme)
    t.Open(width, height)
    t.WaitFor "typeof renderNow === 'function' && document.fonts.status === 'loaded'"
    // le bandeau ne suit plus rien, et ses textes changent sans fondu
    t.Eval "score = loadNext = () => {}; swap = (box, fill) => fill(); $('score').src = 'about:blank'; true" |> ignore
    t

let pieces = (getJson (score + "/pieces")).AsArray() |> List.ofSeq

/// Prépare un morceau ; `band` : la présentation, un onglet par thème, gardé d'un morceau à l'autre.
let prepare (bands: (string * Tab) list) (piece: JsonNode) =
    let clock = Stopwatch.StartNew()
    let movement = string piece["file"]
    let folder = Path.Combine(output, Path.GetFileNameWithoutExtension movement)
    if Directory.Exists folder then Directory.Delete(folder, true)
    let answer = getJson (sprintf "%s/api/music/passages?movement=%s" music (Uri.EscapeDataString movement))
    let passages = answer["passages"].AsArray()
    // bord du bandeau et de ses deux colonnes, au pixel pair (l'image du flux a la couleur en demi-définition)
    let even v = int v / 2 * 2
    let first = snd bands.Head
    let bandTop = even (first.Eval("document.querySelector('footer').getBoundingClientRect().top").GetValue<float>())
    let sideLeft = even (first.Eval("document.getElementById('side').getBoundingClientRect().left - 8").GetValue<float>())
    let lineTop = first.Eval("document.getElementById('line').getBoundingClientRect().top").GetValue<float>()

    let layout = JsonObject()
    layout["width"] <- JsonValue.Create width
    layout["height"] <- JsonValue.Create height
    layout["band_top"] <- JsonValue.Create bandTop
    layout["side_left"] <- JsonValue.Create sideLeft
    layout["line_top"] <- JsonValue.Create lineTop
    layout["passages"] <- JsonArray([| for p in passages -> JsonNode.Parse(sprintf "[%d,%d]" (p["first"].GetValue<int>()) (p["last"].GetValue<int>())) |])
    let colours = JsonObject()
    let mutable tall = 0

    for theme, band in bands do
        let page = Tab(sprintf "%s/?bare&theme=%s&read=%s" score theme (Uri.EscapeDataString movement))
        page.Open(width, bandTop)
        page.WaitFor "systems.length > 0 && document.fonts.status === 'loaded'"
        // la page ne suit plus le serveur : ni curseur, ni changement de morceau demandé par le dock
        page.Eval "poll = show = () => {}; hl.style.display = cur.style.display = 'none'; true" |> ignore
        page.Eval "ajuster(); true" |> ignore
        let g = page.Eval geometry
        let views = g["views"].AsArray() |> Seq.map (fun v -> v.GetValue<int>()) |> List.ofSeq
        views |> List.iteri (fun k system ->
            page.Eval(sprintf "cadre(%d, true); true" system) |> ignore
            page.Capture(0, 0, width, bandTop, Path.Combine(folder, theme, sprintf "view-%03d.png" k)))
        layout["views"] <- JsonValue.Create views.Length
        layout["bars"] <- g["bars"].DeepClone()
        tall <- g["tall"].GetValue<int>()
        let c = JsonObject()
        c["highlight"] <- colour (string g["highlight"])
        c["cursor"] <- colour (string g["cursor"])
        colours[theme] <- c
        page.Close()

        // le bandeau d'avant le premier passage nommé, puis un par passage
        let intents = "" :: [ for p in passages -> string p["intent"] ]
        intents |> List.iteri (fun k intent ->
            band.Eval(sprintf "passages = [{ rank: 1, intent: %s }]; state = { playing: true, passage: 1, title: %s, composer: %s, signature: '', arrangement: 0, paused: false }; renderNow(); true"
                        (text intent) (text (string piece["title"])) (text (string piece["composer"]))) |> ignore
            band.Capture(0, bandTop, sideLeft, height - bandTop, Path.Combine(folder, theme, sprintf "band-%02d.png" k)))
        lighten (Path.Combine(folder, theme))
    layout["colours"] <- colours
    // écrit en dernier : un dossier sans layout.json n'est pas fini
    File.WriteAllText(Path.Combine(folder, "layout.json"), layout.ToJsonString())
    let size = Directory.GetFiles(folder, "*", SearchOption.AllDirectories) |> Array.sumBy (fun f -> FileInfo(f).Length)
    printfn "%s: %d views, %d bars, %d passages, %.1f MB, in %.0f s%s" movement (layout["views"].GetValue<int>()) (layout["bars"].AsObject().Count) passages.Count (float size / 1e6) clock.Elapsed.TotalSeconds
        (if tall > 0 then sprintf " (%d lines taller than the screen, cut at the bottom)" tall else "")

/// Colonne de droite, sans rien du chat : ce qui vient, puis l'invitation à choisir. Une image par morceau.
let prepareSides (bands: (string * Tab) list) =
    let titles = "" :: [ for p in pieces -> string p["title"] ]
    for theme, band in bands do
        let top = int (band.Eval("document.querySelector('footer').getBoundingClientRect().top").GetValue<float>()) / 2 * 2
        let left = int (band.Eval("document.getElementById('side').getBoundingClientRect().left - 8").GetValue<float>()) / 2 * 2
        titles |> List.iteri (fun k title ->
            band.Eval(sprintf "$('next').replaceChildren(el('li', %s, 'one')); $('wordsHead').textContent = 'Pour choisir'; $('words').classList.add('invite'); $('words').textContent = 'Un titre ou une humeur dans le chat, et la musique suit.'; true"
                        (text (if title = "" then "Au gré du chat" else title))) |> ignore
            band.Capture(left, top, width - left, height - top, Path.Combine(output, "sides", theme, sprintf "%03d.png" k)))
        lighten (Path.Combine(output, "sides", theme))
    File.WriteAllText(Path.Combine(output, "sides", "sides.json"), JsonSerializer.Serialize titles)

let mutable failures = 0
try
    let bands = themes |> List.map (fun t -> t, stage t)
    if List.contains "--sides" args then prepareSides bands
    let chosen =
        if movements = [ "all" ] then pieces
        else movements |> List.map (fun m -> pieces |> List.tryFind (fun p -> string p["file"] = m) |> Option.defaultWith (fun () -> failwithf "%s is not in the bank" m))
    let part, parts = match (option "--part" "1/1" args).Split '/' with | [| a; b |] -> int a, int b | _ -> failwith "--part expects N/TOTAL"
    for i, piece in List.indexed chosen do
        if i % parts = part - 1 then
            try prepare bands piece
            with e -> failures <- failures + 1; eprintfn "%s: %s" (string piece["file"]) e.Message
finally
    (try chrome.Kill true; chrome.WaitForExit 5000 |> ignore with _ -> ())
    (try Directory.Delete(profile, true) with _ -> ())
if failures > 0 then exit 1
