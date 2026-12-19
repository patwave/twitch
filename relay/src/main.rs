// Relais SRT → RTMP avec fondu vers une playlist du serveur quand l'entrée tombe.
//
// Le pipeline reprend celui de la v1 (relay.sh) : fallbacksrc relance l'écoute SRT et bascule l'image sur
// la boucle ; tout est réencodé (x264 + AAC) pour que Twitch reçoive un flux continu. Ce programme y ajoute
// la musique du serveur et règle lui-même les volumes, ce que gst-launch ne sait pas faire :
//
//   entrée SRT (audio) ─► volume « live »    ─┐
//   playlist du serveur ─► volume « secours » ─┼─► audiomixer ─► AAC ─► flvmux ─► RTMP
//   silence continu ──────────────────────────┘
//
// Présence de l'entrée : mesurée sur les tampons qui arrivent aux pads principaux des fallbackswitch
// internes de fallbacksrc (priorité 0). L'aiguillage de fallbacksrc ne revient au secours que ~5 s après
// une coupure (délai de SRT pour déclarer le pair perdu, mesuré le 2026-12-19) ; la surveillance des
// tampons réagit après LOSS_MS, et la playlist monte sans attendre.

use gstreamer as gst;
use gstreamer::prelude::*;
use gstreamer_app as gst_app;
use std::env;
use std::path::{Path, PathBuf};
use std::sync::atomic::{AtomicU64, Ordering};
use std::sync::Arc;
use std::thread;
use std::time::{Duration, Instant};

fn var(name: &str, default: &str) -> String {
    env::var(name).unwrap_or_else(|_| default.to_string())
}

fn num(name: &str, default: u64) -> u64 {
    match env::var(name) {
        Ok(v) => v.parse().unwrap_or_else(|_| panic!("{name} must be a whole number, got {v:?}")),
        Err(_) => default,
    }
}

fn gain(name: &str, default: f64) -> f64 {
    match env::var(name) {
        Ok(v) => v.parse().unwrap_or_else(|_| panic!("{name} must be a number, got {v:?}")),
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
    fade_in_ms: u64,
    crossfade_ms: u64,
    music_gain: f64,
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
            stable_ms: num("STABLE_MS", 3000),
            fade_in_ms: num("FADE_IN_MS", 1000),
            crossfade_ms: num("CROSSFADE_MS", 3000),
            music_gain: gain("MUSIC_GAIN", 1.0),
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
    ($($arg:tt)*) => { println!("[{:7.1}s] {}", now_ms() as f64 / 1000.0, format!($($arg)*)) };
}

const AUDIO_CAPS: &str = "audio/x-raw,format=S16LE,layout=interleaved,rate=48000,channels=2";

fn pipeline_description(c: &Config) -> String {
    let ms = |v: u64| v * 1_000_000;
    let fallback = if Path::new(&c.loop_file).is_file() {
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
         src.video_0 ! queue ! videoconvert ! videoscale ! videorate \
           ! video/x-raw,format=I420,width={w},height={h},framerate={fps}/1,pixel-aspect-ratio=1/1 \
           ! x264enc tune=zerolatency speed-preset=veryfast bitrate={vk} key-int-max={gop} \
           ! video/x-h264,profile=main ! h264parse ! queue ! mux. \
         src.audio_0 ! queue ! audioconvert ! audioresample ! {caps} ! volume name=live volume=0 ! amix. \
         appsrc name=music is-live=true format=time do-timestamp=true caps={caps} \
           ! queue max-size-time=0 max-size-buffers=0 max-size-bytes=0 ! volume name=rescue volume=0 ! amix. \
         audiotestsrc is-live=true wave=silence ! {caps} ! amix. \
         audiomixer name=amix latency={mux} \
           ! avenc_aac bitrate={ab} ! aacparse ! queue ! mux. \
         flvmux name=mux streamable=true latency={mux} ! rtmp2sink location=\"{rtmp}\"",
        port = c.srt_port,
        pass = c.passphrase,
        lat = c.srt_latency_ms,
        timeout = ms(c.fallback_timeout_ms),
        restart = ms(c.restart_timeout_ms),
        w = c.width,
        h = c.height,
        fps = c.fps,
        vk = c.video_kbps,
        caps = AUDIO_CAPS,
        mux = ms(c.mux_latency_ms),
        ab = c.audio_kbps * 1000,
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

/// Lit la playlist en boucle, en temps réel (appsink synchronisé sur sa propre horloge), et pousse le son
/// décodé dans l'appsrc du pipeline principal. Un fichier illisible est sauté.
fn run_playlist(dir: String, appsrc: gst_app::AppSrc) {
    thread::spawn(move || loop {
        let files = playlist(&dir);
        if files.is_empty() {
            log!("music: no audio file in {dir}, rescue stays silent (checking again in 30 s)");
            thread::sleep(Duration::from_secs(30));
            continue;
        }
        for file in files {
            let name = file.file_name().map(|n| n.to_string_lossy().to_string()).unwrap_or_default();
            let uri = match gst::glib::filename_to_uri(&file, None) {
                Ok(u) => u,
                Err(_) => continue,
            };
            let desc = format!(
                "uridecodebin uri=\"{uri}\" ! audioconvert ! audioresample ! {AUDIO_CAPS} ! appsink name=sink sync=true"
            );
            let player = match gst::parse::launch(&desc) {
                Ok(p) => p.downcast::<gst::Pipeline>().expect("pipeline"),
                Err(e) => {
                    log!("music: cannot play {name}: {e}");
                    continue;
                }
            };
            let sink = player
                .by_name("sink")
                .and_then(|s| s.downcast::<gst_app::AppSink>().ok())
                .expect("appsink");
            if player.set_state(gst::State::Playing).is_err() {
                log!("music: cannot play {name}");
                let _ = player.set_state(gst::State::Null);
                continue;
            }
            log!("music: playing {name}");
            while let Ok(sample) = sink.pull_sample() {
                if let Some(buffer) = sample.buffer() {
                    // L'appsrc horodate à l'arrivée (do-timestamp) : on retire les horodatages du fichier.
                    let mut copy = buffer.copy();
                    {
                        let b = copy.get_mut().expect("writable copy");
                        b.set_pts(gst::ClockTime::NONE);
                        b.set_dts(gst::ClockTime::NONE);
                    }
                    if appsrc.push_buffer(copy).is_err() {
                        let _ = player.set_state(gst::State::Null);
                        return; // pipeline principal arrêté
                    }
                }
            }
            if let Some(msg) = player.bus().and_then(|b| b.pop_filtered(&[gst::MessageType::Error])) {
                if let gst::MessageView::Error(e) = msg.view() {
                    log!("music: error in {name}: {}", e.error());
                }
            }
            let _ = player.set_state(gst::State::Null);
        }
    });
}

/// Rampe linéaire d'un volume, avancée à chaque tour de boucle.
struct Ramp {
    element: gst::Element,
    current: f64,
    target: f64,
    step_per_ms: f64,
}

impl Ramp {
    fn new(element: gst::Element) -> Ramp {
        Ramp { element, current: 0.0, target: 0.0, step_per_ms: 1.0 }
    }

    fn go(&mut self, target: f64, over_ms: u64) {
        self.target = target;
        self.step_per_ms = (target - self.current).abs() / over_ms.max(1) as f64;
    }

    fn tick(&mut self, elapsed_ms: f64) {
        if self.current == self.target {
            return;
        }
        let step = self.step_per_ms * elapsed_ms;
        self.current = if self.current < self.target {
            (self.current + step).min(self.target)
        } else {
            (self.current - step).max(self.target)
        };
        self.element.set_property("volume", self.current);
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

    // Horodatage (ms depuis le départ, +1) du dernier tampon reçu sur un pad principal ; 0 = jamais.
    now_ms();
    let last_main = Arc::new(AtomicU64::new(0));
    {
        let last_main = last_main.clone();
        pipeline.connect_deep_element_added(move |_, _, element| {
            let is_switch = element.factory().map(|f| f.name() == "fallbackswitch").unwrap_or(false);
            if !is_switch {
                return;
            }
            let watch = {
                let last_main = last_main.clone();
                move |pad: &gst::Pad| {
                    let last_main = last_main.clone();
                    let first = std::sync::atomic::AtomicBool::new(true);
                    let last_here = AtomicU64::new(0);
                    pad.add_probe(gst::PadProbeType::BUFFER, move |pad, _| {
                        // Priorités mesurées dans fallbacksrc : 0 = entrée SRT, 1 = boucle, 2 = noir et silence.
                        let priority = pad.property::<u32>("priority");
                        if first.swap(false, Ordering::Relaxed) {
                            log!(
                                "switch pad {}:{} receiving, priority {priority}",
                                pad.parent().map(|p| p.name().to_string()).unwrap_or_default(),
                                pad.name()
                            );
                        }
                        if priority == 0 {
                            let now = now_ms() + 1;
                            let before = last_here.swap(now, Ordering::Relaxed);
                            if before != 0 && now - before > 300 {
                                log!("input gap of {} ms on {}", now - before, pad.name());
                            }
                            last_main.store(now, Ordering::Relaxed);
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

    let live = pipeline.by_name("live").expect("live volume");
    let rescue = pipeline.by_name("rescue").expect("rescue volume");
    let appsrc = pipeline
        .by_name("music")
        .and_then(|e| e.downcast::<gst_app::AppSrc>().ok())
        .expect("music appsrc");

    log!("output: {}", c.rtmp_url.rsplit_once('/').map(|(a, _)| format!("{a}/****")).unwrap_or_default());
    log!("input: srt listener on udp/{}, latency {} ms", c.srt_port, c.srt_latency_ms);
    log!(
        "switching: lost after {} ms without data, live again after {} ms stable; fade in {} ms, crossfade {} ms",
        c.loss_ms, c.stable_ms, c.fade_in_ms, c.crossfade_ms
    );

    pipeline.set_state(gst::State::Playing).expect("pipeline to PLAYING");
    run_playlist(c.music_dir.clone(), appsrc);

    // Pas d'entrée au départ : la playlist monte tout de suite.
    let mut live_ramp = Ramp::new(live);
    let mut rescue_ramp = Ramp::new(rescue);
    rescue_ramp.go(c.music_gain, c.fade_in_ms);
    let mut mode = Mode::Rescue;
    let mut steady_since: Option<u64> = None; // début du flux continu en cours, en ms
    log!("mode: rescue (waiting for input)");

    let bus = pipeline.bus().expect("bus");
    let mut last_tick = Instant::now();
    loop {
        if let Some(msg) = bus.timed_pop_filtered(
            gst::ClockTime::from_mseconds(20),
            &[gst::MessageType::Error, gst::MessageType::Eos],
        ) {
            match msg.view() {
                gst::MessageView::Error(e) => {
                    eprintln!(
                        "error from {}: {} ({:?})",
                        e.src().map(|s| s.path_string().to_string()).unwrap_or_default(),
                        e.error(),
                        e.debug()
                    );
                }
                _ => eprintln!("end of stream"),
            }
            let _ = pipeline.set_state(gst::State::Null);
            std::process::exit(1);
        }

        let now = now_ms() + 1;
        let last = last_main.load(Ordering::Relaxed);
        let alive = last != 0 && now.saturating_sub(last) < c.loss_ms;
        steady_since = match (alive, steady_since) {
            (true, None) => Some(now),
            (true, s) => s,
            (false, _) => None,
        };

        match mode {
            Mode::Live if !alive => {
                mode = Mode::Rescue;
                log!("input lost ({} ms without data): fade in rescue", now.saturating_sub(last));
                rescue_ramp.go(c.music_gain, c.fade_in_ms);
                live_ramp.go(0.0, 200);
            }
            Mode::Rescue if steady_since.map(|s| now - s >= c.stable_ms).unwrap_or(false) => {
                mode = Mode::Live;
                log!("input back, stable for {} ms: crossfade to live", c.stable_ms);
                live_ramp.go(1.0, c.crossfade_ms);
                rescue_ramp.go(0.0, c.crossfade_ms);
            }
            _ => {}
        }

        let elapsed = last_tick.elapsed().as_secs_f64() * 1000.0;
        last_tick = Instant::now();
        live_ramp.tick(elapsed);
        rescue_ramp.tick(elapsed);
    }
}
