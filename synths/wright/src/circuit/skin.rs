//! Grosse caisse, caisse claire, toms et congas : les circuits résonants, pièce par pièce pour les deux premières.

use super::parts::*;
use std::f64::consts::PI;

const OVER: usize = 16;
/// Écart de chaque pièce du circuit à sa valeur nominale, réglé sur les enregistrements (dans les tolérances).
const KICK: [f64; 14] = [
    0.9876475369118135, 0.9286414360492423, 1.010429138019064, 1.05, 1.1853286375950953, 1.0817002856079923, 1.1408864882413807,
    1.0439315754490184, 1.0356294690695231, 1.2, 4.0, 1.5991887861776712, 0.4701949692559121, 1.1285907622219593,
];

/// Grosse caisse (schéma : Werner, Abel, Smith, DAFx-14, figure 1).
#[derive(Clone, Default)]
pub struct Kick {
    dt: f64,
    i: usize,
    rk: f64,
    req: f64,
    x1: f64,
    x2: f64,
    v40: f64,
    v43: f64,
    v39: f64,
    v38: f64,
    vp: f64,
    vrp: f64,
    lp: f64,
    hp1: f64,
    hp2: f64,
    ic42: f64,
}

impl Kick {
    pub fn new(rate: f64) -> Self {
        Self { dt: 1.0 / (rate * OVER as f64), ..Self::default() }
    }

    pub fn hit(&mut self, tone: f64, decay: f64) {
        let r = 10e3 * (1.0 - tone);
        *self = Self {
            dt: self.dt,
            rk: 500e3 * KICK[9] * decay + 50.0,
            req: 220.0 + 10e3 * r / (10e3 + r),
            v39: -0.1,
            v38: 0.645,
            ..Self::default()
        };
    }

    pub fn tick(&mut self) -> f64 {
        const VT: f64 = 0.026;
        const IS: f64 = 1e-12;
        let p = &KICK;
        let dt = self.dt;
        let (r161, r165, r166, r167, r170) = (1e6 * p[7], 47e3 * p[3], 6.8e3 * p[2], 1e6, 470e3 * p[8]);
        let (c41, c42, c39, c40, c43, c38) = (15e-9 * p[0], 15e-9 * p[1], 33e-9 * p[5], 15e-9 * p[6], 33e-6, 100e-9 * p[4]);
        let (r162, r163, r164, r169, r159, r160, r156) = (4.7e3, 100e3, 47e3, 47e3, 100e3, 22e3, 1e6);
        let rk = self.rk;
        let mut acc = 0.0;
        for _ in 0..OVER {
            let trig = if (self.i as f64) * dt < 1e-3 { p[10] } else { 0.0 };
            self.i += 1;
            // mise en forme de l'impulsion, diode D53 vers le bas (Newton)
            let g = c40 / dt;
            let mut vp = (trig - self.v40).max(-0.8);
            // tant que la diode ne conduit pas, l'équation est linéaire : une division suffit
            let free = (g * (trig - self.v40) + trig / r163) / (g + 1.0 / r163 + 1.0 / r162);
            let tries = if free > -0.1 { 0 } else { 8 };
            if tries == 0 {
                vp = free;
            }
            for _ in 0..tries {
                let e = IS * (-vp / VT).min(60.0).exp();
                let f = g * (trig - vp - self.v40) + (trig - vp) / r163 - vp / r162 + e - IS;
                let s = f / (-g - 1.0 / r163 - 1.0 / r162 - e / VT);
                vp -= s.clamp(-0.05, 0.05) * if s.abs() > 0.05 && vp > 0.5 { s.abs() / 0.05 } else { 1.0 };
                if s.abs() < 1e-9 {
                    break;
                }
            }
            self.vp = vp;
            self.v40 = trig - vp;
            let before = self.v38;
            // enveloppe : Q41 vide C38 pendant l'impulsion, puis C38 remonte jusqu'à rouvrir Q42
            if trig > 1.0 {
                self.v38 += (0.03 - self.v38) * dt / 5e-6;
            } else {
                self.v38 = (self.v38 + (15.0 - self.v38) / r156 / c38 * dt).min(0.68);
            }
            if self.v38 != before {
                self.ic42 = 1e-14 * (self.v38 / VT).exp();
            }
            let ic42 = self.ic42;
            let vcomm = vp + self.x1;
            // D52 bloque vrp au-dessus de 0,6 V
            let free = ((15.0 - self.v39) / r160 - ic42 + vcomm / r161) / (1.0 / r160 + 1.0 / r161);
            let shut = free < 0.1 && self.v39 + free < 0.65;
            if shut {
                self.vrp = free;
            }
            for _ in 0..if shut { 0 } else { 6 } {
                let (v, e) = (self.vrp, IS * (self.vrp / VT).min(60.0).exp());
                let f = (15.0 - self.v39 - v) / r160 - ic42 - (self.v39 + v - 0.65).max(0.0) / r159 - (e - IS) - (v - vcomm) / r161;
                let d = -1.0 / r160 - if self.v39 + v > 0.65 { 1.0 / r159 } else { 0.0 } - e / VT - 1.0 / r161;
                let s = f / d;
                self.vrp = if v > 0.45 { v - s.clamp(-0.05, 0.05) } else { (v - s).min(0.6) };
                if s.abs() < 1e-9 {
                    break;
                }
            }
            if self.v39 + self.vrp < 0.1 {
                self.vrp = 0.1 - self.v39;
            }
            let vrp = self.vrp;
            let venv = self.v39 + vrp;
            self.v39 += (if vrp < 0.1 { 0.0 } else { IS * ((vrp / VT).min(60.0).exp() - 1.0) } + (vrp - vcomm) / r161) / c39 * dt;
            // Q43 : saturé au début, puis seulement sa fuite (équation 8)
            let ib = (venv - 0.65).max(0.0) / r159;
            let u = (-14.315 * (vcomm + p[12])).min(60.0);
            // ln(1 + exp(u)) ; loin de zéro, c'est 0 ou u
            let soft = if ib > 1e-6 || u < -23.0 { 0.0 } else if u > 30.0 { u } else { u.exp().ln_1p() };
            let ic = (150.0 * ib).min(vcomm / r166).max(-4.0 * ib) - soft * 1.4765e-5 * p[11] / 14.315;
            let i166 = (vcomm + r165 * ic) / (r165 + r166);
            // pont en T et retour
            let vbt = (vcomm + self.x2).clamp(-13.5, 13.5);
            let vfb = (self.v43 / rk - vbt / r164) / (1.0 / r169 + 1.0 / rk);
            self.v43 += (vfb - self.v43) / rk / c43 * dt;
            let i41 = -(vbt - vp) / r167;
            self.x1 += i41 / c41 * dt;
            self.x2 += (i41 + i166 - (vrp - vcomm) / r161 - (vfb - vcomm) / r170) / c42 * dt;
            // timbre, niveau, sortie
            self.lp += (vbt - self.lp) * dt / (self.req * 100e-9 * p[13]);
            self.hp1 += (self.lp - self.hp1) * dt / (100e3 * 0.47e-6);
            let o = self.lp - self.hp1;
            self.hp2 += (o - self.hp2) * dt / (182e3 * 0.47e-6);
            acc += o - self.hp2;
        }
        -acc / OVER as f64
    }
}

const SHELLS: [f64; 12] = [
    1.0311511071283963, 0.951529767009863, 1.0337002266392896, 0.985854823856688, 0.994526532444926, 0.9967331033912811, 0.9653624665317511,
    0.9569595542256337, 0.8001467111059486, 0.8789315144738434, 1.0338782191003364, 1.0945927605746872,
];
const WIRES: [f64; 7] = [
    2.1311161356411863, 3259.7769431812717, 175.15547881262898, 0.9807314559614295, 0.994404998485993, 1.0083680936643684, 0.42705617508729127,
];
/// Déclencheur de la caisse claire, en volts.
const ACCENT: f64 = 4.0;

/// Caisse claire : deux fûts et un bruit (schéma Roland).
#[derive(Clone, Default)]
pub struct Snare {
    dt: f64,
    i: usize,
    tone: f64,
    snap: f64,
    x1: f64,
    x2: f64,
    y1: f64,
    y2: f64,
    v57: f64,
    v63: f64,
    v65: f64,
    o: f64,
    e1: f64,
    e2: f64,
    vn: f64,
    vx: f64,
    vc56: f64,
    ns: f64,
    v66: f64,
    v67: f64,
    v69: f64,
    on: f64,
    /// Le bruit et sa polarisation une fois stables : chaque coup repart de là.
    ready: (f64, f64),
}

impl Snare {
    pub fn new(rate: f64, rng: &mut Rng) -> Self {
        let mut s = Self { dt: 1.0 / (rate * OVER as f64), vc56: -0.6, ..Self::default() };
        let (kn, amp) = s.noise();
        for _ in 0..(0.1 / s.dt) as usize {
            s.base(kn, amp, rng);
        }
        s.ready = (s.ns, s.vc56);
        s
    }

    pub fn hit(&mut self, tone: f64, snap: f64) {
        *self = Self { dt: self.dt, tone, snap, vx: 0.05, ns: self.ready.0, vc56: self.ready.1, ready: self.ready, ..Self::default() };
    }

    fn noise(&self) -> (f64, f64) {
        let kn = 1.0 - (-2.0 * PI * WIRES[1] * self.dt).exp();
        (kn, WIRES[0] * ((2.0 - kn) / kn).sqrt() * 12f64.sqrt())
    }

    /// Le bruit, puis le courant de base de Q48.
    #[inline]
    fn base(&mut self, kn: f64, amp: f64, rng: &mut Rng) -> f64 {
        const VT: f64 = 0.026;
        let beta = WIRES[2];
        self.ns += kn * (amp * (rng.next() - 0.5) - self.ns);
        let vb = self.ns - self.vc56;
        let mut x = ((vb - 0.6) / (100.0 * beta)).max(0.0);
        if vb > 0.3 {
            let u = 100.0 * (beta + 1.0);
            for _ in 0..5 {
                let d = vb - u * x - VT * (1.0 + beta * x / 1e-14).ln();
                let s = d / (u + VT * beta / (1e-14 + beta * x));
                x = (x + s).max(0.0);
                if s.abs() < 1e-6 * x {
                    break;
                }
            }
        }
        self.vc56 += (x - 6.5e-6) / 22e-9 * self.dt;
        x
    }

    pub fn tick(&mut self, rng: &mut Rng) -> f64 {
        let p = &SHELLS;
        let dt = self.dt;
        let (c58, c59, r196) = (56e-9 * p[0], 27e-9 * p[1], 680.0 * p[2]);
        let (c60, c61, r195) = (6.8e-9 * p[3], 15e-9 * p[4], 2200.0 * p[5]);
        let (c57, r190) = (6.8e-9 * p[6], 680.0 * p[7]);
        let (c63, c65, r192, c70) = (47e-9 * p[8], 47e-9 * p[9], 220.0 * p[10], 220e-12 * p[11]);
        let (a, b) = (100e3 * self.tone + 50.0, 100e3 * (1.0 - self.tone) + 50.0);
        let rf = 1.0 / (1.0 / 470e3 + 1.0 / 100e3);
        let rp = 1.0 / (1.0 / r190 + 1.0 / 100e3);
        let decay57 = (-dt / (rp * c57)).exp();
        let w = &WIRES;
        let (c51, c52, c53, c54) = (0.47e-6 * w[3], 0.1e-6, 1e-9, 2.7e-9);
        let (c66, c69) = (1.8e-9 * w[4], 10e-9);
        let (kn, amp) = self.noise();
        let mut acc = 0.0;
        for _ in 0..OVER {
            let trig = if (self.i as f64) * dt < 1e-3 { ACCENT } else { 0.0 };
            self.i += 1;
            // les fûts : C57 en parallèle de R189, valeur moyenne sur le pas
            let goal = trig * (1.0 - r190 / (r190 + 100e3));
            let next = goal + (self.v57 - goal) * decay57;
            let vp = trig - (goal + (self.v57 - next) * (rp * c57) / dt);
            self.v57 = next;
            let low = vp + self.x1 + self.x2;
            let il = -(low - vp) / 820e3;
            self.x1 += il / c58 * dt;
            self.x2 += (il + (vp + self.x1) / r196) / c59 * dt;
            let vq = trig * r192 / (r192 + 10e3);
            let high = vq + self.y1 + self.y2;
            let ih = -(high - vq) / 1e6;
            self.y1 += ih / c60 * dt;
            self.y2 += (ih + (vq + self.y1) / r195) / c61 * dt;
            let m = ((low - self.v63) / a + (high - self.v65) / b) / (1.0 / a + 1.0 / b + 1e-5);
            self.v63 += (low - self.v63 - m) / a / c63 * dt;
            self.v65 += (high - self.v65 - m) / b / c65 * dt;
            self.o += (-m / 100e3 * rf - self.o) * dt / (rf * c70);
            // le bruit ; enveloppe : Q47 charge C51 pendant l'impulsion, puis C51 se vide
            let ib = self.base(kn, amp, rng);
            let vw = trig * (1.0 + 10.0 * self.snap) / 11.0;
            let charge = if vw - 0.62 > self.e1 { (200.0 * (vw - 0.62 - self.e1) / 33e3).min(0.04) } else { 0.0 };
            self.e1 += (charge - (self.e1 - self.e2) / 15e3) / c51 * dt;
            self.e2 += ((self.e1 - self.e2) / 15e3 - (self.e2 - self.vn) / 15e3) / c52 * dt;
            // passe-haut (Q49)
            let m = self.vn - self.v66;
            let n = m - self.v67;
            let i67 = n / 47e3;
            let i66 = i67 + (m - n) / 22e3;
            self.v66 += i66 / c66 * dt;
            self.v67 += i67 / c66 * dt;
            // C53, D54 vers le collecteur de Q48 et C54
            self.vn += ((self.e2 - self.vn) / 15e3 - i66) / c53 * dt;
            self.vx = (self.vx - w[2] * ib / c54 * dt).max(0.05);
            if self.vn - self.vx > w[6] {
                self.vn = (c53 * self.vn + c54 * (self.vx + w[6])) / (c53 + c54);
                self.vx = self.vn - w[6];
            }
            let io = (n - self.v69) / 27e3;
            self.v69 += io / c69 * dt;
            self.on += (-io * rf - self.on) * dt / (rf * 220e-12);
            acc += self.o + self.on * w[5];
        }
        0.387 * acc / OVER as f64
    }
}

/// Un tom ou une conga : fréquences et glissés aux trois positions du bouton TUNING (0, ½, 1), durées (ms), puis les détails de l'attaque.
pub type Drum = [f64; 16];
#[rustfmt::skip]
pub const DRUMS: [Drum; 6] = [
    [81.70501455640873, 88.21689430514957, 99.25924363882643, 0.008168613882342109, 0.03066418229196823, 0.06400130462923284, 0.5124583759009208, 0.6378047397584408, 0.8809299906318419, 41.76105846716342, 84.03957519393904, 2.249751788527057, 0.33792941435632573, 1.8449859886683555, 1070.4482475987877, 0.8147243154388284],
    [124.28268281328, 134.93307430415481, 153.30951086640644, 0.0167074697190257, 0.024247579531582863, 0.0644099443669573, 0.5473105334285612, 0.680117305858737, 0.9821570289835688, 33.26382670541011, 54.675111502589886, 2.1995192351722936, 0.3606632625559706, 1.0753721302781472, 1481.752758687262, 0.7726005437642213],
    [170.15542368651498, 187.12874677394868, 211.74544100432823, 0.017405084028977016, 0.030789834180510116, 0.07323441380911538, 0.6400203753236338, 0.8260265128726053, 1.1965016492565965, 22.567875495056775, 39.88917669096312, 2.1220503367377987, 0.2872240522111338, 1.0366731283012829, 1845.953973592002, 0.7537840744935648],
    [184.52443530521828, 200.21491175009467, 224.2568828343401, 0.003783281863060802, 0.005620452484209461, 0.014572740899512203, 0.6441138482420328, 0.733704282365338, 0.9954509309296581, 43.03666524726234, 76.44697125440358, 2.0919982778827815, 0.27165001456788596, 0.9137556181746884, 818.6937537789053, 0.7985754093374854],
    [259.2092319334804, 281.0573696232593, 319.56925987953747, 0.009545813503455042, 0.012366383319584853, 0.020895977642067645, 0.41878945285706964, 0.5211501480093199, 0.7347161312336951, 11.17786270456319, 38.52126122155221, 1.9113760680750085, -0.007739296615368072, 0.10055282458242679, 1796.4457539344103, 0.9880965710012659],
    [375.08323231147, 412.5558551258898, 467.0618362011775, 0.011802118059380348, 0.012365257099635093, 0.017378982413035125, 0.6453819910047544, 0.814812676461983, 1.0815362424285133, 6.755230294458708, 34.188966391509695, 1.8753862021410692, 0.09130680690388165, 0.12608543323160784, 1192.439007199065, 0.7781300554430731],
];

const SLOW: usize = 4;

#[derive(Clone, Default)]
pub struct Tom {
    rate: f64,
    q: [f64; 9],
    clip: f64,
    cut: f64,
    /// Extinction du souffle (ms) ; 0 : une conga, qui n'en a pas.
    breath: f64,
    soft: f64,
    i: usize,
    l: f64,
    abc: [f64; 3],
}

impl Tom {
    pub fn new(rate: f64) -> Self {
        Self { rate, soft: pole(420.0, rate), ..Self::default() }
    }

    pub fn hit(&mut self, which: usize, tuning: f64) {
        let (d, p) = (&DRUMS[which], tuning);
        let through = |a: f64, b: f64, c: f64| a * (2.0 * p - 1.0) * (p - 1.0) + 4.0 * b * p * (1.0 - p) + c * p * (2.0 * p - 1.0);
        *self = Self {
            rate: self.rate,
            soft: self.soft,
            q: [
                through(d[0].ln(), d[1].ln(), d[2].ln()).exp(),
                through(d[3], d[4], d[5]).max(0.0),
                d[9],
                d[10],
                through(d[6], d[7], d[8]),
                d[11],
                d[12],
                d[13],
                6.0,
            ],
            clip: d[15],
            cut: pole(d[14], self.rate * SLOW as f64),
            breath: [108.0, 100.0, 100.0, 0.0, 0.0, 0.0][which],
            ..Self::default()
        };
    }

    pub fn tick(&mut self, rng: &mut Rng) -> f64 {
        let q = &self.q;
        let mut acc = 0.0;
        for _ in 0..SLOW {
            let t = (self.i as f64 / (SLOW as f64 * self.rate) - q[8] / REF) * 1000.0;
            self.i += 1;
            let x = if t < 0.0 {
                0.0
            } else {
                let phase = 2.0 * PI * q[0] * (t + q[1] * q[2] * (1.0 - (-t / q[2]).exp())) / 1000.0 + q[5];
                q[4] * (-t / q[3]).exp() * phase.sin() + q[6] * (-t / q[7]).exp()
            };
            self.l += self.cut * (x - self.l);
            acc += self.l;
        }
        let y = acc / SLOW as f64;
        let mut out = y / (1.0 + (y / self.clip).powi(8)).powf(0.125);
        if self.breath > 0.0 {
            let ms = (self.i / SLOW - 1) as f64 / self.rate * 1000.0;
            let level = 0.36 * (self.rate / REF).sqrt() * (-ms / self.breath).exp();
            let [a, b, c] = &mut self.abc;
            *a += self.soft * ((rng.next() * 2.0 - 1.0) * level - *a);
            *b += self.soft * (*a - *b);
            *c += self.soft * (*b - *c);
            out += *c;
        }
        out
    }
}
