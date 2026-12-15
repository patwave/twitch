// Signaux de synthèse pour les tests et pour le WAV de démonstration : bruit rose, sinus, nappe, frappes.
// Déterministes (générateur pseudo-aléatoire à graine fixe) : un test donne toujours le même résultat.

#pragma once

#include <cmath>
#include <cstdint>

namespace signals {

constexpr double kPi = 3.14159265358979323846;

struct Rng {
	uint64_t state = 0x9E3779B97F4A7C15ull;
	double uniform() // -1 … 1
	{
		state ^= state << 13;
		state ^= state >> 7;
		state ^= state << 17;
		return double(state >> 11) / double(1ull << 52) - 1.0;
	}
};

// Bruit rose (filtre de Paul Kellet), amplitude crête autour de 1.
struct Pink {
	Rng rng;
	double b0 = 0, b1 = 0, b2 = 0, b3 = 0, b4 = 0, b5 = 0, b6 = 0;
	explicit Pink(uint64_t seed = 1) { rng.state ^= seed * 0x2545F4914F6CDD1Dull; }
	double next()
	{
		const double w = rng.uniform();
		b0 = 0.99886 * b0 + w * 0.0555179;
		b1 = 0.99332 * b1 + w * 0.0750759;
		b2 = 0.96900 * b2 + w * 0.1538520;
		b3 = 0.86650 * b3 + w * 0.3104856;
		b4 = 0.55000 * b4 + w * 0.5329522;
		b5 = -0.7616 * b5 - w * 0.0168980;
		const double out = b0 + b1 + b2 + b3 + b4 + b5 + b6 + w * 0.5362;
		b6 = w * 0.115926;
		return out * 0.11;
	}
};

inline double db_to_lin(double db)
{
	return std::pow(10.0, db / 20.0);
}

inline double sine(double f, double t)
{
	return std::sin(2.0 * kPi * f * t);
}

// Nappe douce : trois sinus graves lentement modulés.
inline double pad(double t)
{
	return 0.4 * sine(220.0, t) * (0.8 + 0.2 * sine(0.3, t)) + 0.3 * sine(330.0, t) * (0.8 + 0.2 * sine(0.23, t)) +
	       0.2 * sine(440.0, t) * (0.8 + 0.2 * sine(0.17, t));
}

} // namespace signals
