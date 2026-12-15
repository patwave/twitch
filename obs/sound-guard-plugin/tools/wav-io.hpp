// Lecture et écriture de WAV en flux, sans dépendance. Lecture : PCM 16, 24, 32 bits, flottant 32 et 64 bits,
// WAVE_FORMAT_EXTENSIBLE compris. Écriture : flottant 32 bits.

#pragma once

#include <cstdint>
#include <cstdio>
#include <string>
#include <vector>

class WavReader {
public:
	~WavReader();
	bool open(const std::string &path, std::string &error);
	int channels() const { return channels_; }
	double sample_rate() const { return sample_rate_; }
	uint64_t frames() const { return frames_; }
	// Lit jusqu'à n trames à partir de la position courante, canaux séparés ; renvoie le nombre lu.
	size_t read(std::vector<std::vector<float>> &out, size_t n);
	bool seek(uint64_t frame);

private:
	FILE *f_ = nullptr;
	int channels_ = 0;
	double sample_rate_ = 0;
	int format_ = 0; // 1 entier, 3 flottant
	int bits_ = 0;
	uint64_t data_offset_ = 0;
	uint64_t frames_ = 0;
	uint64_t pos_ = 0;
	std::vector<uint8_t> buf_;
};

class WavWriter {
public:
	~WavWriter();
	bool open(const std::string &path, int channels, double sample_rate, std::string &error);
	// Écrit n trames de canaux séparés, à partir de l'indice offset de chaque canal.
	void write(const std::vector<std::vector<float>> &in, size_t offset, size_t n);
	void write_silence(size_t n);
	bool close();

private:
	FILE *f_ = nullptr;
	int channels_ = 0;
	uint64_t frames_ = 0;
	std::vector<float> buf_;
};
