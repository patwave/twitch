// Relais SRT → RTMP avec fondu vers le secours du serveur (boucle vidéo, playlist) quand l'entrée tombe.
//
// fallbacksrc relance l'écoute SRT ; tout est réencodé (x264 + AAC) pour que Twitch reçoive un flux continu.
// Le secours ne passe plus par fallbacksrc : la boucle vidéo et la playlist sont lues par ce programme, en
// continu, et mélangées à l'entrée ; il règle lui-même l'opacité et les volumes, ce que gst-launch ne sait
// pas faire :
//
//   noir continu ─────────────────────────────┐
//   boucle vidéo du serveur ──────────────────┼─► compositor ─► x264 ─┐
//   entrée SRT (image) ─► opacité « live » ───┘                       │
//                                                                     ├─► flvmux ─► RTMP
//   entrée SRT (son)    ─► volume « live »    ─┐                       │
//   playlist du serveur ─► volume « secours » ─┼─► audiomixer ─► AAC ─┘
//   silence continu ──────────────────────────┘
//
// Volumes et opacité sont des propriétés des pads des mélangeurs, pilotées par des contrôleurs sur l'horloge
// du flux. Le direct est retardé de LIVE_DELAY_MS : à la coupure, il reste de quoi faire un vrai fondu croisé.
//
// Présence de l'entrée : mesurée sur les tampons qui arrivent aux pads principaux des fallbackswitch
// internes de fallbacksrc (priorité 0). L'aiguillage de fallbacksrc ne revient au secours que ~5 s après
// une coupure (délai de SRT pour déclarer le pair perdu, mesuré le 2026-12-19) ; la surveillance des
// tampons réagit après LOSS_MS, et le fondu croisé est placé sur la fin de l'entrée encore en réserve.

use gstreamer as gst;
use gstreamer::prelude::*;
use gstreamer_app as gst_app;
use gstreamer_controller as gst_controller;
use gstreamer_controller::prelude::*;
use std::env;
use std::path::PathBuf;
use std::sync::atomic::{AtomicI64, AtomicU64, Ordering};
use std::sync::{Arc, Mutex};
use std::thread;
use std::time::{Duration, Instant};

fn var(name: &str, default: &str) -> String {
    env::var(name).unwrap_or_else(|_| default.to_string())
}

fn num(name: &str, default: u64) -> u64 {
    match env::var(name) {
        Ok(v) => v
            .parse()
            .unwrap_or_else(|_| panic!("{name} must be a whole number, got {v:?}")),
        Err(_) => default,
    }
}

fn gain(name: &str, default: f64) -> f64 {
    match env::var(name) {
        Ok(v) => v
            .parse()
            .unwrap_or_else(|_| panic!("{name} must be a number, got {v:?}")),
        Err(_) => default,
    }
}

struct Config {
    rtmp_url: String,
    passphrase: String,
    srt_port: u64,
    srt_latency_ms: u64,
    loop_file: String,
    music_dir: String,
    /// Port RTP du son de secours venu du serveur de musique (server/ : Pd, en L16) ; 0 = la playlist.
    music_rtp_port: u64,
    width: u64,
    height: u64,
    fps: u64,
    video_kbps: u64,
    audio_kbps: u64,
    fallback_timeout_ms: u64,
    restart_timeout_ms: u64,
    mux_latency_ms: u64,
    loss_ms: u64,
    stable_ms: u64,
    max_gap_ms: u64,
    fade_in_ms: u64,
    crossfade_ms: u64,
    live_delay_ms: u64,
    music_gain: f64,
    music_delay_ms: u64,
    music_delay_file: String,
    /// Images préparées de la partition (bank/scoreframes.fsx), montrées à la place de la boucle ; vide = la boucle seule.
    score_dir: String,
    score_url: String,
    music_url: String,
    score_delay_ms: u64,
}

impl Config {
    fn from_env() -> Config {
        Config {
            rtmp_url: env::var("RTMP_URL").expect("RTMP_URL is required"),
            passphrase: env::var("SRT_PASSPHRASE").expect("SRT_PASSPHRASE is required"),
            srt_port: num("SRT_PORT", 9000),
            srt_latency_ms: num("SRT_LATENCY_MS", 2000),
            loop_file: var("LOOP_FILE", "/loop/loop.mp4"),
            music_dir: var("MUSIC_DIR", "/music"),
            music_rtp_port: num("MUSIC_RTP_PORT", 0),
            width: num("WIDTH", 1280),
            height: num("HEIGHT", 720),
            fps: num("FPS", 30),
            video_kbps: num("VIDEO_KBPS", 2500),
            audio_kbps: num("AUDIO_KBPS", 160),
            fallback_timeout_ms: num("FALLBACK_TIMEOUT_MS", 2000),
            // Délai sans image décodée avant de relancer l'écoute SRT : doit couvrir la poignée de main
            // et la première image clé. À 1 s, la connexion était coupée avant d'avoir produit ; à 5 s,
            // une connexion d'OBS était coupée en boucle toutes les 6 s (mesuré sur Oracle).
            restart_timeout_ms: num("RESTART_TIMEOUT_MS", 10000),
            // Attente des mélangeurs : à la bascule, les données arrivent en retard (délai de bascule +
            // latence) ; sans marge, audiomixer et flvmux les jettent et Twitch reçoit un trou.
            mux_latency_ms: num("MUX_LATENCY_MS", 3000),
            loss_ms: num("LOSS_MS", 1000),
            // Retour au direct : l'image et le son doivent arriver, chacun sans trou de plus de MAX_GAP_MS, pendant
            // STABLE_MS. Avant, un seul des deux suffisait et un trou plus court que LOSS_MS ne comptait pas : le
            // fondu partait vers une entrée encore hachée (2026-12-21, trous de 4,9 s pendant et après le fondu).
            stable_ms: num("STABLE_MS", 5000),
            max_gap_ms: num("MAX_GAP_MS", 300),
            fade_in_ms: num("FADE_IN_MS", 1000),
            crossfade_ms: num("CROSSFADE_MS", 3000),
            // Retard volontaire du direct : la réserve qui permet un vrai fondu croisé à la coupure. Doit
            // couvrir LOSS_MS + FADE_IN_MS ; la marge de 500 ms absorbe le retard de constat de la perte.
            live_delay_ms: num(
                "LIVE_DELAY_MS",
                num("LOSS_MS", 1000) + num("FADE_IN_MS", 1000) + 500,
            ),
            music_gain: gain("MUSIC_GAIN", 1.0),
            // Son de Pd du serveur (MUSIC_RTP_PORT) : avance du direct sur lui, hors décalage des pads (encodage
            // d'OBS, transport SRT, départ du Mac après le cerveau) ; à peu près la latence SRT d'OBS. Valeur de départ :
            // MUSIC_DELAY_FILE la remplace en marche.
            music_delay_ms: num("MUSIC_DELAY_MS", 0),
            // Fichier relu chaque seconde pour changer MUSIC_DELAY_MS sans redémarrer (écrit par le dock, par SSH) :
            // un nombre de millisecondes. Absent ou illisible : la valeur garde son dernier réglage.
            music_delay_file: var("MUSIC_DELAY_FILE", "/state/music-delay-ms"),
            score_dir: var("SCORE_DIR", ""),
            score_url: var("SCORE_URL", "http://127.0.0.1:9180"),
            music_url: var("MUSIC_URL", "http://127.0.0.1:3000"),
            // Le son de Pd met ce temps à arriver ici (JACK, ffmpeg, RTP) ; il laisse aussi lire deux états et passer de l'un à l'autre.
            score_delay_ms: num("SCORE_DELAY_MS", 150),
        }
    }
}

static START: std::sync::OnceLock<Instant> = std::sync::OnceLock::new();

/// Millisecondes depuis le départ du programme.
fn now_ms() -> u64 {
    START.get_or_init(Instant::now).elapsed().as_millis() as u64
}

/// Ligne de journal horodatée (secondes depuis le départ), pour suivre un essai en direct.
macro_rules! log {
    ($($arg:tt)*) => { println!("[{:7.1}s] {}", $crate::now_ms() as f64 / 1000.0, format!($($arg)*)) };
}

mod score;

const AUDIO_CAPS: &str = "audio/x-raw,format=S16LE,layout=interleaved,rate=48000,channels=2";

fn video_caps(c: &Config) -> String {
    format!(
        "video/x-raw,format=I420,width={},height={},framerate={}/1,pixel-aspect-ratio=1/1",
        c.width, c.height, c.fps
    )
}

fn pipeline_description(c: &Config) -> String {
    let ms = |v: u64| v * 1_000_000;
    let fallback = if std::path::Path::new(&c.loop_file).is_file() {
        format!("fallback-uri=file://{}", c.loop_file)
    } else {
        String::new()
    };
    let gop = c.fps * 2; // Twitch demande une image clé toutes les 2 s
    format!(
        "fallbacksrc name=src \
           uri=\"srt://:{port}?mode=listener&passphrase={pass}&latency={lat}\" {fallback} \
           immediate-fallback=true restart-on-eos=true \
           timeout={timeout} restart-timeout={restart} retry-timeout=18446744073709551614 \
         videotestsrc is-live=true pattern=black ! {vcaps} ! comp.sink_0 \
         appsrc name=loop is-live=true format=time do-timestamp=true caps=\"{vcaps}\" \
           ! queue max-size-time=0 max-size-buffers=0 max-size-bytes=0 ! comp.sink_1 \
         src.video_0 ! queue name=live_vq leaky=downstream max-size-buffers=0 max-size-bytes=0 max-size-time={qtime} ! videoconvert ! videoscale ! videorate ! {vcaps} ! comp.sink_2 \
         compositor name=comp background=black latency={mux} \
           sink_0::zorder=0 sink_1::zorder=1 sink_2::zorder=2 sink_2::alpha=0 \
           ! videoconvert ! {vcaps} \
           ! x264enc tune=zerolatency speed-preset=veryfast bitrate={vk} key-int-max={gop} \
           ! video/x-h264,profile=main ! h264parse ! queue ! mux. \
         src.audio_0 ! queue name=live_aq leaky=downstream max-size-buffers=0 max-size-bytes=0 max-size-time={qtime} ! audioconvert ! audioresample ! {caps} ! amix.sink_1 \
         {music} ! queue max-size-time=0 max-size-buffers=0 max-size-bytes=0 ! amix.sink_2 \
         audiotestsrc is-live=true wave=silence ! {caps} ! amix.sink_0 \
         audiomixer name=amix latency={mux} sink_1::volume=0 sink_2::volume=0 \
           ! avenc_aac bitrate={ab} ! aacparse ! queue ! mux. \
         flvmux name=mux streamable=true latency={mux} ! rtmp2sink location=\"{rtmp}\"",
        port = c.srt_port,
        pass = c.passphrase,
        lat = c.srt_latency_ms,
        timeout = ms(c.fallback_timeout_ms),
        restart = ms(c.restart_timeout_ms),
        vcaps = video_caps(c),
        // Les files de l'entrée gardent la réserve du retard (décalage des pads) en plus de la marge.
        qtime = ms(c.mux_latency_ms + c.live_delay_ms + 4000),
        vk = c.video_kbps,
        caps = AUDIO_CAPS,
        mux = ms(c.mux_latency_ms),
        ab = c.audio_kbps * 1000,
        // secours sonore : le son de Pd en RTP (serveur de musique), sinon la playlist lue par run_feeder.
        // Sans paquets RTP (serveur de musique arrêté), l'entrée se tait : audiomixer continue sans elle.
        music = if c.music_rtp_port > 0 {
            format!(
                "udpsrc port={p} caps=\"application/x-rtp,media=audio,clock-rate=48000,encoding-name=L16,channels=2\" \
                   ! rtpjitterbuffer latency=200 ! rtpL16depay ! audioconvert ! audioresample ! {AUDIO_CAPS}",
                p = c.music_rtp_port
            )
        } else {
            format!(
                "appsrc name=music is-live=true format=time do-timestamp=true caps={AUDIO_CAPS}"
            )
        },
        rtmp = c.rtmp_url,
    )
}

/// Fichiers audio du dossier, triés par nom.
fn playlist(dir: &str) -> Vec<PathBuf> {
    let exts = ["mp3", "ogg", "oga", "opus", "flac", "wav", "m4a", "aac"];
    let mut files: Vec<PathBuf> = std::fs::read_dir(dir)
        .map(|rd| {
            rd.filter_map(|e| e.ok().map(|e| e.path()))
                .filter(|p| {
                    p.extension()
                        .and_then(|e| e.to_str())
                        .map(|e| exts.contains(&e.to_ascii_lowercase().as_str()))
                        .unwrap_or(false)
                })
                .collect()
        })
        .unwrap_or_default();
    files.sort();
    files
}

/// Lit des fichiers en boucle, en temps réel (appsink synchronisé sur sa propre horloge), et pousse ce qui
/// est décodé à `push` (un appsrc du pipeline principal), qui rend faux quand le pipeline est arrêté. `list` redonne les fichiers à chaque tour ; `chain` est
/// la suite du décodeur jusqu'au format attendu. Un fichier illisible est sauté.
fn run_feeder(
    label: &'static str,
    list: impl Fn() -> Vec<PathBuf> + Send + 'static,
    empty: String,
    raw: &'static str,
    chain: String,
    push: impl Fn(gst::Buffer) -> bool + Send + 'static,
) {
    thread::spawn(move || {
        let mut last_name = String::new();
        loop {
            let files = list();
            if files.is_empty() {
                log!("{label}: {empty} (checking again in 30 s)");
                last_name.clear();
                thread::sleep(Duration::from_secs(30));
                continue;
            }
            for file in files {
                let name = file
                    .file_name()
                    .map(|n| n.to_string_lossy().to_string())
                    .unwrap_or_default();
                let uri = match gst::glib::filename_to_uri(&file, None) {
                    Ok(u) => u,
                    Err(_) => continue,
                };
                // Le flux voulu va à l'appsink, l'autre (son d'un mp4, pochette d'un mp3) à un fakesink : laissé
                // sans sortie, sa file se remplissait et bloquait tout le décodage (mesuré : aucune image de la
                // boucle poussée). Sans autre flux, ce second lien reste inutilisé (async=false : le fakesink ne bloque pas le démarrage).
                let other = if raw.starts_with("audio") {
                    "video/x-raw"
                } else {
                    "audio/x-raw"
                };
                let desc = format!(
                    "uridecodebin uri=\"{uri}\" name=d \
                     d. ! {raw} ! queue ! {chain} ! appsink name=sink sync=true \
                     d. ! {other} ! queue ! fakesink sync=false async=false"
                );
                let player = match gst::parse::launch(&desc) {
                    Ok(p) => p.downcast::<gst::Pipeline>().expect("pipeline"),
                    Err(e) => {
                        log!("{label}: cannot play {name}: {e}");
                        continue;
                    }
                };
                let sink = player
                    .by_name("sink")
                    .and_then(|s| s.downcast::<gst_app::AppSink>().ok())
                    .expect("appsink");
                if player.set_state(gst::State::Playing).is_err() {
                    log!("{label}: cannot play {name}");
                    let _ = player.set_state(gst::State::Null);
                    continue;
                }
                if name != last_name {
                    log!("{label}: playing {name}");
                    last_name = name.clone();
                }
                while let Ok(sample) = sink.pull_sample() {
                    if let Some(buffer) = sample.buffer() {
                        // L'appsrc horodate à l'arrivée (do-timestamp) : on retire les horodatages du fichier.
                        let mut copy = buffer.copy();
                        {
                            let b = copy.get_mut().expect("writable copy");
                            b.set_pts(gst::ClockTime::NONE);
                            b.set_dts(gst::ClockTime::NONE);
                        }
                        if !push(copy) {
                            let _ = player.set_state(gst::State::Null);
                            return; // pipeline principal arrêté
                        }
                    }
                }
                if let Some(msg) = player
                    .bus()
                    .and_then(|b| b.pop_filtered(&[gst::MessageType::Error]))
                {
                    if let gst::MessageView::Error(e) = msg.view() {
                        log!("{label}: error in {name}: {}", e.error());
                    }
                }
                let _ = player.set_state(gst::State::Null);
            }
        }
    });
}

/// Fondu linéaire d'une propriété de pad de mélangeur (volume, opacité), programmé sur l'horloge du flux :
/// un contrôleur GStreamer donne à chaque tampon la valeur prévue pour son horodatage. Le son et l'image
/// changent ainsi au même instant du flux, même si leurs mélangeurs ne traitent pas leurs tampons avec le
/// même retard (mesuré : ~2 s d'écart entre compositor et audiomixer, d'où des fondus décalés quand la
/// valeur était posée directement).
struct Ramp {
    source: gst_controller::InterpolationControlSource,
    target: f64,
}

impl Ramp {
    fn new(pad: &impl IsA<gst::Object>, property: &'static str, initial: f64) -> Ramp {
        let source = gst_controller::InterpolationControlSource::new();
        source.set_mode(gst_controller::InterpolationMode::Linear);
        source.set(gst::ClockTime::ZERO, initial);
        let binding = gst_controller::DirectControlBinding::new_absolute(pad, property, &source);
        pad.add_control_binding(&binding).expect("control binding");
        Ramp {
            source,
            target: initial,
        }
    }

    /// Va vers `target` en `over_ms`, à partir de l'instant présent du flux (`now`, temps de fonctionnement
    /// du pipeline). Un tampon plus ancien, encore en route, garde la valeur de départ.
    fn go(&mut self, now: gst::ClockTime, target: f64, over_ms: u64) {
        let from = gst::prelude::ControlSourceExt::value(&self.source, now).unwrap_or(self.target);
        self.source.unset_all();
        self.source.set(now, from);
        self.source
            .set(now + gst::ClockTime::from_mseconds(over_ms.max(1)), target);
        self.target = target;
    }
}

/// Arrivée d'un des deux flux de l'entrée (image ou son), en ms depuis le départ (+1 ; 0 = jamais).
#[derive(Default)]
struct Flow {
    /// dernier tampon reçu
    last: AtomicU64,
    /// premier tampon depuis le dernier trou
    since: AtomicU64,
}

impl Flow {
    /// Un tampon arrive ; rend la durée du trou qui le précède, s'il y en a un.
    fn receive(&self, now: u64, max_gap: u64) -> Option<u64> {
        let before = self.last.load(Ordering::SeqCst);
        let gap = now.saturating_sub(before);
        let broken = before == 0 || gap > max_gap;
        if broken {
            self.since.store(now, Ordering::SeqCst);
        }
        self.last.store(now, Ordering::SeqCst);
        (broken && before != 0).then_some(gap)
    }

    /// Début du flux sans trou en cours ; None si rien n'arrive en ce moment.
    fn steady_since(&self, now: u64, max_gap: u64) -> Option<u64> {
        let last = self.last.load(Ordering::SeqCst);
        (last != 0 && now.saturating_sub(last) <= max_gap)
            .then(|| self.since.load(Ordering::SeqCst))
    }
}

#[derive(PartialEq, Clone, Copy, Debug)]
enum Mode {
    Live,
    Rescue,
}

fn main() {
    gst::init().expect("GStreamer init");
    let c = Config::from_env();
    let pipeline = gst::parse::launch(&pipeline_description(&c))
        .expect("pipeline description")
        .downcast::<gst::Pipeline>()
        .expect("pipeline");

    // Arrivée de l'image et du son de l'entrée, relevée sur les pads principaux.
    now_ms();
    let video_flow = Arc::new(Flow::default());
    let audio_flow = Arc::new(Flow::default());
    let max_gap = c.max_gap_ms;
    {
        let video_flow = video_flow.clone();
        let audio_flow = audio_flow.clone();
        pipeline.connect_deep_element_added(move |_, _, element| {
            let is_switch = element
                .factory()
                .map(|f| f.name() == "fallbackswitch")
                .unwrap_or(false);
            if !is_switch {
                return;
            }
            let watch = {
                let video_flow = video_flow.clone();
                let audio_flow = audio_flow.clone();
                move |pad: &gst::Pad| {
                    let video_flow = video_flow.clone();
                    let audio_flow = audio_flow.clone();
                    let first = std::sync::atomic::AtomicBool::new(true);
                    pad.add_probe(gst::PadProbeType::BUFFER, move |pad, _| {
                        // Priorités mesurées dans fallbacksrc : 0 = entrée SRT, 1 = boucle, 2 = noir et silence.
                        let priority = pad.property::<u32>("priority");
                        if first.swap(false, Ordering::Relaxed) {
                            log!(
                                "switch pad {}:{} receiving, priority {priority}",
                                pad.parent()
                                    .map(|p| p.name().to_string())
                                    .unwrap_or_default(),
                                pad.name()
                            );
                        }
                        if priority == 0 {
                            let is_audio = pad
                                .current_caps()
                                .and_then(|c| c.structure(0).map(|s| s.name().starts_with("audio")))
                                .unwrap_or(false);
                            let (flow, label) = if is_audio {
                                (&audio_flow, "sound")
                            } else {
                                (&video_flow, "image")
                            };
                            if let Some(gap) = flow.receive(now_ms() + 1, max_gap) {
                                log!("input gap of {gap} ms on {label}");
                            }
                        }
                        gst::PadProbeReturn::Ok
                    });
                }
            };
            for pad in element.sink_pads() {
                watch(&pad);
            }
            element.connect_pad_added(move |_, pad| {
                if pad.direction() == gst::PadDirection::Sink {
                    watch(pad);
                }
            });
        });
    }

    // Volumes et opacité sont réglés sur les pads des mélangeurs, appliqués au moment du mélange : le son
    // et l'image changent donc au même instant du flux (un élément volume en amont agissait ~MUX_LATENCY_MS
    // plus tôt que l'opacité du compositor, mesuré : fondus décalés de 3 s).
    let mixer_pad = |mixer: &str, pad: &str| {
        pipeline
            .by_name(mixer)
            .and_then(|m| m.static_pad(pad))
            .expect("mixer pad")
    };
    let live = mixer_pad("amix", "sink_1");
    let rescue = mixer_pad("amix", "sink_2");
    let appsrc = |name: &str| {
        pipeline
            .by_name(name)
            .and_then(|e| e.downcast::<gst_app::AppSrc>().ok())
            .expect("appsrc")
    };
    let into_appsrc = |name: &str| {
        let source = appsrc(name);
        move |buffer: gst::Buffer| source.push_buffer(buffer).is_ok()
    };
    let live_alpha = mixer_pad("comp", "sink_2");
    // Décalage du direct (ns), appliqué aux horodatages de l'image et du son à l'entrée des mélangeurs. Un
    // décalage de pad (set_offset) ne vaut que pour les segments reçus ensuite : il n'agissait qu'à la
    // reconnexion suivante (mesuré), d'où le décalage posé tampon par tampon.
    let shift = Arc::new(AtomicI64::new(0));
    for pad in [&live_alpha, &live] {
        let shift = shift.clone();
        pad.add_probe(gst::PadProbeType::BUFFER, move |_, info| {
            let s = shift.load(Ordering::Relaxed);
            if s != 0 {
                if let Some(buffer) = info.buffer_mut() {
                    let b = buffer.make_mut();
                    if let Some(pts) = b.pts() {
                        b.set_pts(gst::ClockTime::from_nseconds(
                            (pts.nseconds() as i64 + s).max(0) as u64,
                        ));
                    }
                    b.set_dts(gst::ClockTime::NONE);
                }
            }
            gst::PadProbeReturn::Ok
        });
    }
    // Son de Pd du serveur : il joue en même temps que le Pd du Mac (séance du serveur de musique), mais le
    // son du Mac arrive ici en retard (encodage, SRT, puis le décalage du direct). On le retarde d'autant :
    // décalage du direct + MUSIC_DELAY_MS, posé tampon par tampon comme pour le direct. Il ne change que quand
    // ce son est muet (après le fondu vers le direct) : un saut s'entendrait.
    let music_shift = Arc::new(AtomicI64::new((c.music_delay_ms * 1_000_000) as i64));
    if c.music_rtp_port > 0 {
        let music_shift = music_shift.clone();
        rescue.add_probe(gst::PadProbeType::BUFFER, move |_, info| {
            let s = music_shift.load(Ordering::Relaxed);
            if s != 0 {
                if let Some(buffer) = info.buffer_mut() {
                    let b = buffer.make_mut();
                    if let Some(pts) = b.pts() {
                        b.set_pts(gst::ClockTime::from_nseconds(
                            (pts.nseconds() as i64 + s).max(0) as u64,
                        ));
                    }
                    b.set_dts(gst::ClockTime::NONE);
                }
            }
            gst::PadProbeReturn::Ok
        });
    }
    // Retard du direct : après une connexion hachée, les tampons de l'entrée peuvent arriver plusieurs
    // secondes après leur horodatage (mesuré : jusqu'à 4,7 s), au-delà de la marge des mélangeurs, qui les
    // jettent (image du direct absente). On mesure le plus grand retard pendant la période de stabilité, et
    // au passage au direct on décale l'image et le son du même écart (décalage de pad) : le direct arrive à
    // l'heure, et la synchronisation entre image et son est conservée.
    let lag_video = Arc::new(AtomicI64::new(i64::MIN));
    let lag_audio = Arc::new(AtomicI64::new(i64::MIN));
    // Fin (temps du flux, décalage compris) du dernier tampon reçu, pour l'image et pour le son.
    let end_video = Arc::new(AtomicI64::new(0));
    let end_audio = Arc::new(AtomicI64::new(0));
    // Mesures à l'entrée des files du direct (là où arrivent les données) : la réserve du retard attend
    // dans ces files, l'entrée des mélangeurs ne la voit pas. Le décalage est celui du direct (shift).
    let queue_sink = |name: &str| {
        pipeline
            .by_name(name)
            .and_then(|q| q.static_pad("sink"))
            .expect("input queue")
    };
    for (probe_pad, mixer, lag, end) in [
        (
            queue_sink("live_vq"),
            shift.clone(),
            lag_video.clone(),
            end_video.clone(),
        ),
        (
            queue_sink("live_aq"),
            shift.clone(),
            lag_audio.clone(),
            end_audio.clone(),
        ),
    ] {
        probe_pad.add_probe(gst::PadProbeType::BUFFER, move |pad, info| {
            let pts = info.buffer().and_then(|b| b.pts());
            let duration = info
                .buffer()
                .and_then(|b| b.duration())
                .map(|d| d.nseconds() as i64)
                .unwrap_or(0);
            let segment = pad.sticky_event::<gst::event::Segment>(0);
            let now = pad.parent_element().and_then(|e| e.current_running_time());
            if let (Some(pts), Some(ev), Some(now)) = (pts, segment, now) {
                if let Some(seg) = ev.segment().downcast_ref::<gst::ClockTime>() {
                    if let Some(r) = seg.to_running_time(pts) {
                        let arrival = r.nseconds() as i64 + mixer.load(Ordering::Relaxed);
                        lag.fetch_max(now.nseconds() as i64 - arrival, Ordering::Relaxed);
                        end.store(arrival + duration, Ordering::Relaxed);
                    }
                }
            }
            gst::PadProbeReturn::Ok
        });
    }

    log!(
        "output: {}",
        c.rtmp_url
            .rsplit_once('/')
            .map(|(a, _)| format!("{a}/****"))
            .unwrap_or_default()
    );
    log!(
        "input: srt listener on udp/{}, latency {} ms",
        c.srt_port,
        c.srt_latency_ms
    );
    log!(
        "switching: lost after {} ms without data, live again after {} ms without gaps over {} ms; fade in {} ms, crossfade {} ms, live delayed by {} ms",
        c.loss_ms,
        c.stable_ms,
        c.max_gap_ms,
        c.fade_in_ms,
        c.crossfade_ms,
        c.live_delay_ms
    );

    pipeline
        .set_state(gst::State::Playing)
        .expect("pipeline to PLAYING");
    if c.music_rtp_port > 0 {
        log!(
            "rescue sound: music server over RTP on port {}",
            c.music_rtp_port
        );
    } else {
        let dir = c.music_dir.clone();
        run_feeder(
            "music",
            move || playlist(&dir),
            format!("no audio file in {}, rescue stays silent", c.music_dir),
            "audio/x-raw",
            format!("audioconvert ! audioresample ! {AUDIO_CAPS}"),
            into_appsrc("music"),
        );
    }
    // Avec la partition, la boucle ne va plus droit au flux : score::run envoie l'une ou l'autre.
    let push_loop: Box<dyn Fn(gst::Buffer) -> bool + Send> = if c.score_dir.is_empty() {
        Box::new(into_appsrc("loop"))
    } else {
        log!("rescue image: prepared scores from {}", c.score_dir);
        let frame = Arc::new(Mutex::new(None));
        score::run(
            score::Config {
                dir: PathBuf::from(&c.score_dir),
                score_url: c.score_url.clone(),
                music_url: c.music_url.clone(),
                delay_ms: c.score_delay_ms,
                width: c.width as usize,
                height: c.height as usize,
                fps: c.fps,
            },
            appsrc("loop"),
            frame.clone(),
            music_shift.clone(),
        );
        Box::new(move |buffer| {
            *frame.lock().unwrap() = Some(buffer);
            true
        })
    };
    let file = PathBuf::from(&c.loop_file);
    run_feeder(
        "loop",
        move || {
            if file.is_file() {
                vec![file.clone()]
            } else {
                vec![]
            }
        },
        format!("no file at {}, black instead", c.loop_file),
        "video/x-raw",
        format!("videoconvert ! videoscale ! videorate ! {}", video_caps(&c)),
        push_loop,
    );

    // Pas d'entrée au départ : la playlist monte tout de suite.
    let mut live_ramp = Ramp::new(&live, "volume", 0.0);
    let mut rescue_ramp = Ramp::new(&rescue, "volume", 0.0);
    let mut image_ramp = Ramp::new(&live_alpha, "alpha", 0.0);
    let stream_now = || {
        pipeline
            .current_running_time()
            .unwrap_or(gst::ClockTime::ZERO)
    };
    rescue_ramp.go(stream_now(), c.music_gain, c.fade_in_ms);
    let mut mode = Mode::Rescue;
    let mut steady_since: Option<u64> = None; // début du flux continu en cours, en ms
    // nouveau retard du son de Pd, et l'instant (ms) où le poser : la fin du fondu vers le direct
    let mut music_shift_next: Option<(u64, i64)> = None;
    // part fixe du retard du son de Pd (MUSIC_DELAY_MS), changeable en marche par MUSIC_DELAY_FILE
    let mut music_delay = c.music_delay_ms;
    let mut music_delay_read = 0u64;
    log!("mode: rescue (waiting for input)");

    let fallback_src = pipeline.by_name("src");
    let mut last_status = String::new();
    let bus = pipeline.bus().expect("bus");
    loop {
        if let Some(msg) = bus.timed_pop_filtered(
            gst::ClockTime::from_mseconds(20),
            &[gst::MessageType::Error, gst::MessageType::Eos],
        ) {
            match msg.view() {
                gst::MessageView::Error(e) => {
                    eprintln!(
                        "error from {}: {} ({:?})",
                        e.src()
                            .map(|s| s.path_string().to_string())
                            .unwrap_or_default(),
                        e.error(),
                        e.debug()
                    );
                }
                _ => eprintln!("end of stream"),
            }
            let _ = pipeline.set_state(gst::State::Null);
            std::process::exit(1);
        }

        // Journal de fallbacksrc (état, relances et leur raison), à chaque changement.
        if let Some(src) = &fallback_src {
            // Valeurs d'énumération affichées sans leur nom de type (« Running », « Timeout »).
            let plain = |v: String| {
                v.rsplit(") ")
                    .next()
                    .unwrap_or("")
                    .trim_end_matches(')')
                    .to_string()
            };
            let status = plain(format!("{:?}", src.property_value("status")));
            let stats = src.property::<gst::Structure>("statistics");
            let summary = format!(
                "status {status}, retries {:?}, last retry reason {:?}, buffering {:?}",
                stats.get::<u64>("num-retry").ok(),
                stats
                    .get::<gst::glib::Value>("last-retry-reason")
                    .ok()
                    .map(|v| plain(format!("{v:?}"))),
                stats.get::<i32>("buffering-percent").ok()
            );
            if summary != last_status {
                log!("fallbacksrc: {summary}");
                last_status = summary;
            }
        }
        let now = now_ms() + 1;
        let last = video_flow
            .last
            .load(Ordering::SeqCst)
            .max(audio_flow.last.load(Ordering::SeqCst));
        let alive = last != 0 && now.saturating_sub(last) < c.loss_ms;
        // nouveau réglage du retard du son de Pd : en direct (son de Pd muet), posé tout de suite ; pendant le
        // secours, gardé pour le prochain retour au direct (un saut du son qu'on entend s'entendrait)
        if c.music_rtp_port > 0 && now >= music_delay_read + 1000 {
            music_delay_read = now;
            if let Some(v) = std::fs::read_to_string(&c.music_delay_file)
                .ok()
                .and_then(|t| t.trim().parse::<u64>().ok())
                .filter(|v| *v <= 30000)
            {
                if v != music_delay {
                    music_delay = v;
                    log!("music delay set to {} ms", v);
                    if mode == Mode::Live {
                        let at = music_shift_next.map(|(at, _)| at).unwrap_or(now);
                        music_shift_next =
                            Some((at, shift.load(Ordering::Relaxed) + (v * 1_000_000) as i64));
                    }
                }
            }
        }
        // retard du son de Pd : posé une fois le fondu vers le direct fini, ou tout de suite à une nouvelle perte
        if let Some((at, s)) = music_shift_next {
            if now >= at || (mode == Mode::Live && !alive) {
                music_shift.store(s, Ordering::Relaxed);
                music_shift_next = None;
                log!("server music delayed by {} ms", s / 1_000_000);
            }
        }
        // Direct sans trou depuis quand, image et son ensemble. Nouvelle période : on remesure le retard de l'entrée.
        let steady = video_flow
            .steady_since(now, c.max_gap_ms)
            .zip(audio_flow.steady_since(now, c.max_gap_ms))
            .map(|(video, audio)| video.max(audio));
        if steady.is_some() && steady != steady_since {
            lag_video.store(i64::MIN, Ordering::Relaxed);
            lag_audio.store(i64::MIN, Ordering::Relaxed);
        }
        steady_since = steady;

        match mode {
            Mode::Live if !alive => {
                mode = Mode::Rescue;
                log!(
                    "input lost ({} ms without data): fade in rescue",
                    now.saturating_sub(last)
                );
                // Le direct est retardé de LIVE_DELAY_MS (décalage des pads) : quand la perte est constatée,
                // les mélangeurs ont encore en réserve la fin de l'entrée, pas encore envoyée. Le fondu croisé
                // est donc placé sur la dernière seconde reçue (FADE_IN_MS) : le direct s'efface pendant que
                // la playlist et la boucle montent, sans silence ni image figée. S'il reste moins de réserve
                // (retard plus court que LOSS_MS + FADE_IN_MS), le fondu commence maintenant et dure ce qu'il
                // reste.
                let now = stream_now();
                let window = |end: &AtomicI64| {
                    let end =
                        gst::ClockTime::from_nseconds(end.load(Ordering::Relaxed).max(0) as u64);
                    let start = end
                        .saturating_sub(gst::ClockTime::from_mseconds(c.fade_in_ms))
                        .max(now);
                    (start, end.saturating_sub(start).mseconds().max(50))
                };
                let (sound_start, sound_ms) = window(&end_audio);
                let (image_start, image_ms) = window(&end_video);
                log!(
                    "crossfade to rescue in {} ms, over {} ms",
                    (sound_start.saturating_sub(now)).mseconds(),
                    sound_ms
                );
                rescue_ramp.go(sound_start, c.music_gain, sound_ms);
                live_ramp.go(sound_start, 0.0, sound_ms);
                image_ramp.go(image_start, 0.0, image_ms);
            }
            Mode::Rescue
                if steady_since
                    .map(|s| now.saturating_sub(s) >= c.stable_ms)
                    .unwrap_or(false) =>
            {
                mode = Mode::Live;
                let lag = lag_video
                    .load(Ordering::Relaxed)
                    .max(lag_audio.load(Ordering::Relaxed));
                if lag != i64::MIN {
                    let delay = (c.live_delay_ms * 1_000_000) as i64;
                    // (décalage actuel + retard mesuré) remet l'entrée à l'heure ; on y ajoute le retard voulu.
                    let offset = (shift.load(Ordering::Relaxed) + lag).max(0) + delay;
                    shift.store(offset, Ordering::Relaxed);
                    if c.music_rtp_port > 0 {
                        music_shift_next = Some((
                            now + c.live_delay_ms + c.crossfade_ms + 500,
                            offset + (music_delay * 1_000_000) as i64,
                        ));
                    }
                    log!(
                        "input delay: {} ms late, pads shifted by {} ms",
                        lag / 1_000_000,
                        offset / 1_000_000
                    );
                }
                log!(
                    "input back, stable for {} ms: crossfade to live",
                    c.stable_ms
                );
                // Le direct arrive avec LIVE_DELAY_MS de retard : le fondu part quand il est là.
                let start = stream_now() + gst::ClockTime::from_mseconds(c.live_delay_ms);
                live_ramp.go(start, 1.0, c.crossfade_ms);
                rescue_ramp.go(start, 0.0, c.crossfade_ms);
                image_ramp.go(start, 1.0, c.crossfade_ms);
            }
            _ => {}
        }
    }
}
