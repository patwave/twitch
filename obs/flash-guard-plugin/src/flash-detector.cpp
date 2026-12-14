#include "flash-detector.hpp"

#include <algorithm>
#include <cmath>

// fenêtre glissante d'une seconde, moins une marge pour les arrondis des horodatages de trame
static constexpr double kWindow = 1.0 - 0.0005;

bool FlashDetector::Track::step(float v, float threshold, float dark_limit)
{
	if (!init) {
		init = true;
		lo = hi = ext = v;
		return false;
	}
	if (dir == 0) {
		// première excursion : elle compte comme une transition et fixe le sens
		lo = std::min(lo, v);
		hi = std::max(hi, v);
		if (hi - lo >= threshold && lo < dark_limit) {
			dir = v >= hi ? 1 : -1;
			ext = v;
			return true;
		}
		return false;
	}
	if (dir > 0) {
		if (v > ext) {
			ext = v;
			return false;
		}
		// descente : l'état sombre est la nouvelle valeur
		if (ext - v >= threshold && v < dark_limit) {
			dir = -1;
			ext = v;
			return true;
		}
		return false;
	}
	if (v < ext) {
		ext = v;
		return false;
	}
	// montée : l'état sombre est l'extrême quitté
	if (v - ext >= threshold && ext < dark_limit) {
		dir = 1;
		ext = v;
		return true;
	}
	return false;
}

void FlashDetector::reset(int cols, int rows)
{
	cols_ = std::max(0, cols);
	rows_ = std::max(0, rows);
	cells_.assign((size_t)cols_ * rows_, Cell{});
	mask_.assign(cells_.size(), 0);
	report_ = FlashReport{};
}

void FlashDetector::push(const float *luma, const float *red, double t, const FlashParams &p)
{
	const size_t n = cells_.size();
	if (n == 0)
		return;

	std::vector<float> levels(n);
	int max_transitions = 0;
	size_t danger = 0;

	for (size_t i = 0; i < n; i++) {
		Cell &c = cells_[i];
		if (c.luma.step(luma[i], p.luma_threshold, p.dark_limit))
			c.luma_times.push_back(t);
		if (c.red.step(red[i], p.red_threshold, 2.f))
			c.red_times.push_back(t);
		while (!c.luma_times.empty() && c.luma_times.front() <= t - kWindow)
			c.luma_times.pop_front();
		while (!c.red_times.empty() && c.red_times.front() <= t - kWindow)
			c.red_times.pop_front();

		const int count = (int)std::max(c.luma_times.size(), c.red_times.size());
		max_transitions = std::max(max_transitions, count);
		if ((float)count >= p.danger_rate)
			danger++;
		if ((float)count >= p.trigger_rate)
			c.last_hot = t;

		const double since = t - c.last_hot;
		if (since <= p.hold_s)
			c.level = 1.f; // montée immédiate : on ne laisse pas passer le flash suivant
		else if (p.release_s > 0)
			c.level = (float)std::max(0.0, 1.0 - (since - p.hold_s) / p.release_s);
		else
			c.level = 0.f;
		levels[i] = c.level;
	}

	// dilatation 3 × 3 : un objet qui clignote déborde souvent sur la cellule voisine
	size_t active = 0;
	for (int y = 0; y < rows_; y++) {
		for (int x = 0; x < cols_; x++) {
			float m = 0;
			for (int dy = -1; dy <= 1; dy++) {
				const int yy = y + dy;
				if (yy < 0 || yy >= rows_)
					continue;
				for (int dx = -1; dx <= 1; dx++) {
					const int xx = x + dx;
					if (xx < 0 || xx >= cols_)
						continue;
					m = std::max(m, levels[(size_t)yy * cols_ + xx]);
				}
			}
			mask_[(size_t)y * cols_ + x] = (uint8_t)std::lround(m * 255.f);
			if (m > 0)
				active++;
		}
	}

	report_.max_flash_rate = (float)max_transitions / 2.f;
	report_.danger_area = (float)danger / (float)n;
	report_.active_area = (float)active / (float)n;
}
