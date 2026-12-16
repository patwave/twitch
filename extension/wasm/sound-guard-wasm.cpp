// SPDX-License-Identifier: GPL-2.0-or-later
// Raccord C du cœur de Sound Guard pour l'extension : quelques fonctions exportées, appelées par
// l'AudioWorklet (sound-guard-processor.js). Le WASM est compilé seul, sans la colle JavaScript
// d'Emscripten, qui ne tourne pas dans un AudioWorklet.
//
// Un seul traitement par instance du module (un module par lecteur branché). Les canaux passent par
// deux tampons dans la mémoire du WASM : le processeur y écrit l'entrée, appelle sg_process, relit la sortie.

#include "sound-guard-core.hpp"
#include "sound-guard-treatments.hpp"

#include <algorithm>
#include <memory>

namespace {

constexpr int kChannels = 2;
constexpr size_t kMaxFrames = 1024;

std::unique_ptr<sound_guard::Processor> processor;
float buffers[kChannels][kMaxFrames];
float *channels[kChannels] = {buffers[0], buffers[1]};

// relevé depuis le dernier sg_reset_report : le pire gain, le pire creux dans les aigus, le pire creux sur une
// note pure et la note suivie
double min_gain_db = 0;
double min_cut_db = 0;
double min_tone_cut_db = 0;
double min_ear_cut_db = 0;
double tone_hz = 0;

sound_guard::Settings settings_for(int mask, int levels)
{
	sound_guard::Treatments t;
	for (int i = 0; i < sound_guard::kTreatments; ++i)
		t[size_t(i)] = {((mask >> i) & 1) != 0, (levels >> (2 * i)) & 3};
	return sound_guard::treatment_settings(t);
}


} // namespace

extern "C" {

// Types de traitement (sound-guard-treatments.hpp) : mask, un bit par type coché (bit i = Treatment i) ;
// levels, 2 bits par type (bits 2i et 2i+1), du cran 0 (léger) au cran 3 (drastique).
int sg_create(double sample_rate, int mask, int levels)
{
	processor = std::make_unique<sound_guard::Processor>(sample_rate, kChannels,
		settings_for(mask, levels));
	processor->set_observer([](const sound_guard::HopReport &r) {
		min_gain_db = std::min(min_gain_db, r.gain_db);
		for (double cut : r.band_cut_db) min_cut_db = std::min(min_cut_db, cut);
		min_tone_cut_db = std::min(min_tone_cut_db, r.tone_cut_db);
		min_ear_cut_db = std::min(min_ear_cut_db, r.ear_cut_db);
		if (r.tone_hz > 0) tone_hz = r.tone_hz;
	});
	return int(processor->latency_frames());
}

// Change les traitements sans perdre le niveau habituel appris (set_settings ne remet à zéro que si la latence ou
// les bandes changent, ce qu'aucun type ne fait).
void sg_configure(int mask, int levels)
{
	if (processor) processor->set_settings(settings_for(mask, levels));
}

// Réapprend le niveau habituel : nouvelle vidéo, ou demande du spectateur.
void sg_restart()
{
	if (processor) processor->reset(false);
}

float *sg_buffer(int channel) { return buffers[channel]; }
int sg_max_frames() { return int(kMaxFrames); }

void sg_process(int frames)
{
	if (processor && frames > 0 && size_t(frames) <= kMaxFrames) processor->process(channels, size_t(frames));
}

// Rapport : référence et sonie momentanée du dernier pas, pire gain et pire creux depuis le dernier appel.
double sg_reference_lufs() { return processor ? processor->last_report().reference_lufs : 0; }
double sg_momentary_lufs() { return processor ? processor->last_report().momentary_lufs : 0; }
double sg_min_gain_db() { return min_gain_db; }
double sg_min_cut_db() { return min_cut_db; }
double sg_min_tone_cut_db() { return min_tone_cut_db; }
double sg_tone_hz() { return tone_hz; }
double sg_min_ear_cut_db() { return min_ear_cut_db; }
void sg_reset_report() { min_gain_db = 0; min_cut_db = 0; min_tone_cut_db = 0; tone_hz = 0; min_ear_cut_db = 0; }

// Apprentissage : secondes de son retenues, secondes nécessaires, référence fiable (1) ou non (0).
double sg_learned_seconds() { return processor ? processor->learned_seconds() : 0; }
double sg_warmup_seconds() { return processor ? processor->settings().reference_warmup_s : 0; }
int sg_trusted() { return processor && processor->reference_trusted() ? 1 : 0; }
// Le profil protège-t-il déjà pendant l'apprentissage (plafond et aigus d'après la référence initiale) ?
int sg_protects_while_learning() { return processor && processor->settings().protect_while_learning ? 1 : 0; }

} // extern "C"
