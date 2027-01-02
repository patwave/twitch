//! Clap, rimshot, claves et maracas.

use super::parts::*;
use std::f64::consts::PI;

const OVER: usize = 8;
const STARTS: [f64; 4] = [0.0, 0.0109, 0.0230, 0.0309];
const CLAP: [f64; 13] = [
    4.473705440708478, 0.668151166948934, 3.3661384226161473, 19.063328645741453, 1.1481583444262742, 1.420843260181768, 1.151296441708623,
    1.0008317378915934, 1.2738727877903582, 47.478319242041735, 215.61961675651997, 0.0017219873538637277, 4.127507376631267,
];

/// Clap : un bruit filtré, quatre claquements qui saturent, puis une traîne sourde.
#[derive(Clone, Default)]
pub struct Clap {
    fast: f64,
    i: usize,
    band: Svf,
    high: Svf,
    tail: f64,
    top: f64,
    pt: f64,
    ph: f64,
}

impl Clap {
    pub fn new(rate: f64, rng: &mut Rng) -> Self {
        let fast = rate * OVER as f64;
        let mut c =
            Self { fast, band: Svf::new(1158.0, 1.271, fast), high: Svf::new(583.5, 0.7, fast), pt: pole(150.0, fast), ph: pole(15_000.0, fast), ..Self::default() };
        for _ in 0..4000 {
            c.noise(rng);
        }
        c
    }

    pub fn hit(&mut self) {
        (self.i, self.tail, self.top) = (0, 0.0, 0.0);
    }

    /// Le bruit filtré ; son niveau ne dépend pas du débit de l'hôte.
    #[inline]
    fn noise(&mut self, rng: &mut Rng) -> f64 {
        let w = (rng.next() + rng.next() + rng.next() - 1.5) * 2.0 * (self.fast / (REF * OVER as f64)).sqrt();
        let (b, _) = self.band.tick(w);
        self.high.tick(b + 0.04823 * w).1
    }

    pub fn tick(&mut self, rng: &mut Rng) -> f64 {
        let q = &CLAP;
        let mut acc = 0.0;
        for _ in 0..OVER {
            let t = self.i as f64 / self.fast;
            self.i += 1;
            let s = self.noise(rng);
            let k = STARTS.iter().rposition(|x| t >= *x).unwrap_or(0);
            let ms = (t - STARTS[k]) * 1000.0;
            let fall = |tau: f64| (-ms / tau).exp();
            let shape = if k == 3 { fall(q[3]) + q[11] * fall(q[12]) } else { fall(q[2]) };
            let amp = if k == 0 { 1.0 } else { q[3 + k] } * (1.0 - fall(0.15)) * shape;
            let tail = if k < 3 { 0.0 } else { s * (1.0 - fall(0.5)) * (q[7] * fall(q[9]) + q[8] * fall(q[10])) };
            self.tail += self.pt * (tail - self.tail);
            self.top += self.ph * (q[1] * (q[0] * amp * s).tanh() + self.tail - self.top);
            acc += self.top;
        }
        acc / OVER as f64
    }
}

const SLOW: usize = 4;
const RIM: [f64; 19] = [
    465.3041930917542, 6.3886955200719076, 2.0737004771119136, 0.2693237149044164, 1711.2260400385787, 1.7737889773453968, 2.8562895606248024,
    49.78038165353131, -0.003409510115681038, 867.6734047188471, 44160.771639772334, 0.30202223882669005, 20.604087978381436, 25.301782959113282,
    0.025898609992757646, 9.236866187927573, 0.5997052752021714, 0.5763985696131552, 1.3943034739813518,
];

/// Rimshot : deux ponts en T, un transistor qui sature, une porte.
#[derive(Clone, Default)]
pub struct Rim {
    fast: f64,
    i: usize,
    low: f64,
    l: f64,
    m: f64,
}

impl Rim {
    pub fn new(rate: f64) -> Self {
        Self { fast: rate * SLOW as f64, ..Self::default() }
    }

    pub fn hit(&mut self) {
        *self = Self { fast: self.fast, ..Self::default() };
    }

    pub fn tick(&mut self) -> f64 {
        let q = &RIM;
        let (ph, pl) = (pole(q[9], self.fast), pole(q[10], self.fast));
        let mut acc = 0.0;
        for _ in 0..SLOW {
            let t = self.i as f64 / self.fast - q[13] / REF;
            self.i += 1;
            let y = if t < 0.0 {
                0.0
            } else {
                let ms = t * 1000.0;
                let m = q[3] * (2.0 * PI * q[0] * t + q[2]).sin() * (-ms / q[1]).exp() + (2.0 * PI * q[4] * t + q[6]).sin() * (-ms / q[5]).exp();
                let gate = if ms <= q[15] { 1.0 } else { (-(ms - q[15]) / q[16]).exp() };
                let v = m + q[8];
                let bent = if v > 0.0 { q[11] } else { -q[17] } * (q[7] * v.abs().powf(q[18])).tanh();
                gate * ((-ms / q[12]).exp() * bent + q[14] * m)
            };
            self.low += ph * (y - self.low);
            self.l += pl * (y - self.low - self.l);
            self.m += pl * (self.l - self.m);
            acc += self.m;
        }
        acc / SLOW as f64
    }
}

const CLAVES: [f64; 8] =
    [2421.807846595747, 10.03719925513984, 7.276948280384525, 1.345189984143448, 0.6486205028627197, 32.39349689417545, 1.1417505671714439, 8000.002385511352];

/// Claves : un seul pont en T, puis la porte.
#[derive(Clone, Default)]
pub struct Claves {
    fast: f64,
    i: usize,
    l: f64,
}

impl Claves {
    pub fn new(rate: f64) -> Self {
        Self { fast: rate * SLOW as f64, ..Self::default() }
    }

    pub fn hit(&mut self) {
        (self.i, self.l) = (0, 0.0);
    }

    pub fn tick(&mut self) -> f64 {
        let q = &CLAVES;
        let p = pole(q[7], self.fast);
        let mut acc = 0.0;
        for _ in 0..SLOW {
            let t = self.i as f64 / self.fast - q[2] / REF;
            self.i += 1;
            let ms = t * 1000.0;
            let y = if t < 0.0 { 0.0 } else { q[4] * (2.0 * PI * q[0] * t + q[3]).sin() * (-ms / q[1]).exp() };
            let gate = if ms <= q[5] { 1.0 } else { (-(ms - q[5]) / q[6]).exp() };
            self.l += p * (y * gate - self.l);
            acc += self.l;
        }
        acc / SLOW as f64
    }
}

const MARACAS: [f64; 8] =
    [2.956322334021017, 18.543594797052624, 1.0004549817457742, 4.987465886086491E-08, 0.2644451721519844, 11138.580526228146, 1.6366592493072343, 5649.720732850143];

/// Maracas : un bruit qui monte puis tombe, un passe-haut résonant.
#[derive(Clone, Default)]
pub struct Maracas {
    fast: f64,
    i: usize,
    high: Svf,
    l: f64,
    m: f64,
}

impl Maracas {
    pub fn new(rate: f64) -> Self {
        let fast = rate * SLOW as f64;
        Self { fast, high: Svf::new(MARACAS[5], MARACAS[6], fast), ..Self::default() }
    }

    pub fn hit(&mut self) {
        let fast = self.fast;
        *self = Self { fast, high: Svf::new(MARACAS[5], MARACAS[6], fast), ..Self::default() };
    }

    pub fn tick(&mut self, rng: &mut Rng) -> f64 {
        let q = &MARACAS;
        let p = pole(q[7], self.fast);
        let even = (self.fast / (REF * SLOW as f64)).sqrt();
        let mut acc = 0.0;
        for _ in 0..SLOW {
            let ms = self.i as f64 / self.fast * 1000.0;
            self.i += 1;
            let env = if ms <= 0.0 {
                0.0
            } else if ms < q[1] {
                q[0] * (ms / q[1]).powf(q[2])
            } else {
                let d = ms - q[1];
                q[0] * 10f64.powf(-(q[3] * d + q[4] * d * d) / 20.0)
            };
            let (_, h) = self.high.tick(2.0 * (rng.next() * 2.0 - 1.0) * env * even);
            self.l += p * (h - self.l);
            self.m += p * (self.l - self.m);
            acc += self.m;
        }
        acc / SLOW as f64
    }
}
