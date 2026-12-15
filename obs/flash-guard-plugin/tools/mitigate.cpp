// Maquette hors ligne de l'atténuation de Flash Guard, pour comparer deux méthodes sur une vraie vidéo.
//
//   pixel : la méthode du shader actuel (PSMitigate) : chaque pixel ne peut varier que d'un pas par trame.
//   mean  : seule la luminosité moyenne de chaque cellule est ralentie (comme un « deflicker ») ; le détail,
//           donc le mouvement, passe tel quel. Un flash, au sens de la WCAG, est une variation de la luminosité
//           moyenne d'une zone : c'est elle qu'on limite.
//
// Lit des images RGB 8 bits brutes W × H sur l'entrée standard, écrit les images traitées sur la sortie
// standard (même format), et un résumé sur la sortie d'erreur :
//   ffmpeg -i film -f rawvideo -pix_fmt rgb24 - | flash-guard-mitigate 640 480 29.97 mean | ffmpeg ...
// La sortie est repassée dans un second détecteur, pour vérifier qu'elle ne clignote plus au-delà du permis.

#include "flash-detector.hpp"

#include <algorithm>
#include <cmath>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <vector>

namespace {

constexpr int kCols = 48;              // comme le filtre
constexpr float kLumaRange = 0.1f;     // transition de luminance (WCAG)
constexpr float kRedRange = 20.f / 320.f;

float to_linear(float u)
{
	return u <= 0.04045f ? u / 12.92f : std::pow((u + 0.055f) / 1.055f, 2.4f);
}

unsigned char to_srgb8(float u)
{
	u = std::clamp(u, 0.f, 1.f);
	const float s = u <= 0.0031308f ? u * 12.92f : 1.055f * std::pow(u, 1.f / 2.4f) - 0.055f;
	return (unsigned char)std::lround(s * 255.f);
}

float lum(float r, float g, float b)
{
	return 0.2126f * r + 0.7152f * g + 0.0722f * b;
}

float sat_red(float r, float g, float b)
{
	const float s = r + g + b;
	return (s > 0 && r >= 0.8f * s) ? std::max(0.f, r - g - b) : 0.f;
}

// Grille de cellules : moyenne de 8 × 8 points par cellule (la passe Analyze), en lumière linéaire.
struct Grid {
	int cols, rows;
	std::vector<float> luma, red;
	void measure(const std::vector<float> &img, int W, int H)
	{
		luma.assign((size_t)cols * rows, 0);
		red.assign((size_t)cols * rows, 0);
		for (int cy = 0; cy < rows; cy++)
			for (int cx = 0; cx < cols; cx++) {
				float l = 0, r = 0;
				for (int j = 0; j < 8; j++)
					for (int i = 0; i < 8; i++) {
						const int x = std::min(W - 1, (int)((cx + (i + 0.5f) / 8.f) / cols * W));
						const int y = std::min(H - 1, (int)((cy + (j + 0.5f) / 8.f) / rows * H));
						const float *p = &img[((size_t)y * W + x) * 3];
						l += lum(p[0], p[1], p[2]);
						r += sat_red(p[0], p[1], p[2]);
					}
				// la grille passe par une texture 8 bits avant d'être lue par le détecteur
				luma[(size_t)cy * cols + cx] = std::round(l / 64.f * 255.f) / 255.f;
				red[(size_t)cy * cols + cx] = std::round(r / 64.f * 255.f) / 255.f;
			}
	}
};

// Lecture bilinéaire d'une grille aux coordonnées d'un pixel (comme un échantillonneur linéaire, bords bloqués).
float bilinear(const std::vector<float> &v, int cols, int rows, float u, float w)
{
	const float fx = std::clamp(u * cols - 0.5f, 0.f, (float)cols - 1.f);
	const float fy = std::clamp(w * rows - 0.5f, 0.f, (float)rows - 1.f);
	const int x0 = (int)fx, y0 = (int)fy;
	const int x1 = std::min(cols - 1, x0 + 1), y1 = std::min(rows - 1, y0 + 1);
	const float ax = fx - x0, ay = fy - y0;
	const float a = v[(size_t)y0 * cols + x0] * (1 - ax) + v[(size_t)y0 * cols + x1] * ax;
	const float b = v[(size_t)y1 * cols + x0] * (1 - ax) + v[(size_t)y1 * cols + x1] * ax;
	return a * (1 - ay) + b * ay;
}

} // namespace

int main(int argc, char **argv)
{
	if (argc < 5) {
		std::fprintf(stderr, "usage: flash-guard-mitigate <width> <height> <fps> pixel|mean|mean-smooth|rise|rise-smooth|none [--small-spots]\n");
		return 2;
	}
	const int W = std::atoi(argv[1]), H = std::atoi(argv[2]);
	const double fps = std::atof(argv[3]);
	const char *method = argv[4];
	const bool pixel = !std::strcmp(method, "pixel");
	// rise : seules les montées de la moyenne sont ralenties (deux fois plus), les baisses passent ;
	// la correction n'est alors qu'un gain ≤ 1, sans voile gris
	const bool rise = !std::strncmp(method, "rise", 4);
	const bool smooth = !std::strcmp(method, "mean-smooth") || !std::strcmp(method, "rise-smooth");
	const bool mean = rise || smooth || !std::strcmp(method, "mean");
	FlashParams p;
	for (int i = 5; i < argc; i++)
		if (!std::strcmp(argv[i], "--small-spots"))
			p.min_area = 0;
	const float max_rate = 2.f; // flashes par seconde au plus, réglage par défaut
	const int rows = std::max(1, (int)std::lround((double)kCols * H / W));
	const double dt = 1.0 / fps;
	const float step = 2.f * max_rate * (float)dt; // part d'une transition permise par trame

	std::vector<float> lin(256);
	for (int i = 0; i < 256; i++)
		lin[i] = to_linear(i / 255.f);

	const size_t npx = (size_t)W * H;
	std::vector<unsigned char> in8(npx * 3), out8(npx * 3);
	std::vector<float> cur(npx * 3), prv(npx * 3), out(npx * 3);
	Grid gin{kCols, rows, {}, {}}, gout{kCols, rows, {}, {}};
	FlashDetector det, check;
	det.reset(kCols, rows);
	check.reset(kCols, rows);
	std::vector<float> mask((size_t)kCols * rows, 0), held((size_t)kCols * rows, 0);
	std::vector<float> gain((size_t)kCols * rows, 1.f), lift((size_t)kCols * rows, 0.f);
	bool have_prev = false, have_grid = false;
	Grid last{kCols, rows, {}, {}};

	long n = 0, active = 0;
	double diff_sum = 0, out_rate_max = 0, in_rate_max = 0;
	long out_danger = 0, in_danger = 0;

	while (std::fread(in8.data(), 1, in8.size(), stdin) == in8.size()) {
		const double t = n * dt;
		for (size_t i = 0; i < npx * 3; i++)
			cur[i] = lin[in8[i]];

		// le filtre lit la grille de la trame précédente : le masque a une trame de retard
		if (have_grid) {
			det.push(last.luma.data(), last.red.data(), t - dt, p);
			for (size_t c = 0; c < mask.size(); c++)
				mask[c] = det.mask()[c] / 255.f;
		}
		gin.measure(cur, W, H);
		last = gin;
		have_grid = true;
		const FlashReport &r = det.report();
		if (r.active_area > 0)
			active++;
		in_rate_max = std::max(in_rate_max, (double)r.max_flash_rate);
		if (r.danger_area > 0)
			in_danger++;

		if (!have_prev || (!pixel && !mean)) {
			out = cur;
			if (mean)
				held = gin.luma;
		} else if (pixel) {
			// PSMitigate tel quel
			for (int y = 0; y < H; y++)
				for (int x = 0; x < W; x++) {
					const size_t i = ((size_t)y * W + x) * 3;
					const float m = bilinear(mask, kCols, rows, (x + 0.5f) / W, (y + 0.5f) / H);
					const float d0 = cur[i] - prv[i], d1 = cur[i + 1] - prv[i + 1], d2 = cur[i + 2] - prv[i + 2];
					const float dy = std::fabs(lum(d0, d1, d2));
					const float dr = std::fabs(std::max(0.f, cur[i] - cur[i + 1] - cur[i + 2]) -
								   std::max(0.f, prv[i] - prv[i + 1] - prv[i + 2]));
					const float s = std::min(1.f, std::min(kLumaRange * step / std::max(dy, 1e-6f),
									       kRedRange * step / std::max(dr, 1e-6f)));
					const float k = 1.f + (s - 1.f) * m;
					out[i] = prv[i] + d0 * k;
					out[i + 1] = prv[i + 1] + d1 * k;
					out[i + 2] = prv[i + 2] + d2 * k;
				}
		} else {
			// luminosité moyenne tenue par cellule : elle rejoint la vraie moyenne d'au plus un pas par trame
			for (size_t c = 0; c < held.size(); c++) {
				if (mask[c] > 0)
					held[c] = rise ? std::min(gin.luma[c], held[c] + kLumaRange * step / 2.f)
						       : held[c] + std::clamp(gin.luma[c] - held[c], -kLumaRange * step, kLumaRange * step);
				else
					held[c] = gin.luma[c];
			}
			// correction par cellule : un gain pour assombrir (garde le contraste, ne sature pas), un relevé
			// pour éclaircir (marche aussi sur du noir). Appliquée telle quelle dans toute la cellule, la moyenne
			// de sortie vaut exactement la moyenne tenue, sur la grille même que mesure le détecteur.
			for (size_t c = 0; c < held.size(); c++) {
				const bool darken = held[c] < gin.luma[c] && gin.luma[c] > 1e-5f;
				gain[c] = darken ? held[c] / gin.luma[c] : 1.f;
				lift[c] = darken ? 0.f : held[c] - gin.luma[c];
			}
			for (int y = 0; y < H; y++)
				for (int x = 0; x < W; x++) {
					const size_t i = ((size_t)y * W + x) * 3;
					const float u = (x + 0.5f) / W, w = (y + 0.5f) / H;
					float m, g, a;
					if (smooth) {
						m = bilinear(mask, kCols, rows, u, w);
						g = bilinear(gain, kCols, rows, u, w);
						a = bilinear(lift, kCols, rows, u, w);
					} else {
						const size_t c = (size_t)std::min(rows - 1, (int)(w * rows)) * kCols +
								 (size_t)std::min(kCols - 1, (int)(u * kCols));
						m = mask[c];
						g = gain[c];
						a = lift[c];
					}
					float c0 = cur[i] * g + a, c1 = cur[i + 1] * g + a, c2 = cur[i + 2] * g + a;
					// rouge saturé : le pas par pixel reste, il ne joue que sur les pixels rouges
					const float dr = std::fabs(std::max(0.f, c0 - c1 - c2) - std::max(0.f, prv[i] - prv[i + 1] - prv[i + 2]));
					const float sr = std::min(1.f, kRedRange * step / std::max(dr, 1e-6f));
					if (sr < 1.f) {
						c0 = prv[i] + (c0 - prv[i]) * sr;
						c1 = prv[i + 1] + (c1 - prv[i + 1]) * sr;
						c2 = prv[i + 2] + (c2 - prv[i + 2]) * sr;
					}
					out[i] = cur[i] + (c0 - cur[i]) * m;
					out[i + 1] = cur[i + 1] + (c1 - cur[i + 1]) * m;
					out[i + 2] = cur[i + 2] + (c2 - cur[i + 2]) * m;
				}
		}
		prv = out;
		have_prev = true;

		for (size_t i = 0; i < npx * 3; i++) {
			out8[i] = to_srgb8(out[i]);
			diff_sum += std::abs((int)out8[i] - (int)in8[i]);
		}
		std::fwrite(out8.data(), 1, out8.size(), stdout);

		// la sortie repasse dans un détecteur neuf : combien de flashes reste-t-il ?
		std::vector<float> back(npx * 3);
		for (size_t i = 0; i < npx * 3; i++)
			back[i] = lin[out8[i]];
		gout.measure(back, W, H);
		check.push(gout.luma.data(), gout.red.data(), t, p);
		out_rate_max = std::max(out_rate_max, (double)check.report().max_flash_rate);
		if (check.report().danger_area > 0)
			out_danger++;
		n++;
	}
	std::fprintf(stderr,
		     "%s: %ld frames, filter active %.1f %%, mean change %.2f / 255 per channel; "
		     "input max %.1f flashes/s, danger %.1f %%; output max %.1f flashes/s, danger %.1f %%\n",
		     method, n, n ? 100.0 * active / n : 0.0, n ? diff_sum / ((double)n * npx * 3) : 0.0, in_rate_max,
		     n ? 100.0 * in_danger / n : 0.0, out_rate_max, n ? 100.0 * out_danger / n : 0.0);
	return 0;
}
