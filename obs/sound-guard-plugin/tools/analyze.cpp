// Outil d'analyse hors ligne de Sound Guard : passe un WAV dans le même cœur que le filtre OBS et écrit
// le WAV traité (aligné sur l'original), un rapport, la liste des passages atténués, une chronologie,
// et des extraits avant / après pour l'écoute A/B. Tout ce qu'il affiche est en anglais.

#include "settings-io.hpp"
#include "sound-guard-treatments.hpp"
#include "sound-guard-core.hpp"
#include "signals.hpp"
#include "wav-io.hpp"

#include <algorithm>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <filesystem>
#include <fstream>
#include <sstream>
#include <string>
#include <vector>

namespace fs = std::filesystem;
using namespace sound_guard;

namespace {

const char *kBandNames[kHighBands] = {"2.5k", "3.5k", "5k", "7k", "10k", "14k"};

void usage()
{
	std::fprintf(stderr,
		     "usage:\n"
		     "  sound-guard-analyze <input.wav> <output-dir> [options]\n"
		     "  sound-guard-analyze synth <output.wav>\n"
		     "  sound-guard-analyze settings <output.json> [--preset gentle|balanced|protect]\n"
		     "      write a settings file with every value, to edit and pass to --settings\n"
		     "\n"
		     "options:\n"
		     "  --preset <name>           gentle, balanced or protect (default: gentle)\n"
		     "  --treatments <list>       extension treatments, e.g. jumps:2,hits:2,loud:1,highs:2,ear:1\n"
		     "                            (level 0 light to 3 drastic; replaces --preset)\n"
		     "  --settings <file.json>    settings file (its own preset replaces --preset)\n"
		     "  --reference <LUFS>        usual level already learned (the extension's capture .json):\n"
		     "                            replays the live state, without the learning phase\n"
		     "  --lookahead-ms <ms>       added latency, overrides the settings (default: 20)\n"
		     "  --event-threshold-db <dB> reduction that marks a passage (default: 1)\n"
		     "  --clip-pre-s <s>          clip context before a passage (default: 2)\n"
		     "  --clip-post-s <s>         clip context after a passage (default: 3)\n"
		     "  --max-clips <n>           most clips written, strongest first (default: 50)\n"
		     "  --no-clips                write no clips\n");
}

struct Event {
	double start = 0, end = 0, last_active = 0;
	double max_total = 0, max_rise = 0, max_ceiling = 0;
	std::array<double, kHighBands> max_band{};
	double peak_momentary = -200, reference = 0;
};

struct Bucket { // 100 ms de chronologie
	double time = 0, momentary = -200, reference = 0, gain = 0, rise = 0, ceiling = 0;
	std::array<double, kHighBands> band{};
	std::array<double, kHighBands> excess{-200, -200, -200, -200, -200, -200}; // marge des aigus (> 0 : creusé)
	double tone_hz = 0, tone_cut = 0, tone_dominance = -200; // sons purs
	double hits_extra = 0, ear_share = -200, ear_usual = 0, ear_cut = 0, ear_share_sum = 0;
	int ear_share_n = 0; // coups répétés, zone sensible
	bool used = false;
};

std::string causes(const Event &e, double thr)
{
	std::string s;
	auto add = [&](const std::string &w) { s += (s.empty() ? "" : "+") + w; };
	if (e.max_rise > thr)
		add("rise");
	if (e.max_ceiling > thr)
		add("ceiling");
	for (int b = 0; b < kHighBands; ++b)
		if (e.max_band[size_t(b)] > thr)
			add(std::string("highs@") + kBandNames[b]);
	return s.empty() ? "-" : s;
}

std::string clock(double t)
{
	char buf[32];
	const int m = int(t / 60);
	std::snprintf(buf, sizeof buf, "%02d:%06.3f", m, t - 60.0 * m);
	return buf;
}

int synth(const std::string &path)
{
	const double sr = 48000;
	const double dur = 46;
	WavWriter w;
	std::string err;
	if (!w.open(path, 2, sr, err)) {
		std::fprintf(stderr, "error: %s\n", err.c_str());
		return 1;
	}
	signals::Pink pl(11), pr(12);
	std::vector<std::vector<float>> buf(2, std::vector<float>(size_t(sr)));
	for (size_t i0 = 0; i0 < size_t(dur * sr); i0 += size_t(sr)) {
		for (size_t i = 0; i < size_t(sr); ++i) {
			const double t = double(i0 + i) / sr;
			const double nl = pl.next(), nr = pr.next();
			double l = 0, r = 0;
			const double pad = 0.1 * signals::pad(t);
			if (t < 14 || (t >= 18 && t < 32) || t >= 38)
				l = r = pad;
			if (t >= 16 && t < 18) { // attaque brutale après un silence
				l = 0.6 * nl;
				r = 0.6 * nr;
			}
			if (t >= 24 && t < 28) { // sinus aigu tenu
				l += 0.25 * signals::sine(4000.0, t);
				r += 0.25 * signals::sine(4000.0, t);
			}
			if (t >= 32 && t < 38) // passage fort : +12 dB
				l = r = 4.0 * pad;
			if (t >= 38 && t < 42 && std::fmod(t - 38, 0.5) < 0.05) { // frappes répétées
				l += 0.4 * nl;
				r += 0.4 * nr;
			}
			buf[0][i] = float(l);
			buf[1][i] = float(r);
		}
		w.write(buf, 0, size_t(sr));
	}
	w.close();
	std::printf("wrote %s (48 kHz stereo, 46 s)\n"
		    "  00-14 s  soft pad (calm; sets the reference)\n"
		    "  14-16 s  silence\n"
		    "  16-18 s  sudden noise burst, about +11 LU (startle)\n"
		    "  18-24 s  pad\n"
		    "  24-28 s  pad + sustained 4 kHz tone (harsh highs)\n"
		    "  28-32 s  pad\n"
		    "  32-38 s  pad +12 dB (loud passage)\n"
		    "  38-42 s  pad + repeated noise hits every 0.5 s\n"
		    "  42-46 s  pad\n",
		    path.c_str());
	return 0;
}

bool copy_range(WavReader &r, uint64_t start, uint64_t n, WavWriter &w)
{
	std::vector<std::vector<float>> buf;
	r.seek(start);
	while (n > 0) {
		const size_t got = r.read(buf, size_t(std::min<uint64_t>(n, 65536)));
		if (got == 0)
			return false;
		w.write(buf, 0, got);
		n -= got;
	}
	return true;
}

} // namespace

int main(int argc, char **argv)
{
	if (argc >= 3 && std::strcmp(argv[1], "synth") == 0)
		return synth(argv[2]);
	if (argc >= 3 && std::strcmp(argv[1], "settings") == 0) {
		Preset p = Preset::gentle;
		if (argc == 5 && std::strcmp(argv[3], "--preset") == 0 && preset_from_name(argv[4], p)) {
		} else if (argc != 3) {
			usage();
			return 2;
		}
		std::ofstream f(argv[2]);
		f << settings_to_json(Settings::from_preset(p), p);
		if (!f) {
			std::fprintf(stderr, "error: cannot write %s\n", argv[2]);
			return 1;
		}
		std::printf("wrote %s (%s preset)\n", argv[2], preset_name(p));
		return 0;
	}
	if (argc < 3) {
		usage();
		return 2;
	}
	const std::string in_path = argv[1];
	const fs::path out_dir = argv[2];
	Preset preset = Preset::gentle;
	double lookahead = -1, thr = 1.0, pre = 2.0, post = 3.0;
	std::string settings_path;
	std::string treatments_text;
	double reference = 1; // > 0 : non donné
	int max_clips = 50;
	for (int i = 3; i < argc; ++i) {
		const std::string a = argv[i];
		auto next = [&]() -> const char * {
			if (i + 1 >= argc) {
				std::fprintf(stderr, "error: %s needs a value\n", a.c_str());
				std::exit(2);
			}
			return argv[++i];
		};
		if (a == "--preset") {
			const std::string p = next();
			if (!preset_from_name(p, preset)) {
				std::fprintf(stderr, "error: unknown preset '%s' (gentle, balanced or protect)\n", p.c_str());
				return 2;
			}
		} else if (a == "--treatments")
			treatments_text = next();
		else if (a == "--reference")
			reference = std::atof(next());
		else if (a == "--settings")
			settings_path = next();
		else if (a == "--lookahead-ms")
			lookahead = std::atof(next());
		else if (a == "--event-threshold-db")
			thr = std::atof(next());
		else if (a == "--clip-pre-s")
			pre = std::atof(next());
		else if (a == "--clip-post-s")
			post = std::atof(next());
		else if (a == "--max-clips")
			max_clips = std::atoi(next());
		else if (a == "--no-clips")
			max_clips = 0;
		else {
			std::fprintf(stderr, "error: unknown option '%s'\n", a.c_str());
			usage();
			return 2;
		}
	}

	// Réglages d'abord : une erreur ne laisse rien derrière elle.
	std::string err;
	Settings settings = Settings::from_preset(preset);
	if (!treatments_text.empty()) {
		Treatments t;
		if (!treatments_from_text(treatments_text, t, err)) {
			std::fprintf(stderr, "error: --treatments: %s\n", err.c_str());
			return 2;
		}
		settings = treatment_settings(t);
	}
	if (!settings_path.empty()) {
		std::ifstream f(settings_path);
		std::stringstream ss;
		ss << f.rdbuf();
		if (!f || !settings_from_json(ss.str(), settings, preset, err)) {
			std::fprintf(stderr, "error: %s: %s\n", settings_path.c_str(), f ? err.c_str() : "cannot read");
			return 1;
		}
	}
	if (reference <= 0) {
		// niveau habituel déjà appris : jugé fiable dès le début, comme dans l'extension au moment de la capture
		settings.initial_reference_lufs = reference;
		settings.reference_warmup_s = 0;
	}
	if (lookahead >= 0) {
		if (lookahead < 2 || lookahead > 100) {
			std::fprintf(stderr, "error: --lookahead-ms must be between 2 and 100\n");
			return 2;
		}
		settings.lookahead_ms = lookahead;
	}

	WavReader reader;
	if (!reader.open(in_path, err)) {
		std::fprintf(stderr, "error: %s: %s\n", in_path.c_str(), err.c_str());
		return 1;
	}
	fs::create_directories(out_dir);
	const fs::path processed_path = out_dir / "processed.wav";
	WavWriter writer;
	if (!writer.open(processed_path.string(), reader.channels(), reader.sample_rate(), err)) {
		std::fprintf(stderr, "error: %s\n", err.c_str());
		return 1;
	}

	{
		std::ofstream f(out_dir / "settings.json");
		f << settings_to_json(settings, preset);
	}
	Processor proc(reader.sample_rate(), reader.channels(), settings);

	// Passages et statistiques, calculés au fil de l'eau : un set d'une heure ne tient pas en mémoire par pas.
	std::vector<Event> events;
	Event open_ev;
	bool is_open = false;
	const double merge_gap = 0.5;
	double t_reduced = 0, t_rise = 0, t_ceiling = 0, t_highs = 0, t_tones = 0, t_ear = 0, t_total = 0;
	// Passages calmes touchés : pendant la remontée lente qui suit un passage (voulue), ou sans cause (à éviter).
	double t_calm_release = 0, t_calm_unprovoked = 0, last_trigger = -1e9;
	const double release_window = 10.0;
	std::vector<double> pending; // instants « sans cause » en attente : l'anticipation agit avant le déclencheur
	const double grace = settings.lookahead_ms / 1000.0 + 0.03;
	double max_total = 0;
	std::vector<Bucket> timeline;
	const double hop_s = proc.hop_seconds();
	proc.set_observer([&](const HopReport &h) {
		double band_red = 0;
		for (double c : h.band_cut_db)
			band_red = std::max(band_red, -c);
		const double red = std::max({-h.gain_db, band_red, -h.tone_cut_db, -h.ear_cut_db});
		const bool active = red > thr;
		t_total += hop_s;
		if (active)
			t_reduced += hop_s;
		if (-h.rise_db > thr)
			t_rise += hop_s;
		if (-h.ceiling_db > thr)
			t_ceiling += hop_s;
		if (band_red > thr)
			t_highs += hop_s;
		if (-h.tone_cut_db > thr)
			t_tones += hop_s;
		if (-h.ear_cut_db > thr)
			t_ear += hop_s;
		bool triggered = h.rise_db < 0 || h.momentary_lufs > h.reference_lufs + settings.ceiling_lu;
		for (double e : h.band_excess_db)
			triggered = triggered || e > 0;
		if (triggered) {
			last_trigger = h.time_s;
			t_calm_release += hop_s * double(pending.size());
			pending.clear();
		}
		while (!pending.empty() && h.time_s - pending.front() > grace) {
			t_calm_unprovoked += hop_s;
			pending.erase(pending.begin());
		}
		if (h.momentary_lufs < h.reference_lufs && red > 0.5) {
			if (h.time_s - last_trigger < release_window)
				t_calm_release += hop_s;
			else
				pending.push_back(h.time_s);
		}
		max_total = std::max(max_total, red);

		if (active) {
			if (!is_open) {
				open_ev = Event{};
				open_ev.start = h.time_s;
				open_ev.reference = h.reference_lufs;
				is_open = true;
			}
			open_ev.end = open_ev.last_active = h.time_s + hop_s;
		}
		if (is_open) {
			if (h.time_s - open_ev.last_active > merge_gap) {
				events.push_back(open_ev);
				is_open = false;
			} else {
				open_ev.max_total = std::max(open_ev.max_total, red);
				open_ev.max_rise = std::max(open_ev.max_rise, -h.rise_db);
				open_ev.max_ceiling = std::max(open_ev.max_ceiling, -h.ceiling_db);
				for (int b = 0; b < kHighBands; ++b)
					open_ev.max_band[size_t(b)] =
						std::max(open_ev.max_band[size_t(b)], -h.band_cut_db[size_t(b)]);
				open_ev.peak_momentary = std::max(open_ev.peak_momentary, h.momentary_lufs);
			}
		}

		const size_t bi = size_t(h.time_s / 0.1);
		if (timeline.size() <= bi)
			timeline.resize(bi + 1);
		Bucket &b = timeline[bi];
		if (!b.used) {
			b = Bucket{};
			b.time = double(bi) * 0.1;
			b.used = true;
		}
		b.momentary = std::max(b.momentary, h.momentary_lufs);
		b.reference = h.reference_lufs;
		b.gain = std::min(b.gain, h.gain_db);
		b.rise = std::min(b.rise, h.rise_db);
		b.ceiling = std::min(b.ceiling, h.ceiling_db);
		b.tone_cut = std::min(b.tone_cut, h.tone_cut_db);
		b.tone_dominance = std::max(b.tone_dominance, h.tone_dominance_db);
		if (h.tone_hz > 0)
			b.tone_hz = h.tone_hz;
		b.hits_extra = std::min(b.hits_extra, h.hits_extra_db);
		if (h.ear_share_db > -100) { // moyenne sur la tranche : le maximum biaisait la part vers le haut
			b.ear_share_sum += h.ear_share_db;
			++b.ear_share_n;
			b.ear_share = b.ear_share_sum / b.ear_share_n;
		}
		b.ear_usual = h.ear_usual_db;
		b.ear_cut = std::min(b.ear_cut, h.ear_cut_db);
		for (int k = 0; k < kHighBands; ++k) {
			b.band[size_t(k)] = std::min(b.band[size_t(k)], h.band_cut_db[size_t(k)]);
			b.excess[size_t(k)] = std::max(b.excess[size_t(k)], h.band_excess_db[size_t(k)]);
		}
	});

	// Traitement ; la sortie est réalignée sur l'entrée (les latency premières trames sont jetées).
	const size_t latency = proc.latency_frames();
	size_t to_skip = latency;
	const size_t block = 4096;
	std::vector<std::vector<float>> buf;
	std::vector<float *> ptr(static_cast<size_t>(reader.channels()));
	auto run_block = [&](size_t n) {
		for (size_t c = 0; c < ptr.size(); ++c)
			ptr[c] = buf[c].data();
		proc.process(ptr.data(), n);
		const size_t skip = std::min(to_skip, n);
		to_skip -= skip;
		if (n > skip)
			writer.write(buf, skip, n - skip);
	};
	for (;;) {
		const size_t n = reader.read(buf, block);
		if (n == 0)
			break;
		run_block(n);
	}
	for (size_t left = latency; left > 0;) { // vidange de la ligne à retard
		const size_t n = std::min(left, block);
		buf.assign(size_t(reader.channels()), std::vector<float>(n, 0.0f));
		run_block(n);
		left -= n;
	}
	t_calm_unprovoked += hop_s * double(pending.size());
	if (is_open)
		events.push_back(open_ev);
	if (!writer.close()) {
		std::fprintf(stderr, "error: cannot finish %s\n", processed_path.string().c_str());
		return 1;
	}

	// events.csv
	{
		FILE *f = std::fopen((out_dir / "events.csv").string().c_str(), "w");
		std::fprintf(f, "index,start_s,end_s,duration_s,max_reduction_db,rise_db,ceiling_db");
		for (const char *n : kBandNames)
			std::fprintf(f, ",highs_%s_db", n);
		std::fprintf(f, ",peak_momentary_lufs,reference_lufs,causes\n");
		for (size_t i = 0; i < events.size(); ++i) {
			const Event &e = events[i];
			std::fprintf(f, "%zu,%.3f,%.3f,%.3f,%.2f,%.2f,%.2f", i + 1, e.start, e.end, e.end - e.start,
				     e.max_total, e.max_rise, e.max_ceiling);
			for (double b : e.max_band)
				std::fprintf(f, ",%.2f", b);
			std::fprintf(f, ",%.1f,%.1f,%s\n", e.peak_momentary, e.reference, causes(e, thr).c_str());
		}
		std::fclose(f);
	}
	// timeline.csv
	{
		FILE *f = std::fopen((out_dir / "timeline.csv").string().c_str(), "w");
		std::fprintf(f, "time_s,momentary_lufs,reference_lufs,gain_db,rise_db,ceiling_db");
		for (const char *n : kBandNames)
			std::fprintf(f, ",highs_%s_db", n);
		for (const char *n : kBandNames)
			std::fprintf(f, ",excess_%s_db", n);
		std::fprintf(f, ",tone_hz,tone_dominance_db,tone_cut_db,hits_extra_db,ear_share_db,ear_usual_db,ear_cut_db\n");
		for (const Bucket &b : timeline) {
			if (!b.used)
				continue;
			std::fprintf(f, "%.1f,%.1f,%.1f,%.2f,%.2f,%.2f", b.time, b.momentary, b.reference, b.gain, b.rise,
				     b.ceiling);
			for (double c : b.band)
				std::fprintf(f, ",%.2f", c);
			for (double e : b.excess)
				std::fprintf(f, ",%.1f", e);
			std::fprintf(f, ",%.0f,%.1f,%.2f,%.2f,%.1f,%.1f,%.2f\n", b.tone_hz, b.tone_dominance, b.tone_cut,
				     b.hits_extra, b.ear_share, b.ear_usual, b.ear_cut);
		}
		std::fclose(f);
	}

	// Extraits A/B, les passages les plus atténués d'abord.
	std::vector<size_t> order(events.size());
	for (size_t i = 0; i < order.size(); ++i)
		order[i] = i;
	std::sort(order.begin(), order.end(),
		  [&](size_t a, size_t b) { return events[a].max_total > events[b].max_total; });
	int clips = 0;
	if (max_clips > 0 && !events.empty()) {
		const fs::path clip_dir = out_dir / "clips";
		fs::create_directories(clip_dir);
		WavReader before, after;
		if (!before.open(in_path, err) || !after.open(processed_path.string(), err)) {
			std::fprintf(stderr, "error: clips: %s\n", err.c_str());
			return 1;
		}
		const double sr = reader.sample_rate();
		for (size_t k = 0; k < order.size() && clips < max_clips; ++k) {
			const Event &e = events[order[k]];
			const double t0 = std::max(0.0, e.start - pre);
			const double t1 = std::min(e.start + std::min(e.end - e.start, 10.0) + post, double(reader.frames()) / sr);
			const uint64_t f0 = uint64_t(t0 * sr), n = uint64_t((t1 - t0) * sr);
			char name[32];
			std::snprintf(name, sizeof name, "%03zu", order[k] + 1);
			const std::string base = (clip_dir / name).string();
			WavWriter wb, wa, wab;
			wb.open(base + "-before.wav", reader.channels(), sr, err);
			wa.open(base + "-after.wav", reader.channels(), sr, err);
			wab.open(base + "-ab.wav", reader.channels(), sr, err);
			copy_range(before, f0, n, wb);
			copy_range(after, f0, n, wa);
			copy_range(before, f0, n, wab);
			wab.write_silence(size_t(0.5 * sr));
			copy_range(after, f0, n, wab);
			++clips;
		}
	}

	// report.txt
	{
		FILE *f = std::fopen((out_dir / "report.txt").string().c_str(), "w");
		auto pct = [&](double t) { return t_total > 0 ? 100.0 * t / t_total : 0.0; };
		std::fprintf(f,
			     "Sound Guard analysis\n"
			     "input:     %s\n"
			     "format:    %d ch, %.0f Hz, %s\n"
			     "settings:  %s (base %s), lookahead %.0f ms, event threshold %.1f dB\n"
			     "           reference %s\n"
			     "           every value used is in settings.json\n\n",
			     in_path.c_str(), reader.channels(), reader.sample_rate(), clock(t_total).c_str(),
			     settings_path.empty() ? (treatments_text.empty() ? "preset" : "treatments") : settings_path.c_str(),
			     treatments_text.empty() ? preset_name(preset) : treatments_text.c_str(),
			     settings.lookahead_ms, thr,
			     reference <= 0 ? ("given, " + std::to_string(int(reference)) + " LUFS, trusted from the start").c_str()
					    : "learned from the file");
		std::fprintf(f,
			     "time with any reduction > %.1f dB: %s (%.1f %%)\n"
			     "  rise limiter:     %s (%.1f %%)\n"
			     "  relative ceiling: %s (%.1f %%)\n"
			     "  harsh highs:      %s (%.1f %%)\n"
			     "  pure tones:       %s (%.1f %%)\n"
			     "  ear range 2-5k:   %s (%.1f %%)\n"
			     "strongest reduction: %.1f dB\n"
			     "calm passages touched (below reference, > 0.5 dB):\n"
			     "  release after a passage (< %.0f s): %s\n"
			     "  unprovoked: %s (should stay at zero)\n\n",
			     thr, clock(t_reduced).c_str(), pct(t_reduced), clock(t_rise).c_str(), pct(t_rise),
			     clock(t_ceiling).c_str(), pct(t_ceiling), clock(t_highs).c_str(), pct(t_highs), clock(t_tones).c_str(), pct(t_tones),
			     clock(t_ear).c_str(), pct(t_ear), max_total,
			     release_window, clock(t_calm_release).c_str(), clock(t_calm_unprovoked).c_str());
		std::fprintf(f, "%zu passages (merged when closer than %.1f s), %d clips written\n\n", events.size(),
			     merge_gap, clips);
		std::fprintf(f, "  #   start      end        max dB  causes\n");
		for (size_t i = 0; i < events.size(); ++i) {
			const Event &e = events[i];
			std::fprintf(f, "%4zu  %s  %s  %6.1f  %s\n", i + 1, clock(e.start).c_str(), clock(e.end).c_str(),
				     e.max_total, causes(e, thr).c_str());
		}
		std::fclose(f);
	}
	std::printf("%s: %zu passages, %.1f %% of the time reduced, strongest %.1f dB\n"
		    "wrote %s (report.txt, events.csv, timeline.csv, processed.wav%s)\n",
		    in_path.c_str(), events.size(), t_total > 0 ? 100.0 * t_reduced / t_total : 0.0, max_total,
		    out_dir.string().c_str(), clips ? ", clips/" : "");
	return 0;
}
