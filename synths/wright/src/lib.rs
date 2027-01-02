//! Un instrument de Wright Instruments, seul dans son plugin : Pd l'ouvre par son chemin sans chercher parmi 55.
//! La « feature » choisit lequel ; sans elle, il n'y a rien à exporter.

/// Notre boîte à rythmes, qui n'est pas de Wright : seulement leur socle.
#[cfg(feature = "circuitdrums")]
mod circuit;

macro_rules! instrument {
    ($feature:literal, $spec:path) => {
        #[cfg(feature = $feature)]
        mod plugin {
            use nice_plug::prelude::*;
            use wright_core::Spec;
            use wright_shell::{Shell, Unit};

            pub struct Alone;

            impl Unit for Alone {
                const SPEC: &'static Spec = &$spec;
                const CLAP_ID: &'static str = concat!("io.github.diellirexhaj.wright.", $feature);
            }

            nice_export_vst3!(Shell<Alone>);
        }
    };
}

instrument!("pipewright", wright_keys::pipe::SPEC);
instrument!("ensemblewright", wright_keys::ens::SPEC);
instrument!("wheelwright", wright_keys::wheel::SPEC);
instrument!("hammerwright", wright_keys::hammer::SPEC);
instrument!("analogwright", wright_synths::analog::SPEC);
instrument!("beatwright", wright_drums::beat::SPEC);
instrument!("drumwright", wright_drums::drum::SPEC);
instrument!("circuitdrums", crate::circuit::SPEC);
