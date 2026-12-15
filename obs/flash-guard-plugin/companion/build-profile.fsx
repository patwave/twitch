// Fabrique le profil Bitfocus Companion de Flash Guard (une page, quatre touches) en pilotant un Companion
// lancé sur ce poste, comme le ferait son interface web, puis enregistre l'export de la page.
//
//   dotnet fsi build-profile.fsx <fichier de sortie .companionconfig> [page]
//
// Attention : la page choisie (1 par défaut) est vidée. Lancer sur un Companion de test, pas sur celui du stream.
// Écrit pour Companion 5.1.4 et le module Generic OSC 3.0.0 (API tRPC interne de Companion, non garantie).

open System
open System.IO
open System.Net.Http
open System.Net.WebSockets
open System.Text
open System.Text.Json.Nodes
open System.Threading

let companion = "127.0.0.1:8000"
let moduleId = "generic-osc"
let moduleVersion = "3.0.0"
let label = "flash_guard"
let prefix = "/obs/flash"

// --- Client tRPC sur WebSocket ---------------------------------------------------------------------------

type Trpc(url: string) =
    let ws = new ClientWebSocket()
    do ws.ConnectAsync(Uri url, CancellationToken.None).Wait()
    let mutable next = 0
    let buf = Array.zeroCreate<byte> (1 <<< 20)

    member _.Send(json: string) =
        ws.SendAsync(ArraySegment(Encoding.UTF8.GetBytes json), WebSocketMessageType.Text, true, CancellationToken.None).Wait()

    member _.Receive() : JsonNode =
        use ms = new MemoryStream()
        let mutable fin = false
        while not fin do
            let r = ws.ReceiveAsync(ArraySegment buf, CancellationToken.None).Result
            ms.Write(buf, 0, r.Count)
            fin <- r.EndOfMessage
        JsonNode.Parse(ms.ToArray())

    /// meth : "query", "mutation" ou "subscription" (renvoie la première donnée non vide, puis arrête l'abonnement).
    member this.Call(meth: string, path: string, ?input: string) : JsonNode =
        next <- next + 1
        let id = next
        let p = JsonObject()
        p["path"] <- JsonValue.Create path
        input |> Option.iter (fun i -> p["input"] <- JsonNode.Parse i)
        let msg = JsonObject()
        msg["id"] <- JsonValue.Create id
        msg["method"] <- JsonValue.Create meth
        msg["params"] <- p
        this.Send(msg.ToJsonString())
        let rec loop () =
            let m = this.Receive()
            let mid = m["id"]
            if not (isNull mid) && mid.ToJsonString() = string id then
                if not (isNull m["error"]) then failwithf "%s: %s" path (m["error"].ToJsonString())
                let res = m["result"]
                let kind = if isNull res || isNull res["type"] then "data" else res["type"].GetValue<string>()
                if meth = "subscription" && (kind <> "data" || isNull res["data"]) then loop ()
                else
                    if meth = "subscription" then this.Send(sprintf """{"id":%d,"method":"subscription.stop"}""" id)
                    if isNull res then null else res["data"]
            else loop ()
        loop ()

let q (s: string) = JsonValue.Create(s).ToJsonString()
let ev (v: string) = sprintf """{"isExpression":false,"value":%s}""" v

// --- Arguments ------------------------------------------------------------------------------------------

let args = fsi.CommandLineArgs |> Array.skip 1
if args.Length < 1 then
    eprintfn "usage: dotnet fsi build-profile.fsx <output.companionconfig> [page]"
    exit 2
let output = Path.GetFullPath args[0]
let page = if args.Length > 1 then int args[1] else 1

let http = new HttpClient()
let exportFull () =
    JsonNode.Parse(http.GetStringAsync(sprintf "http://%s/int/export/full?format=json" companion).Result)

let c = new Trpc(sprintf "ws://%s/trpc" companion)

// --- Module et connexion ----------------------------------------------------------------------------------

c.Call("mutation", "instances.modulesManager.installStoreModule",
       sprintf """{"moduleType":"connection","moduleId":%s,"versionId":%s}""" (q moduleId) (q moduleVersion)) |> ignore

let existing =
    let full = exportFull ()
    full["instances"].AsObject()
    |> Seq.tryFind (fun kv -> kv.Value["moduleId"].GetValue<string>() = moduleId && kv.Value["label"].GetValue<string>() = label)
    |> Option.map (fun kv -> kv.Key)

let conn =
    match existing with
    | Some id -> id
    | None ->
        c.Call("mutation", "instances.connections.add",
               sprintf """{"module":{"type":%s},"label":%s,"versionId":%s}""" (q moduleId) (q label) (q moduleVersion))
            .GetValue<string>()

let err =
    c.Call("mutation", "instances.connections.setConfig",
           sprintf """{"connectionId":%s,"label":%s,"enabled":true,"config":{"host":"127.0.0.1","targetPort":9001,"protocol":"udp","listen":true,"feedbackPort":"9000"}}"""
               (q conn) (q label))
if not (isNull err) then failwithf "setConfig: %s" (err.ToJsonString())
printfn "connection %s (%s %s)" conn moduleId moduleVersion

// --- Touches ----------------------------------------------------------------------------------------------

let blue = 0x1E5AC8
let grey = 0x505050
let green = 0x00963C

type Key =
    { Column: int
      Text: string
      Action: string * (string * string) list   // définition, options (clé, valeur JSON)
      Feedback: string * int * int }            // chemin, valeur attendue, couleur de fond

let keys =
    [ { Column = 1; Text = "AUTO"; Action = "send_int", [ "path", q (prefix + "/mode"); "int", "0" ]; Feedback = prefix + "/mode", 0, blue }
      { Column = 2; Text = "ALWAYS"; Action = "send_int", [ "path", q (prefix + "/mode"); "int", "1" ]; Feedback = prefix + "/mode", 1, blue }
      { Column = 3; Text = "OFF"; Action = "send_int", [ "path", q (prefix + "/mode"); "int", "2" ]; Feedback = prefix + "/mode", 2, grey }
      { Column = 4; Text = "FILTERING"; Action = "send_blank", [ ("path", q (prefix + "/query")) ]; Feedback = prefix + "/active", 1, green } ]

c.Call("mutation", "pages.clearPage", sprintf """{"pageNumber":%d}""" page) |> ignore

let row = 0
for k in keys do
    let loc = sprintf """{"pageNumber":%d,"row":%d,"column":%d}""" page row k.Column
    c.Call("mutation", "controls.resetControls", sprintf """{"locations":[%s],"newType":"button-layered"}""" loc) |> ignore

let pageIds = c.Call("subscription", "pages.watch")
let pageId = pageIds["order"].[page - 1].GetValue<string>()
let controlAt (col: int) =
    let controls = pageIds["pages"].[pageId].["controls"]
    controls.[string row].[string col].GetValue<string>()

for k in keys do
    let ctl = controlAt k.Column
    c.Call("mutation", "controls.styles.updateOption",
           sprintf """{"controlId":%s,"elementId":"text0","key":"text","value":%s}""" (q ctl) (ev (q k.Text))) |> ignore

    let def, opts = k.Action
    let down = """{"stepId":"0","setId":"down"}"""
    let action =
        c.Call("mutation", "controls.entities.add",
               sprintf """{"controlId":%s,"entityLocation":%s,"ownerId":null,"connectionId":%s,"entityType":"action","entityDefinition":%s}"""
                   (q ctl) down (q conn) (q def)).GetValue<string>()
    for key, value in opts do
        c.Call("mutation", "controls.entities.setOption",
               sprintf """{"controlId":%s,"entityLocation":%s,"entityId":%s,"key":%s,"value":%s}""" (q ctl) down (q action) (q key) (ev value)) |> ignore

    let path, expected, color = k.Feedback
    let fb =
        c.Call("mutation", "controls.entities.add",
               sprintf """{"controlId":%s,"entityLocation":"feedbacks","ownerId":null,"connectionId":%s,"entityType":"feedback","entityDefinition":"osc_feedback_int"}"""
                   (q ctl) (q conn)).GetValue<string>()
    for key, value in [ "path", q path; "arguments", string expected; "comparison", q "equal" ] do
        c.Call("mutation", "controls.entities.setOption",
               sprintf """{"controlId":%s,"entityLocation":"feedbacks","entityId":%s,"key":%s,"value":%s}""" (q ctl) (q fb) (q key) (ev value)) |> ignore
    c.Call("mutation", "controls.entities.replaceStyleOverride",
           sprintf """{"controlId":%s,"entityLocation":"feedbacks","entityId":%s,"override":{"overrideId":"bg","elementId":"box0","elementProperty":"color","override":%s}}"""
               (q ctl) (q fb) (ev (string color))) |> ignore
    printfn "key %-9s %s" k.Text ctl

c.Call("mutation", "pages.setName", sprintf """{"pageNumber":%d,"name":"FLASH GUARD"}""" page) |> ignore

// --- Export -----------------------------------------------------------------------------------------------

let exported = http.GetStringAsync(sprintf "http://%s/int/export/page/%d?format=json" companion page).Result
File.WriteAllText(output, exported)
printfn "wrote %s" output
