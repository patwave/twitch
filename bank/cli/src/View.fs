/// Vue de la partition pendant bank play : une page locale (http://127.0.0.1:9180) montre la partition
/// gravée du mouvement en cours, surligne la mesure jouée et y fait avancer un curseur.
///
/// La partition vient de score.fsx --svg : la source telle qu'elle produit le MIDI de la banque, chaque
/// note, silence et barre marqué de son numéro de mesure (data-bar), le même que Midi.position. La
/// gravure est gardée dans ~/Library/Caches/bank-score, compressée (.svg.gz : 15 fois moins lourd, et le navigateur
/// décompresse lui-même), par empreinte de ses entrées : elle n'est refaite
/// que si la partition ou l'outil change. Elle ne retarde jamais une lecture : faite d'avance (graverDavance)
/// ou à côté de la lecture (afficherSansAttendre).
module View

open System
open System.IO
open System.IO.Compression
open System.Net
open System.Security.Cryptography
open System.Text

/// État lu par la page : mouvement, pages SVG, mesure et position dans la mesure (0 à 1).
type Etat =
    { Id: string; Titre: string; Dossier: string; Pages: string list; Attente: bool; Mesure: int; Fraction: float; Pause: bool }

let mutable private etat = { Id = ""; Titre = ""; Dossier = ""; Pages = []; Attente = false; Mesure = -1; Fraction = 0.0; Pause = false }
let private verrou = obj ()
let mutable private dernierAppel = DateTime.MinValue

let private json (s: string) =
    "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\n", "\\n") + "\""

/// Fichiers communs aux pages : l'arborescence des morceaux (tree.js, tree.css), le bouton rotatif (knob.js, knob.css, knob.svg).
let fichierArbre (nom: string) =
    use s = Reflection.Assembly.GetExecutingAssembly().GetManifestResourceStream nom
    use r = new StreamReader(s, Encoding.UTF8)
    r.ReadToEnd()

let private page = """<!DOCTYPE html>
<html lang="en"><head><meta charset="utf-8"><title>bank play · score</title>
<link rel="stylesheet" href="/tree.css"><script src="/tree.js"></script>
<style>
  /* Thèmes : un jeu de couleurs chacun, choisi par ?theme=light dans l'adresse ; sans rien, clair sur noir.
     Ni blanc pur ni papier blanc : à l'écran, ils fatiguent les yeux. */
  :root { --paper: #000; --ink: #d9d3c5; --note: #a8a293; --desk: #000; --shadow: none; --bar: #161616; --bar-ink: #eee; --paused: #f0b040;
          --highlight: rgba(255, 200, 40, .26); --cursor: #ff5a3c;
          --panel: #1e1f24; --panel-ink: #d9d3c5; --field: #15161a; --tree-hover: #2b2d34; --tree-soft: #a0a0aa; --tree-current: #33405f; --tree-playing: #9ecbff; }
  :root[data-theme="light"] { --paper: #d8cfbb; --ink: #1f1b14; --note: #1f1b14; --desk: #d8cfbb; --shadow: none; --bar: #222; --bar-ink: #eee;
          --paused: #f0b040; --highlight: rgba(255, 200, 40, .28); --cursor: rgba(200, 40, 20, .8);
          --panel: #cbc1ab; --panel-ink: #1f1b14; --field: #d8cfbb; --tree-hover: #bdb299; --tree-soft: #574f40; --tree-current: #b3a789; --tree-playing: #234a86; }
  body { margin: 0; font-family: system-ui, sans-serif; background: var(--desk); color: var(--ink); }
  header { position: sticky; top: 0; z-index: 2; background: var(--bar); color: var(--bar-ink); padding: 6px 14px;
           display: flex; gap: 18px; align-items: baseline; font-size: 15px; }
  /* ?bare : sans bandeau, pour la présentation du stream, qui montre déjà le titre ; il ne revient que s'il manque la partition */
  :root[data-bare] header.engraved { display: none; }
  :root[data-bare] { scrollbar-width: none; overflow-x: hidden; }
  /* des lignes entières, centrées : de la place pour défiler au-delà des bords */
  :root[data-bare] #pages { padding: 100vh 0; max-width: none; }
  :root[data-bare] .page { margin: 0; background: none; }
  /* au bout de chaque ligne, la première mesure de la suivante, plus pâle */
  svg.ahead { position: absolute; width: auto; overflow: hidden; opacity: 0; transition: opacity .5s ease; }
  header .bar { font-variant-numeric: tabular-nums; font-weight: 600; }
  header .paused { color: var(--paused); }
  #pages { position: relative; max-width: 1100px; margin: 0 auto; padding: 10px; }
  .page { background: var(--paper); margin: 0 0 14px; box-shadow: var(--shadow); }
  .page svg { display: block; width: 100%; height: auto; }
  /* les notes, pleines, éblouissent plus que les traits fins : elles ont leur couleur ; portées, barres et textes gardent l'encre */
  .page svg, svg.ahead { color: var(--note); }
  :is(.page svg, svg.ahead) :is(line, text, [data-kind="bar"]) { color: var(--ink); }
  /* LilyPond écrit en blanc des caches qui effacent ce qui passe dessous : ils prennent la couleur du papier */
  :is(.page svg, svg.ahead) [color^="rgb(100.0000%, 100.0000%, 100.0000%"] { color: var(--paper); }
  #hl { position: absolute; background: var(--highlight); border-radius: 3px; pointer-events: none;
        transition: all .12s ease-out; display: none; }
  #cursor { position: absolute; width: 2px; background: var(--cursor); pointer-events: none; display: none; }
  /* choisir un morceau à lire ; sur la page du direct, le bouton n'apparaît que si une souris y bouge : jamais dans OBS */
  #choose { display: none; padding: 1px 10px; border: 0; border-radius: 5px; background: #3c3f4a; color: #eee; font: inherit; cursor: pointer; }
  :root[data-read] #choose, :root[data-mouse] #choose { display: block; }
  :root[data-bare] #choose { display: none; }
  #pieces { position: fixed; top: 0; left: 0; bottom: 0; z-index: 3; box-sizing: border-box; width: min(380px, 100vw); padding: 10px; overflow-y: auto;
            background: var(--panel); color: var(--panel-ink); font-size: 14px; box-shadow: 0 0 24px rgba(0, 0, 0, .6); }
  #pieces[hidden] { display: none; }
  #pieces .top { display: flex; gap: 8px; margin-bottom: 8px; }
  #pieces input { flex: 1; min-width: 0; padding: 6px; border-radius: 5px; border: 1px solid var(--tree-soft); background: var(--field); color: inherit; font: inherit; }
  #pieces .top button { border: 0; border-radius: 5px; background: var(--tree-hover); color: inherit; cursor: pointer; }
  #pieces a { display: block; padding: 5px 6px; border-radius: 4px; color: inherit; text-decoration: none; }
  #pieces a:hover { background: var(--tree-hover); }
  #pieces a[aria-current] { background: var(--tree-current); }
</style></head>
<body><header><button id="choose" type="button">Pieces</button><span id="title">waiting for bank play…</span><span class="bar" id="bar"></span><span class="paused" id="paused"></span></header>
<nav id="pieces" hidden><div class="top"><input id="filter" type="search" placeholder="Filter: title, composer" aria-label="Filter"><button id="closepieces" type="button" aria-label="Close">✕</button></div>
<a id="playing" href="/">What is playing now</a><ul id="tree"></ul></nav>
<div id="pages"><div id="hl"></div><div id="cursor"></div></div>
<script>
const VERSION = '@VERSION@';
document.documentElement.dataset.theme = new URLSearchParams(location.search).get('theme') || 'dark';
// vue par les spectateurs : elle leur parle en français
const bare = new URLSearchParams(location.search).has('bare');
// la présentation change de thème en route : elle le dit à la partition, qu'elle contient
addEventListener('message', e => { if (bare && e.source === parent && ['dark', 'light'].includes(e.data && e.data.theme)) document.documentElement.dataset.theme = e.data.theme; });
if (bare) { document.documentElement.dataset.bare = ''; document.getElementById('title').textContent = 'La partition arrive…'; }
const pagesDiv = document.getElementById('pages'), hl = document.getElementById('hl'), cur = document.getElementById('cursor');
// ?read=<fichier> : lire la partition d'un morceau, joué ou non ; s'il l'est, la page le suit
const read = new URLSearchParams(location.search).get('read');
if (read) document.documentElement.dataset.read = '';
// le dock ouvre les morceaux dans cette page : elle garde son numéro d'un morceau à l'autre
let pageId = '';
if (read) { pageId = sessionStorage.getItem('page') || String(Math.random()).slice(2); sessionStorage.setItem('page', pageId); }
addEventListener('mousemove', () => { document.documentElement.dataset.mouse = ''; }, { once: true });
// choisir un morceau à lire
const panel = document.getElementById('pieces'), filter = document.getElementById('filter'), showPieces = pieceTree(document.getElementById('tree'), 'folders');
const address = file => { const q = new URLSearchParams(location.search); q.delete('read'); if (file) q.set('read', file); return '/' + (q.size ? '?' + q : ''); };
let pieces = [];
function renderPieces() {
  const words = plain(filter.value).split(/\s+/).filter(Boolean);
  showPieces(pieces.filter(p => words.every(w => plain(p.composer + ' ' + p.title).includes(w))).map(p => ({ composer: p.composer, group: p.group, current: p.file === read, line: () => {
    const li = document.createElement('li'), a = document.createElement('a');
    a.href = address(p.file); a.textContent = p.short; if (p.file === read) a.setAttribute('aria-current', 'page');
    li.append(a); return li; } })), words.length > 0);
}
async function openPieces() {
  panel.hidden = false; filter.focus();
  document.getElementById('playing').href = address('');
  try { pieces = await (await fetch('/pieces')).json(); } catch (e) { pieces = []; }
  renderPieces();
}
document.getElementById('choose').onclick = () => { if (panel.hidden) openPieces(); else panel.hidden = true; };
document.getElementById('closepieces').onclick = () => { panel.hidden = true; };
filter.oninput = renderPieces;
addEventListener('keydown', e => { if (e.key === 'Escape') panel.hidden = true; });
let id = null, boxes = new Map(), parts = new Map(), last = null, shown = null;
async function load(s) {
  if (read) document.title = s.title;
  id = s.id; boxes.clear(); parts.clear(); lines.clear(); systemTop = null; shown = null;
  document.getElementById('title').textContent = s.title;
  // gravure ratée (bank play l'écrit dans le terminal) : le dire ici plutôt qu'une page blanche
  if (!s.pages.length) document.getElementById('title').textContent = s.title + (s.pending ? ' · engraving the score…' : ' · no score (engraving off, or failed: see the log)');
  if (!s.pages.length && bare) document.getElementById('title').textContent = s.pending ? 'La partition arrive…' : 'Pas de partition pour ce morceau';
  document.querySelector('header').classList.toggle('engraved', s.pages.length > 0);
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
// Mesure étalée sur plusieurs lignes, ou coupée par une barre (une cadence : LilyPond donne son numéro à la mesure qui suit) :
// ses notes morceau par morceau, avec leur moment (data-when, posé par LilyPond).
// null pour toutes les autres mesures, et pour une gravure d'avant data-when.
function split(n) {
  if (parts.has(n)) return parts.get(n);
  parts.set(n, null);
  const here = [...pagesDiv.querySelectorAll(`[data-bar="${n}"][data-kind="note"][data-when]`)];
  const next = [...pagesDiv.querySelectorAll(`[data-bar="${n + 1}"][data-when]`)].map(e => +e.dataset.when);
  const from = Math.min(...here.map(e => +e.dataset.when)), end = next.length ? Math.min(...next) : Math.max(...here.map(e => +e.dataset.when));
  // barres dessinées à l'intérieur de la mesure
  const inner = [...pagesDiv.querySelectorAll(`[data-bar="${n}"][data-kind="bar"][data-when]`)]
    .filter(e => +e.dataset.when > from + 1e-6 && +e.dataset.when < end - 1e-6 && rects([e]).length);
  if (new Set(here.map(e => e.dataset.line)).size < 2 && !inner.length) return null;
  const own = new Map();
  for (const e of here) {
    const c = rect(e); if (!(c.r > c.l || c.b > c.t)) continue;
    if (!own.has(e.dataset.line)) own.set(e.dataset.line, []);
    own.get(e.dataset.line).push({ at: +e.dataset.when, x: c.l, r: c.r });
  }
  const rows = [...own].map(([line, notes]) => {
    notes.sort((a, b) => a.at - b.at || a.x - b.x);
    // un silence d'une mesure est dessiné en son milieu : rien ne se place plus à droite que ce qui vient après, le curseur ne recule pas
    for (let i = notes.length - 2; i >= 0; i--) notes[i].x = Math.min(notes[i].x, notes[i + 1].x);
    return { line, notes, from: notes[0].at };
  });
  // une source gravée deux fois (Debussy, Préludes) reprend la mesure depuis le début : seule la première compte
  const again = rows.findIndex((r, i) => i > 0 && r.from <= rows[i - 1].notes[rows[i - 1].notes.length - 1].at);
  const res = (again < 0 ? rows : rows.slice(0, again)).flatMap(({ line, notes }) => {
    const cuts = [...new Set(inner.filter(e => e.dataset.line === line).map(e => +e.dataset.when))].sort((a, b) => a - b), lb = lineBox(line);
    return [-Infinity, ...cuts].map((at, i) => notes.filter(c => c.at >= at - 1e-6 && c.at < (cuts[i] ?? Infinity) - 1e-6)).filter(part => part.length)
      .map(part => ({ line, notes: part, from: part[0].at, l: Math.min(...part.map(c => c.x)) - 6, r: Math.max(...part.map(c => c.r)) + 6, t: lb.t - 6, b: lb.b + 6 }));
  });
  if (res.length < 2) return null;
  parts.set(n, { rows: res, from: res[0].from, end });
  return parts.get(n);
}
// Ligne et endroit où l'on en est dans une mesure étalée : entre deux notes, le curseur avance comme le temps.
function within(n, fraction) {
  const p = split(n);
  if (!p) return null;
  const at = p.from + fraction * (p.end - p.from);
  let i = p.rows.length - 1;
  while (i > 0 && p.rows[i].from > at + 1e-6) i--;
  const row = p.rows[i], before = row.notes.filter(c => c.at <= at + 1e-6).pop() || row.notes[0], after = row.notes.find(c => c.at > at + 1e-6);
  const until = after ? after.at : i + 1 < p.rows.length ? p.rows[i + 1].from : p.end, x = after ? after.x : row.r;
  const k = until > before.at ? Math.max(0, Math.min(1, (at - before.at) / (until - before.at))) : 0;
  return { ...row, x: before.x + k * (x - before.x), next: p.rows[i + 1] || null };
}
function show(s) {
  document.getElementById('bar').textContent = s.bar >= 0 ? 'bar ' + s.bar : '';
  document.getElementById('paused').textContent = s.paused ? 'paused' : '';
  // une mesure sans boîte (fin d'une cadence) : on garde la dernière surlignée
  const b = s.bar >= 0 ? (within(s.bar, s.fraction) || box(s.bar) || shown) : null;
  if (!b) { hl.style.display = cur.style.display = 'none'; return; }
  shown = b;
  Object.assign(hl.style, { display: 'block', left: b.l + 'px', top: b.t + 'px', width: (b.r - b.l) + 'px', height: (b.b - b.t) + 'px' });
  Object.assign(cur.style, { display: 'block', left: (b.x !== undefined ? b.x : b.l + s.fraction * (b.r - b.l)) + 'px', top: b.t + 'px', height: (b.b - b.t) + 'px' });
  const place = s.bar + ' ' + b.line;
  if (place !== last) { last = place; follow(s.bar, b); }
}
// Défilement en avance. Dans une ligne : la ligne jouée en haut de l'écran. À sa dernière mesure : on
// descend déjà, pour montrer la ligne suivante en entier, sans perdre la mesure jouée de vue (sur un écran
// qui ne tient qu'une ligne, attendre la ligne suivante pour descendre, c'est une mesure trop tard).
let systemTop = null;
function follow(n, b) {
  if (bare) { const i = systems.findIndex(s => s.line === b.line); if (i >= 0 && cadre(i)) return; }
  const header = document.querySelector('header').offsetHeight;
  const origine = pagesDiv.getBoundingClientRect().top + scrollY;     // haut de #pages, dans le document
  let target = origine + b.t - header - 40;                           // la ligne jouée en haut
  const next = b.next || box(n + 1);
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
    const s = await (await fetch('/state' + (read ? '?read=' + encodeURIComponent(read) + '&page=' + pageId : ''))).json();
    if (s.open && s.open !== read) { location.href = address(s.open); return; }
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
  if (bare) { ajusterCadre(); return; }
  pagesDiv.style.maxWidth = largeurMax + 'px'; boxes.clear(); parts.clear(); lines.clear();
  const h = []; for (let n = 2; n <= 30; n++) { const b = box(n); if (b) h.push(b.b - b.t); }
  boxes.clear(); parts.clear(); lines.clear(); systemTop = null;
  if (!h.length) return;
  h.sort((a, b) => a - b);
  const ligne = h[Math.floor(h.length / 2)];
  const header = document.querySelector('header').offsetHeight;
  const echelle = Math.max(0.4, Math.min(1, (innerHeight - header - 60) / (2 * ligne)));
  pagesDiv.style.maxWidth = Math.round(largeurMax * echelle) + 'px';
  boxes.clear(); parts.clear(); lines.clear();
}
// ?bare : cadre de la présentation. Une ligne de musique y compte avec tout ce qui l'entoure (liaisons, nuances, textes,
// numéros de mesure), que LilyPond ne marque pas : chaque dessin va à la ligne la plus proche. Ce qui est loin de toute
// ligne (titre, numéro de page, mention de bas de page) est caché : la présentation montre déjà le titre.
let systems = [];
const margin = 14;
function measure() {
  const res = [], reach = pagesDiv.clientWidth * 0.06;
  pagesDiv.querySelectorAll('.page').forEach((page, p) => {
    const own = new Map();
    for (const e of page.querySelectorAll('[data-line]')) {
      const c = rect(e); if (!(c.r > c.l || c.b > c.t)) continue;
      const s = own.get(e.dataset.line);
      if (s) { s.t = Math.min(s.t, c.t); s.b = Math.max(s.b, c.b); } else own.set(e.dataset.line, { line: e.dataset.line, page: p, t: c.t, b: c.b });
    }
    const here = [...own.values()].sort((a, b) => a.t - b.t);
    for (const s of here) { s.top = s.t; s.bottom = s.b; s.left = Infinity; s.right = -Infinity; s.drawn = []; }
    if (!here.length) return;
    for (const e of page.querySelectorAll('svg path, svg line, svg rect, svg polygon, svg text')) {
      const c = rect(e); if (!(c.r > c.l || c.b > c.t)) continue;
      // la gravure dit à quelle ligne va presque tout ; le reste va au plus proche
      const said = e.closest('[data-line], [data-system]'), sure = said && here.find(s => s.line === (said.dataset.line || said.dataset.system));
      let best = sure || null, d = sure ? 0 : Infinity;
      if (!sure) for (const s of here) { const k = Math.max(0, s.t - c.b, c.t - s.b); if (k < d) { d = k; best = s; } }
      if (d > reach) { e.style.visibility = 'hidden'; continue; }
      best.top = Math.min(best.top, c.t); best.bottom = Math.max(best.bottom, c.b);
      best.drawn.push({ el: e, box: c });
      best.left = Math.min(best.left, c.l); best.right = Math.max(best.right, c.r);
    }
    res.push(...here);
  });
  // une source qui a deux partitions (l'une pour son MIDI : Debussy, Préludes) se grave deux fois : la seconde, qui reprend au début, est cachée
  const first = s => Math.min(...[...pagesDiv.querySelectorAll('.page')[s.page].querySelectorAll(`[data-line="${s.line}"][data-kind="note"]`)].map(e => +e.dataset.bar));
  const again = res.findIndex((s, i) => i > 0 && first(s) < first(res[i - 1]));
  if (again < 0) return res;
  for (const s of res.slice(again)) for (const d of s.drawn) d.el.style.visibility = 'hidden';
  return res.slice(0, again);
}
// Première mesure d'une ligne, sans sa clef ni son armure : bords gauche et droit, et ses portées (haut et bas de chacune).
function firstBar(s) {
  const here = [...pagesDiv.querySelectorAll('.page')[s.page].querySelectorAll(`[data-line="${s.line}"]`)];
  const notes = here.filter(e => e.dataset.kind === 'note'), bars = here.filter(e => e.dataset.kind === 'bar');
  if (!notes.length || !bars.length) return null;
  const n = Math.min(...notes.map(e => +e.dataset.bar));
  const own = rects(notes.filter(e => +e.dataset.bar === n)), ends = rects(bars.filter(e => +e.dataset.bar === n + 1));
  if (!own.length || !ends.length) return null;
  // une barre par portée ; celles d'une même portée se recouvrent
  const staves = [];
  for (const c of rects(bars).sort((a, b) => a.t - b.t)) {
    const s = staves[staves.length - 1];
    if (s && c.t < s.b - 1) s.b = Math.max(s.b, c.b); else staves.push({ t: c.t, b: c.b });
  }
  const space = Math.min(...own.map(c => c.b - c.t));
  return { l: Math.min(...own.map(c => c.l)) - 2.5 * space, r: Math.max(...ends.map(c => c.r)), staves, space };
}
// Recopie, au bout de la ligne a, la première mesure de la ligne b, chaque portée à la hauteur de la sienne : leur écart change d'une ligne à l'autre.
function lookAhead(a, b, end) {
  const from = firstBar(b), to = firstBar(a);
  if (!from || !to) return;
  const page = pagesDiv.querySelectorAll('.page')[b.page], svg = page.querySelector('svg'), o = rect(svg);
  const view = svg.viewBox.baseVal, k = view.width / (o.r - o.l);
  const copy = document.createElementNS('http://www.w3.org/2000/svg', 'svg');
  copy.classList.add('ahead');
  for (const d of svg.querySelectorAll(':scope > defs, :scope > style')) copy.append(d.cloneNode(true));
  const same = from.staves.length === to.staves.length, A = to.staves, B = from.staves;
  const shift = c => {
    if (!same) return 0;
    const m = (c.t + c.b) / 2; let best = 0, d = Infinity;
    B.forEach((s, i) => { const k = Math.max(0, s.t - m, m - s.b); if (k < d) { d = k; best = i; } });
    return (A[best].t - A[0].t) - (B[best].t - B[0].t);
  };
  const seen = new Set();
  let low = -Infinity;
  for (const e of b.drawn) {
    const c = e.box;
    if (c.r < from.l || c.l > from.r || (c.l < from.l && c.r - c.l < 4 * from.space)) continue;
    let g = e.el; while (g.parentNode !== svg) g = g.parentNode;
    if (seen.has(g)) continue;
    seen.add(g);
    const dy = shift(c), moved = document.createElementNS('http://www.w3.org/2000/svg', 'g');
    moved.setAttribute('transform', `translate(0, ${dy * k})`);
    moved.append(g.cloneNode(true)); copy.append(moved);
    low = Math.max(low, c.b + dy);
  }
  // la copie ne doit pas passer pour la vraie mesure
  copy.querySelectorAll('[data-line]').forEach(e => { e.removeAttribute('data-line'); e.removeAttribute('data-bar'); });
  const w = from.r - from.l, h = low + 2 - b.top;
  copy.setAttribute('viewBox', [view.x + (from.l - o.l) * k, view.y + (b.top - o.t) * k, w * k, h * k].join(' '));
  Object.assign(copy.style, { left: end + 'px', top: (A[0].t - (B[0].t - b.top)) + 'px', width: w + 'px', height: h + 'px' });
  pagesDiv.append(copy); a.ahead = copy;
}
const rankOf = (l, q) => [...l].sort((a, b) => a - b)[Math.min(l.length - 1, Math.floor(l.length * q))];
function ajusterCadre() {
  boxes.clear(); parts.clear(); lines.clear(); systemTop = null; systems = [];
  const pages = [...pagesDiv.querySelectorAll('.page')];
  if (!pages.length) return;
  const largeur = 1000;
  pagesDiv.querySelectorAll('svg.ahead').forEach(e => e.remove());
  for (const p of pages) p.style.marginTop = '0';
  pagesDiv.style.width = largeur + 'px'; pagesDiv.style.marginLeft = '0';
  let s = measure();
  if (!s.length) return;
  // écart entre deux lignes d'une même page : il sert aussi d'une page à l'autre, à la place des marges du papier
  const gaps = s.slice(1).flatMap((b, i) => b.page === s[i].page ? [b.top - s[i].bottom] : []);
  const gap = gaps.length ? Math.max(6, rankOf(gaps, 0.5)) : 20;
  const pairs = s.slice(1).map((b, i) => (s[i].bottom - s[i].top) + (b.bottom - b.top) + (b.page === s[i].page ? b.top - s[i].bottom : gap));
  const one = rankOf(s.map(b => b.bottom - b.top), 0.95), two = pairs.length ? rankOf(pairs, 0.95) : one;
  // la musique prend la largeur de l'image, sans les marges du papier
  // et, au bout des lignes, celle de la mesure suivante (un quart de la ligne au plus)
  const left = Math.min(...s.map(b => b.left)), end = Math.max(...s.map(b => b.right)), apart = 10;
  const ahead = s.slice(1).map(firstBar).filter(Boolean).map(f => f.r - f.l);
  const right = end + (ahead.length ? apart + Math.min((end - left) / 4, rankOf(ahead, 0.95)) : 0);
  // lisible d'abord : deux lignes entières (la jouée et la suivante) si elles tiennent à peu près sur toute la largeur ; sinon
  // une seule, en grand
  const wide = (innerWidth - 40) / (right - left), room = innerHeight - 2 * margin;
  const scale = Math.min(wide, room / (wide * two * 0.8 <= room ? two : one));
  pagesDiv.style.width = Math.round(largeur * scale) + 'px';
  pagesDiv.style.marginLeft = Math.round((innerWidth - (left + right) * scale) / 2) + 'px';
  s = measure();
  s.forEach((b, i) => { if (i && b.page !== s[i - 1].page) pages[b.page].style.marginTop = Math.round(gap * scale - (b.top - s[i - 1].bottom)) + 'px'; });
  systems = measure();
  systems.forEach((b, i) => { if (i) lookAhead(systems[i - 1], b, systems[i - 1].right + apart * scale); });
  cadre(0, true);
}
// Montre la ligne i et toutes les suivantes qui tiennent en entier. Faux si la ligne est plus haute que l'image : le
// défilement ordinaire prend le relais.
function cadre(i, now) {
  const room = innerHeight - 2 * margin, fits = (a, b) => systems[b].bottom - systems[a].top <= room;
  // la dernière ligne reste sous l'avant-dernière, sans bouger
  if (i === systems.length - 1 && i > 0 && fits(i - 1, i)) i--;
  let j = i;
  while (j + 1 < systems.length && fits(i, j + 1)) j++;
  // un aperçu peut être plus haut que sa ligne : seuls ceux des lignes montrées se voient, sinon ils débordent sur elles
  systems.forEach((s, k) => { if (s.ahead) s.ahead.style.opacity = k >= i && k <= j ? .5 : 0; });
  if (!fits(i, i) && !now) return false;
  const h = systems[j].bottom - systems[i].top, free = Math.max(margin, (innerHeight - h) / 2);
  const target = pagesDiv.getBoundingClientRect().top + scrollY + systems[i].top - free;
  if (systemTop !== null && Math.abs(target - systemTop) < 2) return true;
  systemTop = target;
  scrollTo({ top: target, behavior: now ? 'instant' : 'smooth' });
  return true;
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

/// Empreinte des entrées de la gravure : source, corrections, score.patch, build.json, outils.
let private empreinte (oeuvre: string) (outils: string list) =
    use sha = SHA256.Create()
    let fichiers =
        [ yield! Directory.GetFiles(Path.Combine(oeuvre, "source")) |> Array.sort
          for f in [ "corrections.patch"; "score.patch"; "build.json" ] do
              let c = Path.Combine(oeuvre, f)
              if File.Exists c then yield c
          // outils absents (serveur sans gravure : score.fsx n'y est pas) : ignorés, l'empreinte reste calculable
          yield! outils |> List.filter File.Exists ]
    let tout = fichiers |> List.collect (fun f -> List.ofArray (Encoding.UTF8.GetBytes(Path.GetFileName f)) @ List.ofArray (File.ReadAllBytes f))
    Convert.ToHexString(sha.ComputeHash(Array.ofList tout)).Substring(0, 12).ToLowerInvariant()

/// Cache des gravures : un dossier durable (~/Library/Caches sur macOS), pas le dossier temporaire, que le
/// système vide : une partition gravée une fois le reste. L'ancien cache temporaire y est déplacé une fois.
let private cache =
    lazy
        let racine =
            if OperatingSystem.IsMacOS() then
                Path.Combine(Environment.GetFolderPath Environment.SpecialFolder.UserProfile, "Library", "Caches", "bank-score")
            else Path.Combine(Environment.GetFolderPath Environment.SpecialFolder.LocalApplicationData, "bank-score")
        let svg = Path.Combine(racine, "svg")
        let ancien = Path.Combine(Path.GetTempPath(), "bank-score", "svg")
        if not (Directory.Exists svg) && Directory.Exists ancien then
            Directory.CreateDirectory racine |> ignore
            try Directory.Move(ancien, svg) with _ -> ()
        svg

/// Dossier de la gravure d'un mouvement (son MIDI de partition) : un par version de la partition et des outils.
let private dossierDe (scoreFsx: string) (outils: string list) (partition: string) =
    let oeuvre = Path.GetDirectoryName partition
    let nom = Path.GetFileNameWithoutExtension partition
    Path.Combine(cache.Value, nom + "-" + empreinte oeuvre (scoreFsx :: outils))

/// Pages SVG gravées dans un dossier, dans l'ordre (nom-1.svg.gz, nom-2.svg.gz … nom-10.svg.gz ; .svg pour les
/// gravures d'avant la compression).
let private pagesDe (dossier: string) =
    if Directory.Exists dossier then
        Array.append (Directory.GetFiles(dossier, "*.svg")) (Directory.GetFiles(dossier, "*.svg.gz")) |> Array.map Path.GetFileName
        |> Array.sortBy (fun p -> let s = p.Substring(0, p.LastIndexOf ".svg") in match Int32.TryParse(s.Substring(s.LastIndexOf '-' + 1)) with | true, n -> n | _ -> 0)
        |> List.ofArray
    else []

/// Copie des pages dans un dossier, compressées. Tout s'écrit à côté, puis prend sa place d'un coup : la vue ne voit
/// jamais une partition à moitié écrite.
let private compresser (pages: string list) (dossier: string) =
    let provisoire = dossier + ".part"
    if Directory.Exists provisoire then Directory.Delete(provisoire, true)
    Directory.CreateDirectory provisoire |> ignore
    for p in pages do
        if p.EndsWith ".gz" then File.Copy(p, Path.Combine(provisoire, Path.GetFileName p))
        else
            use entree = File.OpenRead p
            use sortie = new GZipStream(File.Create(Path.Combine(provisoire, Path.GetFileName p + ".gz")), CompressionLevel.SmallestSize)
            entree.CopyTo sortie
    if Directory.Exists dossier then Directory.Delete(dossier, true)
    Directory.Move(provisoire, dossier)

/// Grave un mouvement par score.fsx (plusieurs secondes : un processus dotnet fsi et LilyPond).
let private graver (scoreFsx: string) (partition: string) (dossier: string) =
    let brut = Path.Combine(Path.GetTempPath(), "bank-svg-" + Guid.NewGuid().ToString "N")
    let psi = Diagnostics.ProcessStartInfo("dotnet", RedirectStandardOutput = true, RedirectStandardError = true)
    for a in [ "fsi"; scoreFsx; Path.GetDirectoryName partition; Path.GetFileName partition; "--svg"; brut ] do psi.ArgumentList.Add a
    use p = Diagnostics.Process.Start psi
    // priorité la plus basse (LilyPond, lancé ensuite, en hérite) : la gravure ne doit jamais prendre le
    // processeur à Pd ni à OBS pendant un stream
    (try p.PriorityClass <- Diagnostics.ProcessPriorityClass.Idle with _ -> ())
    let sortie = p.StandardOutput.ReadToEndAsync()
    let erreurs = p.StandardError.ReadToEndAsync()
    p.WaitForExit()
    if p.ExitCode <> 0 then
        eprintfn "score view: engraving %s failed\n%s%s" (Path.GetFileName partition) sortie.Result erreurs.Result
    else compresser (pagesDe brut |> List.map (fun p -> Path.Combine(brut, p))) dossier
    if Directory.Exists brut then Directory.Delete(brut, true)

// Gravures : celle du mouvement qui joue part tout de suite, dans son propre fil ; celles demandées d'avance
// (graverDavance) passent une à une dans un fil de fond. Une gravure prend une à deux minutes (LilyPond) :
// d'avance, une lecture trouve sa partition prête ; sinon la lecture part quand même, la page suit.
let private enCours = Collections.Generic.HashSet<string>()   // dossiers en cours de gravure

/// Grave un mouvement s'il ne l'est pas déjà et que personne ne le grave ; puis le montre si la page l'attendait.
let private graverUne (scoreFsx: string) (partition: string) (dossier: string) =
    if Banque.MidiImport.hasScore partition && (pagesDe dossier).IsEmpty && lock enCours (fun () -> enCours.Add dossier) then
        try
            printfn "engraving the score of %s…" (Path.GetFileNameWithoutExtension partition)
            try graver scoreFsx partition dossier with e -> eprintfn "score view: %s" e.Message
        finally
            lock enCours (fun () -> enCours.Remove dossier |> ignore)
    // le mouvement affiché attendait cette gravure : la page la montre (nouvel id : elle se recharge)
    if not (pagesDe dossier).IsEmpty then
        lock verrou (fun () ->
            if etat.Dossier = dossier && etat.Attente then
                etat <- { etat with Id = Path.GetFileName dossier; Pages = pagesDe dossier; Attente = false })

let private fond = Collections.Concurrent.BlockingCollection<string * string * string>()
let private graveurDeFond =
    lazy
        let t =
            Threading.Thread((fun () ->
                for (scoreFsx, partition, dossier) in fond.GetConsumingEnumerable() do
                    graverUne scoreFsx partition dossier), IsBackground = true, Name = "engraving")
        t.Start()

/// Gravure permise : à false (ENGRAVE=false du serveur de musique), rien n'est gravé, ni d'avance ni pendant
/// une lecture : la vue ne montre que les partitions déjà en cache (pour ne pas prendre le processeur à Pd et à
/// OBS pendant un stream).
let mutable gravure = true

/// La partition de ce mouvement est-elle déjà gravée ? Un MIDI importé n'en a pas : rien à attendre.
let estGrave (scoreFsx: string) (outils: string list) (partition: string) =
    not (Banque.MidiImport.hasScore partition) || not (pagesDe (dossierDe scoreFsx outils partition)).IsEmpty

/// Une partition copiée par exporter : faite, déjà à jour, ou pas gravée.
type Export = Copiee | DejaLa | Manquante

/// Copie dans `cible` la gravure à jour d'un mouvement, compressée, pour un serveur qui ne grave pas. Ce serveur n'a pas
/// score.fsx et ses outils : il calcule l'empreinte sur la partition seule ; le dossier copié porte donc celle-là, et
/// le serveur la retrouve tant que sa banque est la même. Rend le nom du dossier et ce qui a été fait. `graverSiManquante` :
/// attend la gravure (une à deux minutes) au lieu de la signaler.
let exporter (scoreFsx: string) (outils: string list) (graverSiManquante: bool) (cible: string) (partition: string) =
    let dossier = dossierDe scoreFsx outils partition
    if graverSiManquante && (pagesDe dossier).IsEmpty then graverUne scoreFsx partition dossier
    let pages = pagesDe dossier
    let nom = Path.GetFileNameWithoutExtension partition + "-" + empreinte (Path.GetDirectoryName partition) []
    let sortie = Path.Combine(cible, nom)
    // repère : l'empreinte complète, qui change aussi avec les outils de gravure
    let repere = Path.Combine(sortie, "engraving.txt")
    if pages.IsEmpty then nom, Manquante
    elif File.Exists repere && File.ReadAllText repere = Path.GetFileName dossier then nom, DejaLa
    else
        compresser (pages |> List.map (fun p -> Path.Combine(dossier, p))) sortie
        File.WriteAllText(repere, Path.GetFileName dossier)
        nom, Copiee

/// Demande d'avance la gravure de mouvements (au démarrage du serveur de musique) ; ne bloque pas.
let graverDavance (scoreFsx: string) (outils: string list) (partitions: string list) =
    if gravure then
        graveurDeFond.Force()
        for p in partitions do
            let dossier = dossierDe scoreFsx outils p
            if Banque.MidiImport.hasScore p && (pagesDe dossier).IsEmpty then fond.Add((scoreFsx, p, dossier))

/// Affiche un mouvement sans attendre sa gravure : pages en cache, sinon gravure lancée tout de suite à côté et
/// page « en cours de gravure » jusqu'à ce qu'elle soit faite (la lecture, elle, part tout de suite).
let afficherSansAttendre (scoreFsx: string) (outils: string list) (partition: string) =
    let dossier = dossierDe scoreFsx outils partition
    let pages = pagesDe dossier
    let titre = Banque.Doctor.enTete partition
    let aGraver = pages.IsEmpty && gravure && Banque.MidiImport.hasScore partition
    lock verrou (fun () ->
        etat <- { etat with
                    Id = Path.GetFileName dossier + (if pages.IsEmpty then "-pending" else "")
                    Titre = titre; Dossier = dossier; Pages = pages; Attente = aGraver
                    Mesure = -1; Fraction = 0.0; Pause = false })
    if aGraver then
        Threading.Thread((fun () -> graverUne scoreFsx partition dossier), IsBackground = true).Start()

/// Le mouvement affiché.
let afficher (id: string) (titre: string) (dossier: string) (pages: string list) =
    lock verrou (fun () -> etat <- { etat with Id = id; Titre = titre; Dossier = dossier; Pages = pages; Attente = false; Mesure = -1; Fraction = 0.0; Pause = false })

/// La mesure jouée et la position dans la mesure.
let position (mesure: int) (fraction: float) (pause: bool) =
    lock verrou (fun () -> etat <- { etat with Mesure = mesure; Fraction = fraction; Pause = pause })

// Lecture d'une partition sans la jouer (?read=<fichier>, le bouton Score du dock) : ni Pd ni lecteur, et la page du
// direct, qu'OBS montre, ne change pas.

/// Comment trouver un morceau par son nom de fichier : score.fsx, ses outils et la partition. Donné par le serveur de musique.
let mutable chercher: string -> (string * string list * string) option = fun _ -> None

/// Les morceaux qu'on peut lire, rangés. Donné par le serveur de musique.
let mutable lister: unit -> Banque.Doctor.Rangement list = fun () -> []

let private lus = Collections.Concurrent.ConcurrentDictionary<string, DateTime * Etat>()
let private gravuresDemandees = Collections.Concurrent.ConcurrentDictionary<string, bool>()

/// Partition demandée par une page de lecture, relue sur le disque toutes les 2 s au plus. Pas encore gravée, elle l'est à
/// côté, une seule fois. Si c'est elle qu'on joue, la mesure en cours vient avec.
let private aLire (fichier: string) =
    let vide = { Id = "unknown"; Titre = "no such piece: " + fichier; Dossier = ""; Pages = []; Attente = false; Mesure = -1; Fraction = 0.0; Pause = false }
    let trouve =
        match lus.TryGetValue fichier with
        | true, (quand, e) when DateTime.Now - quand < TimeSpan.FromSeconds 2.0 -> e
        | _ ->
            match chercher fichier with
            | None -> vide
            | Some(scoreFsx, outils, partition) ->
                let dossier = dossierDe scoreFsx outils partition
                let pages = pagesDe dossier
                let aGraver = pages.IsEmpty && gravure && Banque.MidiImport.hasScore partition
                if aGraver && gravuresDemandees.TryAdd(dossier, true) then
                    Threading.Thread((fun () ->
                        graverUne scoreFsx partition dossier
                        gravuresDemandees[dossier] <- false), IsBackground = true).Start()
                let attente = aGraver && gravuresDemandees[dossier]
                let e = { vide with Id = Path.GetFileName dossier + (if attente then "-pending" elif pages.IsEmpty then "-none" else "")
                                    Titre = Banque.Doctor.enTete partition; Dossier = dossier; Pages = pages; Attente = attente }
                lus[fichier] <- (DateTime.Now, e)
                e
    let joue = lock verrou (fun () -> etat)
    if trouve.Dossier <> "" && joue.Dossier = trouve.Dossier then { trouve with Mesure = joue.Mesure; Fraction = joue.Fraction; Pause = joue.Pause }
    else trouve

// Pages de lecture ouvertes : numéro que se donne la page → première et dernière visite. Le bouton Score du dock réutilise la
// dernière ouverte, où qu'elle soit (autre fenêtre, autre navigateur que le dock d'OBS).
let private lecteurs = Collections.Concurrent.ConcurrentDictionary<string, DateTime * DateTime>()
let private aOuvrir = Collections.Concurrent.ConcurrentDictionary<string, string>()

/// Montre ce morceau dans la page de lecture déjà ouverte ; faux s'il n'y en a pas.
let ouvrirDansLecteur (fichier: string) =
    for KeyValue(page, (_, vue)) in lecteurs do
        if (DateTime.Now - vue).TotalSeconds > 3.0 then lecteurs.TryRemove page |> ignore
    match lecteurs |> Seq.sortByDescending (fun (KeyValue(_, (ouverte, _))) -> ouverte) |> Seq.tryHead with
    | Some(KeyValue(page, _)) -> aOuvrir[page] <- fichier; true
    | None -> false

/// Morceau montré, mesure et part déjà jouée de la mesure : pour le relais (relay/src/score.rs), qui dessine le curseur sur ses propres images.
let currentPlace () =
    let e = lock verrou (fun () -> etat)
    e.Id, e.Mesure, e.Fraction

let private servir (ctx: HttpListenerContext) =
    let chemin = ctx.Request.Url.AbsolutePath
    if chemin = "/" then repondre ctx 200 "text/html; charset=utf-8" (Encoding.UTF8.GetBytes(page.Replace("@VERSION@", version)))
    elif chemin = "/state" then
        let lu = ctx.Request.QueryString["read"]
        // une page de lecture ne compte pas comme la page qui suit bank play
        if isNull lu then dernierAppel <- DateTime.Now
        let e = if isNull lu then lock verrou (fun () -> etat) else aLire lu
        let pages = String.Join(",", e.Pages |> List.map json)
        // demandé par le dock pour cette page : dit une fois
        let ouvrir =
            match ctx.Request.QueryString["page"] with
            | null -> ""
            | page when page.Length > 40 -> ""
            | page ->
                let maintenant = DateTime.Now
                lecteurs.AddOrUpdate(page, (maintenant, maintenant), fun _ (ouverte, _) -> ouverte, maintenant) |> ignore
                match aOuvrir.TryRemove page with
                | true, f -> f
                | _ -> ""
        let s = sprintf "{\"version\":%s,\"id\":%s,\"title\":%s,\"pages\":[%s],\"bar\":%d,\"fraction\":%s,\"paused\":%b,\"pending\":%b,\"open\":%s}"
                    (json version) (json e.Id) (json e.Titre) pages e.Mesure (e.Fraction.ToString("0.000", Globalization.CultureInfo.InvariantCulture)) e.Pause e.Attente (json ouvrir)
        repondre ctx 200 "application/json" (Encoding.UTF8.GetBytes s)
    elif chemin = "/tree.js" then repondre ctx 200 "text/javascript; charset=utf-8" (Encoding.UTF8.GetBytes(fichierArbre "tree.js"))
    elif chemin = "/tree.css" then repondre ctx 200 "text/css; charset=utf-8" (Encoding.UTF8.GetBytes(fichierArbre "tree.css"))
    elif chemin = "/pieces" then
        let l = lister () |> List.map (fun r -> sprintf "{\"file\":%s,\"title\":%s,\"short\":%s,\"composer\":%s,\"group\":%s}" (json (Path.GetFileName r.Mouvement.Mid)) (json r.Mouvement.Titre) (json r.Court) (json r.Compositeur) (json r.Groupe))
        repondre ctx 200 "application/json" (Encoding.UTF8.GetBytes("[" + String.Join(",", l) + "]"))
    elif chemin.StartsWith "/svg/" then
        let morceaux = chemin.Substring(5).Split('/') |> Array.map Uri.UnescapeDataString
        let montres = lock verrou (fun () -> etat) :: [ for KeyValue(_, (_, e)) in lus -> e ]
        // seulement une page du mouvement en cours ou d'un mouvement lu, par son nom : rien d'autre du disque n'est servi
        let trouve =
            match morceaux with
            | [| i; p |] -> montres |> List.tryFind (fun e -> e.Id = i && List.contains p e.Pages) |> Option.map (fun e -> Path.Combine(e.Dossier, p))
            | _ -> None
        match trouve with
        | Some fichier ->
            if fichier.EndsWith ".gz" then ctx.Response.Headers["Content-Encoding"] <- "gzip"
            repondre ctx 200 "image/svg+xml" (File.ReadAllBytes fichier)
        | None -> repondre ctx 404 "text/plain" (Encoding.UTF8.GetBytes "not found")
    else repondre ctx 404 "text/plain" (Encoding.UTF8.GetBytes "not found")

/// Serveur déjà démarré dans ce processus (le serveur de musique enchaîne plusieurs lectures).
let mutable private demarre = false

/// Démarre le serveur (local seulement) et ouvre la page si aucune n'est déjà ouverte.
let demarrer (ouvrir: bool) (port: int) =
    if demarre then true else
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
        demarre <- true
        true
    with e ->
        eprintfn "score view unavailable (port %d): %s" port e.Message
        false
