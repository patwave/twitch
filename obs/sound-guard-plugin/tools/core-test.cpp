// Banc d'essai du cœur : mesure le comportement sur des signaux de synthèse et vérifie les garanties.
// Sortie en anglais ; code de retour non nul si un test échoue.

#include "../src/settings-io.hpp"
#include "../src/sound-guard-core.hpp"
#include "../src/sound-guard-treatments.hpp"
#include "signals.hpp"

#include <algorithm>
#include <cstdio>
#include <functional>
#include <vector>

using namespace sound_guard;

namespace {

int failures = 0;

void check(bool ok, const char *name, const char *fmt, double a, double b = 0)
{
	std::printf("[%s] %-34s ", ok ? "pass" : "FAIL", name);
	std::printf(fmt, a, b);
	std::printf("\n");
	if (!ok)
		++failures;
}

struct Run {
	std::vector<HopReport> hops;          // un par pas, en temps d'entrée
	std::vector<std::vector<float>> out;  // sortie, réalignée sur l'entrée (latence retirée)
	size_t latency = 0;
	double hop_s = 0;
};

using Gen = std::function<void(size_t i, double t, float *frame)>;

Run run(const Settings &s, double sr, int nch, double seconds, const Gen &gen)
{
	Processor p(sr, nch, s);
	Run r;
	r.latency = p.latency_frames();
	r.hop_s = p.hop_seconds();
	p.set_observer([&](const HopReport &h) { r.hops.push_back(h); });
	const size_t total = size_t(seconds * sr);
	r.out.assign(size_t(nch), std::vector<float>(total + r.latency, 0.0f));
	std::vector<std::vector<float>> block(size_t(nch), std::vector<float>(512));
	std::vector<float *> ptr(static_cast<size_t>(nch));
	std::vector<float> frame(static_cast<size_t>(nch));
	size_t written = 0;
	for (size_t i0 = 0; i0 < total + r.latency; i0 += 512) {
		const size_t n = std::min<size_t>(512, total + r.latency - i0);
		for (size_t i = 0; i < n; ++i) {
			const size_t idx = i0 + i;
			if (idx < total)
				gen(idx, double(idx) / sr, frame.data());
			else
				std::fill(frame.begin(), frame.end(), 0.0f);
			for (int c = 0; c < nch; ++c)
				block[size_t(c)][i] = frame[size_t(c)];
		}
		for (int c = 0; c < nch; ++c)
			ptr[size_t(c)] = block[size_t(c)].data();
		p.process(ptr.data(), n);
		for (int c = 0; c < nch; ++c)
			std::copy(block[size_t(c)].begin(), block[size_t(c)].begin() + long(n), r.out[size_t(c)].begin() + long(written));
		written += n;
	}
	for (auto &c : r.out)
		c.erase(c.begin(), c.begin() + long(r.latency));
	return r;
}

Settings all_off()
{
	Settings s;
	s.rise_enabled = s.ceiling_enabled = s.highs_enabled = false;
	return s;
}

// Niveau rapide (pondéré K, fenêtre en ms) de la sortie, un point par milliseconde.
std::vector<double> fast_levels(const Run &r, double sr, double window_ms)
{
	const size_t hop = size_t(std::lround(sr * 0.001));
	const size_t win = size_t(std::lround(window_ms));
	std::vector<KWeighting> kw(r.out.size());
	for (auto &k : kw)
		k.init(sr);
	std::vector<double> e;
	double acc = 0;
	for (size_t i = 0; i < r.out[0].size(); ++i) {
		for (size_t c = 0; c < r.out.size(); ++c) {
			const double z = kw[c].run(r.out[c][i]);
			acc += z * z;
		}
		if ((i + 1) % hop == 0) {
			e.push_back(acc);
			acc = 0;
		}
	}
	std::vector<double> l(e.size(), -200.0);
	for (size_t h = win; h < e.size(); ++h) {
		double s = 0;
		for (size_t j = h + 1 - win; j <= h; ++j)
			s += e[j];
		l[h] = energy_to_lufs(s / double(win * hop));
	}
	return l;
}

double min_gain(const Run &r, double t0, double t1)
{
	double m = 0;
	for (const auto &h : r.hops)
		if (h.time_s >= t0 && h.time_s < t1)
			m = std::min(m, h.gain_db);
	return m;
}

double min_band(const Run &r, double t0, double t1)
{
	double m = 0;
	for (const auto &h : r.hops)
		if (h.time_s >= t0 && h.time_s < t1)
			for (double c : h.band_cut_db)
				m = std::min(m, c);
	return m;
}

const HopReport &at(const Run &r, double t)
{
	size_t i = size_t(t / r.hop_s);
	return r.hops[std::min(i, r.hops.size() - 1)];
}

void test_loudness()
{
	for (double sr : {48000.0, 44100.0}) {
		Processor p(sr, 2, all_off());
		std::vector<float> l(size_t(sr * 3)), rr(size_t(sr * 3), 0.0f);
		for (size_t i = 0; i < l.size(); ++i)
			l[i] = float(signals::sine(997.0, double(i) / sr));
		float *ch[2] = {l.data(), rr.data()};
		p.process(ch, l.size());
		const double m = p.last_report().momentary_lufs;
		check(std::fabs(m + 3.01) < 0.05, sr == 48000 ? "BS.1770 997 Hz 0 dBFS (48 kHz)" : "BS.1770 997 Hz 0 dBFS (44.1 kHz)",
		      "%.3f LUFS (expected -3.01)", m);
	}
}

void test_latency()
{
	const double sr = 48000;
	const Run r = run(all_off(), sr, 2, 0.2, [](size_t i, double, float *f) { f[0] = f[1] = i == 1000 ? 1.0f : 0.0f; });
	const auto it = std::max_element(r.out[0].begin(), r.out[0].end());
	const long pos = long(it - r.out[0].begin());
	check(pos == 1000 && *it == 1.0f, "latency is exact (20 ms)", "impulse back at %.0f, latency %.0f frames",
	      double(pos), double(r.latency));
}

void test_pink_untouched()
{
	const double sr = 48000;
	signals::Pink pl(1), pr(2);
	const Run r = run(Settings{}, sr, 2, 40, [&](size_t, double, float *f) {
		f[0] = float(0.2 * pl.next());
		f[1] = float(0.2 * pr.next());
	});
	const double g = min_gain(r, 15, 40), b = min_band(r, 15, 40);
	check(g > -0.5 && b > -0.5, "steady pink noise untouched", "min gain %.2f dB, min band cut %.2f dB", g, b);
	const HopReport &h = at(r, 30);
	std::printf("       pink: momentary %.1f LUFS, reference %.1f; band excess (< 0: no cut):", h.momentary_lufs,
		    h.reference_lufs);
	for (double e : h.band_excess_db)
		std::printf(" %+.1f", e);
	std::printf(" dB\n");
}

void test_startle(Preset preset, const char *name)
{
	const double sr = 48000;
	const Settings s = Settings::from_preset(preset);
	// Sinus à 1 kHz : niveau stable sur 10 ms, la pente mesurée n'est pas noyée dans les fluctuations d'un bruit.
	const double onset = 30.0; // 10 s de silence : le niveau tenu est retombé au plancher
	const Run r = run(s, sr, 2, 34, [&](size_t, double t, float *f) {
		const double a = t < 20 ? 0.05 : t < onset ? 0.0 : 0.5; // puis +20 dB d'un coup
		f[0] = f[1] = float(a * signals::sine(1000.0, t));
	});
	const std::vector<double> lv = fast_levels(r, sr, s.fast_window_ms);
	const double ref = at(r, onset).reference_lufs;
	const double floor = ref + s.rise_floor_lu + s.rise_tolerance_db;
	double worst = 0;
	const size_t step = 20; // pente mesurée sur 20 ms
	for (size_t h = size_t((onset - 0.05) * 1000); h + step < size_t((onset + 1.0) * 1000); ++h)
		if (lv[h] > floor + 1.0)
			worst = std::max(worst, (lv[h + step] - lv[h]) / (step * 0.001));
	check(worst < s.rise_db_per_s * 1.5, name, "output rise %.0f dB/s (limit %.0f)", worst, s.rise_db_per_s);
	const double g = min_gain(r, onset, onset + 0.05);
	check(g < -10, "  attack reduced at onset", "min gain %.1f dB in the first 50 ms", g);
	// Montée de l'entrée au niveau plein en sortie : de combien de temps est-elle étirée ?
	double t_full = 0;
	const double input_level = at(r, onset + 0.5).fast_lufs + at(r, onset + 0.5).gain_db;
	for (size_t h = size_t(onset * 1000); h < lv.size(); ++h)
		if (lv[h] > input_level - 3.0) {
			t_full = double(h) / 1000.0 - onset;
			break;
		}
	std::printf("       reference %.1f LUFS, floor %.1f, output within 3 dB of its settled level after %.0f ms\n", ref,
		    floor, t_full * 1000);
}

void test_repeated_hits()
{
	const double sr = 48000;
	signals::Pink pl(5), pr(6);
	const Run r = run(Settings{}, sr, 2, 26, [&](size_t, double t, float *f) {
		double a = 0.05;
		if (t >= 20 && std::fmod(t - 20, 0.5) < 0.06)
			a = 0.2; // frappes à +12 dB, 60 ms toutes les 500 ms
		f[0] = float(a * pl.next());
		f[1] = float(a * pr.next());
	});
	const double first = min_gain(r, 20, 20.1);
	double later = 0;
	for (int k = 2; k < 12; ++k)
		later = std::min(later, min_gain(r, 20 + 0.5 * k, 20 + 0.5 * k + 0.1));
	check(first < -3 && later > -1, "repeated hits: only the first one", "first hit %.1f dB, later hits %.2f dB", first,
	      later);
}

// Coups répétés : sauts et coups au cran Strong de l'extension ; chaque frappe est réduite comme la première
// (même signal que le test précédent).
void test_hits_each_like_first()
{
	const double sr = 48000;
	signals::Pink pl(5), pr(6);
	Treatments t{};
	t[size_t(Treatment::jumps)] = {true, 2};
	t[size_t(Treatment::hits)] = {true, 2};
	const Settings s = treatment_settings(t);
	const Run r = run(s, sr, 2, 26, [&](size_t, double t, float *f) {
		double a = 0.05;
		if (t >= 20 && std::fmod(t - 20, 0.5) < 0.06)
			a = 0.2;
		f[0] = float(a * pl.next());
		f[1] = float(a * pr.next());
	});
	const double first = min_gain(r, 20, 20.1);
	double weakest = -100;
	for (int k = 2; k < 12; ++k)
		weakest = std::max(weakest, min_gain(r, 20 + 0.5 * k, 20 + 0.5 * k + 0.1));
	check(first < -3 && weakest < 0.6 * first, "repeated hits: no habituation", "first hit %.1f dB, weakest later hit %.1f dB",
	      first, weakest);
}

// Zone sensible, cran Strong : un sinus à 3,2 kHz qui s'ajoute à un bruit rose est creusé ; le même bruit 6 dB plus
// fort, non.
void test_ear_range()
{
	const double sr = 48000;
	Treatments t{};
	t[size_t(Treatment::ear)] = {true, 2};
	const Settings s = treatment_settings(t);
	signals::Pink p1(7), p2(8);
	const Run tone = run(s, sr, 2, 30, [&](size_t, double t, float *f) {
		double x = 0.1 * p1.next();
		if (t >= 20)
			x += 0.1 * signals::sine(3200.0, t);
		f[0] = f[1] = float(x);
	});
	const Run louder = run(s, sr, 2, 30, [&](size_t, double t, float *f) { f[0] = f[1] = float((t >= 20 ? 0.2 : 0.1) * p2.next()); });
	double before = 0, during = 0, loud = 0;
	for (const auto &h : tone.hops)
		(h.time_s < 19.9 ? before : during) = std::min(h.time_s < 19.9 ? before : during, h.ear_cut_db);
	for (const auto &h : louder.hops)
		loud = std::min(loud, h.ear_cut_db);
	check(before > -0.1 && during < -1.5 && loud > -0.5, "2-5 kHz range cut when it takes more room",
	      "with a 3.2 kHz tone %.1f dB, same noise +6 dB %.2f dB", during, loud);
	std::printf("       before the tone %.2f dB; usual share %.1f dB, share with the tone %.1f dB\n", before, at(tone, 19).ear_usual_db, at(tone, 25).ear_share_db);
}

void test_harsh_tone()
{
	const double sr = 48000;
	const Run r = run(Settings{}, sr, 2, 16, [&](size_t, double t, float *f) {
		double x = 0.3 * signals::pad(t);
		if (t >= 10)
			x += 0.3 * signals::sine(4000.0, t);
		f[0] = f[1] = float(x);
	});
	// la coupe arrive 20 ms avant le son : voulu, d'où 9,9 s
	const double before = min_band(r, 5, 9.9), during = min_band(r, 12, 16);
	check(before > -0.1 && during < -3, "4 kHz tone over a pad is cut", "band cut before %.2f dB, during %.1f dB",
	      before, during);
	const HopReport &h = at(r, 14);
	std::printf("       cuts at 14 s:");
	for (double c : h.band_cut_db)
		std::printf(" %.1f", c);
	std::printf(" dB (2.5k 3.5k 5k 7k 10k 14k), broadband gain %.1f dB\n", h.gain_db);
}

void test_ceiling()
{
	const double sr = 48000;
	const Settings s;
	signals::Pink pl(7), pr(8);
	const Run r = run(s, sr, 2, 70, [&](size_t, double t, float *f) {
		const double a = t < 60 ? 0.05 : 0.05 * signals::db_to_lin(16.0);
		f[0] = float(a * pl.next());
		f[1] = float(a * pr.next());
	});
	const double expected = -(16.0 - s.ceiling_lu) * (1.0 - 1.0 / s.ceiling_ratio);
	const HopReport &h = at(r, 67);
	check(std::fabs(h.gain_db - expected) < 1.0, "relative ceiling (+16 LU passage)", "gain %.2f dB (expected %.2f)",
	      h.gain_db, expected);
}

// Chaque réglage doit protéger autant ou plus, de gentle à balanced puis à protect.
// Début fort, sans niveau habituel appris : le plafond n'agit qu'avec protect_while_learning, d'après la
// référence initiale ; une fois la référence fiable, il se relâche (le niveau du flux devient l'habituel).
void test_protect_while_learning()
{
	const double sr = 48000;
	const auto loud = [](unsigned seed) {
		return [pl = signals::Pink(seed), pr = signals::Pink(seed + 1)](size_t, double, float *f) mutable {
			f[0] = float(2.0 * pl.next()); // environ -6 LUFS : au-dessus de -18 + plafond
			f[1] = float(2.0 * pr.next());
		};
	};
	Settings s = Settings::from_preset(Preset::protect);
	const Run plain = run(s, sr, 2, 30, loud(11));
	s.protect_while_learning = true;
	const Run strict = run(s, sr, 2, 30, loud(11));
	const double level = at(strict, 5).momentary_lufs;
	const double expected = -(level - (s.initial_reference_lufs + s.ceiling_lu)) * (1.0 - 1.0 / s.ceiling_ratio);
	const double g_plain = min_gain(plain, 2, 8), g_strict = at(strict, 5).gain_db, g_late = at(strict, 29).gain_db;
	check(g_plain > -1 && std::abs(g_strict - expected) < 1.5 && g_late > -1, "loud start: protect while learning",
	      "gain at 5 s %.1f dB (expected %.1f)", g_strict, expected);
	std::printf("       level %.1f LUFS; without the option down to %.1f dB; at 29 s %.1f dB\n", level, g_plain, g_late);

	Processor p(sr, 2, s);
	std::vector<float> l(size_t(sr * 4)), rr(size_t(sr * 4));
	signals::Pink pl(3), pr(4);
	for (size_t i = 0; i < l.size(); ++i) {
		l[i] = float(i < l.size() / 2 ? 0.0 : 0.1 * pl.next()); // 2 s de silence, puis 2 s de son
		rr[i] = float(i < l.size() / 2 ? 0.0 : 0.1 * pr.next());
	}
	float *ch[2] = {l.data(), rr.data()};
	p.process(ch, l.size());
	check(std::abs(p.learned_seconds() - 2.0) < 0.5 && !p.reference_trusted(), "learned seconds count sound only",
	      "%.1f s learned after 2 s of silence and 2 s of sound", p.learned_seconds());
}

// Flux fort d'un bout à l'autre (environ -5,6 LUFS) : avec reference_climb_lu_per_min, la référence ne dépasse
// -18 LUFS qu'au rythme donné, en minutes de son après le rodage ; sans, elle prend le niveau du flux.
void test_reference_climb()
{
	const double sr = 48000;
	Settings s = Settings::from_preset(Preset::balanced);
	s.protect_while_learning = true;
	s.reference_climb_lu_per_min = 3.0;
	signals::Pink pl(21), pr(22);
	const Run r = run(s, sr, 2, 70, [&](size_t, double, float *f) {
		f[0] = float(2.0 * pl.next());
		f[1] = float(2.0 * pr.next());
	});
	const double expected = s.initial_reference_lufs + (70.0 - 0.5 - s.reference_warmup_s) / 60.0 * 3.0;
	const double ref = at(r, 69.5).reference_lufs, gain = at(r, 69.5).gain_db;
	check(std::abs(ref - expected) < 0.5 && gain < -2, "loud stream: reference climbs slowly",
	      "reference at 70 s %.1f LUFS (expected %.1f)", ref, expected);
	std::printf("       stream %.1f LUFS, gain at 70 s %.1f dB\n", at(r, 69.5).momentary_lufs, gain);
}

// Sons purs continus : un sinus tenu est creusé jusqu'au maximum ; un son riche (12 harmoniques égales, comme une
// voix ou un instrument plein) ne l'est pas. Le niveau n'y est pour rien : les deux sont au même niveau.
void test_pure_tone()
{
	const double sr = 48000;
	Settings s;
	s.rise_enabled = s.ceiling_enabled = s.highs_enabled = false;
	s.tone_enabled = true;
	const Run pure = run(s, sr, 2, 4, [&](size_t, double t, float *f) { f[0] = f[1] = float(0.1 * signals::sine(533.0, t)); });
	const Run rich = run(s, sr, 2, 4, [&](size_t, double t, float *f) {
		double x = 0;
		for (int h = 1; h <= 12; ++h)
			x += signals::sine(220.0 * h, t);
		f[0] = f[1] = float(0.03 * x);
	});
	double pure_cut = 0, rich_cut = 0, early = 0;
	for (const auto &h : pure.hops) {
		pure_cut = std::min(pure_cut, h.tone_cut_db);
		if (h.time_s < s.tone_delay_s)
			early = std::min(early, h.tone_cut_db);
	}
	for (const auto &h : rich.hops)
		rich_cut = std::min(rich_cut, h.tone_cut_db);
	check(pure_cut < -s.tone_max_cut_db + 0.5 && early > -0.1 && rich_cut > -0.1, "pure tone cut, rich sound left",
	      "pure 533 Hz: %.1f dB, 12 harmonics: %.1f dB", pure_cut, rich_cut);
	std::printf("       tracked %.0f Hz; before the %.1f s delay: %.2f dB\n", at(pure, 3.5).tone_hz, s.tone_delay_s, early);
}

void test_preset_order()
{
	const Settings g = Settings::from_preset(Preset::gentle), b = Settings::from_preset(Preset::balanced),
		       p = Settings::from_preset(Preset::protect);
	// +1 : plus grand protège plus ; -1 : plus petit protège plus
	struct Rule {
		const char *name;
		double Settings::*m;
		int dir;
	};
	const Rule rules[] = {
		{"rise_db_per_s", &Settings::rise_db_per_s, -1},
		{"rise_floor_lu", &Settings::rise_floor_lu, -1},
		{"rise_tolerance_db", &Settings::rise_tolerance_db, -1},
		{"rise_hold_s", &Settings::rise_hold_s, +1},
		{"rise_fall_db_per_s", &Settings::rise_fall_db_per_s, -1},
		{"ceiling_lu", &Settings::ceiling_lu, -1},
		{"ceiling_ratio", &Settings::ceiling_ratio, +1},
		{"ceiling_release_db_per_s", &Settings::ceiling_release_db_per_s, -1},
		{"high_margin_db", &Settings::high_margin_db, -1},
		{"high_gate_lu", &Settings::high_gate_lu, -1},
		{"high_level_lu", &Settings::high_level_lu, -1},
		{"high_ratio", &Settings::high_ratio, +1},
		{"high_max_cut_db", &Settings::high_max_cut_db, +1},
	};
	int bad = 0;
	for (const Rule &r : rules) {
		const double a = g.*r.m * r.dir, m = b.*r.m * r.dir, c = p.*r.m * r.dir;
		if (!(a < m && m < c)) {
			++bad;
			std::printf("       %s: %g, %g, %g\n", r.name, g.*r.m, b.*r.m, p.*r.m);
		}
	}
	check(bad == 0, "presets ordered gentle < balanced < protect", "%.0f settings out of order", bad);
}

void test_settings_file()
{
	bool ok = true;
	for (Preset p : {Preset::gentle, Preset::balanced, Preset::protect}) {
		Settings back;
		Preset pb;
		std::string err;
		Settings s = Settings::from_preset(p);
		const std::string text = settings_to_json(s, p);
		ok = ok && settings_from_json(text, back, pb, err) && pb == p && settings_to_json(back, pb) == text;
	}
	check(ok, "settings file round trip", "three presets, %.0f fields", double(settings_fields().size()));
	struct Case {
		const char *json, *expect;
	};
	const Case cases[] = {
		{"{\"preset\": \"protect\", \"ceiling_lu\": 6}", ""},
		{"{\"ceilling_lu\": 6}", "unknown setting"},
		{"{\"ceiling_ratio\": 0.5}", "out of range"},
		{"{\"rise_enabled\": 1}", "true or false"},
		{"{\"preset\": \"loud\"}", "\"preset\""},
		{"[1, 2]", "flat JSON"},
	};
	int bad = 0;
	for (const Case &c : cases) {
		Settings s;
		Preset p;
		std::string err;
		const bool r = settings_from_json(c.json, s, p, err);
		const bool good = *c.expect ? (!r && err.find(c.expect) != std::string::npos)
					    : (r && p == Preset::protect && s.ceiling_lu == 6 && s.ceiling_ratio == 4);
		if (!good) {
			++bad;
			std::printf("       %s -> %s\n", c.json, r ? "accepted" : err.c_str());
		}
	}
	check(bad == 0, "settings file errors", "%.0f of 6 cases wrong", bad);
}

} // namespace

int main()
{
	test_loudness();
	test_latency();
	test_pink_untouched();
	test_startle(Preset::gentle, "startle, gentle preset");
	test_startle(Preset::balanced, "startle, balanced preset");
	test_startle(Preset::protect, "startle, protect preset");
	test_repeated_hits();
	test_hits_each_like_first();
	test_ear_range();
	test_harsh_tone();
	test_ceiling();
	test_protect_while_learning();
	test_reference_climb();
	test_pure_tone();
	test_preset_order();
	test_settings_file();
	std::printf("%s\n", failures ? "SOME TESTS FAILED" : "all tests passed");
	return failures ? 1 : 0;
}
