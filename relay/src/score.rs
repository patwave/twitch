//! Partition du secours : à la place de la boucle vidéo, la ligne jouée par la musique du serveur, avec son surlignage, son
//! curseur et le bandeau de la présentation. Rien n'est gravé ni mis en page ici : les images sont préparées sur le Mac
//! (bank/scoreframes.fsx) ; ce module en choisit une et dessine trois rectangles.
//!
//! La mesure, la fraction et le morceau sont lus sur le serveur de musique, plusieurs fois par seconde. L'image montre l'état
//! d'il y a `music_shift` : c'est le retard posé sur le son de secours (main.rs), donc le curseur reste avec ce qu'on entend.
//! Aucun changement n'est brusque (photosensibilité) : une ligne en remplace une autre en fondu.

use gst::prelude::*;
use gstreamer as gst;
use gstreamer_app as gst_app;
use serde_json::Value;
use std::collections::{HashMap, VecDeque};
use std::io::{Read, Write};
use std::net::{TcpStream, ToSocketAddrs};
use std::path::{Path, PathBuf};
use std::sync::atomic::{AtomicI64, Ordering};
use std::sync::{Arc, Mutex, mpsc};
use std::thread;
use std::time::{Duration, Instant};

pub struct Config {
    /// Dossier des images préparées (<morceau>/layout.json, <morceau>/<thème>/…, sides/).
    pub dir: PathBuf,
    /// Page de la partition du serveur de musique : morceau, mesure et fraction.
    pub score_url: String,
    /// Serveur de musique : ce qui joue, thème, position, suite.
    pub music_url: String,
    /// Retard propre au son de Pd entre le serveur de musique et ce relais.
    pub delay_ms: u64,
    pub width: usize,
    pub height: usize,
    pub fps: u64,
}

/// Lecture de la mesure ; entre deux, l'image calcule où l'on en est. Le reste (thème, position) change lentement.
const POLL: Duration = Duration::from_millis(100);
const SLOW_POLL: Duration = Duration::from_millis(500);
const FADE: Duration = Duration::from_millis(500);
/// Serveur de musique muet, ou plus rien qui joue : la partition reste encore ce temps, puis la boucle revient.
const HOLD: Duration = Duration::from_secs(10);

// ── images I420 ─────────────────────────────────────────────────────────────

/// Image I420, plans rangés comme GStreamer les range.
#[derive(Clone)]
struct Image {
    width: usize,
    height: usize,
    data: Vec<u8>,
}

fn up(v: usize, to: usize) -> usize {
    v.div_ceil(to) * to
}

impl Image {
    /// (début, pas, largeur, hauteur) d'un plan.
    fn plane(width: usize, height: usize, plane: usize) -> (usize, usize, usize, usize) {
        let stride = up(width, 4);
        let half = up(up(width, 2) / 2, 4);
        let luma = stride * up(height, 2);
        let rows = up(height, 2) / 2;
        match plane {
            0 => (0, stride, width, height),
            p => (luma + (p - 1) * half * rows, half, up(width, 2) / 2, rows),
        }
    }

    fn size(width: usize, height: usize) -> usize {
        let (start, stride, _, rows) = Image::plane(width, height, 2);
        start + stride * rows
    }

    fn black(width: usize, height: usize) -> Image {
        let mut data = vec![128u8; Image::size(width, height)];
        let chroma = Image::plane(width, height, 1).0;
        data[..chroma].fill(16);
        Image {
            width,
            height,
            data,
        }
    }

    fn from_buffer(width: usize, height: usize, buffer: &gst::BufferRef) -> Option<Image> {
        let map = buffer.map_readable().ok()?;
        (map.len() == Image::size(width, height)).then(|| Image {
            width,
            height,
            data: map.to_vec(),
        })
    }

    /// Pose une image, coin haut gauche en (x, y), pairs ; ce qui dépasse est coupé.
    fn paste(&mut self, other: &Image, x: usize, y: usize) {
        for p in 0..3 {
            let k = if p == 0 { 1 } else { 2 };
            let (to, to_stride, to_width, to_rows) = Image::plane(self.width, self.height, p);
            let (from, from_stride, width, rows) = Image::plane(other.width, other.height, p);
            let (x, y) = (x / k, y / k);
            let width = width.min(to_width.saturating_sub(x));
            for row in 0..rows.min(to_rows.saturating_sub(y)) {
                let a = to + (y + row) * to_stride + x;
                let b = from + row * from_stride;
                self.data[a..a + width].copy_from_slice(&other.data[b..b + width]);
            }
        }
    }

    /// Mélange deux images de même taille : 0 = la première, 1 = la seconde.
    fn blend(first: &Image, second: &Image, amount: f64) -> Image {
        let k = (amount.clamp(0.0, 1.0) * 256.0) as u32;
        let data = first
            .data
            .iter()
            .zip(&second.data)
            .map(|(a, b)| ((*a as u32 * (256 - k) + *b as u32 * k + 128) >> 8) as u8)
            .collect();
        Image {
            width: first.width,
            height: first.height,
            data,
        }
    }

    /// Rectangle de couleur, en pixels ; les bords entre deux pixels sont adoucis, si bien que le curseur glisse.
    fn fill(&mut self, r: Rect, colour: &Colour) {
        for p in 0..3 {
            let k = if p == 0 { 1.0 } else { 2.0 };
            let (start, stride, width, rows) = Image::plane(self.width, self.height, p);
            let (l, r_, t, b) = (r.l / k, r.r / k, r.t / k, r.b / k);
            let columns = l.max(0.0) as usize..(r_.max(0.0).ceil() as usize).min(width);
            let lines = t.max(0.0) as usize..(b.max(0.0).ceil() as usize).min(rows);
            let cover = |i: usize, from: f64, to: f64| {
                (to.min(i as f64 + 1.0) - from.max(i as f64)).clamp(0.0, 1.0)
            };
            for y in lines {
                let line = cover(y, t, b) * colour.alpha;
                for x in columns.clone() {
                    let a = line * cover(x, l, r_);
                    let v = &mut self.data[start + y * stride + x];
                    *v = (*v as f64 + (colour.yuv[p] - *v as f64) * a).round() as u8;
                }
            }
        }
    }
}

#[derive(Clone, Copy)]
struct Rect {
    l: f64,
    r: f64,
    t: f64,
    b: f64,
}

struct Colour {
    yuv: [f64; 3],
    alpha: f64,
}

impl Colour {
    /// [rouge, vert, bleu, opacité] (0 à 255, 0 à 1) vers BT.709 en plage réduite, comme les images décodées.
    fn read(v: &Value) -> Option<Colour> {
        let c: Vec<f64> = v.as_array()?.iter().filter_map(Value::as_f64).collect();
        let [r, g, b, alpha] = c[..] else { return None };
        let (r, g, b) = (r / 255.0, g / 255.0, b / 255.0);
        let y = 0.2126 * r + 0.7152 * g + 0.0722 * b;
        Some(Colour {
            yuv: [
                16.0 + 219.0 * y,
                128.0 + 224.0 * (b - y) / 1.8556,
                128.0 + 224.0 * (r - y) / 1.5748,
            ],
            alpha,
        })
    }
}

/// Décode un PNG à l'échelle demandée.
fn decode(file: &Path, scale: f64) -> Option<Image> {
    let launch = |caps: &str| {
        let line = format!(
            "filesrc name=file ! pngdec ! videoconvert ! videoscale ! video/x-raw,format=I420,colorimetry=bt709,pixel-aspect-ratio=1/1{caps} ! appsink name=sink sync=false"
        );
        let pipeline = gst::parse::launch(&line)
            .ok()?
            .downcast::<gst::Pipeline>()
            .ok()?;
        pipeline
            .by_name("file")?
            .set_property("location", file.to_str()?);
        let sink = pipeline
            .by_name("sink")?
            .downcast::<gst_app::AppSink>()
            .ok()?;
        pipeline.set_state(gst::State::Playing).ok()?;
        let sample = sink.try_pull_sample(gst::ClockTime::from_seconds(5));
        let _ = pipeline.set_state(gst::State::Null);
        sample
    };
    // taille du fichier : dans l'en-tête du PNG
    let mut head = [0u8; 24];
    std::fs::File::open(file).ok()?.read_exact(&mut head).ok()?;
    let side = |at: usize| u32::from_be_bytes([head[at], head[at + 1], head[at + 2], head[at + 3]]);
    let fit = |v: u32| even(v as f64 * scale);
    let (width, height) = (fit(side(16)), fit(side(20)));
    let sample = launch(&format!(",width={width},height={height}"))?;
    Image::from_buffer(width, height, sample.buffer()?)
}

fn even(v: f64) -> usize {
    (v / 2.0).round() as usize * 2
}

/// Images décodées à côté : l'image du flux n'attend jamais un fichier.
struct Images {
    wanted: mpsc::Sender<PathBuf>,
    ready: Arc<Mutex<HashMap<PathBuf, Option<Arc<Image>>>>>,
    asked: VecDeque<PathBuf>,
}

impl Images {
    const KEPT: usize = 16;

    fn new(scale: f64) -> Images {
        let (wanted, requests) = mpsc::channel::<PathBuf>();
        let ready = Arc::new(Mutex::new(HashMap::new()));
        let store = ready.clone();
        thread::spawn(move || {
            for file in requests {
                let image = decode(&file, scale).map(Arc::new);
                if image.is_none() {
                    log!("score: cannot read {}", file.display());
                }
                store.lock().unwrap().insert(file, image);
            }
        });
        Images {
            wanted,
            ready,
            asked: VecDeque::new(),
        }
    }

    /// None : pas encore décodée ; Some(None) : illisible.
    fn get(&mut self, file: &Path) -> Option<Option<Arc<Image>>> {
        if let Some(i) = self.asked.iter().position(|f| f == file) {
            let f = self.asked.remove(i).expect("position");
            self.asked.push_back(f);
        } else {
            let _ = self.wanted.send(file.to_path_buf());
            self.asked.push_back(file.to_path_buf());
        }
        let mut ready = self.ready.lock().unwrap();
        while self.asked.len() > Images::KEPT {
            // pas encore décodée : on la garde, sinon elle arriverait après son oubli et resterait
            if !ready.contains_key(&self.asked[0]) {
                break;
            }
            let old = self.asked.pop_front().expect("not empty");
            ready.remove(&old);
        }
        ready.get(file).cloned()
    }
}

// ── place des mesures (layout.json) ─────────────────────────────────────────

/// Une mesure sur une ligne ; une mesure étalée sur plusieurs lignes en a plusieurs.
struct Row {
    view: usize,
    area: Rect,
    from: f64,
    /// (fraction de la mesure, abscisse)
    path: Vec<(f64, f64)>,
}

struct Layout {
    views: usize,
    band_top: usize,
    side_left: usize,
    line_top: f64,
    passages: Vec<(i64, i64)>,
    bars: HashMap<i64, Vec<Row>>,
    /// thème → surlignage, curseur
    colours: HashMap<String, (Colour, Colour)>,
}

impl Layout {
    fn read(file: &Path, width: usize) -> Option<Layout> {
        let v: Value = serde_json::from_str(&std::fs::read_to_string(file).ok()?).ok()?;
        let k = width as f64 / v["width"].as_f64()?;
        let row = |r: &Value| {
            let at = |name: &str| r[name].as_f64().map(|n| n * k);
            Some(Row {
                view: r["view"].as_u64()? as usize,
                area: Rect {
                    l: at("l")?,
                    r: at("r")?,
                    t: at("t")?,
                    b: at("b")?,
                },
                from: r["from"].as_f64()?,
                path: r["path"]
                    .as_array()?
                    .iter()
                    .filter_map(|p| Some((p[0].as_f64()?, p[1].as_f64()? * k)))
                    .collect(),
            })
        };
        Some(Layout {
            views: v["views"].as_u64()? as usize,
            band_top: even(v["band_top"].as_f64()? * k),
            side_left: even(v["side_left"].as_f64()? * k),
            line_top: v["line_top"].as_f64()? * k,
            passages: v["passages"]
                .as_array()?
                .iter()
                .filter_map(|p| Some((p[0].as_i64()?, p[1].as_i64()?)))
                .collect(),
            bars: v["bars"]
                .as_object()?
                .iter()
                .filter_map(|(n, rows)| {
                    let rows: Vec<Row> = rows.as_array()?.iter().filter_map(row).collect();
                    (!rows.is_empty()).then_some((n.parse().ok()?, rows))
                })
                .collect(),
            colours: v["colours"]
                .as_object()?
                .iter()
                .filter_map(|(t, c)| {
                    Some((
                        t.clone(),
                        (Colour::read(&c["highlight"])?, Colour::read(&c["cursor"])?),
                    ))
                })
                .collect(),
        })
    }

    /// Ligne où l'on en est, et abscisse du curseur.
    fn place(&self, bar: i64, fraction: f64) -> Option<(&Row, f64)> {
        let rows = self.bars.get(&bar)?;
        let row = rows
            .iter()
            .rev()
            .find(|r| r.from <= fraction + 1e-6)
            .unwrap_or(&rows[0]);
        let after = row.path.iter().position(|p| p.0 > fraction);
        let x = match after {
            Some(0) => row.path[0].1,
            Some(i) => {
                let (a, b) = (row.path[i - 1], row.path[i]);
                a.1 + (b.1 - a.1) * (fraction - a.0) / (b.0 - a.0)
            }
            None => row.path.last().map_or(row.area.l, |p| p.1),
        };
        Some((row, x))
    }

    /// Bandeau du passage : le n-ième, ou 0 hors de tout passage.
    fn band(&self, bar: i64) -> usize {
        self.passages
            .iter()
            .position(|(a, b)| (*a..=*b).contains(&bar))
            .map_or(0, |i| i + 1)
    }
}

// ── état du serveur de musique ──────────────────────────────────────────────

#[derive(Clone, Default)]
struct State {
    /// nom du morceau, sans extension ; vide si rien ne joue
    movement: String,
    theme: String,
    bar: i64,
    fraction: f64,
    /// part du morceau déjà jouée
    progress: f64,
}

/// GET tout simple (HTTP/1.0, sans TLS : le serveur de musique est sur la même machine).
fn get(url: &str) -> Option<Value> {
    let (host, path) = url.strip_prefix("http://")?.split_once('/')?;
    let limit = Duration::from_millis(1000);
    let mut stream =
        TcpStream::connect_timeout(&host.to_socket_addrs().ok()?.next()?, limit).ok()?;
    stream.set_read_timeout(Some(limit)).ok()?;
    let host = if host.contains(':') {
        host.to_string()
    } else {
        format!("{host}:80")
    };
    // en un seul envoi : write! sur la connexion ferait un paquet par morceau de texte
    stream
        .write_all(format!("GET /{path} HTTP/1.0\r\nHost: {host}\r\n\r\n").as_bytes())
        .ok()?;
    let mut answer = Vec::new();
    stream.read_to_end(&mut answer).ok()?;
    let body = answer.windows(4).position(|w| w == b"\r\n\r\n")? + 4;
    serde_json::from_slice(&answer[body..]).ok()
}

/// Morceau (sans son empreinte de gravure), mesure et fraction, d'après la page de la partition.
fn read_place(c: &Config) -> Option<State> {
    let v = get(&format!("{}/state", c.score_url))?;
    let id = v["id"].as_str()?;
    // pas gravé sur ce serveur : cela ne change rien aux images préparées
    let id = id.trim_end_matches("-pending").trim_end_matches("-none");
    Some(State {
        movement: id.rsplit_once('-').map_or("", |(name, _)| name).to_string(),
        bar: v["bar"].as_i64()?,
        fraction: v["fraction"].as_f64()?,
        ..State::default()
    })
}

/// Thème et part déjà jouée du morceau ; None dedans : rien ne joue.
fn read_music(c: &Config) -> Option<Option<(String, f64)>> {
    let v = get(&format!("{}/api/music/state", c.music_url))?;
    let (position, duration) = (v["position"].as_f64()?, v["duration"].as_f64()?);
    let progress = if duration > 0.0 {
        (position / duration).clamp(0.0, 1.0)
    } else {
        0.0
    };
    Some(
        v["playing"]
            .as_bool()?
            .then(|| (v["theme"].as_str().unwrap_or("").to_string(), progress)),
    )
}

/// Titre du morceau suivant, dans l'ordre de la présentation (osc/wwwroot/stage.html, loadNext) ; vide si l'on ne sait pas.
fn read_next(c: &Config) -> Option<String> {
    let v = get(&format!("{}/api/music/arrangements", c.music_url))?;
    let first = |list: &Value| list[0]["title"].as_str().map(str::to_string);
    let queued = || {
        let id = v["queue"].get(0)?;
        v["items"].as_array()?.iter().find(|a| a["id"] == *id)?["title"]
            .as_str()
            .map(str::to_string)
    };
    let submitted = v["submitted"].as_bool().unwrap_or(false);
    let talk = || {
        (v["conversation"]["on"] == Value::Bool(true))
            .then(|| first(&v["conversation"]["next"]))
            .flatten()
    };
    let head = if submitted {
        queued().or_else(|| first(&v["asked"]))
    } else {
        first(&v["asked"]).or_else(queued)
    };
    head.or_else(|| first(&v["chain"]))
        .or_else(talk)
        .or_else(|| v["background"].as_str().map(str::to_string))
}

/// États récents, avec l'instant où chacun a été lu.
type History = Arc<Mutex<VecDeque<(Instant, State)>>>;

fn follow(c: Arc<Config>, history: History, next: Arc<Mutex<String>>) {
    let config = c.clone();
    thread::spawn(move || {
        loop {
            if let Some(title) = read_next(&config) {
                *next.lock().unwrap() = title;
            }
            thread::sleep(Duration::from_secs(3));
        }
    });
    thread::spawn(move || {
        let mut answering = true;
        let mut answered = Instant::now();
        let mut music = None;
        let mut music_read = Instant::now() - SLOW_POLL;
        loop {
            let start = Instant::now();
            if music_read.elapsed() >= SLOW_POLL {
                if let Some(m) = read_music(&c) {
                    music = m;
                }
                music_read = start;
            }
            let asked = Instant::now();
            let state = read_place(&c).map(|s| match &music {
                Some((theme, progress)) => State {
                    theme: theme.clone(),
                    progress: *progress,
                    ..s
                },
                None => State::default(),
            });
            if state.is_some() {
                answered = Instant::now();
            }
            if answering != (answered.elapsed() < Duration::from_secs(2)) {
                answering = !answering;
                log!(
                    "score: music server {}",
                    if answering {
                        "answering"
                    } else {
                        "not answering"
                    }
                );
            }
            if let Some(s) = state {
                let mut h = history.lock().unwrap();
                h.push_back((asked + asked.elapsed() / 2, s));
                // le plus long retard du son de secours, et de la marge
                while h
                    .front()
                    .is_some_and(|(t, _)| t.elapsed() > Duration::from_secs(60))
                {
                    h.pop_front();
                }
            }
            thread::sleep(POLL.saturating_sub(start.elapsed()));
        }
    });
}

/// État à un instant passé ; entre deux lectures, la fraction avance régulièrement. None : rien de connu, ou trop vieux.
fn state_at(history: &VecDeque<(Instant, State)>, when: Instant) -> Option<State> {
    let i = history.partition_point(|(t, _)| *t <= when);
    let (t, before) = history.get(i.checked_sub(1)?)?;
    if when - *t > HOLD {
        return None;
    }
    let mut state = before.clone();
    if let Some((u, after)) = history.get(i) {
        let k = (when - *t).as_secs_f64() / (*u - *t).as_secs_f64().max(1e-6);
        let step = (after.bar - before.bar) as f64 + after.fraction - before.fraction;
        // deux mesures au plus, le temps d'une ou deux lectures manquées : au-delà, on a sauté ailleurs dans le morceau
        if before.bar >= 0 && after.movement == before.movement && (0.0..2.5).contains(&step) {
            let at = before.fraction + k * step;
            state.bar += at as i64;
            state.fraction = at.fract();
            state.progress += k * (after.progress - before.progress).max(0.0);
        }
    }
    Some(state)
}

// ── image du secours ────────────────────────────────────────────────────────

/// Ce qui est montré : change = fondu.
#[derive(Clone, PartialEq)]
struct Scene {
    movement: String,
    theme: String,
    view: usize,
    band: usize,
    side: usize,
}

/// Envoie l'image du secours dans `appsrc` : la partition quand le morceau joué en a une, sinon la boucle vidéo, dont la
/// dernière image arrive dans `loop_frame`.
pub fn run(
    c: Config,
    appsrc: gst_app::AppSrc,
    loop_frame: Arc<Mutex<Option<gst::Buffer>>>,
    music_shift: Arc<AtomicI64>,
) {
    let c = Arc::new(c);
    let history: History = Arc::default();
    let next = Arc::new(Mutex::new(String::new()));
    follow(c.clone(), history.clone(), next.clone());
    thread::spawn(move || {
        let sides: Vec<String> = std::fs::read_to_string(c.dir.join("sides/sides.json"))
            .ok()
            .and_then(|t| serde_json::from_str(&t).ok())
            .unwrap_or_default();
        // images préparées à la taille du premier morceau venu (toutes les mêmes)
        let mut images: Option<Images> = None;
        let mut layouts: HashMap<String, Option<Layout>> = HashMap::new();
        let mut scene: Option<Scene> = None; // None : la boucle
        let mut base = Image::black(c.width, c.height); // image de la scène, sans surlignage ni curseur
        let mut before = base.clone(); // image d'où part le fondu
        let mut sent = base.clone(); // dernière image envoyée
        let mut changed = Instant::now() - FADE;
        let mut heard = Instant::now() - HOLD; // dernière fois qu'un morceau jouait
        let mut last_movement = String::new();
        let frame = Duration::from_nanos(1_000_000_000 / c.fps);
        let mut due = Instant::now();
        loop {
            due += frame;
            let now = Instant::now();
            if due > now {
                thread::sleep(due - now);
            } else if now - due > Duration::from_secs(1) {
                due = now; // machine figée un moment : ne pas rattraper en rafale
            }
            let now = Instant::now();
            let late = Duration::from_millis(c.delay_ms)
                + Duration::from_nanos(music_shift.load(Ordering::Relaxed).max(0) as u64);
            let state = now
                .checked_sub(late)
                .and_then(|t| state_at(&history.lock().unwrap(), t))
                .filter(|s| !s.movement.is_empty());

            // le fond de la scène en cours, s'il s'agit de la boucle, bouge
            if scene.is_none() {
                let frame = loop_frame.lock().unwrap().clone();
                if let Some(i) = frame.and_then(|b| Image::from_buffer(c.width, c.height, &b)) {
                    base = i;
                }
            }
            let mut drawn: Option<(Rect, f64, f64)> = None;
            match &state {
                Some(s) => {
                    heard = now;
                    if s.movement != last_movement {
                        last_movement = s.movement.clone();
                        let file = c.dir.join(&s.movement).join("layout.json");
                        let layout = Layout::read(&file, c.width);
                        if images.is_none() && layout.is_some() {
                            let v: Option<Value> = std::fs::read_to_string(&file)
                                .ok()
                                .and_then(|t| serde_json::from_str(&t).ok());
                            let width = v
                                .and_then(|v| v["width"].as_f64())
                                .unwrap_or(c.width as f64);
                            images = Some(Images::new(c.width as f64 / width));
                        }
                        log!(
                            "score: {} {}",
                            s.movement,
                            if layout.is_some() {
                                "shown"
                            } else {
                                "has no prepared score, loop video instead"
                            }
                        );
                        layouts.clear();
                        layouts.insert(s.movement.clone(), layout);
                    }
                    if let (Some(Some(l)), Some(images)) =
                        (layouts.get(&s.movement), images.as_mut())
                    {
                        let place = l.place(s.bar, s.fraction);
                        let same = scene.as_ref().filter(|x| x.movement == s.movement);
                        let title = next.lock().unwrap().clone();
                        let wanted = Scene {
                            movement: s.movement.clone(),
                            theme: if l.colours.contains_key(&s.theme) {
                                s.theme.clone()
                            } else {
                                "dark".into()
                            },
                            // une mesure sans place (fin d'une cadence) garde la ligne d'avant
                            view: place
                                .as_ref()
                                .map_or(same.map_or(0, |x| x.view), |(r, _)| r.view),
                            band: l.band(s.bar),
                            side: sides.iter().position(|t| *t == title).unwrap_or(0),
                        };
                        let view = |k: usize| {
                            c.dir
                                .join(&wanted.movement)
                                .join(&wanted.theme)
                                .join(format!("view-{k:03}.png"))
                        };
                        if scene.as_ref() != Some(&wanted) {
                            let parts = [
                                images.get(&view(wanted.view)),
                                images.get(
                                    &c.dir
                                        .join(&wanted.movement)
                                        .join(&wanted.theme)
                                        .join(format!("band-{:02}.png", wanted.band)),
                                ),
                                images.get(
                                    &c.dir
                                        .join("sides")
                                        .join(&wanted.theme)
                                        .join(format!("{:03}.png", wanted.side)),
                                ),
                            ];
                            // toutes prêtes (une illisible laisse du noir) : on change ; sinon la scène d'avant reste
                            if let [Some(page), Some(band), Some(side)] = parts {
                                let mut image = Image::black(c.width, c.height);
                                for (part, x, y) in [
                                    (page, 0, 0),
                                    (band, 0, l.band_top),
                                    (side, l.side_left, l.band_top),
                                ] {
                                    if let Some(part) = part {
                                        image.paste(&part, x, y);
                                    }
                                }
                                before = sent.clone();
                                base = image;
                                changed = now;
                                if wanted.view + 1 < l.views {
                                    images.get(&view(wanted.view + 1)); // la ligne d'après, décodée d'avance
                                }
                                scene = Some(wanted);
                            }
                        }
                        if let (Some(x), Some((row, at))) = (&scene, place)
                            && x.movement == s.movement
                            && x.view == row.view
                        {
                            drawn = Some((row.area, at, s.progress));
                        }
                    } else if scene.is_some() {
                        before = sent.clone();
                        changed = now;
                        scene = None;
                    }
                }
                None if scene.is_some() && now - heard > HOLD => {
                    log!("score: nothing playing, loop video");
                    before = sent.clone();
                    changed = now;
                    scene = None;
                    last_movement.clear();
                }
                None => {}
            }

            let fade = (now - changed).as_secs_f64() / FADE.as_secs_f64();
            let mut image = base.clone();
            if let (Some((area, x, progress)), Some(s)) = (drawn, &scene)
                && let Some(Some(l)) = layouts.get(&s.movement)
                && let Some((highlight, cursor)) = l.colours.get(&s.theme)
            {
                let k = c.width as f64 / 1280.0;
                image.fill(area, highlight);
                image.fill(
                    Rect {
                        l: x,
                        r: x + 2.0 * k,
                        ..area
                    },
                    cursor,
                );
                image.fill(
                    Rect {
                        l: 0.0,
                        r: progress * c.width as f64,
                        t: l.line_top,
                        b: l.line_top + 2.0 * k,
                    },
                    cursor,
                );
            }
            if fade < 1.0 {
                image = Image::blend(&before, &image, fade);
            }
            sent.data.copy_from_slice(&image.data);
            if appsrc
                .push_buffer(gst::Buffer::from_mut_slice(image.data))
                .is_err()
            {
                return; // pipeline principal arrêté
            }
        }
    });
}
