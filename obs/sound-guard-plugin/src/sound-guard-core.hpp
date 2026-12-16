// Cœur de traitement de Sound Guard : atténue les passages difficiles pour les personnes hyperacousiques,
// sans toucher au reste. Pas de dépendance à OBS : le même code sert au filtre et à l'outil d'analyse.
//
// Trois détecteurs, chacun relatif à une référence glissante (la sonie médiane des dernières minutes,
// celle sur laquelle le spectateur a réglé son volume) :
// 1. montées brutales (sursaut) : le niveau rapide ne peut monter que de rise_db_per_s au-dessus d'un plancher ;
// 2. excursions de niveau : plafond relatif sur la sonie momentanée (BS.1770, 400 ms), avec un taux ;
// 3. aigus agressifs : EQ dynamique en cloche sur quelques bandes entre 2 et 8 kHz.
// Le signal est retardé de lookahead_ms pour que la réduction soit en place avant l'attaque.
//
// Garantie (montées) : pour chaque pas de contrôle (1 ms), le gain appliqué au son de ce pas est
// au plus la cible calculée pour ce pas (fenêtre de minimum sur lookahead + 1 pas, puis moyenne sur
// lookahead − 1 pas, gain interpolé entre deux valeurs qui respectent toutes deux la cible).

#pragma once

#include <array>
#include <complex>
#include <cmath>
#include <cstddef>
#include <functional>
#include <vector>

namespace sound_guard {

constexpr int kHighBands = 6;

// Du moins au plus protecteur. Les noms (gentle, balanced, protect) sont ceux des fichiers et de l'OSC.
enum class Preset { gentle, balanced, protect };

struct Settings {
	double lookahead_ms = 20.0; // latence ajoutée ; au moins 2 pas de contrôle

	// Montées brutales
	bool rise_enabled = true;
	double rise_db_per_s = 200.0;     // vitesse de montée permise au-dessus du plancher
	double rise_floor_lu = -10.0;     // plancher, relatif à la référence : en dessous, rien n'est limité
	double rise_tolerance_db = 3.0;   // marge au-dessus du niveau tenu : les fluctuations ne sont pas limitées
	double rise_hold_s = 2.0;         // le niveau atteint reste permis pendant ce temps
	double rise_fall_db_per_s = 10.0; // puis le niveau permis redescend à cette vitesse
	// Quand le niveau rapide tombe à plus de rise_drop_db sous le niveau permis, celui-ci redescend à
	// rise_drop_fall_db_per_s sans attendre rise_hold_s : une voix qui reprend après un silence est adoucie.
	// 0 : désactivé (filtre OBS). Absent des fichiers de réglages, comme protect_while_learning.
	double rise_drop_db = 0.0;
	double rise_drop_fall_db_per_s = 60.0;
	double rise_drop_depth_db = 0.0; // l'oubli s'arrête à tant de dB sous le dernier sommet (0 : sans limite)
	double fast_window_ms = 10.0;     // fenêtre du niveau rapide

	// Plafond relatif
	bool ceiling_enabled = true;
	double ceiling_lu = 8.0;               // au-dessus de la référence
	double ceiling_ratio = 3.0;            // 3 : 1 au-delà du plafond
	double ceiling_release_db_per_s = 3.0; // retour lent : pas de pompage

	// Référence glissante
	double reference_window_s = 180.0;
	double reference_gate_lufs = -50.0;   // les silences n'entrent pas dans la référence
	double initial_reference_lufs = -18.0; // tant que la référence n'a pas assez de mesures
	double reference_warmup_s = 10.0;
	// Pendant l'apprentissage, le plafond et le critère de niveau des aigus agissent quand même, d'après la
	// plus basse de la référence partielle et de initial_reference_lufs (profils stricts de l'extension).
	// Absent des fichiers de réglages et d'OBS : le filtre OBS garde le comportement d'origine.
	bool protect_while_learning = false;
	// Au-dessus de initial_reference_lufs, la référence ne monte qu'à ce rythme, en LU par minute de son entendu
	// (silences exclus) depuis la fin du rodage : un début fort ne devient pas « le niveau habituel » d'un coup.
	// 0 : pas de limite (filtre OBS). Absent des fichiers de réglages, comme protect_while_learning.
	double reference_climb_lu_per_min = 0.0;

	// Aigus agressifs
	bool highs_enabled = true;
	std::array<double, kHighBands> high_freqs{2500.0, 3500.0, 5000.0, 7000.0, 10000.0, 14000.0};
	double high_q = 2.0;
	double high_window_ms = 50.0;
	// Deux critères, le plus fort l'emporte :
	// - saillance : rapport bande / reste du spectre, au-dessus de celui d'un bruit rose (si la bande
	//   dépasse aussi la porte high_gate_lu) ;
	// - niveau : la bande seule comparée à la référence (un sinus aigu aussi fort que la musique).
	double high_margin_db = 8.0;
	double high_gate_lu = -10.0;
	double high_level_lu = -3.0;
	double high_ratio = 3.0;
	double high_max_cut_db = 9.0;
	double high_attack_ms = 10.0;
	double high_release_ms = 300.0;

	// Sons purs continus : une seule fréquence domine nettement le spectre et tient. Un creux étroit s'y creuse
	// à mesure que la note dure, quel que soit son niveau (une note pure tenue peut faire mal même à volume
	// normal). Désactivé par défaut : extension seulement, absent des fichiers de réglages et d'OBS.
	bool tone_enabled = false;
	double tone_dominance_db = 10.0;   // le pic (±2 cases) au-dessus de tout le reste du spectre, 100 Hz – 16 kHz
	double tone_min_hz = 200.0;        // plage où l'on cherche le pic
	double tone_max_hz = 8000.0;
	double tone_delay_s = 0.5;         // durée avant le premier creux : les notes courtes ne sont pas touchées
	double tone_ramp_s = 1.5;          // puis le creux atteint tone_max_cut_db en ce temps
	double tone_max_cut_db = 9.0;
	double tone_q = 8.0;               // creux étroit : environ un sixième d'octave
	double tone_release_db_per_s = 30.0;

	// Coups répétés (claquements, tirs, percussions) : le limiteur de montées garde le niveau atteint, donc
	// s'habitue et laisse passer les coups suivants. Ici, quand le son retombe de hits_drop_db après un saut
	// limité, le niveau permis redescend vite vers le fond (hits_margin_db au-dessus) : chaque coup est jugé comme
	// le premier. hits_sensitize_db : chaque coup d'une série est réduit d'autant de plus que le précédent.
	// Désactivé par défaut : extension seulement, absent des fichiers de réglages et d'OBS.
	bool hits_enabled = false;
	double hits_drop_db = 6.0;
	double hits_margin_db = 3.0;
	double hits_fall_db_per_s = 120.0;
	double hits_sensitize_db = 0.0;
	double hits_sensitize_max_db = 8.0;
	double hits_series_s = 2.0; // un coup qui arrive moins de tant après le précédent continue la série
	// Un coup : le limiteur agit et le niveau dépasse le fond d'au moins hits_arm_db. Le fond suit les baisses tout
	// de suite et ne monte qu'à hits_background_rise_db_per_s : une phrase le fait monter, un coup bref non.
	double hits_arm_db = 10.0;
	double hits_arm_cut_db = 3.0; // et le limiteur réduit d'au moins tant (la parole déclenchait à 1 dB)
	double hits_background_rise_db_per_s = 3.0;

	// Zone la plus sensible de l'oreille (2-5 kHz, résonance du conduit auditif) : sa part dans le son est
	// comparée à sa part habituelle dans ce stream (apprise lentement) ; au-delà de ear_margin_db, un creux
	// large s'y creuse (cris, voix saturées, alarmes). Désactivé par défaut : extension seulement.
	bool ear_enabled = false;
	double ear_low_hz = 2000.0, ear_high_hz = 5000.0;
	double ear_margin_db = 6.0;      // au-dessus de la part habituelle
	double ear_gate_lu = -14.0;      // la zone doit dépasser référence + tant pour être jugée
	double ear_slope = 1.5; // creux par dB de dépassement (la part ne dépasse jamais 0 dB : un taux de compresseur
	                         // plafonnait le creux vers 1 à 3 dB)
	double ear_max_cut_db = 6.0;
	double ear_usual_share_db = -12.0; // part de départ (captures : médianes de −9 à −23 dB)
	double ear_learn_s = 60.0;         // après 10 s de son, la part habituelle bouge d'au plus 30 dB par ear_learn_s

	static Settings from_preset(Preset p);
};

// État d'un pas de contrôle, au temps du son qui sort (temps de l'entrée, latence déjà retirée).
struct HopReport {
	double time_s = 0;          // début du pas, en temps d'entrée
	double momentary_lufs = 0;  // sonie momentanée de l'entrée (400 ms)
	double fast_lufs = 0;       // niveau rapide de l'entrée (fast_window_ms)
	double reference_lufs = 0;  // référence glissante
	double rise_db = 0;         // cible du limiteur de montée (≤ 0)
	double ceiling_db = 0;      // cible du plafond (≤ 0)
	double gain_db = 0;         // gain large bande appliqué (≤ 0)
	std::array<double, kHighBands> band_cut_db{}; // creux appliqués (≤ 0)
	std::array<double, kHighBands> band_excess_db{}; // dépassement mesuré, avant taux et porte
	double tone_hz = 0;           // note pure suivie (0 : aucune)
	double tone_dominance_db = -200; // domination du pic le plus fort, mesurée toutes les 50 ms
	double tone_cut_db = 0;       // creux appliqué à la note (≤ 0)
	double hits_extra_db = 0;     // réduction ajoutée par la sensibilisation aux coups répétés (≤ 0)
	double ear_share_db = -200;   // part de 2-5 kHz dans le son (50 ms)
	double ear_usual_db = 0;      // part habituelle apprise
	double ear_cut_db = 0;        // creux appliqué à 2-5 kHz (≤ 0)
};

// Biquad en forme transposée directe II.
struct Biquad {
	double b0 = 1, b1 = 0, b2 = 0, a1 = 0, a2 = 0;
	double z1 = 0, z2 = 0;
	double run(double x)
	{
		const double y = b0 * x + z1;
		z1 = b1 * x - a1 * y + z2;
		z2 = b2 * x - a2 * y;
		return y;
	}
	void clear() { z1 = z2 = 0; }
	void set_kweight_shelf(double sr);
	void set_kweight_highpass(double sr);
	void set_bandpass(double sr, double f0, double q); // gain 0 dB au centre
	void set_peaking(double sr, double f0, double q, double gain_db);
};

// Pondération K de BS.1770 pour un canal.
struct KWeighting {
	Biquad shelf, highpass;
	void init(double sr)
	{
		shelf.set_kweight_shelf(sr);
		highpass.set_kweight_highpass(sr);
	}
	double run(double x) { return highpass.run(shelf.run(x)); }
};

inline double energy_to_lufs(double mean_square)
{
	return mean_square > 1e-20 ? -0.691 + 10.0 * std::log10(mean_square) : -200.0;
}

class Processor {
public:
	Processor(double sample_rate, int channels, const Settings &s);

	// Traite en place, canaux séparés. frames quelconque.
	void process(float *const *channels, size_t frames);

	// Change les réglages. Si la latence ou les bandes changent, l'état est remis à zéro.
	void set_settings(const Settings &s);
	const Settings &settings() const { return s_; }

	size_t latency_frames() const { return size_t(lookahead_hops_) * hop_; }
	double hop_seconds() const { return hop_s_; }
	int channels() const { return channels_; }
	double sample_rate() const { return sr_; }

	// Appelé à chaque pas de contrôle (environ 1 ms), depuis process().
	void set_observer(std::function<void(const HopReport &)> f) { observer_ = std::move(f); }
	const HopReport &last_report() const { return last_; }

	// Apprentissage du niveau habituel : secondes de son non silencieux dans la fenêtre de la référence,
	// et référence jugée fiable (reference_warmup_s atteint).
	double learned_seconds() const { return double(hist_count_) * 0.1; }
	bool reference_trusted() const { return ref_trusted_; }

	// keep_reference : garde le niveau habituel mesuré (coupure du flux, pause, saut dans le lecteur).
	void reset(bool keep_reference = false);

	// Rapport d'énergie bande / reste d'un bruit rose (20 Hz – 20 kHz), intégré sur la réponse du filtre, en dB.
	double pink_band_ratio_db(int band) const { return pink_ratio_db_[size_t(band)]; }

private:
	void rebuild();
	void control_update();
	void update_reference();
	double reference() const;

	double sr_;
	int channels_;
	Settings s_;

	// Pas de contrôle
	size_t hop_ = 48;
	double hop_s_ = 0.001;
	size_t hop_pos_ = 0;
	long long hop_index_ = 0;
	int lookahead_hops_ = 20; // latence en pas

	// Analyse (entrée)
	std::vector<KWeighting> kw_;
	std::vector<std::array<Biquad, kHighBands>> bp_;
	double hop_k_ = 0, hop_total_ = 0;
	std::array<double, kHighBands> hop_band_{};
	std::vector<double> k_ring_;  // énergie K par pas, 400 ms
	size_t k_pos_ = 0;
	int fast_hops_ = 10;
	std::vector<double> total_ring_; // énergie non pondérée, fenêtre des aigus
	std::vector<std::array<double, kHighBands>> band_ring_;
	size_t hb_pos_ = 0;

	// Référence : histogramme glissant de la sonie momentanée, une valeur toutes les 100 ms
	static constexpr double kHistMin = -70.0, kHistStep = 0.25;
	static constexpr int kHistBins = 320; // -70 … +10 LUFS
	std::vector<int> ref_ring_;            // indice de case, ou -1 hors porte
	size_t ref_pos_ = 0;
	std::array<int, kHistBins> hist_{};
	int hist_count_ = 0;
	int ref_every_hops_ = 100;
	int ref_counter_ = 0;
	double ref_cached_ = -18.0;
	bool ref_trusted_ = false; // assez de mesures : le plafond et le critère de niveau des aigus agissent
	double sound_s_ = 0; // secondes de son entendu depuis la remise à zéro, sans fenêtre (reference_climb_lu_per_min)

	// Détecteurs
	double allowed_db_ = -200.0; // niveau permis (montées)
	double hold_left_s_ = 0;
	double peak_db_ = -200.0; // dernier sommet du niveau permis (rise_drop_depth_db)
	double ceiling_smooth_db_ = 0;
	std::array<double, kHighBands> band_cut_{};
	std::array<double, kHighBands> band_coef_cut_{};
	std::array<double, kHighBands> pink_ratio_db_{};

	// Anticipation : cibles, minimum glissant, moyenne
	std::vector<double> target_ring_; // lookahead + 1 pas
	std::vector<double> min_ring_;    // lookahead − 1 pas
	size_t t_pos_ = 0, m_pos_ = 0;
	double gain_prev_db_ = 0, gain_cur_db_ = 0;
	double gain_from_ = 1, gain_to_ = 1;
	std::vector<HopReport> snap_ring_; // détections, pour les publier au temps de sortie
	size_t snap_pos_ = 0;

	// Sortie
	std::vector<std::vector<float>> delay_;
	size_t delay_pos_ = 0;
	std::vector<std::array<Biquad, kHighBands>> eq_;

	// Sons purs : tampon mono de l'entrée, spectre toutes les 50 ms, note suivie, creux sur la sortie
	void tone_update(double momentary);
	std::vector<float> tone_ring_;
	size_t tone_pos_ = 0;
	int tone_counter_ = 0;
	int tone_every_hops_ = 50;
	std::vector<double> tone_window_;
	double tone_hz_ = 0, tone_held_s_ = 0, tone_dominance_db_ = -200;
	double tone_target_db_ = 0, tone_cut_db_ = 0, tone_notch_hz_ = 0, tone_coef_cut_db_ = 0;
	std::vector<Biquad> tone_eq_;
	std::vector<std::complex<double>> tone_fft_;
	int tone_miss_ = 0;

	// Coups répétés
	double since_limited_s_ = 1e9; // temps depuis le dernier pas où le limiteur de montées réduisait
	double since_hit_s_ = 1e9;     // temps depuis le début du dernier coup
	bool limiting_ = false;
	double hits_background_db_ = -200.0;
	int hit_count_ = 0;

	// Zone sensible : passe-bande sur l'entrée, creux large sur la sortie
	std::vector<Biquad> ear_bp_, ear_eq_;
	std::vector<double> ear_ring_; // énergie par pas, même fenêtre que les aigus
	double ear_sound_s_ = 0; // son entendu depuis le début de l'apprentissage de la part habituelle
	double hop_ear_ = 0, ear_usual_db_ = -12.0, ear_cut_db_ = 0, ear_coef_cut_db_ = 0;

	std::function<void(const HopReport &)> observer_;
	HopReport last_;
};

} // namespace sound_guard
