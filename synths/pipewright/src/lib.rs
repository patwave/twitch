//! L'orgue de Wright Instruments, seul dans son plugin : Pd l'ouvre par son chemin sans chercher parmi 55 instruments.

use nice_plug::prelude::*;
use wright_core::Spec;
use wright_shell::{Shell, Unit};

pub struct Pipewright;

impl Unit for Pipewright {
    const SPEC: &'static Spec = &wright_keys::pipe::SPEC;
    const CLAP_ID: &'static str = "io.github.diellirexhaj.wright.pipewright";
}

nice_export_vst3!(Shell<Pipewright>);
