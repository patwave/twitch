// Analyse hors ligne d'une vidéo par le détecteur de Flash Guard, réglages par défaut.
//
// Lit sur l'entrée standard des images RGB 8 bits brutes de (cols × 8) × (rows × 8) pixels, comme les
// produit ffmpeg :
//   ffmpeg -i film.webm -vf scale=384:216:flags=bilinear -f rawvideo -pix_fmt rgb24 - |
//     flash-guard-analyze 48 27 24
// Chaque cellule est la moyenne de ses 8 × 8 pixels en lumière linéaire, quantifiée sur 8 bits : c'est ce
// que fait la passe Analyze du filtre. Écrit un résumé, et une ligne par seconde avec --timeline.

#include "flash-detector.hpp"

#include <cmath>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <string>
#include <vector>

namespace {

float to_linear(float u)
{
	return u <= 0.04045f ? u / 12.92f : std::pow((u + 0.055f) / 1.055f, 2.4f);
}

struct Second {
	int frames = 0, active_frames = 0, danger_frames = 0;
	double active_area = 0, frame_luma_min = 1, frame_luma_max = 0;
	float max_rate = 0;
};

} // namespace

int main(int argc, char **argv)
{
	if (argc < 4) {
		std::fprintf(stderr, "usage: flash-guard-analyze <cols> <rows> <fps> [--trigger flashes/s] [--small-spots] [--heatmap out.pgm] [--timeline]\n");
		return 2;
	}
	const int cols = std::atoi(argv[1]), rows = std::atoi(argv[2]);
	const double fps = std::atof(argv[3]);
	FlashParams p;
	bool timeline = false;
	const char *heatmap = nullptr; // PGM : part du temps où chaque cellule est atténuée
	for (int i = 4; i < argc; i++) {
		if (!std::strcmp(argv[i], "--timeline"))
			timeline = true;
		else if (!std::strcmp(argv[i], "--heatmap") && i + 1 < argc)
			heatmap = argv[++i];
		else if (!std::strcmp(argv[i], "--small-spots"))
			p.min_area = 0;
		else if (!std::strcmp(argv[i], "--trigger") && i + 1 < argc)
			p.trigger_rate = 2.f * (float)std::atof(argv[++i]);
	}
	if (cols <= 0 || rows <= 0 || fps <= 0) {
		std::fprintf(stderr, "bad size or fps\n");
		return 2;
	}

	const int W = cols * 8, H = rows * 8;
	std::vector<unsigned char> frame((size_t)W * H * 3);
	std::vector<float> lin(256);
	for (int i = 0; i < 256; i++)
		lin[i] = to_linear(i / 255.f);
	std::vector<float> luma((size_t)cols * rows), red((size_t)cols * rows);

	FlashDetector det;
	det.reset(cols, rows);
	std::vector<double> cell_active((size_t)cols * rows, 0);
	std::vector<Second> secs;
	long n = 0, active = 0, danger = 0;
	double area_sum = 0;
	if (timeline)
		std::printf("second,active_share,mean_active_area,danger_share,max_flash_rate,frame_luma_min,frame_luma_max\n");

	while (std::fread(frame.data(), 1, frame.size(), stdin) == frame.size()) {
		double frame_luma = 0;
		for (int cy = 0; cy < rows; cy++) {
			for (int cx = 0; cx < cols; cx++) {
				float l = 0, r = 0;
				for (int y = cy * 8; y < cy * 8 + 8; y++) {
					const unsigned char *px = &frame[((size_t)y * W + cx * 8) * 3];
					for (int x = 0; x < 8; x++, px += 3) {
						const float R = lin[px[0]], G = lin[px[1]], B = lin[px[2]];
						l += 0.2126f * R + 0.7152f * G + 0.0722f * B;
						const float s = R + G + B;
						if (s > 0 && R >= 0.8f * s)
							r += std::max(0.f, R - G - B);
					}
				}
				// la grille passe par une texture 8 bits avant d'être lue
				const size_t i = (size_t)cy * cols + cx;
				luma[i] = std::round(l / 64.f * 255.f) / 255.f;
				red[i] = std::round(r / 64.f * 255.f) / 255.f;
				frame_luma += luma[i];
			}
		}
		frame_luma /= (double)cols * rows;
		const double t = n / fps;
		det.push(luma.data(), red.data(), t, p);
		const FlashReport &rep = det.report();
		for (size_t i = 0; i < cell_active.size(); i++)
			cell_active[i] += det.mask()[i] > 0;

		const size_t s = (size_t)t;
		if (secs.size() <= s)
			secs.resize(s + 1);
		Second &sec = secs[s];
		sec.frames++;
		sec.max_rate = std::max(sec.max_rate, rep.max_flash_rate);
		sec.frame_luma_min = std::min(sec.frame_luma_min, frame_luma);
		sec.frame_luma_max = std::max(sec.frame_luma_max, frame_luma);
		if (rep.active_area > 0) {
			sec.active_frames++;
			sec.active_area += rep.active_area;
			active++;
			area_sum += rep.active_area;
		}
		if (rep.danger_area > 0) {
			sec.danger_frames++;
			danger++;
		}
		n++;
	}

	if (timeline) {
		for (size_t s = 0; s < secs.size(); s++) {
			const Second &x = secs[s];
			if (!x.frames)
				continue;
			std::printf("%zu,%.2f,%.3f,%.2f,%.1f,%.3f,%.3f\n", s, (double)x.active_frames / x.frames,
				    x.active_frames ? x.active_area / x.active_frames : 0.0, (double)x.danger_frames / x.frames,
				    x.max_rate, x.frame_luma_min, x.frame_luma_max);
		}
	}
	if (heatmap && n) {
		if (FILE *f = std::fopen(heatmap, "wb")) {
			std::fprintf(f, "P5 %d %d 255\n", cols, rows);
			for (double a : cell_active)
				std::fputc((int)std::lround(255.0 * a / n), f);
			std::fclose(f);
		}
	}
	std::fprintf(stderr,
		     "%ld frames (%.1f s): filter active %.1f %% of the time, mean area while active %.1f %%, "
		     "danger (> 3 flashes/s over the WCAG area) %.1f %% of the time\n",
		     n, n / fps, n ? 100.0 * active / n : 0.0, active ? 100.0 * area_sum / active : 0.0,
		     n ? 100.0 * danger / n : 0.0);
	return 0;
}
