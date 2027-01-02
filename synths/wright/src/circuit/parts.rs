//! Les pièces communes : filtres, bruit, transistor « swing », six oscillateurs.

use std::f64::consts::PI;
use std::sync::Arc;

/// Débit des enregistrements sur lesquels les modèles ont été réglés : il fixe le niveau des bruits et les départs comptés en échantillons.
pub const REF: f64 = 44_100.0;

pub fn pole(f: f64, rate: f64) -> f64 {
    1.0 - (-2.0 * PI * f / rate).exp()
}

/// Filtre du second ordre à la règle du trapèze : passe-bande (1 au centre) et passe-haut.
#[derive(Clone, Default)]
pub struct Svf {
    g: f64,
    k: f64,
    a1: f64,
    s1: f64,
    s2: f64,
}

impl Svf {
    pub fn new(f: f64, q: f64, rate: f64) -> Self {
        let (g, k) = ((PI * f / rate).tan(), 1.0 / q);
        Self { g, k, a1: 1.0 / (1.0 + g * (g + k)), s1: 0.0, s2: 0.0 }
    }

    #[inline]
    pub fn tick(&mut self, v: f64) -> (f64, f64) {
        let b = self.a1 * self.s1 + self.g * self.a1 * (v - self.s2);
        let l = self.s2 + self.g * b;
        self.s1 = 2.0 * b - self.s1;
        self.s2 = 2.0 * l - self.s2;
        (self.k * b, v - self.k * b - l)
    }
}

/// Hasard uniforme de 0 à 1, différent à chaque coup.
#[derive(Clone)]
pub struct Rng(pub u64);

impl Rng {
    #[inline]
    pub fn next(&mut self) -> f64 {
        self.0 ^= self.0 << 13;
        self.0 ^= self.0 >> 7;
        self.0 ^= self.0 << 17;
        (self.0 >> 11) as f64 / (1u64 << 53) as f64
    }
}

const LOW: f64 = -30.0;
const HIGH: f64 = 12.0;
const SIZE: usize = 8192;

/// Le transistor « swing » : x / (1 + x^3,5)^(1/3,5) avec x = exp(u), en table.
pub struct Bend(Vec<f64>);

impl Bend {
    pub fn new() -> Arc<Self> {
        let at = |i: usize| {
            let x = (LOW + (HIGH - LOW) * i as f64 / SIZE as f64).exp();
            x / (1.0 + x.powf(3.5)).powf(1.0 / 3.5)
        };
        Arc::new(Self((0..=SIZE + 1).map(at).collect()))
    }

    #[inline]
    pub fn at(&self, u: f64) -> f64 {
        let x = ((u - LOW) * (SIZE as f64 / (HIGH - LOW))).clamp(0.0, SIZE as f64);
        let i = x as usize;
        let a = self.0[i];
        a + (x - i as f64) * (self.0[i + 1] - a)
    }
}

const FREQS: [f64; 6] = [345.38, 486.13, 558.41, 630.53, 823.73, 851.83];
const DUTY: [f64; 6] = [0.4651, 0.4600, 0.4585, 0.4746, 0.4705, 0.4766];

/// La somme des six carrés, moyennée sur chaque pas (bords exacts), sans continu.
#[derive(Clone)]
pub struct Squares {
    phase: [f64; 6],
    step: [f64; 6],
}

impl Squares {
    pub fn new(rate: f64, rng: &mut Rng) -> Self {
        Self { phase: std::array::from_fn(|_| rng.next()), step: FREQS.map(|f| f / rate) }
    }

    #[inline]
    pub fn tick(&mut self) -> f64 {
        let mut s = 0.0;
        for j in 0..6 {
            let (a, d, w) = (self.phase[j], self.step[j], DUTY[j]);
            let b = a + d;
            let over = b >= 1.0;
            let end = if over { w + w.min(b - 1.0) } else { w.min(b) };
            s += (end - w.min(a)) / d - w;
            self.phase[j] = if over { b - 1.0 } else { b };
        }
        s
    }
}
