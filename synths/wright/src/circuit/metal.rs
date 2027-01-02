//! Charleys, cymbale et cloche : les oscillateurs carrés de la machine.

use super::parts::*;
use std::sync::Arc;

pub const OVER: usize = 8;

/// Réglages d'un chemin : bande, Q, entrée, attaque du transistor (V), polarisation (V), passe-haut, Q, coupure finale.
type Path = [f64; 8];
const OPEN: Path = [6813.19, 2.0552, 7200.0, 0.039966, 0.152535, 7773.680059, 0.620455, 11419.651163];
const CLOSED: Path = [6813.19, 2.0552, 7200.0, 0.075329, 0.168457, 12741.158077, 2.469889, 16474.958262];
const LOW: Path =
    [3182.1495433967107, 4.0628979833001795, 1366.218076709913, 0.25440174735522236, 0.025458760781811987, 1539.2029927361677, 0.8447460811326702, 5000.0];
const MID: Path = [
    6566.690990170003, 4.8525374727779065, 6730.766759190975, 0.2855502768867834, 0.025399287631835566, 8617.207543112714, 1.0498401575082579,
    21731.381953579927,
];
const SHORT: Path = [6462.767309289436, 3.452990827752763, 7200.0, 0.07862, 0.04232, 11150.0, 4.683, 32420.0];

/// Oscillateurs -> passe-bande -> transistor : le début d'un chemin.
#[derive(Clone)]
struct Front {
    bend: Arc<Bend>,
    low: f64,
    cut: f64,
    band: Svf,
    gain: f64,
    shift: f64,
    /// moyenne du transistor, retirée : elle ferait un claquement au départ
    mean: f64,
}

impl Front {
    fn new(p: &Path, rate: f64, bend: &Arc<Bend>) -> Self {
        let mut f = Self {
            bend: bend.clone(),
            low: 0.0,
            cut: pole(p[2], rate),
            band: Svf::new(p[0], p[1], rate),
            gain: p[3] / 0.02585,
            shift: p[4] / 0.02585 + 1.35f64.ln(),
            mean: 0.0,
        };
        let mut osc = Squares::new(rate, &mut Rng(0x9E37_79B9));
        let (skip, n) = ((rate * 0.01) as usize, (rate * 0.15) as usize);
        let mut sum = 0.0;
        for i in 0..skip + n {
            let s = f.raw(osc.tick());
            sum += if i < skip { 0.0 } else { s };
        }
        f.mean = sum / n as f64;
        f
    }

    #[inline]
    fn raw(&mut self, x: f64) -> f64 {
        self.low += self.cut * (x - self.low);
        let (b, _) = self.band.tick(x - self.low);
        self.bend.at(self.gain * b - self.shift)
    }

    #[inline]
    fn tick(&mut self, x: f64) -> f64 {
        self.mean - self.raw(x)
    }
}

/// Passe-haut résonant et coupure finale.
#[derive(Clone)]
struct Back {
    high: Svf,
    cut: f64,
    y: f64,
}

impl Back {
    fn new(f: f64, q: f64, cut: f64, rate: f64) -> Self {
        Self { high: Svf::new(f, q, rate), cut: pole(cut, rate), y: 0.0 }
    }

    #[inline]
    fn tick(&mut self, x: f64) -> f64 {
        let (_, h) = self.high.tick(x);
        self.y += self.cut * (h - self.y);
        self.y
    }
}

fn knob<const N: usize>(v: [f64; N], k: f64) -> f64 {
    let x = k.clamp(0.0, 1.0) * (N - 1) as f64;
    let i = (x as usize).min(N - 2);
    v[i] + (x - i as f64) * (v[i + 1] - v[i])
}

/// Les deux charleys : même chemin, la porte et le dernier filtre changent.
#[derive(Clone)]
pub struct Hat {
    rate: f64,
    osc: Squares,
    front: Front,
    back: Back,
    open: bool,
    decay: f64,
    /// Instant où le charley fermé étouffe l'ouvert.
    pub choke: f64,
    t: usize,
    level: f64,
}

/// Le condensateur qui se vide, aux cinq positions mesurées du bouton DECAY : tension de départ, durée (s).
const DECAYS: [(f64, f64); 5] = [(4.05, 0.057), (0.96, 0.551), (0.83, 1.564), (1.03, 1.2), (1.34, 0.85)];

impl Hat {
    pub fn new(open: bool, rate: f64, bend: &Arc<Bend>, rng: &mut Rng) -> Self {
        let p = if open { &OPEN } else { &CLOSED };
        let fast = rate * OVER as f64;
        Self {
            rate,
            osc: Squares::new(fast, rng),
            front: Front::new(p, fast, bend),
            back: Back::new(p[5], p[6], p[7], fast),
            open,
            decay: 0.5,
            choke: f64::MAX,
            t: 0,
            level: 0.0,
        }
    }

    pub fn hit(&mut self, decay: f64, rng: &mut Rng) {
        let fast = self.rate * OVER as f64;
        self.osc = Squares::new(fast, rng);
        self.decay = decay;
        self.choke = f64::MAX;
        self.t = 0;
        self.level = 0.0;
        let p = if self.open { &OPEN } else { &CLOSED };
        self.back = Back::new(p[5], p[6], p[7], fast);
        for _ in 0..(fast * 0.003) as usize {
            self.front.raw(self.osc.tick());
        }
    }

    pub fn now(&self) -> f64 {
        self.t as f64 / self.rate
    }

    fn env(&self, t: f64) -> f64 {
        let rise = 1.0 - (-t / 0.0005).exp();
        if !self.open {
            return rise * if t < 0.008 { 1.0 } else { (-(t - 0.008) / 0.0162).exp() };
        }
        let at = |(v, tau): (f64, f64)| ((v * (-t / tau).exp() - 0.65) / (v - 0.65)).max(0.0);
        let shut = if t > self.choke { (-(t - self.choke) / 0.006).exp() } else { 1.0 };
        rise * shut * knob(DECAYS.map(at), self.decay)
    }

    pub fn tick(&mut self) -> f64 {
        self.t += 1;
        let to = self.env(self.now());
        let step = (to - self.level) / OVER as f64;
        let mut acc = 0.0;
        for _ in 0..OVER {
            acc += self.back.tick(self.front.tick(self.osc.tick()) * self.level);
            self.level += step;
        }
        acc / OVER as f64
    }
}

/// Cymbale : trois transistors, quatre passe-haut. À l'attaque, le grave n'a d'abord que son haut : il s'ouvre en 150 ms.
#[derive(Clone)]
pub struct Cymbal {
    rate: f64,
    osc: Squares,
    fronts: [Front; 3],
    backs: [Back; 4],
    gains: [f64; 4],
    decay: f64,
    t: usize,
    levels: [f64; 4],
}

fn backs(rate: f64) -> [Back; 4] {
    [
        Back::new(LOW[5], LOW[6], LOW[7], rate),
        Back::new(3549.1, 1.2, LOW[7], rate),
        Back::new(MID[5], MID[6], MID[7], rate),
        Back::new(SHORT[5], SHORT[6], SHORT[7], rate),
    ]
}

impl Cymbal {
    pub fn new(rate: f64, bend: &Arc<Bend>, rng: &mut Rng) -> Self {
        let fast = rate * OVER as f64;
        Self {
            rate,
            osc: Squares::new(fast, rng),
            fronts: [&LOW, &MID, &SHORT].map(|p| Front::new(p, fast, bend)),
            backs: backs(fast),
            gains: [0.0; 4],
            decay: 0.5,
            t: 0,
            levels: [0.0; 4],
        }
    }

    pub fn hit(&mut self, tone: f64, decay: f64, rng: &mut Rng) {
        let fast = self.rate * OVER as f64;
        self.osc = Squares::new(fast, rng);
        self.backs = backs(fast);
        self.decay = decay;
        self.t = 0;
        self.levels = [0.0; 4];
        let low = 1.339883 * knob([1.0, 1.0, 1.0, 0.785, 0.398], tone);
        self.gains = [
            low,
            low,
            2.713766 * knob([1.0, 1.0, 1.0, 0.9, 0.5555], tone),
            11.076390 * knob([0.02, 0.14, 0.2804, 0.4, 0.4705], tone),
        ];
        for _ in 0..(fast * 0.005) as usize {
            let x = self.osc.tick();
            self.fronts.iter_mut().for_each(|f| _ = f.raw(x));
        }
    }

    fn env(&self, t: f64) -> [f64; 4] {
        let d = self.decay;
        let fall = |tau: f64| (-t / tau).exp();
        let rise = 1.0 - fall(0.0014);
        let low = 0.112 * (1.0 - 0.7712 * fall(0.111)) * (fall(knob([0.388, 0.619, 0.922, 1.168, 1.307], d)) - 0.07935).max(0.0);
        let mid = knob([0.317, 0.264, 0.276, 0.319, 0.329], d) * fall(knob([0.088, 0.102, 0.094, 0.076, 0.075], d))
            + 0.136 * fall(knob([0.171, 0.229, 0.343, 0.44, 0.491], d));
        [low, 0.032 * rise * fall(0.324), rise * mid, rise * fall(0.02823)]
    }

    pub fn tick(&mut self) -> f64 {
        // le modèle part du niveau de l'instant zéro : le grave n'y est pas nul
        if self.t == 0 {
            self.levels = self.env(0.0);
        }
        self.t += 1;
        let to = self.env(self.t as f64 / self.rate);
        let step: [f64; 4] = std::array::from_fn(|i| (to[i] - self.levels[i]) / OVER as f64);
        let short = self.levels[3] > 1e-7;
        let mut acc = 0.0;
        for _ in 0..OVER {
            let x = self.osc.tick();
            let low = self.fronts[0].tick(x);
            let mid = self.fronts[1].tick(x);
            acc += self.gains[0] * self.backs[0].tick(low * self.levels[0])
                + self.gains[1] * self.backs[1].tick(low * self.levels[1])
                + self.gains[2] * self.backs[2].tick(mid * self.levels[2]);
            if short {
                let high = self.fronts[2].tick(x);
                acc += self.gains[3] * self.backs[3].tick(high * self.levels[3]);
            }
            for (l, s) in self.levels.iter_mut().zip(step) {
                *l += s;
            }
        }
        acc / OVER as f64
    }
}

/// Cloche : deux oscillateurs, une porte, un passe-bande. Forme : bande, Q, part haute de chacun, montée et chute (µs), dosage, fuite, coupure.
const BELL: [f64; 9] = [
    779.8243318841633, 6.472122874335093, 0.058105708310473396, 0.11254868065057913, 359.4623499811495, 6.0139318234831745, 0.6496740612168369,
    0.01816103319451486, 25586.025600399007,
];
const RING: [f64; 9] = [
    20.053690070190395, 32.31620947815012, 5.423718146974757, 2.170758661789866, 8.313174168847663, 107.12393914764074, 0.9161261160177537,
    27.596985512635, 496.6784690980421,
];

#[derive(Clone)]
pub struct Bell {
    rate: f64,
    band: Svf,
    phase: [f64; 2],
    v: [f64; 2],
    mean: [f64; 2],
    up: f64,
    down: f64,
    level: f64,
    y: f64,
    t: usize,
}

impl Bell {
    pub fn new(rate: f64) -> Self {
        let fast = rate * OVER as f64;
        let coef = |us: f64| 1.0 - (-1.0 / fast / (us * 1e-6)).exp();
        let mut b = Self {
            rate,
            band: Svf::new(BELL[0], BELL[1], fast),
            phase: [0.0; 2],
            v: [0.0; 2],
            mean: [0.0; 2],
            up: coef(BELL[4]),
            down: coef(BELL[5]),
            level: 0.0,
            y: 0.0,
            t: 0,
        };
        let (skip, n) = ((fast * 0.02) as usize, (fast * 0.2) as usize);
        let mut sum = [0.0; 2];
        for i in 0..skip + n {
            b.waves();
            if i >= skip {
                sum[0] += b.v[0];
                sum[1] += b.v[1];
            }
        }
        b.mean = sum.map(|s| s / n as f64);
        b
    }

    #[inline]
    fn waves(&mut self) {
        for (j, f) in [558.35, 823.65].into_iter().enumerate() {
            let p = &mut self.phase[j];
            *p += f / (self.rate * OVER as f64);
            if *p >= 1.0 {
                *p -= 1.0;
            }
            let high = *p < BELL[2 + j];
            self.v[j] += (high as u8 as f64 - self.v[j]) * if high { self.up } else { self.down };
        }
    }

    pub fn hit(&mut self, rng: &mut Rng) {
        let fast = self.rate * OVER as f64;
        self.phase = [rng.next(), rng.next()];
        self.band = Svf::new(BELL[0], BELL[1], fast);
        (self.level, self.y, self.t) = (0.0, 0.0, 0);
        for _ in 0..(fast * 0.003) as usize {
            self.waves();
        }
    }

    pub fn tick(&mut self) -> f64 {
        self.t += 1;
        let ms = self.t as f64 * 1000.0 / self.rate;
        let fall = |tau: f64| (-ms / tau).exp();
        let to = (1.0 - fall(RING[6])) * (RING[0] * fall(RING[3]) + RING[1] * fall(RING[4]) + RING[2] * fall(RING[5]));
        let step = (to - self.level) / OVER as f64;
        let cut = pole(BELL[8].min(1000.0 * RING[7] * fall(RING[8])), self.rate * OVER as f64);
        let mut acc = 0.0;
        for _ in 0..OVER {
            self.waves();
            let s = ((self.v[0] - self.mean[0]) + BELL[6] * (self.v[1] - self.mean[1])) * self.level;
            let (b, _) = self.band.tick(s);
            self.y += (b + BELL[7] * s - self.y) * cut;
            acc += self.y;
            self.level += step;
        }
        acc / OVER as f64
    }
}
