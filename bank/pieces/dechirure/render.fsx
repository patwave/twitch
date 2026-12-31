// Calcule le clip avec cave.html (carte graphique, dans un Chrome sans fenêtre), et l'écrit sans perte.
//   dotnet fsi --optimize+ render.fsx <sortie.mkv> <LxH> <images/s> <début> <fin> <prises par image> [finesse, 2 par défaut : plus grand = plus lisse]
#load "Score.fs" "Scene.fs" "Story.fs"
open System
open System.Diagnostics
open System.IO
open System.Net
let a = fsi.CommandLineArgs
let out, size, fps, from, until, shots = a[1], a[2].Split 'x', float a[3], float a[4], float a[5], int a[6]
let coarse = if a.Length > 7 then float a[7] else 2.0
let inv (x: float) = x.ToString("R", Globalization.CultureInfo.InvariantCulture)
let first, count = int (from * fps), int (until * fps) - int (from * fps)
let vector (x, y, z) = sprintf "[%s,%s,%s]" (inv x) (inv y) (inv z)
let shot t =
    match Story.at t with
    | None -> "null"
    | Some s -> sprintf """{"eye":%s,"look":%s,"oursAt":%s,"theirsAt":%s,"power":%s,"ours":%s,"theirs":%s,"fov":%s,"ambient":%s}""" (vector s.Eye) (vector s.Look) (vector s.OursAt) (vector Scene.theirLamp) (inv s.Power) (inv s.Ours) (inv s.Theirs) (inv s.Fov) (inv s.Ambient)
/// Les prises d'une image s'étalent sur la moitié de sa durée, comme l'obturateur d'une caméra.
let shotsOf i = [ for k in 0 .. shots - 1 -> shot ((float (first + i) + 0.5 * float k / float shots) / fps) ] |> String.concat "," |> sprintf "[%s]"

let socket = new Sockets.TcpListener(IPAddress.Loopback, 0)
socket.Start()
let port = (socket.LocalEndpoint :?> IPEndPoint).Port
socket.Stop()
let http = new HttpListener()
http.Prefixes.Add(sprintf "http://127.0.0.1:%d/" port)
http.Start()
let ffmpeg = Process.Start(ProcessStartInfo("ffmpeg", [ "-v"; "error"; "-y"; "-f"; "rawvideo"; "-pix_fmt"; "rgba"; "-s"; a[2]; "-r"; a[3]; "-i"; "-"; "-vf"; "vflip"; "-c:v"; "ffv1"; "-pix_fmt"; "bgr0"; out ], RedirectStandardInput = true))
let profile = Path.Combine(Path.GetTempPath(), "cave-" + string port)
let chrome = Process.Start(ProcessStartInfo("/Applications/Google Chrome.app/Contents/MacOS/Google Chrome", [ "--headless=new"; "--use-angle=metal"; "--no-first-run"; "--disable-background-networking"; "--user-data-dir=" + profile; sprintf "http://127.0.0.1:%d/" port ], RedirectStandardError = true))
chrome.ErrorDataReceived.Add ignore
chrome.BeginErrorReadLine()
let clock = Stopwatch.StartNew()
let mutable running, seen = true, 0
try
    while running do
        let c = http.GetContext()
        let reply (kind: string) (text: string) =
            let b = Text.Encoding.UTF8.GetBytes text
            c.Response.ContentType <- kind
            c.Response.OutputStream.Write(b, 0, b.Length)
        match c.Request.Url.AbsolutePath with
        | "/" -> reply "text/html" (File.ReadAllText(Path.Combine(__SOURCE_DIRECTORY__, "cave.html")))
        | "/job" -> reply "application/json" (sprintf """{"width":%s,"height":%s,"count":%d,"coarse":%s}""" size[0] size[1] count (inv coarse))
        | "/shots" -> reply "application/json" (shotsOf (int (c.Request.Url.Query.TrimStart '?')))
        | "/image" ->
            c.Request.InputStream.CopyTo ffmpeg.StandardInput.BaseStream
            seen <- seen + 1
            if seen = 1 then clock.Restart()
            if seen % 100 = 0 then printfn "%d / %d, %.2f s each" seen count (clock.Elapsed.TotalSeconds / float (seen - 1))
        | "/log" -> (use r = new StreamReader(c.Request.InputStream) in eprintfn "page: %s" (r.ReadToEnd())); running <- false
        | "/done" -> running <- false
        | _ -> c.Response.StatusCode <- 404
        c.Response.Close()
finally
    ffmpeg.StandardInput.Close()
    ffmpeg.WaitForExit()
    chrome.Kill true
    chrome.WaitForExit()
    try Directory.Delete(profile, true) with _ -> ()
printfn "%d images, %.3f s each" seen (clock.Elapsed.TotalSeconds / float (max 1 (seen - 1)))
