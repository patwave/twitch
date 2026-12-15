// Détection des clignotements sur une grille de cellules (luminance moyenne de chaque cellule).
//
// Critères repris de WCAG 2.x (2.3.1) / ITU-R BT.1702 :
// - une transition est une variation de luminance relative ≥ 0,1 dans un sens, puis dans l'autre,
//   l'état le plus sombre restant sous 0,8 ; un flash est une paire de transitions opposées ;
// - flash rouge : variation de (R − G − B) ≥ 20/320 sur des pixels de rouge saturé (R/(R+G+B) ≥ 0,8) ;
// - danger au-delà de 3 flashes par seconde (donc plus de 6 transitions sur une seconde).
// - seules comptent les zones qui couvrent au moins 25 % d'un champ visuel de 10° (critère de surface).
// Pas de dépendance à OBS : ce fichier se teste seul.

#pragma once

#include <cstdint>
#include <deque>
#include <vector>

struct FlashParams {
	float luma_threshold = 0.1f;        // variation de luminance relative qui fait une transition
	float dark_limit = 0.8f;            // l'état le plus sombre doit être sous cette luminance
	float red_threshold = 20.f / 320.f; // variation de (R − G − B) qui fait une transition rouge
	float trigger_rate = 4.f;           // transitions par seconde qui déclenchent l'atténuation
	float danger_rate = 7.f;            // transitions par seconde comptées comme dangereuses (> 3 flashes/s)
	float hold_s = 1.5f;                // l'atténuation reste en place après le dernier flash
	float release_s = 0.5f;             // puis s'efface sur cette durée
	float min_area = 0.25f;             // part d'un champ visuel de 10° qui doit clignoter (WCAG) ; 0 : toute taille
};

struct FlashReport {
	float max_flash_rate = 0; // flashes par seconde, cellule la plus touchée
	float danger_area = 0;    // part de l'image (0–1) où le rythme dépasse le seuil de danger
	float active_area = 0;    // part de l'image (0–1) où l'atténuation est en place
};

class FlashDetector {
public:
	void reset(int cols, int rows);
	// luma et red : cols × rows valeurs en lumière linéaire (0–1), ligne par ligne ; t en secondes
	void push(const float *luma, const float *red, double t, const FlashParams &p);

	int cols() const { return cols_; }
	int rows() const { return rows_; }
	// niveau d'atténuation par cellule (0–255), dilaté d'une cellule pour couvrir les bords
	const std::vector<uint8_t> &mask() const { return mask_; }
	const FlashReport &report() const { return report_; }

private:
	// Suit les extrêmes d'un signal et signale chaque changement de sens d'au moins `threshold`.
	struct Track {
		bool init = false;
		int dir = 0; // 0 : sens pas encore établi
		float lo = 0, hi = 0, ext = 0;
		bool step(float v, float threshold, float dark_limit);
	};
	void keep_large(const std::vector<uint8_t> &in, float share, std::vector<uint8_t> &out) const;

	struct Cell {
		Track luma, red;
		std::deque<double> luma_times, red_times; // instants des transitions de la dernière seconde
		double last_hot = -1e9;
		float level = 0;
	};

	int cols_ = 0, rows_ = 0;
	std::vector<Cell> cells_;
	std::vector<uint8_t> mask_;
	FlashReport report_;
};
