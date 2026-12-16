// Types de traitement de l'extension Gentle Stream : chacun se coche à part et a son niveau, en 4 crans (léger,
// moyen, fort, drastique). Partagé par le WASM (extension/wasm/sound-guard-wasm.cpp) et l'outil d'analyse
// (--treatments), pour rejouer hors ligne ce qu'entend le spectateur. Le filtre OBS garde ses trois préréglages.

#pragma once

#include "sound-guard-core.hpp"

#include <array>
#include <string>

namespace sound_guard {

// Les numéros sont ceux qu'utilise engine.js (TREATMENTS, champ bit) : ne pas les réordonner.
enum class Treatment { jumps = 0, restarts = 1, loud = 2, highs = 3, tones = 4, hits = 5, ear = 6 };
constexpr int kTreatments = 7;
constexpr int kLevels = 4; // 0 léger, 1 moyen, 2 fort, 3 drastique

struct TreatmentChoice {
	bool on = false;
	int level = 1;
};
using Treatments = std::array<TreatmentChoice, kTreatments>;

Settings treatment_settings(const Treatments &t);
const char *treatment_name(Treatment t); // jumps, restarts, loud, highs, tones, hits, ear

// « jumps:2,restarts:3,highs:1 » : les types cités sont cochés, au niveau donné (0 à 3) ; les autres décochés.
bool treatments_from_text(const std::string &text, Treatments &out, std::string &error);
std::string treatments_to_text(const Treatments &t);

} // namespace sound_guard
