// SPDX-License-Identifier: GPL-2.0-or-later
// Raccord C du cœur de Sound Guard pour l'extension : quelques fonctions exportées, appelées par
// l'AudioWorklet (sound-guard-processor.js). Le WASM est compilé seul, sans la colle JavaScript
// d'Emscripten, qui ne tourne pas dans un AudioWorklet.
//
// Un seul traitement par instance du module (un module par lecteur branché). Les canaux passent par
// deux tampons dans la mémoire du WASM : le processeur y écrit l'entrée, appelle sg_process, relit la sortie.

#include "sound-guard-core.hpp"

#include <algorithm>
#include <memory>

namespace {

constexpr int kChannels = 2;
constexpr size_t kMaxFrames = 1024;

std::unique_ptr<sound_guard::Processor> processor;
float buffers[kChannels][kMaxFrames];
float *channels[kChannels] = {buffers[0], buffers[1]};

// relevé depuis le dernier sg_read_report : le pire gain et le pire creux dans les aigus
double min_gain_db = 0;
double min_cut_db = 0;

sound_guard::Preset to_preset(int p)
{
	return p == 0 ? sound_guard::Preset::gentle : p == 2 ? sound_guard::Preset::protect : sound_guard::Preset::balanced;
}

} // namespace

extern "C" {

// preset : 0 doux, 1 équilibré, 2 protection
int sg_create(double sample_rate, int preset)
{
	processor = std::make_unique<sound_guard::Processor>(sample_rate, kChannels,
		sound_guard::Settings::from_preset(to_preset(preset)));
	processor->set_observer([](const sound_guard::HopReport &r) {
		min_gain_db = std::min(min_gain_db, r.gain_db);
		for (double cut : r.band_cut_db) min_cut_db = std::min(min_cut_db, cut);
	});
	return int(processor->latency_frames());
}

void sg_set_preset(int preset)
{
	if (processor) processor->set_settings(sound_guard::Settings::from_preset(to_preset(preset)));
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
void sg_reset_report() { min_gain_db = 0; min_cut_db = 0; }

} // extern "C"
