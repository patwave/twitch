//! Les sons d'usine et les paramètres d'un instrument, en JSON, pour bank/wrightsounds.fsx : `wright-sounds <instrument>`.
//! Les valeurs ont la forme de l'état du plugin (f32 de 0 à 1, i32, bool), telle que wright-shell l'enregistre.

#[path = "../circuit/mod.rs"]
mod circuit;

use serde_json::{Map, Value, json};
use wright_core::shared::write_array;
use wright_core::{Def, Kind, Spec};

fn stored(d: &Def, plain: f32, all: usize) -> Value {
    match d.kind {
        Kind::Num { .. } => json!({ "f32": d.norm(plain, all) }),
        Kind::Switch(_) => json!({ "bool": plain > 0.5 }),
        _ => json!({ "i32": plain as i32 }),
    }
}

fn main() {
    let id = std::env::args().nth(1).unwrap_or_default();
    let mut all = wright_keys::ALL.iter().chain(wright_synths::ALL).chain(wright_drums::ALL).chain(&[&circuit::SPEC]);
    let Some(spec) = all.find(|s: &&&'static Spec| s.id == id) else {
        eprintln!("usage: wright-sounds <instrument>, e.g. wright-sounds wheelwright");
        std::process::exit(1);
    };
    let defs = spec.all_defs();
    let n = defs.len();
    let params: Vec<Value> = defs
        .iter()
        .enumerate()
        .map(|(index, d)| {
            let range = match d.kind {
                Kind::Num { min, max, .. } => json!([min, max]),
                Kind::Pick { names, .. } => json!(names),
                _ => Value::Null,
            };
            let (curve, unit) = match d.kind {
                Kind::Num { curve, unit, .. } => (format!("{curve:?}"), format!("{unit:?}")),
                _ => Default::default(),
            };
            json!({ "id": d.id, "index": index, "page": d.page, "name": d.name, "range": range, "curve": curve, "unit": unit, "default": stored(d, d.default(), n) })
        })
        .collect();
    let sounds: Vec<Value> = (spec.presets)()
        .iter()
        .map(|p| {
            let values: Map<String, Value> = p.values.iter().map(|(i, v)| (defs[*i].id.to_owned(), stored(&defs[*i], *v, n))).collect();
            let tables: Map<String, Value> = p.arrays.iter().map(|(k, v)| (k.clone(), write_array(v).into())).collect();
            json!({ "bank": p.bank, "name": p.name, "values": values, "tables": tables })
        })
        .collect();
    println!("{}", json!({ "params": params, "sounds": sounds }));
}
