// Face Props — accessoires (lunettes, chapeau…) qui suivent le visage, pour une source Navigateur OBS.
// Détection : MediaPipe Face Landmarker (478 points), entièrement dans le navigateur.

import { FilesetResolver, FaceLandmarker } from
  "https://cdn.jsdelivr.net/npm/@mediapipe/tasks-vision@0.10.14/vision_bundle.mjs";

const WASM = "https://cdn.jsdelivr.net/npm/@mediapipe/tasks-vision@0.10.14/wasm";
const MODEL = "https://storage.googleapis.com/mediapipe-models/face_landmarker/face_landmarker/float16/1/face_landmarker.task";
const VIDEO_EXT = /\.(mp4|webm|mov|m4v|ogv|mkv)$/i;

// Points du maillage utilisés
const LM = { eyeOuterA: 33, eyeOuterB: 263, cheekA: 234, cheekB: 454 };

const $ = (id) => document.getElementById(id);
const video = $("video"), canvas = $("stage"), ctx = canvas.getContext("2d");
const inOBS = typeof window.obsstudio !== "undefined";

// ---------- paramètres (URL) ----------
const q = new URLSearchParams(location.search);
if (inOBS || q.get("bg") === "transparent") document.documentElement.classList.add("obs");
const cfg = {
  // Le partage d'onglet est impossible dans OBS : on y lit toujours une caméra (par défaut la caméra virtuelle).
  src: inOBS && (q.get("src") || "tab") === "tab" ? "webcam" : (q.get("src") || "tab"),   // tab | webcam | file
  device: q.get("device") ?? (inOBS ? "OBS" : ""),     // sous-chaîne du nom du périphérique
  file: q.get("file") || "",                     // chemin relatif, ex. videos/test.mp4
  mode: q.get("mode") || "composite",            // composite | overlay
  mirror: q.has("mirror") ? q.get("mirror") === "1" : null, // null = auto (miroir si webcam)
  audio: q.get("audio") === "1",
  props: q.get("props"),                         // liste d'id séparés par des virgules ; null = tous
  faces: Math.max(1, parseInt(q.get("faces") || "1", 10)),
  smooth: q.has("smooth") ? parseFloat(q.get("smooth")) : 0.5,
  ui: q.has("ui") ? q.get("ui") === "1" : !inOBS,
  debug: q.get("debug") === "1",
  detectFps: Math.max(1, parseFloat(q.get("detect") || "30")),   // détections max par seconde
};

const status = (msg) => { $("status").textContent = msg || ""; };

// ---------- accessoires ----------
let propDefs = [];     // depuis props/props.json
const images = {};     // id -> HTMLImageElement
let enabled = new Set();

async function loadProps() {
  propDefs = await (await fetch("props/props.json")).json();
  await Promise.all(propDefs.map((p) => new Promise((ok, ko) => {
    const img = new Image();
    img.onload = () => { images[p.id] = img; ok(); };
    img.onerror = () => ko(new Error("image introuvable : props/" + p.file));
    img.src = "props/" + p.file;
  })));
  const wanted = cfg.props === null ? propDefs.map((p) => p.id) : cfg.props.split(",").filter(Boolean);
  enabled = new Set(wanted);
}

// ---------- sources vidéo ----------
let currentStream = null;

function stopSource() {
  if (currentStream) currentStream.getTracks().forEach((t) => t.stop());
  currentStream = null;
  video.pause();
  video.srcObject = null;
  video.removeAttribute("src");
  ctx.clearRect(0, 0, canvas.width, canvas.height);
}

async function listCameras() {
  return (await navigator.mediaDevices.enumerateDevices()).filter((d) => d.kind === "videoinput");
}

async function openCamera(name) {
  if (!navigator.mediaDevices?.getUserMedia) {
    throw new Error("caméra indisponible : servir la page en http://localhost ou https" +
      (inOBS ? ", et lancer OBS avec --enable-media-stream" : ""));
  }
  const hd = { width: { ideal: 1920 }, height: { ideal: 1080 }, frameRate: { ideal: 30 } };
  // Premier accès sans contrainte : nécessaire pour obtenir les noms des périphériques.
  let stream = await navigator.mediaDevices.getUserMedia({ video: hd });
  if (name) {
    const dev = (await listCameras()).find((d) => d.label.toLowerCase().includes(name.toLowerCase()));
    if (dev) {
      stream.getTracks().forEach((t) => t.stop());
      stream = await navigator.mediaDevices.getUserMedia({ video: { ...hd, deviceId: { exact: dev.deviceId } } });
    } else {
      status(`périphérique « ${name} » introuvable, caméra par défaut`);
    }
  }
  currentStream = stream;
  video.srcObject = stream;
  video.muted = true;
  await video.play();
}

async function openFile(url) {
  video.src = url;
  video.muted = !cfg.audio;
  await video.play().catch(() => { video.muted = true; return video.play(); });
}

// Partage d'onglet : Chrome exige un clic de l'utilisateur, donc pas de démarrage automatique.
async function openTab() {
  if (!navigator.mediaDevices?.getDisplayMedia) {
    throw new Error("partage d'onglet indisponible ici : ouvrir cette page dans Chrome (pas dans OBS)");
  }
  const stream = await navigator.mediaDevices.getDisplayMedia({
    video: { displaySurface: "browser", frameRate: { ideal: 30 } },
    audio: false,
    preferCurrentTab: false,
    selfBrowserSurface: "exclude",
    surfaceSwitching: "include",
  });
  stopSource();
  currentStream = stream;
  stream.getVideoTracks()[0].addEventListener("ended", () => {
    if (currentStream !== stream) return;
    stopSource();
    showTabPrompt();
    status("partage d'onglet arrêté");
  });
  video.srcObject = stream;
  video.muted = true;
  await video.play();
}

function showTabPrompt() { $("tabPrompt").hidden = cfg.src !== "tab" || !!currentStream; }

async function pickTab() {
  try {
    await openTab();
    status("");
  } catch (e) {
    console.error(e);
    status(e.name === "NotAllowedError" ? "partage annulé" : "erreur partage : " + e.message);
  }
  showTabPrompt();
  applyMirror();
}
document.querySelectorAll(".pickTab").forEach((b) => b.addEventListener("click", pickTab));

async function startSource() {
  stopSource();
  status("");
  showTabPrompt();
  try {
    if (cfg.src === "tab") {
      // attend le clic sur « Choisir un onglet »
    } else if (cfg.src === "file") {
      if (!cfg.file) { status("choisir une vidéo"); return; }
      await openFile(cfg.file);
    } else {
      await openCamera(cfg.device);
    }
  } catch (e) {
    console.error(e);
    if (e.name === "NotAllowedError") {
      status(inOBS
        ? "caméra refusée : quitter OBS (⌘Q) puis le relancer avec  open -a OBS --args --enable-media-stream"
        : "caméra refusée : autoriser la caméra pour ce site (icône à gauche de l'adresse) " +
          "et pour Chrome dans Réglages Système → Confidentialité → Caméra");
    } else if (e.name === "NotReadableError") {
      status("caméra occupée ou illisible : une autre application la bloque peut-être");
    } else if (e.name === "NotFoundError") {
      status("aucune caméra trouvée");
    } else {
      status("erreur source : " + e.message);
    }
  }
  applyMirror();
}

// Miroir automatique : seulement pour une vraie webcam (pas la caméra virtuelle d'OBS, ni un onglet, ni un fichier).
const autoMirror = () => cfg.src === "webcam" && !/obs/i.test(cfg.device);

function applyMirror() {
  const m = cfg.mirror === null ? autoMirror() : cfg.mirror;
  canvas.classList.toggle("mirror", m);
}

// ---------- détection ----------
let landmarker = null;

async function initLandmarker() {
  const fileset = await FilesetResolver.forVisionTasks(WASM);
  const opts = (delegate) => ({
    baseOptions: { modelAssetPath: MODEL, delegate },
    runningMode: "VIDEO",
    numFaces: cfg.faces,
  });
  try {
    landmarker = await FaceLandmarker.createFromOptions(fileset, opts("GPU"));
  } catch (e) {
    console.warn("GPU indisponible, repli CPU", e);
    landmarker = await FaceLandmarker.createFromOptions(fileset, opts("CPU"));
  }
}

// ---------- géométrie ----------
const smoothed = [];   // par visage : { id -> {x, y, a, w} }

function facePose(lm, W, H) {
  const P = (i) => ({ x: lm[i].x * W, y: lm[i].y * H });
  const A = P(LM.eyeOuterA), B = P(LM.eyeOuterB);
  const a = Math.atan2(B.y - A.y, B.x - A.x);
  const cA = P(LM.cheekA), cB = P(LM.cheekB);
  const faceW = Math.hypot(cB.x - cA.x, cB.y - cA.y);
  const anchor = (k) => k === "eyes" ? { x: (A.x + B.x) / 2, y: (A.y + B.y) / 2 } : P(k);
  return { a, faceW, anchor };
}

function placeProp(def, pose) {
  const { a, faceW } = pose;
  const base = pose.anchor(def.anchor);
  const [dx, dy] = def.offset || [0, 0];       // en largeurs de visage : dx vers la droite, dy vers le haut
  const right = { x: Math.cos(a), y: Math.sin(a) };
  const up = { x: Math.sin(a), y: -Math.cos(a) };
  return {
    x: base.x + (right.x * dx + up.x * dy) * faceW,
    y: base.y + (right.y * dx + up.y * dy) * faceW,
    a,
    w: faceW * def.width,
  };
}

function smooth(faceIdx, id, t) {
  const store = (smoothed[faceIdx] ||= {});
  const s = store[id];
  if (!s) return (store[id] = { ...t });
  const k = 1 - Math.min(Math.max(cfg.smooth, 0), 0.95);
  let da = t.a - s.a;
  da = Math.atan2(Math.sin(da), Math.cos(da));
  s.x += (t.x - s.x) * k; s.y += (t.y - s.y) * k;
  s.w += (t.w - s.w) * k; s.a += da * k;
  return s;
}

function drawProp(def, t) {
  const img = images[def.id];
  const h = t.w * img.naturalHeight / img.naturalWidth;
  const [px, py] = def.pivot || [0.5, 0.5];
  ctx.save();
  ctx.translate(t.x, t.y);
  ctx.rotate(t.a);
  ctx.drawImage(img, -px * t.w, -py * h, t.w, h);
  ctx.restore();
}

// ---------- boucle ----------
let lastVideoTime = -1;
let nextDetect = 0, detectMs = 0;
let faces = [];

function frame() {
  requestAnimationFrame(frame);
  render();
}

// Horloge de secours : Chrome suspend requestAnimationFrame quand l'onglet est caché
// (par ex. quand on regarde l'onglet de la vidéo). Un Worker n'est pas suspendu.
const backupClock = new Worker(URL.createObjectURL(
  new Blob(["setInterval(() => postMessage(0), 33)"], { type: "text/javascript" })));
backupClock.onmessage = () => { if (document.hidden) render(); };

function render() {
  if (!landmarker || video.readyState < 2 || !video.videoWidth) return;
  const W = video.videoWidth, H = video.videoHeight;
  if (canvas.width !== W || canvas.height !== H) { canvas.width = W; canvas.height = H; }

  // La détection est synchrone et bloque l'affichage : on la limite pour qu'elle prenne
  // au plus la moitié du temps, la vidéo et les accessoires restent fluides entre deux détections.
  const now = performance.now();
  if (video.currentTime !== lastVideoTime && now >= nextDetect) {
    lastVideoTime = video.currentTime;
    const t0 = performance.now();
    try {
      faces = landmarker.detectForVideo(video, t0).faceLandmarks || [];
      const dt = performance.now() - t0;
      detectMs = detectMs ? detectMs * 0.9 + dt * 0.1 : dt;
      nextDetect = t0 + Math.max(1000 / cfg.detectFps, 2 * detectMs);
    } catch (e) {
      status("erreur détection : " + e.message);
      console.error(e);
      faces = [];
    }
    smoothed.length = faces.length;   // oublie les visages disparus
  }

  ctx.clearRect(0, 0, W, H);
  if (cfg.mode === "composite") ctx.drawImage(video, 0, 0, W, H);

  faces.forEach((lm, i) => {
    const pose = facePose(lm, W, H);
    for (const def of propDefs) {
      if (!enabled.has(def.id) || !images[def.id]) continue;
      drawProp(def, smooth(i, def.id, placeProp(def, pose)));
    }
  });

  if (cfg.debug) drawDebug(W, H);
}

// Diagnostic (?debug=1) : points du visage, cadre de la vidéo, état de la détection.
let fpsT = performance.now(), fpsN = 0, fps = 0;
function drawDebug(W, H) {
  fpsN++;
  const now = performance.now();
  if (now - fpsT > 1000) { fps = fpsN * 1000 / (now - fpsT); fpsN = 0; fpsT = now; }
  ctx.save();
  ctx.strokeStyle = "#0f0"; ctx.lineWidth = 4; ctx.strokeRect(2, 2, W - 4, H - 4);
  ctx.fillStyle = "#0f0";
  const r = Math.max(1.5, W / 600);
  for (const lm of faces) for (const p of lm) ctx.fillRect(p.x * W - r, p.y * H - r, 2 * r, 2 * r);
  ctx.restore();
  status(`debug — vidéo ${W}×${H}, ${fps.toFixed(0)} img/s, détection ${detectMs.toFixed(0)} ms, visages : ${faces.length}, ` +
    `accessoires : ${[...enabled].filter((id) => images[id]).join(",") || "aucun"}`);
}

// ---------- panneau ----------
async function videoFilesFromServer() {
  // Lit la page d'index de `python3 -m http.server` pour lister videos/
  try {
    const html = await (await fetch("videos/")).text();
    const doc = new DOMParser().parseFromString(html, "text/html");
    return [...doc.querySelectorAll("a")].map((a) => a.getAttribute("href"))
      .filter((h) => h && VIDEO_EXT.test(h)).map((h) => "videos/" + decodeURIComponent(h));
  } catch { return []; }
}

function obsUrl() {
  const u = new URL(location.href.split("?")[0]);
  const p = u.searchParams;
  p.set("src", cfg.src);
  if (cfg.src === "webcam" && cfg.device) p.set("device", cfg.device);
  if (cfg.src === "file" && cfg.file && !cfg.file.startsWith("blob:")) p.set("file", cfg.file);
  p.set("mode", cfg.mode);
  if (cfg.mirror !== null) p.set("mirror", cfg.mirror ? "1" : "0");
  if (cfg.audio) p.set("audio", "1");
  p.set("props", [...enabled].join(","));
  if (cfg.faces > 1) p.set("faces", cfg.faces);
  if (cfg.debug) p.set("debug", "1");
  p.set("smooth", cfg.smooth);
  return u.toString();
}

async function initPanel() {
  const panel = $("panel");
  panel.hidden = !cfg.ui;
  addEventListener("keydown", (e) => { if (e.key === "h" || e.key === "H") panel.hidden = !panel.hidden; });

  const refresh = () => {
    $("camBox").hidden = cfg.src !== "webcam";
    $("fileBox").hidden = cfg.src !== "file";
    $("tabBox").hidden = cfg.src !== "tab";
    $("mirror").checked = cfg.mirror === null ? autoMirror() : cfg.mirror;
    $("smoothVal").textContent = cfg.smooth.toFixed(2);
    $("url").value = obsUrl();
  };

  $("src").value = cfg.src;
  $("mode").value = cfg.mode;
  $("audio").checked = cfg.audio;
  $("smooth").value = cfg.smooth;

  // accessoires
  for (const def of propDefs) {
    const l = document.createElement("label");
    l.innerHTML = `<input type="checkbox"> ${def.label || def.id}`;
    const cb = l.querySelector("input");
    cb.checked = enabled.has(def.id);
    cb.onchange = () => { cb.checked ? enabled.add(def.id) : enabled.delete(def.id); refresh(); };
    $("propsBox").append(l);
  }

  // vidéos du dossier
  for (const f of await videoFilesFromServer()) $("file").add(new Option(f.replace(/^videos\//, ""), f));
  if (cfg.file && ![...$("file").options].some((o) => o.value === cfg.file)) $("file").add(new Option(cfg.file, cfg.file));
  $("file").value = cfg.file;

  const fillCameras = async () => {
    const sel = $("device");
    sel.length = 1;
    for (const d of await listCameras().catch(() => [])) if (d.label) sel.add(new Option(d.label, d.label));
    sel.value = [...sel.options].some((o) => o.value === cfg.device) ? cfg.device : "";
  };
  fillCameras();   // sans attendre : enumerateDevices peut tarder
  navigator.mediaDevices?.addEventListener?.("devicechange", fillCameras);

  $("src").onchange = async (e) => { cfg.src = e.target.value; cfg.mirror = null; refresh(); await startSource(); fillCameras(); };
  $("device").onchange = (e) => { cfg.device = e.target.value; refresh(); startSource(); };
  $("file").onchange = (e) => { cfg.file = e.target.value; refresh(); startSource(); };
  $("pick").onchange = (e) => {
    const f = e.target.files[0];
    if (!f) return;
    cfg.file = URL.createObjectURL(f);
    refresh(); startSource();
  };
  $("mode").onchange = (e) => { cfg.mode = e.target.value; refresh(); };
  $("mirror").onchange = (e) => { cfg.mirror = e.target.checked; applyMirror(); refresh(); };
  $("audio").onchange = (e) => { cfg.audio = e.target.checked; video.muted = !cfg.audio || cfg.src !== "file"; refresh(); };
  $("smooth").oninput = (e) => { cfg.smooth = parseFloat(e.target.value); refresh(); };
  $("url").onfocus = (e) => e.target.select();

  refresh();
  return fillCameras;
}

// ---------- démarrage ----------
(async () => {
  try {
    status("chargement des accessoires…");
    await loadProps();
    status("chargement du modèle MediaPipe…");
    await initLandmarker();
    await startSource();
    const fillCameras = await initPanel();
    fillCameras();   // les noms de caméras ne sont visibles qu'après autorisation
    requestAnimationFrame(frame);
  } catch (e) {
    status("erreur : " + e.message);
    console.error(e);
  }
})();
