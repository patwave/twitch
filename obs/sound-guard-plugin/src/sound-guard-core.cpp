#include "sound-guard-core.hpp"

#include <algorithm>
#include <cmath>
#include <complex>

namespace sound_guard {

namespace {

constexpr double kPi = 3.14159265358979323846;

double db_to_lin(double db)
{
	return std::pow(10.0, db / 20.0);
}

int at_least(int v, int lo)
{
	return v < lo ? lo : v;
}

// FFT radix 2 en place (taille puissance de 2), pour la recherche des sons purs.
void fft(std::vector<std::complex<double>> &a)
{
	const size_t n = a.size();
	for (size_t i = 1, j = 0; i < n; ++i) {
		size_t bit = n >> 1;
		for (; j & bit; bit >>= 1)
			j ^= bit;
		j ^= bit;
		if (i < j)
			std::swap(a[i], a[j]);
	}
	for (size_t len = 2; len <= n; len <<= 1) {
		const std::complex<double> w = std::polar(1.0, -2.0 * kPi / double(len));
		for (size_t i = 0; i < n; i += len) {
			std::complex<double> wn(1.0, 0.0);
			for (size_t k = 0; k < len / 2; ++k) {
				const std::complex<double> u = a[i + k], v = a[i + k + len / 2] * wn;
				a[i + k] = u + v;
				a[i + k + len / 2] = u - v;
				wn *= w;
			}
		}
	}
}

} // namespace

Settings Settings::from_preset(Preset p)
{
	Settings s;
	if (p == Preset::balanced) { // à mi-chemin entre doux et protégé
		s.rise_db_per_s = 130.0;
		s.rise_floor_lu = -14.0;
		s.rise_tolerance_db = 2.5;
		s.rise_hold_s = 3.0;
		s.rise_fall_db_per_s = 7.0;
		s.ceiling_lu = 6.0;
		s.ceiling_ratio = 3.5;
		s.ceiling_release_db_per_s = 2.0;
		s.high_margin_db = 5.5;
		s.high_gate_lu = -13.0;
		s.high_level_lu = -6.0;
		s.high_ratio = 3.5;
		s.high_max_cut_db = 12.0;
	} else if (p == Preset::protect) {
		s.rise_db_per_s = 80.0;
		s.rise_floor_lu = -18.0;
		s.rise_tolerance_db = 2.0;
		s.rise_hold_s = 4.0;
		s.rise_fall_db_per_s = 5.0;
		s.ceiling_lu = 4.0;
		s.ceiling_ratio = 4.0;
		s.ceiling_release_db_per_s = 1.5;
		s.high_margin_db = 3.0;
		s.high_gate_lu = -16.0;
		s.high_level_lu = -9.0;
		s.high_ratio = 4.0;
		s.high_max_cut_db = 15.0;
	}
	return s;
}

// Coefficients de BS.1770 recalculés pour la fréquence d'échantillonnage (comme libebur128).
void Biquad::set_kweight_shelf(double sr)
{
	const double f0 = 1681.974450955533, g = 3.999843853973347, q = 0.7071752369554196;
	const double k = std::tan(kPi * f0 / sr);
	const double vh = std::pow(10.0, g / 20.0);
	const double vb = std::pow(vh, 0.4996667741545416);
	const double a0 = 1.0 + k / q + k * k;
	b0 = (vh + vb * k / q + k * k) / a0;
	b1 = 2.0 * (k * k - vh) / a0;
	b2 = (vh - vb * k / q + k * k) / a0;
	a1 = 2.0 * (k * k - 1.0) / a0;
	a2 = (1.0 - k / q + k * k) / a0;
}

void Biquad::set_kweight_highpass(double sr)
{
	const double f0 = 38.13547087602444, q = 0.5003270373238773;
	const double k = std::tan(kPi * f0 / sr);
	const double a0 = 1.0 + k / q + k * k;
	b0 = 1.0;
	b1 = -2.0;
	b2 = 1.0;
	a1 = 2.0 * (k * k - 1.0) / a0;
	a2 = (1.0 - k / q + k * k) / a0;
}

void Biquad::set_bandpass(double sr, double f0, double q)
{
	const double w0 = 2.0 * kPi * f0 / sr;
	const double alpha = std::sin(w0) / (2.0 * q);
	const double a0 = 1.0 + alpha;
	b0 = alpha / a0;
	b1 = 0.0;
	b2 = -alpha / a0;
	a1 = -2.0 * std::cos(w0) / a0;
	a2 = (1.0 - alpha) / a0;
}

void Biquad::set_peaking(double sr, double f0, double q, double gain_db)
{
	const double a = std::pow(10.0, gain_db / 40.0);
	const double w0 = 2.0 * kPi * f0 / sr;
	const double alpha = std::sin(w0) / (2.0 * q);
	const double a0 = 1.0 + alpha / a;
	b0 = (1.0 + alpha * a) / a0;
	b1 = -2.0 * std::cos(w0) / a0;
	b2 = (1.0 - alpha * a) / a0;
	a1 = b1;
	a2 = (1.0 - alpha / a) / a0;
}

// Rapport bande / reste d'un bruit rose : intégrale de |H|² × 1/f sur 20 Hz – 20 kHz (ou Nyquist), en pas de ln f.
static double pink_ratio_for(const Biquad &f, double sr)
{
	const double lo = std::log(20.0), hi = std::log(std::min(20000.0, 0.5 * sr));
	const int n = 4000;
	double band = 0;
	for (int i = 0; i < n; ++i) {
		const double w = 2.0 * kPi * std::exp(lo + (hi - lo) * (i + 0.5) / n) / sr;
		const std::complex<double> z1 = std::polar(1.0, -w), z2 = z1 * z1;
		const std::complex<double> h = (f.b0 + f.b1 * z1 + f.b2 * z2) / (1.0 + f.a1 * z1 + f.a2 * z2);
		band += std::norm(h);
	}
	band /= n; // part de l'énergie totale
	return 10.0 * std::log10(band / (1.0 - band));
}

Processor::Processor(double sample_rate, int channels, const Settings &s)
	: sr_(sample_rate), channels_(channels), s_(s)
{
	rebuild();
}

void Processor::set_settings(const Settings &s)
{
	const bool structural = s.lookahead_ms != s_.lookahead_ms || s.high_freqs != s_.high_freqs ||
				s.high_q != s_.high_q || s.high_window_ms != s_.high_window_ms ||
				s.fast_window_ms != s_.fast_window_ms ||
				s.reference_window_s != s_.reference_window_s;
	s_ = s;
	if (structural)
		rebuild();
}

void Processor::rebuild()
{
	hop_ = std::max<size_t>(1, size_t(std::lround(sr_ * 0.001)));
	hop_s_ = double(hop_) / sr_;
	lookahead_hops_ = at_least(int(std::lround(s_.lookahead_ms / 1000.0 / hop_s_)), 2);
	fast_hops_ = at_least(int(std::lround(s_.fast_window_ms / 1000.0 / hop_s_)), 1);
	ref_every_hops_ = at_least(int(std::lround(0.1 / hop_s_)), 1);

	k_ring_.assign(size_t(at_least(int(std::lround(0.4 / hop_s_)), fast_hops_)), 0.0);
	const size_t hb = size_t(at_least(int(std::lround(s_.high_window_ms / 1000.0 / hop_s_)), 1));
	total_ring_.assign(hb, 0.0);
	band_ring_.assign(hb, std::array<double, kHighBands>{});
	ref_ring_.assign(size_t(at_least(int(std::lround(s_.reference_window_s / 0.1)), 1)), -1);

	target_ring_.assign(size_t(lookahead_hops_ + 1), 0.0);
	min_ring_.assign(size_t(lookahead_hops_ - 1), 0.0);
	snap_ring_.assign(size_t(lookahead_hops_ + 1), HopReport{});

	kw_.assign(size_t(channels_), KWeighting{});
	bp_.assign(size_t(channels_), std::array<Biquad, kHighBands>{});
	eq_.assign(size_t(channels_), std::array<Biquad, kHighBands>{});
	for (int c = 0; c < channels_; ++c) {
		kw_[size_t(c)].init(sr_);
		for (int b = 0; b < kHighBands; ++b) {
			const double f = s_.high_freqs[size_t(b)];
			if (f < 0.45 * sr_)
				bp_[size_t(c)][size_t(b)].set_bandpass(sr_, f, s_.high_q);
			else
				bp_[size_t(c)][size_t(b)] = Biquad{0, 0, 0, 0, 0}; // bande hors d'atteinte : muette
		}
	}
	delay_.assign(size_t(channels_), std::vector<float>(latency_frames(), 0.0f));
	// sons purs : 4096 échantillons (85 ms à 48 kHz, cases de 11,7 Hz), spectre toutes les 50 ms
	tone_ring_.assign(4096, 0.0f);
	tone_fft_.assign(tone_ring_.size(), {});
	tone_window_.resize(tone_ring_.size());
	for (size_t i = 0; i < tone_window_.size(); ++i)
		tone_window_[i] = 0.5 - 0.5 * std::cos(2.0 * kPi * double(i) / double(tone_window_.size() - 1));
	tone_every_hops_ = at_least(int(std::lround(0.05 / hop_s_)), 1);
	tone_eq_.assign(size_t(channels_), Biquad{});
	ear_bp_.assign(size_t(channels_), Biquad{});
	{
		const double f0 = std::sqrt(s_.ear_low_hz * s_.ear_high_hz);
		for (auto &f : ear_bp_)
			if (f0 < 0.45 * sr_)
				f.set_bandpass(sr_, f0, f0 / std::max(s_.ear_high_hz - s_.ear_low_hz, 1.0));
			else
				f = Biquad{0, 0, 0, 0, 0};
	}
	ear_eq_.assign(size_t(channels_), Biquad{});
	ear_ring_.assign(hb, 0.0);
	for (int b = 0; b < kHighBands; ++b)
		pink_ratio_db_[size_t(b)] = s_.high_freqs[size_t(b)] < 0.45 * sr_ ? pink_ratio_for(bp_[0][size_t(b)], sr_) : 0.0;
	reset();
}

void Processor::reset(bool keep_reference)
{
	for (auto &k : kw_) {
		k.shelf.clear();
		k.highpass.clear();
	}
	for (auto &a : bp_)
		for (auto &f : a)
			f.clear();
	for (auto &a : eq_)
		for (auto &f : a)
			f = Biquad{};
	for (auto &d : delay_)
		std::fill(d.begin(), d.end(), 0.0f);
	std::fill(k_ring_.begin(), k_ring_.end(), 0.0);
	std::fill(total_ring_.begin(), total_ring_.end(), 0.0);
	std::fill(band_ring_.begin(), band_ring_.end(), std::array<double, kHighBands>{});
	std::fill(target_ring_.begin(), target_ring_.end(), 0.0);
	std::fill(min_ring_.begin(), min_ring_.end(), 0.0);
	std::fill(snap_ring_.begin(), snap_ring_.end(), HopReport{});
	if (!keep_reference) {
		std::fill(ref_ring_.begin(), ref_ring_.end(), -1);
		hist_.fill(0);
		hist_count_ = 0;
		ref_pos_ = 0;
		ref_cached_ = s_.initial_reference_lufs;
		ref_trusted_ = false;
		sound_s_ = 0;
	}
	k_pos_ = hb_pos_ = t_pos_ = m_pos_ = snap_pos_ = delay_pos_ = 0;
	hop_pos_ = 0;
	hop_index_ = 0;
	ref_counter_ = 0;
	hop_k_ = hop_total_ = 0;
	hop_band_.fill(0);
	allowed_db_ = -200.0;
	hold_left_s_ = 0;
	peak_db_ = -200.0;
	ceiling_smooth_db_ = 0;
	std::fill(tone_ring_.begin(), tone_ring_.end(), 0.0f);
	tone_pos_ = 0;
	tone_counter_ = 0;
	tone_miss_ = 0;
	tone_hz_ = tone_held_s_ = 0;
	tone_dominance_db_ = -200;
	tone_target_db_ = tone_cut_db_ = tone_notch_hz_ = tone_coef_cut_db_ = 0;
	for (auto &f : tone_eq_)
		f = Biquad{};
	since_limited_s_ = since_hit_s_ = 1e9;
	limiting_ = false;
	hit_count_ = 0;
	hits_background_db_ = -200.0;
	for (auto &f : ear_bp_)
		f.clear();
	for (auto &f : ear_eq_)
		f = Biquad{};
	std::fill(ear_ring_.begin(), ear_ring_.end(), 0.0);
	hop_ear_ = ear_cut_db_ = ear_coef_cut_db_ = 0;
	if (!keep_reference) {
		ear_usual_db_ = s_.ear_usual_share_db;
		ear_sound_s_ = 0;
	}
	band_cut_.fill(0);
	band_coef_cut_.fill(0);
	gain_prev_db_ = gain_cur_db_ = 0;
	gain_from_ = gain_to_ = 1;
	last_ = HopReport{};
}

void Processor::process(float *const *ch, size_t frames)
{
	const size_t dlen = latency_frames();
	for (size_t i = 0; i < frames; ++i) {
		const double frac = double(hop_pos_ + 1) / double(hop_);
		const double g = gain_from_ + (gain_to_ - gain_from_) * frac;
		double mono = 0;
		for (int c = 0; c < channels_; ++c) {
			const size_t cc = size_t(c);
			const double x = ch[c][i];
			mono += x;
			const double z = kw_[cc].run(x);
			hop_k_ += z * z;
			hop_total_ += x * x;
			for (int b = 0; b < kHighBands; ++b) {
				const double y = bp_[cc][size_t(b)].run(x);
				hop_band_[size_t(b)] += y * y;
			}
			if (s_.ear_enabled) {
				const double e = ear_bp_[cc].run(x);
				hop_ear_ += e * e;
			}
			float &d = delay_[cc][delay_pos_];
			double y = d;
			d = float(x);
			for (int b = 0; b < kHighBands; ++b)
				y = eq_[cc][size_t(b)].run(y);
			y = tone_eq_[cc].run(y);
			y = ear_eq_[cc].run(y);
			ch[c][i] = float(y * g);
		}
		if (s_.tone_enabled) {
			tone_ring_[tone_pos_] = float(mono / channels_);
			if (++tone_pos_ == tone_ring_.size())
				tone_pos_ = 0;
		}
		if (++delay_pos_ == dlen)
			delay_pos_ = 0;
		if (++hop_pos_ == hop_) {
			hop_pos_ = 0;
			control_update();
		}
	}
}

double Processor::reference() const
{
	// une seconde de mesures suffit pour une première idée ; avant, la valeur initiale
	if (hist_count_ < 10)
		return s_.initial_reference_lufs;
	const int half = (hist_count_ + 1) / 2;
	int acc = 0;
	for (int b = 0; b < kHistBins; ++b) {
		acc += hist_[size_t(b)];
		if (acc >= half)
			return kHistMin + (b + 0.5) * kHistStep;
	}
	return s_.initial_reference_lufs;
}

void Processor::update_reference()
{
	const double m = energy_to_lufs([&] {
		double sum = 0;
		for (double e : k_ring_)
			sum += e;
		return sum / (double(k_ring_.size()) * double(hop_));
	}());
	int &slot = ref_ring_[ref_pos_];
	if (slot >= 0) {
		--hist_[size_t(slot)];
		--hist_count_;
	}
	slot = -1;
	if (m > s_.reference_gate_lufs) {
		slot = std::clamp(int((m - kHistMin) / kHistStep), 0, kHistBins - 1);
		++hist_[size_t(slot)];
		++hist_count_;
		sound_s_ += 0.1;
	}
	ref_pos_ = (ref_pos_ + 1) % ref_ring_.size();
	ref_cached_ = reference();
	if (s_.reference_climb_lu_per_min > 0) {
		const double climb = std::max(0.0, sound_s_ - s_.reference_warmup_s) / 60.0 * s_.reference_climb_lu_per_min;
		ref_cached_ = std::min(ref_cached_, s_.initial_reference_lufs + climb);
	}
	ref_trusted_ = double(hist_count_) * 0.1 >= s_.reference_warmup_s;
}

// Sons purs : le pic le plus fort entre tone_min_hz et tone_max_hz, sa domination sur tout le reste du spectre
// (100 Hz – 16 kHz), et sa durée. Une note est suivie tant qu'elle domine et reste à moins de 3 % de sa
// fréquence (le vibrato passe) ; jusqu'à 250 ms de mesures manquées (souffle, articulation) ne l'interrompent pas.
void Processor::tone_update(double momentary)
{
	const size_t n = tone_ring_.size();
	for (size_t i = 0; i < n; ++i)
		tone_fft_[i] = {tone_window_[i] * double(tone_ring_[(tone_pos_ + i) % n]), 0.0};
	fft(tone_fft_);
	const double bin = sr_ / double(n);
	const auto power = [&](size_t k) { return std::norm(tone_fft_[k]); };
	const size_t lo = std::max<size_t>(3, size_t(std::ceil(s_.tone_min_hz / bin)));
	const size_t hi = std::min(n / 2 - 3, size_t(std::min(s_.tone_max_hz, 0.45 * sr_) / bin));
	const size_t t_lo = std::max<size_t>(1, size_t(100.0 / bin));
	const size_t t_hi = std::min(n / 2 - 1, size_t(std::min(16000.0, 0.45 * sr_) / bin));
	double total = 0;
	for (size_t k = t_lo; k <= t_hi; ++k)
		total += power(k);
	size_t peak = lo;
	for (size_t k = lo; k <= hi; ++k)
		if (power(k) > power(peak))
			peak = k;
	double e = 0;
	for (size_t k = peak - 2; k <= peak + 2; ++k)
		e += power(k);
	const double rest = std::max(total - e, 1e-30);
	const bool audible = momentary > s_.reference_gate_lufs && e > 1e-20;
	tone_dominance_db_ = audible ? 10.0 * std::log10(e / rest) : -200.0;

	// fréquence affinée par interpolation parabolique sur le logarithme de la puissance
	const double l = std::log(power(peak - 1) + 1e-30), c = std::log(power(peak) + 1e-30),
		     r = std::log(power(peak + 1) + 1e-30);
	const double den = l - 2.0 * c + r;
	const double f = (double(peak) + (den != 0 ? 0.5 * (l - r) / den : 0.0)) * bin;

	const double step = double(tone_every_hops_) * hop_s_;
	// hystérésis : une note commence au-dessus du seuil, et continue tant qu'elle reste à moins de 4 dB dessous
	// (flûte tenue 2,7 s : la domination fléchit brièvement à 5-9 dB pendant une articulation)
	const bool same = tone_hz_ > 0 && std::fabs(f / tone_hz_ - 1.0) < 0.03;
	if (same && tone_dominance_db_ > s_.tone_dominance_db - 4.0) {
		tone_miss_ = 0;
		tone_held_s_ += step;
		tone_hz_ += 0.2 * (f - tone_hz_);
	} else if (tone_dominance_db_ > s_.tone_dominance_db) {
		tone_miss_ = 0;
		tone_hz_ = f;
		tone_held_s_ = step;
	} else if (tone_held_s_ > 0 && ++tone_miss_ <= 5) {
		// mesure manquée : la note est gardée, sans compter ce temps
	} else {
		tone_hz_ = tone_held_s_ = 0;
		tone_miss_ = 0;
	}
	const double over = tone_held_s_ - s_.tone_delay_s;
	tone_target_db_ = over > 0 ? -std::min(s_.tone_max_cut_db, s_.tone_max_cut_db * over / std::max(s_.tone_ramp_s, 0.05)) : 0.0;
}

void Processor::control_update()
{
	const double dt = hop_s_;
	const double hop_n = double(hop_);

	// Niveaux de l'entrée
	k_ring_[k_pos_] = hop_k_;
	k_pos_ = (k_pos_ + 1) % k_ring_.size();
	total_ring_[hb_pos_] = hop_total_;
	band_ring_[hb_pos_] = hop_band_;
	ear_ring_[hb_pos_] = hop_ear_;
	hop_ear_ = 0;
	hb_pos_ = (hb_pos_ + 1) % total_ring_.size();
	hop_k_ = hop_total_ = 0;
	hop_band_.fill(0);

	double k_sum = 0;
	for (double e : k_ring_)
		k_sum += e;
	const double momentary = energy_to_lufs(k_sum / (double(k_ring_.size()) * hop_n));
	double fast_sum = 0;
	for (int j = 1; j <= fast_hops_; ++j)
		fast_sum += k_ring_[(k_pos_ + k_ring_.size() - size_t(j)) % k_ring_.size()];
	const double fast = energy_to_lufs(fast_sum / (double(fast_hops_) * hop_n));

	if (++ref_counter_ >= ref_every_hops_) {
		ref_counter_ = 0;
		update_reference();
	}
	const double ref = ref_cached_;
	// Référence des juges de niveau (plafond, aigus) : avant qu'elle soit fiable, ils ne jugent que si le profil
	// le demande, et alors d'après la plus basse des deux valeurs : la référence partielle peut venir d'un début fort.
	const bool judge = ref_trusted_ || s_.protect_while_learning;
	const double judge_ref = ref_trusted_ ? ref : std::min(ref, s_.initial_reference_lufs);

	// 1. Montées : le niveau permis ne monte qu'à rise_db_per_s, garde le maximum atteint, puis redescend.
	if (fast > allowed_db_) {
		allowed_db_ = std::min(fast, allowed_db_ + s_.rise_db_per_s * dt);
		hold_left_s_ = s_.rise_hold_s;
		peak_db_ = allowed_db_;
	} else if (s_.hits_enabled && since_limited_s_ < 0.5 && fast < allowed_db_ - s_.hits_drop_db) {
		// coups répétés : le son retombe peu après un saut limité ; le niveau permis rejoint vite le fond, pour
		// que le coup suivant soit jugé comme le premier (sans quoi le limiteur s'habitue)
		hold_left_s_ = 0;
		allowed_db_ = std::max(fast + s_.hits_margin_db, allowed_db_ - s_.hits_fall_db_per_s * dt);
	} else if (s_.rise_drop_db > 0 && fast < allowed_db_ - s_.rise_drop_db &&
		   (s_.rise_drop_depth_db <= 0 || allowed_db_ > peak_db_ - s_.rise_drop_depth_db)) {
		// le son est retombé nettement (fin de phrase, silence) : le niveau atteint est vite oublié, jusqu'à
		// rise_drop_depth_db sous le dernier sommet (0 : sans limite) ; la reprise suivante est adoucie même si
		// elle revient au même niveau. Une fois la limite atteinte, maintien et redescente habituels.
		hold_left_s_ = 0;
		double next = std::max(fast + s_.rise_drop_db, allowed_db_ - s_.rise_drop_fall_db_per_s * dt);
		if (s_.rise_drop_depth_db > 0) {
			next = std::max(next, peak_db_ - s_.rise_drop_depth_db);
			if (next <= peak_db_ - s_.rise_drop_depth_db)
				hold_left_s_ = s_.rise_hold_s; // limite atteinte : on la tient, puis redescente habituelle
		}
		allowed_db_ = next;
	} else if (hold_left_s_ > 0) {
		hold_left_s_ -= dt;
	} else {
		allowed_db_ = std::max(fast, allowed_db_ - s_.rise_fall_db_per_s * dt);
	}
	allowed_db_ = std::max(allowed_db_, ref + s_.rise_floor_lu);
	double rise = s_.rise_enabled ? std::min(0.0, allowed_db_ + s_.rise_tolerance_db - fast) : 0.0;
	// début d'un coup (le limiteur se met à réduire) : série si le précédent est récent, sensibilisation
	since_limited_s_ += dt;
	since_hit_s_ += dt;
	hits_background_db_ = std::min(fast, hits_background_db_ + s_.hits_background_rise_db_per_s * dt);
	const bool limiting = rise < -s_.hits_arm_cut_db && fast > hits_background_db_ + s_.hits_arm_db;
	if (limiting && !limiting_ && since_hit_s_ > 0.15) { // un coup ne se compte qu'une fois
		hit_count_ = since_hit_s_ < s_.hits_series_s ? hit_count_ + 1 : 0;
		since_hit_s_ = 0;
	}
	limiting_ = limiting;
	if (limiting)
		since_limited_s_ = 0;
	double hits_extra = 0;
	if (s_.hits_enabled && s_.hits_sensitize_db > 0 && rise < -0.5)
		hits_extra = -std::min(s_.hits_sensitize_max_db, s_.hits_sensitize_db * double(hit_count_));
	rise += hits_extra;

	// 2. Plafond relatif, avec un taux ; descente immédiate, retour lent. Inactif tant que le niveau habituel
	//    n'est pas connu (sinon il jugerait « trop fort » d'après une valeur arbitraire), sauf protect_while_learning.
	const double excess = momentary - (judge_ref + s_.ceiling_lu);
	const double ceil_target = judge && excess > 0 ? -excess * (1.0 - 1.0 / s_.ceiling_ratio) : 0.0;
	ceiling_smooth_db_ = std::min(ceil_target, ceiling_smooth_db_ + s_.ceiling_release_db_per_s * dt);
	const double ceiling = s_.ceiling_enabled ? ceiling_smooth_db_ : 0.0;

	// 3. Aigus : rapport bande / reste du spectre, comparé à celui d'un bruit rose.
	double total = 0;
	std::array<double, kHighBands> band{};
	for (size_t j = 0; j < total_ring_.size(); ++j) {
		total += total_ring_[j];
		for (int b = 0; b < kHighBands; ++b)
			band[size_t(b)] += band_ring_[j][size_t(b)];
	}
	const double n_hb = double(total_ring_.size()) * hop_n;
	const double a_att = 1.0 - std::exp(-dt / (s_.high_attack_ms / 1000.0));
	const double a_rel = 1.0 - std::exp(-dt / (s_.high_release_ms / 1000.0));
	std::array<double, kHighBands> band_excess{};
	for (int b = 0; b < kHighBands; ++b) {
		const size_t bb = size_t(b);
		const double rest = std::max(total - band[bb], 1e-20);
		const double rel = band[bb] > 1e-20 ? 10.0 * std::log10(band[bb] / rest) : -200.0;
		const double band_lufs = energy_to_lufs(band[bb] / n_hb);
		const double salience = band_lufs > ref + s_.high_gate_lu ? rel - (pink_ratio_db_[bb] + s_.high_margin_db) : -200.0;
		const double level = judge ? band_lufs - (judge_ref + s_.high_level_lu) : -200.0;
		band_excess[bb] = std::max(salience, level);
		double target = 0;
		if (s_.highs_enabled && band_excess[bb] > 0)
			target = -std::min(s_.high_max_cut_db, band_excess[bb] * (1.0 - 1.0 / s_.high_ratio));
		band_cut_[bb] += (target - band_cut_[bb]) * (target < band_cut_[bb] ? a_att : a_rel);
		if (band_cut_[bb] > -0.01)
			band_cut_[bb] = 0;
	}

	// 3 bis. Zone sensible de l'oreille : part de 2-5 kHz comparée à sa part habituelle dans ce stream.
	double ear_band = 0;
	for (double e : ear_ring_)
		ear_band += e;
	const double ear_share = ear_band > 1e-20 && total > 1e-20 ? 10.0 * std::log10(ear_band / total) : -200.0;
	double ear_target = 0;
	if (s_.ear_enabled && ear_share > -100.0 && momentary > s_.reference_gate_lufs) {
		const double ear_lufs = energy_to_lufs(ear_band / n_hb);
		const double ear_excess = ear_share - (ear_usual_db_ + s_.ear_margin_db);
		if (ear_excess > 0 && ear_lufs > ref + s_.ear_gate_lu)
			ear_target = -std::min(s_.ear_max_cut_db, ear_excess * s_.ear_slope);
		// Part habituelle : médiane glissante (un pas fixe vers la valeur du moment, vers le haut ou le bas), sur le son
		// proche du niveau habituel. Une moyenne en dB était tirée vers le bas par les passages calmes, où la zone ne
		// pèse rien : sur une capture, la part la dépassait de 5 dB la moitié du temps. Vite pendant les 10 premières
		// secondes de son, puis lentement (ear_learn_s) : un cri de quelques secondes ne devient pas la norme.
		if (momentary > ref - 10.0) {
			ear_sound_s_ += dt;
			const double rate = ear_sound_s_ < 10.0 ? 3.0 : 30.0 / std::max(s_.ear_learn_s, 1.0); // dB/s
			ear_usual_db_ += (ear_share > ear_usual_db_ ? rate : -rate) * dt;
		}
	}
	ear_cut_db_ += (ear_target - ear_cut_db_) * (ear_target < ear_cut_db_ ? a_att : a_rel);
	if (ear_cut_db_ > -0.01)
		ear_cut_db_ = 0;
	if (std::fabs(ear_cut_db_ - ear_coef_cut_db_) > 0.05 || (ear_cut_db_ == 0 && ear_coef_cut_db_ != 0)) {
		ear_coef_cut_db_ = ear_cut_db_;
		const double f0 = std::sqrt(s_.ear_low_hz * s_.ear_high_hz);
		if (f0 < 0.45 * sr_)
			for (auto &f : ear_eq_) {
				const double z1 = f.z1, z2 = f.z2;
				f.set_peaking(sr_, f0, f0 / std::max(s_.ear_high_hz - s_.ear_low_hz, 1.0), ear_cut_db_);
				f.z1 = z1;
				f.z2 = z2;
			}
	}

	// 4. Sons purs continus : spectre toutes les 50 ms, puis creux lissé au pas. La fréquence du creux ne change
	//    que lorsqu'il est revenu à zéro : pas de saut de filtre pendant qu'il agit.
	if (s_.tone_enabled) {
		if (++tone_counter_ >= tone_every_hops_) {
			tone_counter_ = 0;
			tone_update(momentary);
		}
	} else {
		tone_hz_ = tone_held_s_ = 0;
		tone_target_db_ = 0;
		tone_dominance_db_ = -200;
	}
	if (tone_target_db_ < tone_cut_db_)
		tone_cut_db_ = std::max(tone_target_db_, tone_cut_db_ - s_.tone_max_cut_db / std::max(s_.tone_ramp_s, 0.05) * dt);
	else
		tone_cut_db_ = std::min(tone_target_db_, tone_cut_db_ + s_.tone_release_db_per_s * dt);
	if (tone_target_db_ == 0 && tone_cut_db_ > -0.01) { // fin du relâchement seulement
		tone_cut_db_ = 0;
		if (tone_hz_ > 0)
			tone_notch_hz_ = tone_hz_;
	}
	if (tone_notch_hz_ > 0 && tone_notch_hz_ < 0.45 * sr_ &&
	    (std::fabs(tone_cut_db_ - tone_coef_cut_db_) > 0.05 || (tone_cut_db_ == 0 && tone_coef_cut_db_ != 0))) {
		tone_coef_cut_db_ = tone_cut_db_;
		for (auto &f : tone_eq_) {
			const double z1 = f.z1, z2 = f.z2;
			f.set_peaking(sr_, tone_notch_hz_, s_.tone_q, tone_cut_db_);
			f.z1 = z1;
			f.z2 = z2;
		}
	}

	// Rapport du son qui vient de sortir (entrée d'il y a lookahead_hops_ pas), avec les gains appliqués.
	HopReport snap;
	snap.time_s = double(hop_index_) * dt;
	snap.momentary_lufs = momentary;
	snap.fast_lufs = fast;
	snap.reference_lufs = ref;
	snap.rise_db = rise;
	snap.ceiling_db = ceiling;
	snap.band_excess_db = band_excess;
	snap.tone_hz = tone_held_s_ > 0 ? tone_hz_ : 0;
	snap.tone_dominance_db = tone_dominance_db_;
	snap.hits_extra_db = hits_extra;
	snap.ear_share_db = ear_share;
	snap.ear_usual_db = ear_usual_db_;
	snap_ring_[snap_pos_] = snap;
	snap_pos_ = (snap_pos_ + 1) % snap_ring_.size();
	if (hop_index_ >= lookahead_hops_) {
		last_ = snap_ring_[snap_pos_]; // le plus ancien : écrit il y a lookahead_hops_ pas
		last_.gain_db = gain_cur_db_;
		last_.band_cut_db = band_coef_cut_;
		last_.tone_cut_db = tone_coef_cut_db_;
		last_.ear_cut_db = ear_coef_cut_db_;
		if (observer_)
			observer_(last_);
	}

	// Gains pour le pas suivant. EQ : prêt bien avant que le son analysé sorte.
	for (int b = 0; b < kHighBands; ++b) {
		const size_t bb = size_t(b);
		const bool changed = std::fabs(band_cut_[bb] - band_coef_cut_[bb]) > 0.05 ||
				     (band_cut_[bb] == 0 && band_coef_cut_[bb] != 0);
		if (changed && s_.high_freqs[bb] < 0.45 * sr_) {
			band_coef_cut_[bb] = band_cut_[bb];
			for (auto &eq : eq_) {
				Biquad &f = eq[bb];
				const double z1 = f.z1, z2 = f.z2;
				f.set_peaking(sr_, s_.high_freqs[bb], s_.high_q, band_cut_[bb]);
				f.z1 = z1;
				f.z2 = z2;
			}
		}
	}

	// Large bande : minimum glissant sur lookahead + 1 pas, puis moyenne sur lookahead − 1 pas.
	target_ring_[t_pos_] = std::min(rise, ceiling);
	t_pos_ = (t_pos_ + 1) % target_ring_.size();
	const double m = *std::min_element(target_ring_.begin(), target_ring_.end());
	min_ring_[m_pos_] = m;
	m_pos_ = (m_pos_ + 1) % min_ring_.size();
	double s = 0;
	for (double v : min_ring_)
		s += v;
	s /= double(min_ring_.size());
	gain_prev_db_ = gain_cur_db_;
	gain_cur_db_ = s;
	gain_from_ = db_to_lin(gain_prev_db_);
	gain_to_ = db_to_lin(gain_cur_db_);

	++hop_index_;
}

} // namespace sound_guard
