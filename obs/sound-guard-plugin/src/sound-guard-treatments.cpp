// Types de traitement et leurs 4 crans : voir sound-guard-treatments.hpp. Les crans léger, moyen et fort reprennent
// les préréglages doux, équilibré et protégé du filtre OBS ; drastique est le mode retenu à l'écoute du 2026-12-16
// (« Migraine attack » avec tous les ajouts : il permet de suivre un stream avec une grosse migraine).
// Valeurs à régler sur des captures (bouton « Save the last 60 s ») et à l'écoute.

#include "sound-guard-treatments.hpp"

#include <sstream>

namespace sound_guard {

namespace {

const char *const kNames[kTreatments] = {"jumps", "restarts", "loud", "highs", "tones", "hits", "ear"};

template <typename T> T pick(const std::array<T, kLevels> &values, int level)
{
	return values[size_t(level < 0 ? 0 : level >= kLevels ? kLevels - 1 : level)];
}

} // namespace

Settings treatment_settings(const Treatments &t)
{
	Settings s;
	const auto &jumps = t[size_t(Treatment::jumps)], &restarts = t[size_t(Treatment::restarts)],
		   &loud = t[size_t(Treatment::loud)], &highs = t[size_t(Treatment::highs)],
		   &tones = t[size_t(Treatment::tones)], &hits = t[size_t(Treatment::hits)], &ear = t[size_t(Treatment::ear)];

	// Sauts brusques : le limiteur de montées
	s.rise_enabled = jumps.on;
	if (jumps.on) {
		s.rise_db_per_s = pick<double>({200, 130, 80, 40}, jumps.level);
		s.rise_floor_lu = pick<double>({-10, -14, -18, -22}, jumps.level);
		s.rise_tolerance_db = pick<double>({3, 2.5, 2, 1.5}, jumps.level);
		s.rise_hold_s = pick<double>({2, 3, 4, 4}, jumps.level);
		s.rise_fall_db_per_s = pick<double>({10, 7, 5, 5}, jumps.level);
	}
	// Reprises après un silence : agit sur le limiteur de montées, donc seulement avec les sauts. L'oubli du niveau
	// précédent s'arrête à 6, 12 ou 18 dB sous le dernier sommet ; drastique : sans limite (24 dB et plus mesurés).
	if (jumps.on && restarts.on) {
		s.rise_drop_db = 15.0; // voix qui reprend à +35-41 dB après un silence (captures Twitch)
		s.rise_drop_depth_db = pick<double>({6, 12, 18, 0}, restarts.level);
	}
	// Passages forts : le plafond relatif. Fort et drastique protègent dès l'apprentissage ; drastique freine aussi
	// la montée du niveau habituel au-dessus de −18 LUFS.
	s.ceiling_enabled = loud.on;
	if (loud.on) {
		s.ceiling_lu = pick<double>({8, 6, 4, 2}, loud.level);
		s.ceiling_ratio = pick<double>({3, 3.5, 4, 8}, loud.level);
		s.ceiling_release_db_per_s = pick<double>({3, 2, 1.5, 1}, loud.level);
		if (loud.level >= 3)
			s.reference_climb_lu_per_min = 3.0;
	}
	// Aigus agressifs : l'EQ dynamique entre 2,5 et 14 kHz
	s.highs_enabled = highs.on;
	if (highs.on) {
		s.high_margin_db = pick<double>({8, 5.5, 3, 2.5}, highs.level);
		s.high_gate_lu = pick<double>({-10, -13, -16, -18}, highs.level);
		s.high_level_lu = pick<double>({-3, -6, -9, -11}, highs.level);
		s.high_ratio = pick<double>({3, 3.5, 4, 5}, highs.level);
		s.high_max_cut_db = pick<double>({9, 12, 15, 18}, highs.level);
	}
	s.protect_while_learning = (loud.on && loud.level >= 2) || (highs.on && highs.level >= 2);
	// Sons purs continus : creux étroit sur une note pure qui dure (flûte à 533 Hz, capture du 2026-12-16)
	s.tone_enabled = tones.on;
	if (tones.on) {
		s.tone_max_cut_db = pick<double>({4, 8, 12, 18}, tones.level);
		s.tone_delay_s = pick<double>({1.0, 0.75, 0.5, 0.3}, tones.level);
	}
	// Coups répétés : agit sur le limiteur de montées, donc seulement avec les sauts. Sans lui, le limiteur s'habitue :
	// sur 10 coups à +25 dB toutes les 0,7 s (signal d'essai), la réduction tombait de 22 à 2 dB en Drastic.
	// Drastic ajoute la sensibilisation : chaque coup d'une série est réduit de 2 dB de plus (8 dB au plus).
	if (jumps.on && hits.on) {
		s.hits_enabled = true;
		s.hits_margin_db = pick<double>({6, 4, 2, 0}, hits.level);
		s.hits_fall_db_per_s = pick<double>({60, 90, 120, 200}, hits.level);
		s.hits_sensitize_db = hits.level >= 3 ? 2.0 : 0.0;
	}
	// Zone sensible de l'oreille, 2-5 kHz : sur les captures, sa part habituelle varie de −9 à −23 dB selon le
	// stream, et monte par moments à presque tout le son ; les aigus (cran Strong) n'y retiraient que 1 à 2 dB.
	s.ear_enabled = ear.on;
	if (ear.on) {
		s.ear_margin_db = pick<double>({12, 9, 6, 4}, ear.level);
		s.ear_gate_lu = pick<double>({-10, -14, -18, -22}, ear.level);
		s.ear_slope = pick<double>({1, 1.5, 2, 3}, ear.level);
		s.ear_max_cut_db = pick<double>({4, 6, 9, 12}, ear.level);
	}
	return s;
}

const char *treatment_name(Treatment t)
{
	const int i = int(t);
	return i >= 0 && i < kTreatments ? kNames[i] : "?";
}

bool treatments_from_text(const std::string &text, Treatments &out, std::string &error)
{
	Treatments t{};
	std::stringstream list(text);
	for (std::string item; std::getline(list, item, ',');) {
		const size_t colon = item.find(':');
		const std::string name = item.substr(0, colon);
		int level = 1;
		if (colon != std::string::npos) {
			const std::string v = item.substr(colon + 1);
			if (v.size() != 1 || v[0] < '0' || v[0] > '3') {
				error = "level of '" + name + "' must be 0, 1, 2 or 3";
				return false;
			}
			level = v[0] - '0';
		}
		int i = 0;
		while (i < kTreatments && name != kNames[i])
			++i;
		if (i == kTreatments) {
			error = "unknown treatment '" + name + "' (jumps, restarts, loud, highs, tones, hits or ear)";
			return false;
		}
		t[size_t(i)] = {true, level};
	}
	out = t;
	return true;
}

std::string treatments_to_text(const Treatments &t)
{
	std::string s;
	for (int i = 0; i < kTreatments; ++i)
		if (t[size_t(i)].on)
			s += (s.empty() ? "" : ",") + std::string(kNames[i]) + ":" + std::to_string(t[size_t(i)].level);
	return s.empty() ? "none" : s;
}

} // namespace sound_guard
