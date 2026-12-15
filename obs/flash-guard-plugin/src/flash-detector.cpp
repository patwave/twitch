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

// Garde, parmi les cellules `in`, celles qui appartiennent à une zone assez grande : une fenêtre de la taille
// d'un champ visuel de 10° (un tiers de l'image dans chaque sens, comme 341 × 256 sur un écran 1024 × 768 dans
// la WCAG) où les cellules marquées occupent au moins `share` de la surface. share ≤ 0 : tout est gardé.
void FlashDetector::keep_large(const std::vector<uint8_t> &in, float share, std::vector<uint8_t> &out) const
{
	out = in;
	if (share <= 0)
		return;
	const int ww = std::max(1, (int)std::lround(cols_ / 3.0));
	const int wh = std::max(1, (int)std::lround(rows_ / 3.0));
	const int need = std::max(1, (int)std::ceil(share * ww * wh));
	// table des sommes : sum[(y)(cols+1)+x] = cellules marquées au-dessus et à gauche de (x, y)
	std::vector<int> sum((size_t)(cols_ + 1) * (rows_ + 1), 0);
	for (int y = 0; y < rows_; y++)
		for (int x = 0; x < cols_; x++)
			sum[(size_t)(y + 1) * (cols_ + 1) + x + 1] = in[(size_t)y * cols_ + x] + sum[(size_t)y * (cols_ + 1) + x + 1] +
								     sum[(size_t)(y + 1) * (cols_ + 1) + x] - sum[(size_t)y * (cols_ + 1) + x];
	std::vector<uint8_t> covered(in.size(), 0);
	for (int y0 = 0; y0 + wh <= rows_; y0++) {
		for (int x0 = 0; x0 + ww <= cols_; x0++) {
			const int y1 = y0 + wh, x1 = x0 + ww;
			const int count = sum[(size_t)y1 * (cols_ + 1) + x1] - sum[(size_t)y0 * (cols_ + 1) + x1] -
					  sum[(size_t)y1 * (cols_ + 1) + x0] + sum[(size_t)y0 * (cols_ + 1) + x0];
			if (count < need)
				continue;
			for (int y = y0; y < y1; y++)
				for (int x = x0; x < x1; x++)
					covered[(size_t)y * cols_ + x] = 1;
		}
	}
	for (size_t i = 0; i < out.size(); i++)
		out[i] = in[i] && covered[i];
}

void FlashDetector::push(const float *luma, const float *red, double t, const FlashParams &p)
{
	const size_t n = cells_.size();
	if (n == 0)
		return;

	std::vector<uint8_t> hot(n, 0), dangerous(n, 0);
	int max_transitions = 0;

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
		hot[i] = (float)count >= p.trigger_rate;
		dangerous[i] = (float)count >= p.danger_rate;
	}

	// seules comptent les zones assez grandes (critère de surface de la WCAG), sauf si min_area vaut 0
	std::vector<uint8_t> large_hot, large_danger;
	keep_large(hot, p.min_area, large_hot);
	keep_large(dangerous, p.min_area, large_danger);

	std::vector<float> levels(n);
	size_t danger = 0;
	for (size_t i = 0; i < n; i++) {
		Cell &c = cells_[i];
		if (large_hot[i]) {
			c.last_hot = t;
			const int count = (int)std::max(c.luma_times.size(), c.red_times.size());
			max_transitions = std::max(max_transitions, count);
		}
		if (large_danger[i])
			danger++;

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
