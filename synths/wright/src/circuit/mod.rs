//! Circuitdrums : une boîte à rythmes analogique de 1980, calculée d'après ses circuits. Aucun enregistrement dans le plugin.
//!
//! Sources : schéma du manuel d'entretien de la Roland TR-808 ; Werner, Abel, Smith, « A Physically-Informed, Circuit-Bendable, Digital Model
//! of the Roland TR-808 Bass Drum Circuit » (DAFx-14) et « The TR-808 Cymbal » (ICMC-SMC 2014). Chaque son a été réglé sur des enregistrements
//! de la machine, puis comparé à eux à l'aveugle : ne pas changer les nombres sans refaire ces écoutes.

mod metal;
mod parts;
mod skin;
mod small;

use metal::{Bell, Cymbal, Hat};
use parts::{Bend, Rng};
use skin::{Kick, Snare, Tom};
use small::{Clap, Claves, Maracas, Rim};
use std::sync::Arc;
use wright_core::{Ctx, Def, Engine, Event, Io, Preset, Shared, Spec, Values, params};

params! { P {
    "Bass drum" {
        KICK_LEVEL = Def::db("kick_level", "Level", -60.0, 12.0, 0.0),
        KICK_TONE = Def::pct("kick_tone", "Tone", 0.5),
        KICK_DECAY = Def::pct("kick_decay", "Decay", 0.45)
    }
    "Snare drum" {
        SNARE_LEVEL = Def::db("snare_level", "Level", -60.0, 12.0, 0.0),
        SNARE_TONE = Def::pct("snare_tone", "Tone", 0.35),
        SNARE_SNAPPY = Def::pct("snare_snappy", "Snappy", 0.7)
    }
    "Toms" {
        LT_LEVEL = Def::db("lt_level", "Low tom level", -60.0, 12.0, 0.0),
        LT_TUNING = Def::pct("lt_tuning", "Low tom tuning", 0.5),
        MT_LEVEL = Def::db("mt_level", "Mid tom level", -60.0, 12.0, 0.0),
        MT_TUNING = Def::pct("mt_tuning", "Mid tom tuning", 0.5),
        HT_LEVEL = Def::db("ht_level", "High tom level", -60.0, 12.0, 0.0),
        HT_TUNING = Def::pct("ht_tuning", "High tom tuning", 0.5)
    }
    "Congas" {
        LC_LEVEL = Def::db("lc_level", "Low conga level", -60.0, 12.0, 0.0),
        LC_TUNING = Def::pct("lc_tuning", "Low conga tuning", 0.5),
        MC_LEVEL = Def::db("mc_level", "Mid conga level", -60.0, 12.0, 0.0),
        MC_TUNING = Def::pct("mc_tuning", "Mid conga tuning", 0.5),
        HC_LEVEL = Def::db("hc_level", "High conga level", -60.0, 12.0, 0.0),
        HC_TUNING = Def::pct("hc_tuning", "High conga tuning", 0.5)
    }
    "Hand percussion" {
        RIM_LEVEL = Def::db("rim_level", "Rim shot level", -60.0, 12.0, 0.0),
        CLAVES_LEVEL = Def::db("claves_level", "Claves level", -60.0, 12.0, 0.0),
        CLAP_LEVEL = Def::db("clap_level", "Hand clap level", -60.0, 12.0, 0.0),
        MARACAS_LEVEL = Def::db("maracas_level", "Maracas level", -60.0, 12.0, 0.0),
        BELL_LEVEL = Def::db("bell_level", "Cowbell level", -60.0, 12.0, 0.0)
    }
    "Cymbal" {
        CYMBAL_LEVEL = Def::db("cymbal_level", "Level", -60.0, 12.0, 0.0),
        CYMBAL_TONE = Def::pct("cymbal_tone", "Tone", 0.5),
        CYMBAL_DECAY = Def::pct("cymbal_decay", "Decay", 0.5)
    }
    "Hi-hats" {
        OPEN_LEVEL = Def::db("open_level", "Open level", -60.0, 12.0, 0.0),
        OPEN_DECAY = Def::pct("open_decay", "Open decay", 0.5),
        CLOSED_LEVEL = Def::db("closed_level", "Closed level", -60.0, 12.0, 0.0)
    }
} }

const PIECES: usize = 16;
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
#[repr(usize)]
pub enum Piece {
    Kick, Snare, LowTom, MidTom, HighTom, LowConga, MidConga, HighConga, Rim, Claves, Clap, Maracas, Bell, Cymbal, Open, Closed,
}

/// Le niveau de chaque son dans le rythme de référence, et son réglage de niveau.
const MIX: [(f64, P); PIECES] = [
    (0.12486, P::KICK_LEVEL),
    (0.58615, P::SNARE_LEVEL),
    (0.53236, P::LT_LEVEL),
    (0.59148, P::MT_LEVEL),
    (0.57151, P::HT_LEVEL),
    (0.32806, P::LC_LEVEL),
    (0.61055, P::MC_LEVEL),
    (0.43569, P::HC_LEVEL),
    (0.40961, P::RIM_LEVEL),
    (0.29517, P::CLAVES_LEVEL),
    (0.63992, P::CLAP_LEVEL),
    (0.21950, P::MARACAS_LEVEL),
    (0.27390, P::BELL_LEVEL),
    (0.24833, P::CYMBAL_LEVEL),
    (181.30996, P::OPEN_LEVEL),
    (168.48629, P::CLOSED_LEVEL),
];

/// Ce que joue une touche (General MIDI, avec le son le plus proche pour ce que la machine n'a pas), et l'écart du bouton TUNING :
/// la norme a six toms, la machine trois.
pub fn piece_of(key: u8) -> (Piece, f64) {
    use Piece::*;
    match key {
        ..=36 => (Kick, 0.0),
        37 => (Rim, 0.0),
        38 | 40 => (Snare, 0.0),
        39 => (Clap, 0.0),
        41 => (LowTom, -0.35),
        43 => (LowTom, 0.35),
        45 => (MidTom, -0.35),
        47 => (MidTom, 0.35),
        48 => (HighTom, -0.35),
        50 => (HighTom, 0.35),
        42 | 44 => (Closed, 0.0),
        46 => (Open, 0.0),
        49 | 51..=53 | 55 | 57 | 59 => (Cymbal, 0.0),
        56 | 67 | 68 | 80 | 81 => (Bell, 0.0),
        60 | 62 | 65 => (HighConga, 0.0),
        61 | 63 | 66 => (MidConga, 0.0),
        64 | 78 | 79 => (LowConga, 0.0),
        75..=77 => (Claves, 0.0),
        _ => (Maracas, 0.0),
    }
}

#[derive(Clone)]
enum Sound {
    Kick(Kick),
    Snare(Snare),
    Tom(Tom, usize),
    Rim(Rim),
    Claves(Claves),
    Clap(Clap),
    Maracas(Maracas),
    Bell(Bell),
    Cymbal(Cymbal),
    Hat(Hat),
}

#[derive(Clone)]
struct Voice {
    sound: Sound,
    on: bool,
    gain: f64,
    /// Un nouveau coup du même son étouffe l'ancien en 3 ms : la machine n'a qu'un circuit par son.
    fade: f64,
    fall: f64,
    quiet: usize,
}

struct Machine {
    rate: f64,
    rng: Rng,
    /// Deux exemplaires de chaque son, le temps du passage de l'un à l'autre.
    voices: Vec<[Voice; 2]>,
    last: [usize; PIECES],
}

impl Machine {
    fn new(rate: f32) -> Self {
        let rate = rate as f64;
        let mut rng = Rng(0x2545_F491_4F6C_DD1D);
        let bend = Bend::new();
        let r = &mut rng;
        let sounds = [
            Sound::Kick(Kick::new(rate)),
            Sound::Snare(Snare::new(rate, r)),
            Sound::Tom(Tom::new(rate), 0),
            Sound::Tom(Tom::new(rate), 1),
            Sound::Tom(Tom::new(rate), 2),
            Sound::Tom(Tom::new(rate), 3),
            Sound::Tom(Tom::new(rate), 4),
            Sound::Tom(Tom::new(rate), 5),
            Sound::Rim(Rim::new(rate)),
            Sound::Claves(Claves::new(rate)),
            Sound::Clap(Clap::new(rate, r)),
            Sound::Maracas(Maracas::new(rate)),
            Sound::Bell(Bell::new(rate)),
            Sound::Cymbal(Cymbal::new(rate, &bend, r)),
            Sound::Hat(Hat::new(true, rate, &bend, r)),
            Sound::Hat(Hat::new(false, rate, &bend, r)),
        ];
        let voices = sounds.into_iter().map(|sound| {
            let v = Voice { sound, on: false, gain: 0.0, fade: 1.0, fall: 1.0, quiet: 0 };
            [v.clone(), v]
        });
        Self { rate, rng, voices: voices.collect(), last: [0; PIECES] }
    }

    fn hit(&mut self, piece: Piece, shift: f64, vel: f32, v: &Values) {
        let p = piece as usize;
        let drop = (-1.0 / (0.003 * self.rate)).exp();
        self.voices[p][self.last[p]].fall = drop;
        self.last[p] = 1 - self.last[p];
        if piece == Piece::Closed {
            for o in &mut self.voices[Piece::Open as usize] {
                if let Sound::Hat(h) = &mut o.sound {
                    h.choke = h.choke.min(h.now());
                }
            }
        }
        let k = |p: P| v[p] as f64;
        let rng = &mut self.rng;
        let o = &mut self.voices[p][self.last[p]];
        match &mut o.sound {
            Sound::Kick(s) => s.hit(k(P::KICK_TONE), k(P::KICK_DECAY)),
            Sound::Snare(s) => s.hit(k(P::SNARE_TONE), k(P::SNARE_SNAPPY)),
            Sound::Tom(s, n) => {
                let knob = [P::LT_TUNING, P::MT_TUNING, P::HT_TUNING, P::LC_TUNING, P::MC_TUNING, P::HC_TUNING][*n];
                s.hit(*n, (k(knob) + shift).clamp(0.0, 1.0));
            }
            Sound::Rim(s) => s.hit(),
            Sound::Claves(s) => s.hit(),
            Sound::Clap(s) => s.hit(),
            Sound::Maracas(s) => s.hit(),
            Sound::Bell(s) => s.hit(rng),
            Sound::Cymbal(s) => s.hit(k(P::CYMBAL_TONE), k(P::CYMBAL_DECAY), rng),
            Sound::Hat(s) => s.hit(k(P::OPEN_DECAY), rng),
        }
        // la force 100 est le niveau de référence
        let force = (vel as f64 * 1.27).powf(1.5);
        let (mix, level) = MIX[p];
        (o.on, o.fade, o.fall, o.quiet) = (true, 1.0, 1.0, 0);
        o.gain = mix * force * 10f64.powf(k(level) / 20.0);
    }
}

impl Engine for Machine {
    fn event(&mut self, e: Event, v: &Values, _ctx: &mut Ctx) {
        match e {
            Event::On { key, vel, .. } => {
                let (piece, shift) = piece_of(key);
                self.hit(piece, shift, vel, v);
            }
            Event::Panic => self.voices.iter_mut().flatten().for_each(|o| o.fall = (-1.0 / (0.003 * self.rate)).exp()),
            _ => {}
        }
    }

    fn render(&mut self, io: &mut Io, _v: &Values, _ctx: &mut Ctx) {
        let rng = &mut self.rng;
        let end = (self.rate * 0.06) as usize;
        for o in self.voices.iter_mut().flatten().filter(|o| o.on) {
            for (l, r) in io.l.iter_mut().zip(io.r.iter_mut()) {
                let x = match &mut o.sound {
                    Sound::Kick(s) => s.tick(),
                    Sound::Snare(s) => s.tick(rng),
                    Sound::Tom(s, _) => s.tick(rng),
                    Sound::Rim(s) => s.tick(),
                    Sound::Claves(s) => s.tick(),
                    Sound::Clap(s) => s.tick(rng),
                    Sound::Maracas(s) => s.tick(rng),
                    Sound::Bell(s) => s.tick(),
                    Sound::Cymbal(s) => s.tick(),
                    Sound::Hat(s) => s.tick(),
                };
                o.fade *= o.fall;
                let y = (x * o.gain * o.fade) as f32;
                o.quiet = if y.abs() < 1e-5 { o.quiet + 1 } else { 0 };
                *l += y;
                *r += y;
            }
            o.on = o.quiet < end;
        }
    }
}

fn presets() -> Vec<Preset> {
    vec![Preset::new("Kits", "Circuit kit")]
}

pub const SPEC: Spec = Spec {
    name: "Circuitdrums",
    id: "circuitdrums",
    tagline: "An analog drum machine from 1980, computed from its circuits",
    defs: DEFS,
    presets,
    engine: |rate, _: &Arc<Shared>| Box::new(Machine::new(rate)),
    ..Spec::BASE
};
