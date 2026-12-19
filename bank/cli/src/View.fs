/// Vue de la partition pendant bank play : une page locale (http://127.0.0.1:9180) montre la partition
/// gravée du mouvement en cours, surligne la mesure jouée et y fait avancer un curseur.
///
/// La partition vient de score.fsx --svg : la source telle qu'elle produit le MIDI de la banque, chaque
/// note, silence et barre marqué de son numéro de mesure (data-bar), le même que Midi.position. La
/// gravure est gardée dans le dossier temporaire du système, par empreinte de ses entrées : elle n'est
/// refaite que si la partition ou l'outil change.
module View

open System
open System.IO
open System.Net
open System.Security.Cryptography
open System.Text

/// État lu par la page : mouvement, pages SVG, mesure et position dans la mesure (0 à 1).
type Etat =
    { Id: string; Titre: string; Dossier: string; Pages: string list; Mesure: int; Fraction: float; Pause: bool }

let mutable private etat = { Id = ""; Titre = ""; Dossier = ""; Pages = []; Mesure = -1; Fraction = 0.0; Pause = false }
let private verrou = obj ()
let mutable private dernierAppel = DateTime.MinValue

let private json (s: string) =
    "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\n", "\\n") + "\""

let private page = """<!DOCTYPE html>
<html lang="en"><head><meta charset="utf-8"><title>bank play · score</title>
<style>
  body { margin: 0; font-family: system-ui, sans-serif; background: #f4f1ea; color: #222; }
  header { position: sticky; top: 0; z-index: 2; background: #222; color: #eee; padding: 6px 14px;
           display: flex; gap: 18px; align-items: baseline; font-size: 15px; }
  header .bar { font-variant-numeric: tabular-nums; font-weight: 600; }
  header .paused { color: #f0b040; }
  #pages { position: relative; max-width: 1100px; margin: 0 auto; padding: 10px; }
  .page { background: #fff; margin: 0 0 14px; box-shadow: 0 1px 4px rgba(0,0,0,.2); }
  .page svg { display: block; width: 100%; height: auto; }
  #hl { position: absolute; background: rgba(255, 200, 40, .28); border-radius: 3px; pointer-events: none;
        transition: all .12s ease-out; display: none; }
  #cursor { position: absolute; width: 2px; background: rgba(200, 40, 20, .8); pointer-events: none; display: none; }
</style></head>
<body><header><span id="title">waiting for bank play…</span><span class="bar" id="bar"></span><span class="paused" id="paused"></span></header>
<div id="pages"><div id="hl"></div><div id="cursor"></div></div>
<script>
const VERSION = '@VERSION@';
const pagesDiv = document.getElementById('pages'), hl = document.getElementById('hl'), cur = document.getElementById('cursor');
let id = null, boxes = new Map(), last = null, shown = null;
async function load(s) {
  id = s.id; boxes.clear(); lines.clear(); systemTop = null; shown = null;
  document.getElementById('title').textContent = s.title;
  // gravure ratée (bank play l'écrit dans le terminal) : le dire ici plutôt qu'une page blanche
  if (!s.pages.length) document.getElementById('title').textContent = s.title + ' · no score: engraving failed (see the bank play terminal)';
  pagesDiv.querySelectorAll('.page').forEach(p => p.remove());
  for (const p of s.pages) {
    const div = document.createElement('div'); div.className = 'page';
    div.innerHTML = await (await fetch('/svg/' + encodeURIComponent(s.id) + '/' + encodeURIComponent(p))).text();
    const svg = div.querySelector('svg'); svg.removeAttribute('width'); svg.removeAttribute('height');
    pagesDiv.appendChild(div);
  }
}
// boîte d'une mesure, en coordonnées de #pages : ses notes et silences pour la hauteur, ses barres pour les bords
function rect(el) { const r = el.getBoundingClientRect(), o = pagesDiv.getBoundingClientRect();
  return { l: r.left - o.left, r: r.right - o.left, t: r.top - o.top, b: r.bottom - o.top }; }
// Boîtes des éléments dessinés : un groupe SVG vide (une barre invisible en fin de ligne…) rend une boîte nulle
// au coin de la page, qui étirait la ligne jusqu'en haut de la page (surlignage sur les lignes du dessus).
function rects(els) { return [...els].map(rect).filter(c => c.r > c.l || c.b > c.t); }
// Ligne d'une mesure (data-line, posé par LilyPond) : celle de ses notes, sinon celle de sa barre de fin (la
// barre de début d'une mesure en tête de ligne est à la fin de la ligne précédente).
function lineOf(n) {
  const e = pagesDiv.querySelector(`[data-bar="${n}"][data-kind="note"]`) || pagesDiv.querySelector(`[data-bar="${n + 1}"][data-kind="bar"]`);
  return e ? e.dataset.line : null;
}
// Hauteur d'une ligne : tous ses éléments (toutes les portées, même celles qui se taisent dans la mesure).
const lines = new Map();
function lineBox(L) {
  if (lines.has(L)) return lines.get(L);
  const r = rects(pagesDiv.querySelectorAll(`[data-line="${L}"]`));
  const res = { t: Math.min(...r.map(c => c.t)), b: Math.max(...r.map(c => c.b)) };
  lines.set(L, res); return res;
}
function box(n) {
  if (boxes.has(n)) return boxes.get(n);
  const L = lineOf(n);
  if (L === null) { boxes.set(n, null); return null; }
  const sur = sel => rects([...pagesDiv.querySelectorAll(sel)].filter(e => e.dataset.line === L));
  const notes = sur(`[data-bar="${n}"][data-kind="note"]`);
  const starts = sur(`[data-bar="${n}"][data-kind="bar"]`), ends = sur(`[data-bar="${n + 1}"][data-kind="bar"]`);
  const lb = lineBox(L);
  let l = starts.length ? Math.max(...starts.map(c => c.r)) : (notes.length ? Math.min(...notes.map(c => c.l)) - 6 : null);
  let r = ends.length ? Math.min(...ends.map(c => c.l)) : (notes.length ? Math.max(...notes.map(c => c.r)) + 6 : null);
  // barres à l'envers (cadence finale : \cadenzaOn n'avance pas le compteur de LilyPond) : l'étendue des notes
  if (l !== null && r !== null && r <= l && notes.length) { l = Math.min(...notes.map(c => c.l)) - 6; r = Math.max(...notes.map(c => c.r)) + 6; }
  const res = (l === null || r === null) ? null : { l, r, t: lb.t - 6, b: lb.b + 6, line: L };
  boxes.set(n, res); return res;
}
function show(s) {
  document.getElementById('bar').textContent = s.bar >= 0 ? 'bar ' + s.bar : '';
  document.getElementById('paused').textContent = s.paused ? 'paused' : '';
  // une mesure sans boîte (fin d'une cadence) : on garde la dernière surlignée
  const b = s.bar >= 0 ? (box(s.bar) || shown) : null;
  if (!b) { hl.style.display = cur.style.display = 'none'; return; }
  shown = b;
  Object.assign(hl.style, { display: 'block', left: b.l + 'px', top: b.t + 'px', width: (b.r - b.l) + 'px', height: (b.b - b.t) + 'px' });
  Object.assign(cur.style, { display: 'block', left: (b.l + s.fraction * (b.r - b.l)) + 'px', top: b.t + 'px', height: (b.b - b.t) + 'px' });
  if (s.bar !== last) { last = s.bar; follow(s.bar, b); }
}
// Défilement en avance. Dans une ligne : la ligne jouée en haut de l'écran. À sa dernière mesure : on
// descend déjà, pour montrer la ligne suivante en entier, sans perdre la mesure jouée de vue (sur un écran
// qui ne tient qu'une ligne, attendre la ligne suivante pour descendre, c'est une mesure trop tard).
let systemTop = null;
function follow(n, b) {
  const header = document.querySelector('header').offsetHeight;
  const origine = pagesDiv.getBoundingClientRect().top + scrollY;     // haut de #pages, dans le document
  let target = origine + b.t - header - 40;                           // la ligne jouée en haut
  const next = box(n + 1);
  if (next && next.line !== b.line) {                                // dernière mesure de la ligne
    const montrerSuivante = origine + next.b + 20 - innerHeight;      // la ligne suivante en bas de l'écran
    const garderMesure = origine + b.t - header - 10;                 // la mesure jouée encore visible
    target = Math.max(target, Math.min(montrerSuivante, garderMesure));
  }
  if (systemTop !== null && Math.abs(target - systemTop) < 20) return;
  systemTop = target;
  scrollTo({ top: target, behavior: 'smooth' });
}
async function poll() {
  try {
    const s = await (await fetch('/state')).json();
    if (s.version !== VERSION) { location.reload(); return; }
    if (s.id && s.id !== id) {
      await load(s); ajuster();
      // contrôle : ?boxes écrit la boîte de chaque mesure dans le DOM (n:gauche,haut,largeur,hauteur)
      if (location.search.includes('boxes')) {
        const l = []; for (let n = 0; n <= 400; n++) { const b = box(n); if (b) l.push(n + ':' + [b.l, b.t, b.r - b.l, b.b - b.t].map(Math.round).join(',')); }
        document.body.dataset.boxes = l.join(' ');
      }
    }
    show(s);
  } catch (e) {}
  setTimeout(poll, 80);
}
// Échelle : la partition est réduite pour que deux lignes tiennent à l'écran (la jouée et la suivante) ;
// sinon on ne peut pas lire en avance. Hauteur d'une ligne : la médiane des mesures 2 à 30.
const largeurMax = 1100;
function ajuster() {
  pagesDiv.style.maxWidth = largeurMax + 'px'; boxes.clear(); lines.clear();
  const h = []; for (let n = 2; n <= 30; n++) { const b = box(n); if (b) h.push(b.b - b.t); }
  boxes.clear(); lines.clear(); systemTop = null;
  if (!h.length) return;
  h.sort((a, b) => a - b);
  const ligne = h[Math.floor(h.length / 2)];
  const header = document.querySelector('header').offsetHeight;
  const echelle = Math.max(0.4, Math.min(1, (innerHeight - header - 60) / (2 * ligne)));
  pagesDiv.style.maxWidth = Math.round(largeurMax * echelle) + 'px';
  boxes.clear(); lines.clear();
}
let attente = null;
addEventListener('resize', () => { clearTimeout(attente); attente = setTimeout(() => { ajuster(); last = null; }, 200); });
poll();
</script></body></html>
"""

/// Version de la page : son empreinte. Une page ouverte qui en voit une autre dans /state se recharge.
let private version =
    use sha = SHA256.Create()
    Convert.ToHexString(sha.ComputeHash(Encoding.UTF8.GetBytes page)).Substring(0, 12)

let private repondre (ctx: HttpListenerContext) (code: int) (typ: string) (corps: byte[]) =
    ctx.Response.StatusCode <- code
    ctx.Response.ContentType <- typ
    ctx.Response.Headers["Cache-Control"] <- "no-store"
    ctx.Response.OutputStream.Write(corps, 0, corps.Length)
    ctx.Response.Close()

let private servir (ctx: HttpListenerContext) =
    let chemin = ctx.Request.Url.AbsolutePath
    if chemin = "/" then repondre ctx 200 "text/html; charset=utf-8" (Encoding.UTF8.GetBytes(page.Replace("@VERSION@", version)))
    elif chemin = "/state" then
        dernierAppel <- DateTime.Now
        let e = lock verrou (fun () -> etat)
        let pages = String.Join(",", e.Pages |> List.map json)
        let s = sprintf "{\"version\":%s,\"id\":%s,\"title\":%s,\"pages\":[%s],\"bar\":%d,\"fraction\":%s,\"paused\":%b}"
                    (json version) (json e.Id) (json e.Titre) pages e.Mesure (e.Fraction.ToString("0.000", Globalization.CultureInfo.InvariantCulture)) e.Pause
        repondre ctx 200 "application/json" (Encoding.UTF8.GetBytes s)
    elif chemin.StartsWith "/svg/" then
        let e = lock verrou (fun () -> etat)
        let morceaux = chemin.Substring(5).Split('/') |> Array.map Uri.UnescapeDataString
        // seulement une page du mouvement en cours, par son nom : rien d'autre du disque n'est servi
        match morceaux with
        | [| i; p |] when i = e.Id && List.contains p e.Pages ->
            repondre ctx 200 "image/svg+xml" (File.ReadAllBytes(Path.Combine(e.Dossier, p)))
        | _ -> repondre ctx 404 "text/plain" (Encoding.UTF8.GetBytes "not found")
    else repondre ctx 404 "text/plain" (Encoding.UTF8.GetBytes "not found")

/// Démarre le serveur (local seulement) et ouvre la page si aucune n'est déjà ouverte.
let demarrer (ouvrir: bool) (port: int) =
    let l = new HttpListener()
    l.Prefixes.Add(sprintf "http://127.0.0.1:%d/" port)
    try
        l.Start()
        let t = Threading.Thread((fun () ->
                    while l.IsListening do
                        try servir (l.GetContext()) with _ -> ()), IsBackground = true)
        t.Start()
        // une page déjà ouverte (bank play précédent) interroge /state toutes les 80 ms
        Threading.Thread.Sleep 600
        if ouvrir && (DateTime.Now - dernierAppel).TotalSeconds > 1.0 then
            Diagnostics.Process.Start("open", sprintf "http://127.0.0.1:%d/" port) |> ignore
        printfn "score view: http://127.0.0.1:%d/" port
        true
    with e ->
        eprintfn "score view unavailable (port %d): %s" port e.Message
        false

/// Empreinte des entrées de la gravure : source, corrections, score.patch, build.json, outils.
let private empreinte (oeuvre: string) (outils: string list) =
    use sha = SHA256.Create()
    let fichiers =
        [ yield! Directory.GetFiles(Path.Combine(oeuvre, "source")) |> Array.sort
          for f in [ "corrections.patch"; "score.patch"; "build.json" ] do
              let c = Path.Combine(oeuvre, f)
              if File.Exists c then yield c
          yield! outils ]
    let tout = fichiers |> List.collect (fun f -> List.ofArray (Encoding.UTF8.GetBytes(Path.GetFileName f)) @ List.ofArray (File.ReadAllBytes f))
    Convert.ToHexString(sha.ComputeHash(Array.ofList tout)).Substring(0, 12).ToLowerInvariant()

/// Pages SVG d'un mouvement (son MIDI de partition), gravées par score.fsx si elles ne sont pas en cache.
let preparer (scoreFsx: string) (outils: string list) (partition: string) =
    let oeuvre = Path.GetDirectoryName partition
    let nom = Path.GetFileNameWithoutExtension partition
    let dossier = Path.Combine(Path.GetTempPath(), "bank-score", "svg", nom + "-" + empreinte oeuvre (scoreFsx :: outils))
    let pagesDe () =
        if Directory.Exists dossier then
            Directory.GetFiles(dossier, "*.svg") |> Array.map Path.GetFileName
            // nom-1.svg, nom-2.svg … nom-10.svg : dans l'ordre des numéros
            |> Array.sortBy (fun p -> let s = Path.GetFileNameWithoutExtension p in match Int32.TryParse(s.Substring(s.LastIndexOf '-' + 1)) with | true, n -> n | _ -> 0)
            |> List.ofArray
        else []
    if (pagesDe ()).IsEmpty then
        printfn "engraving the score for the view (once per version of the score)…"
        let psi = Diagnostics.ProcessStartInfo("dotnet", RedirectStandardOutput = true, RedirectStandardError = true)
        for a in [ "fsi"; scoreFsx; oeuvre; Path.GetFileName partition; "--svg"; dossier ] do psi.ArgumentList.Add a
        use p = Diagnostics.Process.Start psi
        let sortie = p.StandardOutput.ReadToEndAsync()
        let erreurs = p.StandardError.ReadToEndAsync()
        p.WaitForExit()
        if p.ExitCode <> 0 then
            eprintfn "score view: engraving failed\n%s%s" sortie.Result erreurs.Result
    dossier, pagesDe ()

/// Le mouvement affiché.
let afficher (id: string) (titre: string) (dossier: string) (pages: string list) =
    lock verrou (fun () -> etat <- { etat with Id = id; Titre = titre; Dossier = dossier; Pages = pages; Mesure = -1; Fraction = 0.0; Pause = false })

/// La mesure jouée et la position dans la mesure.
let position (mesure: int) (fraction: float) (pause: bool) =
    lock verrou (fun () -> etat <- { etat with Mesure = mesure; Fraction = fraction; Pause = pause })
