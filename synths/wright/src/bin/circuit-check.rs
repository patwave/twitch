//! Pour comparer le kit aux modèles de référence : `circuit-check <dossier> [débit] [coups]` écrit chaque son brut (f32, 44,1 kHz) et affiche ce qu'il coûte.

#[path = "../circuit/mod.rs"]
mod circuit;

use circuit::{P, SPEC};
use std::time::Instant;
use wright_core::{Event, harness::Rig};

fn main() {
    let dir = std::env::args().nth(1).expect("usage: circuit-check <folder>");
    let rate: f32 = std::env::args().nth(2).and_then(|r| r.parse().ok()).unwrap_or(44_100.0);
    // plus de coups : des moyennes plus sûres pour les sons de bruit
    let hits: Option<usize> = std::env::args().nth(3).and_then(|n| n.parse().ok());
    let k: &[(&str, u8, f32, usize, &[(P, f32)])] = &[
        ("kick", 36, 1.5, 1, &[(P::KICK_DECAY, 0.5)]),
        ("kick-long", 36, 2.5, 1, &[(P::KICK_DECAY, 1.0), (P::KICK_TONE, 1.0)]),
        ("kick-short", 36, 1.0, 1, &[(P::KICK_DECAY, 0.0), (P::KICK_TONE, 0.0)]),
        ("snare", 38, 0.6, 8, &[]),
        ("closed", 42, 0.3, 8, &[]),
        ("open", 46, 0.8, 8, &[]),
        ("open-long", 46, 1.2, 8, &[(P::OPEN_DECAY, 1.0)]),
        ("cymbal", 49, 1.5, 8, &[]),
        ("cymbal-dark", 49, 1.5, 8, &[(P::CYMBAL_TONE, 1.0), (P::CYMBAL_DECAY, 0.0)]),
        ("bell", 56, 0.8, 8, &[]),
        ("clap", 39, 0.6, 8, &[]),
        ("rim", 37, 0.2, 1, &[]),
        ("claves", 75, 0.2, 1, &[]),
        ("maracas", 70, 0.15, 8, &[]),
        ("lt", 43, 0.6, 8, &[(P::LT_TUNING, 0.15)]),
        ("mt", 47, 0.6, 8, &[(P::MT_TUNING, 0.15)]),
        ("ht", 50, 0.6, 8, &[(P::HT_TUNING, 0.15)]),
        ("lc", 64, 0.6, 1, &[]),
        ("mc", 63, 0.6, 1, &[]),
        ("hc", 62, 0.6, 1, &[]),
    ];
    for (name, key, secs, count, set) in k {
        let count = &if *count > 1 { hits.unwrap_or(*count) } else { 1 };
        let mut rig = Rig::new(&SPEC, rate);
        for (p, x) in *set {
            rig = rig.with(*p, *x);
        }
        let mut bytes = Vec::new();
        let start = Instant::now();
        for _ in 0..*count {
            let s = rig.play(&[(0.0, Event::On { key: *key, ch: 0, vel: 100.0 / 127.0 })], *secs, None);
            bytes.extend(s.l.iter().flat_map(|x| x.to_le_bytes()));
        }
        println!("{name:12} {:5.1} % of a core", 100.0 * start.elapsed().as_secs_f32() / (secs * *count as f32));
        std::fs::write(format!("{dir}/{name}.f32"), bytes).unwrap();
    }
    // un rythme de huit mesures qui passe par tous les sons, 112 à la noire
    let step = 60.0 / 112.0 / 4.0;
    let mut events = Vec::new();
    let mut add = |bar: usize, key: u8, steps: &[usize], vel: f32| {
        for s in steps {
            events.push(((bar * 16 + s) as f32 * step + 0.01, Event::On { key, ch: 0, vel: vel / 127.0 }));
        }
    };
    for bar in 0..8 {
        let last = bar % 4 == 3;
        add(bar, 36, if bar % 2 == 0 { &[0, 7, 10] } else { &[0, 3, 10, 11] }, 100.0);
        add(bar, if bar < 4 { 38 } else { 39 }, &[4, 12], 100.0);
        add(bar, 42, &[0, 2, 4, 6, 8, 10, 12], 92.0);
        add(bar, 42, &[1, 5, 9, 13], 55.0);
        add(bar, 46, &[14], 92.0);
        if bar >= 2 {
            add(bar, 70, &[0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15], 75.0);
        }
        if bar % 4 == 1 {
            add(bar, 56, &[0, 3, 6, 10, 12], 95.0);
        }
        if bar % 4 == 2 {
            add(bar, 62, &[2, 3], 100.0);
            add(bar, 64, &[6, 14], 100.0);
            add(bar, 63, &[11], 100.0);
            add(bar, 75, &[0, 7], 90.0);
        }
        if last {
            add(bar, 50, &[8, 9], 105.0);
            add(bar, 47, &[10, 11], 105.0);
            add(bar, 43, &[12], 105.0);
            add(bar, 41, &[14], 110.0);
            add(bar, 37, &[3, 6], 100.0);
        }
        if bar % 4 == 0 {
            add(bar, 49, &[0], 100.0);
        }
    }
    let secs = 8.0 * 16.0 * step + 1.5;
    let start = Instant::now();
    let s = Rig::new(&SPEC, rate).play(&events, secs, None);
    println!("beat         {:5.1} % of a core", 100.0 * start.elapsed().as_secs_f32() / secs);
    std::fs::write(format!("{dir}/beat.f32"), s.l.iter().flat_map(|x| x.to_le_bytes()).collect::<Vec<u8>>()).unwrap();
}
