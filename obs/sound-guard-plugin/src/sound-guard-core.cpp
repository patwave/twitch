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
	}
	k_pos_ = hb_pos_ = t_pos_ = m_pos_ = snap_pos_ = delay_pos_ = 0;
	hop_pos_ = 0;
	hop_index_ = 0;
	ref_counter_ = 0;
	hop_k_ = hop_total_ = 0;
	hop_band_.fill(0);
	allowed_db_ = -200.0;
	hold_left_s_ = 0;
	ceiling_smooth_db_ = 0;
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
		for (int c = 0; c < channels_; ++c) {
			const size_t cc = size_t(c);
			const double x = ch[c][i];
			const double z = kw_[cc].run(x);
			hop_k_ += z * z;
			hop_total_ += x * x;
			for (int b = 0; b < kHighBands; ++b) {
				const double y = bp_[cc][size_t(b)].run(x);
				hop_band_[size_t(b)] += y * y;
			}
			float &d = delay_[cc][delay_pos_];
			double y = d;
			d = float(x);
			for (int b = 0; b < kHighBands; ++b)
				y = eq_[cc][size_t(b)].run(y);
			ch[c][i] = float(y * g);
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
	}
	ref_pos_ = (ref_pos_ + 1) % ref_ring_.size();
	ref_cached_ = reference();
	ref_trusted_ = double(hist_count_) * 0.1 >= s_.reference_warmup_s;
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

	// 1. Montées : le niveau permis ne monte qu'à rise_db_per_s, garde le maximum atteint, puis redescend.
	if (fast > allowed_db_) {
		allowed_db_ = std::min(fast, allowed_db_ + s_.rise_db_per_s * dt);
		hold_left_s_ = s_.rise_hold_s;
	} else if (hold_left_s_ > 0) {
		hold_left_s_ -= dt;
	} else {
		allowed_db_ = std::max(fast, allowed_db_ - s_.rise_fall_db_per_s * dt);
	}
	allowed_db_ = std::max(allowed_db_, ref + s_.rise_floor_lu);
	const double rise = s_.rise_enabled ? std::min(0.0, allowed_db_ + s_.rise_tolerance_db - fast) : 0.0;

	// 2. Plafond relatif, avec un taux ; descente immédiate, retour lent. Inactif tant que le niveau habituel
	//    n'est pas connu : sinon il jugerait « trop fort » d'après une valeur arbitraire.
	const double excess = momentary - (ref + s_.ceiling_lu);
	const double ceil_target = ref_trusted_ && excess > 0 ? -excess * (1.0 - 1.0 / s_.ceiling_ratio) : 0.0;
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
		const double level = ref_trusted_ ? band_lufs - (ref + s_.high_level_lu) : -200.0;
		band_excess[bb] = std::max(salience, level);
		double target = 0;
		if (s_.highs_enabled && band_excess[bb] > 0)
			target = -std::min(s_.high_max_cut_db, band_excess[bb] * (1.0 - 1.0 / s_.high_ratio));
		band_cut_[bb] += (target - band_cut_[bb]) * (target < band_cut_[bb] ? a_att : a_rel);
		if (band_cut_[bb] > -0.01)
			band_cut_[bb] = 0;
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
	snap_ring_[snap_pos_] = snap;
	snap_pos_ = (snap_pos_ + 1) % snap_ring_.size();
	if (hop_index_ >= lookahead_hops_) {
		last_ = snap_ring_[snap_pos_]; // le plus ancien : écrit il y a lookahead_hops_ pas
		last_.gain_db = gain_cur_db_;
		last_.band_cut_db = band_coef_cut_;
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
