#include "wav-io.hpp"

#include <cstring>

namespace {

// Positions sur 64 bits : un set d'une heure dépasse 2 Gio en flottant.
int seek64(FILE *f, uint64_t off, int whence)
{
#ifdef _WIN32
	return _fseeki64(f, int64_t(off), whence);
#else
	return fseeko(f, off_t(off), whence);
#endif
}

uint64_t tell64(FILE *f)
{
#ifdef _WIN32
	return uint64_t(_ftelli64(f));
#else
	return uint64_t(ftello(f));
#endif
}

uint32_t le32(const uint8_t *p)
{
	return uint32_t(p[0]) | uint32_t(p[1]) << 8 | uint32_t(p[2]) << 16 | uint32_t(p[3]) << 24;
}

uint16_t le16(const uint8_t *p)
{
	return uint16_t(p[0] | p[1] << 8);
}

void put32(FILE *f, uint32_t v)
{
	const uint8_t b[4] = {uint8_t(v), uint8_t(v >> 8), uint8_t(v >> 16), uint8_t(v >> 24)};
	fwrite(b, 1, 4, f);
}

void put16(FILE *f, uint16_t v)
{
	const uint8_t b[2] = {uint8_t(v), uint8_t(v >> 8)};
	fwrite(b, 1, 2, f);
}

} // namespace

WavReader::~WavReader()
{
	if (f_)
		fclose(f_);
}

bool WavReader::open(const std::string &path, std::string &error)
{
	f_ = fopen(path.c_str(), "rb");
	if (!f_) {
		error = "cannot open " + path;
		return false;
	}
	uint8_t h[12];
	if (fread(h, 1, 12, f_) != 12 || memcmp(h, "RIFF", 4) != 0 || memcmp(h + 8, "WAVE", 4) != 0) {
		error = "not a RIFF/WAVE file";
		return false;
	}
	bool have_fmt = false;
	for (;;) {
		uint8_t ch[8];
		if (fread(ch, 1, 8, f_) != 8) {
			error = "no data chunk";
			return false;
		}
		const uint32_t size = le32(ch + 4);
		if (memcmp(ch, "fmt ", 4) == 0) {
			std::vector<uint8_t> fmt(size);
			if (size < 16 || fread(fmt.data(), 1, size, f_) != size) {
				error = "bad fmt chunk";
				return false;
			}
			format_ = le16(&fmt[0]);
			channels_ = le16(&fmt[2]);
			sample_rate_ = le32(&fmt[4]);
			bits_ = le16(&fmt[14]);
			if (format_ == 0xFFFE && size >= 26)
				format_ = le16(&fmt[24]); // sous-format : deux premiers octets du GUID
			if (size & 1)
				fseek(f_, 1, SEEK_CUR);
			have_fmt = true;
		} else if (memcmp(ch, "data", 4) == 0) {
			if (!have_fmt) {
				error = "data before fmt";
				return false;
			}
			data_offset_ = tell64(f_);
			const uint64_t bytes = size == 0xFFFFFFFF ? 0 : size;
			frames_ = bytes / (uint64_t(channels_) * uint64_t(bits_ / 8));
			break;
		} else {
			seek64(f_, uint64_t(size) + (size & 1), SEEK_CUR);
		}
	}
	const bool ok = (format_ == 1 && (bits_ == 16 || bits_ == 24 || bits_ == 32)) ||
			(format_ == 3 && (bits_ == 32 || bits_ == 64));
	if (!ok || channels_ < 1) {
		error = "unsupported format (" + std::to_string(format_) + ", " + std::to_string(bits_) + " bits)";
		return false;
	}
	pos_ = 0;
	return true;
}

bool WavReader::seek(uint64_t frame)
{
	if (frame > frames_)
		frame = frames_;
	pos_ = frame;
	return seek64(f_, data_offset_ + frame * uint64_t(channels_) * uint64_t(bits_ / 8), SEEK_SET) == 0;
}

size_t WavReader::read(std::vector<std::vector<float>> &out, size_t n)
{
	if (pos_ + n > frames_)
		n = size_t(frames_ - pos_);
	const size_t bps = size_t(bits_ / 8);
	const size_t frame_bytes = bps * size_t(channels_);
	buf_.resize(n * frame_bytes);
	n = fread(buf_.data(), frame_bytes, n, f_);
	pos_ += n;
	out.resize(size_t(channels_));
	for (auto &c : out)
		c.resize(n);
	for (size_t i = 0; i < n; ++i) {
		for (int c = 0; c < channels_; ++c) {
			const uint8_t *p = &buf_[i * frame_bytes + size_t(c) * bps];
			float v = 0;
			if (format_ == 1) {
				if (bits_ == 16)
					v = float(int16_t(le16(p))) / 32768.0f;
				else if (bits_ == 24)
					v = float(int32_t(uint32_t(p[0]) << 8 | uint32_t(p[1]) << 16 | uint32_t(p[2]) << 24) >> 8) /
					    8388608.0f;
				else
					v = float(double(int32_t(le32(p))) / 2147483648.0);
			} else if (bits_ == 32) {
				uint32_t u = le32(p);
				memcpy(&v, &u, 4);
			} else {
				uint64_t u = uint64_t(le32(p)) | uint64_t(le32(p + 4)) << 32;
				double d;
				memcpy(&d, &u, 8);
				v = float(d);
			}
			out[size_t(c)][i] = v;
		}
	}
	return n;
}

WavWriter::~WavWriter()
{
	close();
}

bool WavWriter::open(const std::string &path, int channels, double sample_rate, std::string &error)
{
	f_ = fopen(path.c_str(), "wb");
	if (!f_) {
		error = "cannot write " + path;
		return false;
	}
	channels_ = channels;
	frames_ = 0;
	const uint32_t sr = uint32_t(sample_rate + 0.5);
	fwrite("RIFF", 1, 4, f_);
	put32(f_, 0);
	fwrite("WAVE", 1, 4, f_);
	fwrite("fmt ", 1, 4, f_);
	put32(f_, 16);
	put16(f_, 3); // flottant IEEE
	put16(f_, uint16_t(channels));
	put32(f_, sr);
	put32(f_, sr * uint32_t(channels) * 4);
	put16(f_, uint16_t(channels * 4));
	put16(f_, 32);
	fwrite("fact", 1, 4, f_);
	put32(f_, 4);
	put32(f_, 0);
	fwrite("data", 1, 4, f_);
	put32(f_, 0);
	return true;
}

void WavWriter::write(const std::vector<std::vector<float>> &in, size_t offset, size_t n)
{
	buf_.resize(n * size_t(channels_));
	for (size_t i = 0; i < n; ++i)
		for (int c = 0; c < channels_; ++c)
			buf_[i * size_t(channels_) + size_t(c)] = in[size_t(c)][offset + i];
	fwrite(buf_.data(), sizeof(float), buf_.size(), f_); // macOS, Windows, Linux x86/ARM : petit-boutiste
	frames_ += n;
}

void WavWriter::write_silence(size_t n)
{
	buf_.assign(n * size_t(channels_), 0.0f);
	fwrite(buf_.data(), sizeof(float), buf_.size(), f_);
	frames_ += n;
}

bool WavWriter::close()
{
	if (!f_)
		return true;
	const uint64_t bytes = frames_ * uint64_t(channels_) * 4;
	fseek(f_, 4, SEEK_SET);
	put32(f_, uint32_t(4 + 8 + 16 + 8 + 4 + 8 + bytes));
	fseek(f_, 12 + 8 + 16 + 8, SEEK_SET);
	put32(f_, uint32_t(frames_));
	fseek(f_, 12 + 8 + 16 + 12 + 4, SEEK_SET);
	put32(f_, uint32_t(bytes));
	const bool ok = fclose(f_) == 0;
	f_ = nullptr;
	return ok;
}
