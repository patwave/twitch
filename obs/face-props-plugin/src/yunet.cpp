#include "yunet.hpp"

// L'API est initialisée à la main (Ort::InitApi) : sous Windows, onnxruntime.dll est chargée en différé
// depuis le dossier du plugin, pour ne pas tomber sur l'ancienne version présente dans System32.
#define ORT_API_MANUAL_INIT
#include <onnxruntime_cxx_api.h>

#include <util/platform.h>

#include <algorithm>
#include <cmath>
#include <cstdio>
#include <mutex>
#include <stdexcept>

#ifdef _WIN32
#define WIN32_LEAN_AND_MEAN
#ifndef NOMINMAX
#define NOMINMAX
#endif
#include <windows.h>
#endif

namespace {

std::once_flag g_ort_once;
std::string g_ort_error;

#ifdef _WIN32
// Charge onnxruntime.dll depuis le dossier qui contient ce plugin.
bool load_ort_dll_next_to_plugin()
{
	HMODULE self = nullptr;
	if (!GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT,
				reinterpret_cast<LPCWSTR>(&load_ort_dll_next_to_plugin), &self))
		return false;
	wchar_t path[MAX_PATH];
	DWORD n = GetModuleFileNameW(self, path, MAX_PATH);
	if (n == 0 || n >= MAX_PATH)
		return false;
	std::wstring dir(path, n);
	dir = dir.substr(0, dir.find_last_of(L"\\/") + 1);
	return LoadLibraryExW((dir + L"onnxruntime.dll").c_str(), nullptr, LOAD_WITH_ALTERED_SEARCH_PATH) != nullptr;
}
#endif

void init_ort()
{
	std::call_once(g_ort_once, [] {
#ifdef _WIN32
		if (!load_ort_dll_next_to_plugin()) {
			g_ort_error = "onnxruntime.dll introuvable à côté du plugin";
			return;
		}
#endif
		const OrtApiBase *base = OrtGetApiBase();
		const OrtApi *api = base ? base->GetApi(ORT_API_VERSION) : nullptr;
		if (!api) {
			g_ort_error = "version d'ONNX Runtime incompatible";
			return;
		}
		Ort::InitApi(api);
	});
	if (!g_ort_error.empty())
		throw std::runtime_error(g_ort_error);
}

std::vector<char> read_file(const std::string &path)
{
	FILE *f = os_fopen(path.c_str(), "rb");
	if (!f)
		throw std::runtime_error("modèle introuvable : " + path);
	std::vector<char> data;
	char buf[65536];
	size_t n;
	while ((n = fread(buf, 1, sizeof(buf), f)) > 0)
		data.insert(data.end(), buf, buf + n);
	fclose(f);
	return data;
}

float iou(const Face &a, const Face &b)
{
	float ix = std::max(0.f, std::min(a.x + a.w, b.x + b.w) - std::max(a.x, b.x));
	float iy = std::max(0.f, std::min(a.y + a.h, b.y + b.h) - std::max(a.y, b.y));
	float inter = ix * iy;
	return inter / (a.w * a.h + b.w * b.h - inter);
}

} // namespace

struct YuNet::Impl {
	Ort::Env env{ORT_LOGGING_LEVEL_WARNING, "face-props"};
	Ort::Session session{nullptr};
	std::vector<float> input = std::vector<float>(3 * kSize * kSize);
	std::vector<std::string> out_names;
};

YuNet::YuNet(const std::string &model_path)
{
	init_ort();
	impl = std::make_unique<Impl>();
	std::vector<char> model = read_file(model_path);
	Ort::SessionOptions opts;
	opts.SetIntraOpNumThreads(2);
	opts.SetGraphOptimizationLevel(GraphOptimizationLevel::ORT_ENABLE_ALL);
	impl->session = Ort::Session(impl->env, model.data(), model.size(), opts);
	for (int s : {8, 16, 32})
		for (const char *k : {"cls", "obj", "bbox", "kps"})
			impl->out_names.push_back(std::string(k) + "_" + std::to_string(s));
}

YuNet::~YuNet() = default;

std::vector<Face> YuNet::detect(const uint8_t *bgra, int w, int h, int stride, float score_threshold, float nms_iou)
{
	// Entrée : BGR, valeurs 0–255, CHW, image en haut à gauche, reste à zéro.
	const int N = kSize * kSize;
	float *in = impl->input.data();
	std::fill(impl->input.begin(), impl->input.end(), 0.f);
	w = std::min(w, kSize);
	h = std::min(h, kSize);
	for (int y = 0; y < h; y++) {
		const uint8_t *p = bgra + (size_t)y * stride;
		float *b = in + y * kSize, *g = b + N, *r = g + N;
		for (int x = 0; x < w; x++, p += 4) {
			b[x] = p[0];
			g[x] = p[1];
			r[x] = p[2];
		}
	}

	auto mem = Ort::MemoryInfo::CreateCpu(OrtArenaAllocator, OrtMemTypeDefault);
	const int64_t shape[4] = {1, 3, kSize, kSize};
	Ort::Value tensor = Ort::Value::CreateTensor<float>(mem, in, impl->input.size(), shape, 4);
	const char *in_names[] = {"input"};
	std::vector<const char *> out_names;
	for (auto &n : impl->out_names)
		out_names.push_back(n.c_str());
	auto outs = impl->session.Run(Ort::RunOptions{nullptr}, in_names, &tensor, 1, out_names.data(),
				      out_names.size());

	std::vector<Face> dets;
	int oi = 0;
	for (int s : {8, 16, 32}) {
		const float *cls = outs[oi++].GetTensorData<float>();
		const float *obj = outs[oi++].GetTensorData<float>();
		const float *bb = outs[oi++].GetTensorData<float>();
		const float *kp = outs[oi++].GetTensorData<float>();
		const int cols = kSize / s, cells = cols * cols;
		for (int i = 0; i < cells; i++) {
			float c = std::clamp(cls[i], 0.f, 1.f), o = std::clamp(obj[i], 0.f, 1.f);
			float score = std::sqrt(c * o);
			if (score < score_threshold)
				continue;
			int row = i / cols, col = i % cols;
			Face f;
			f.score = score;
			float cx = (col + bb[i * 4 + 0]) * s, cy = (row + bb[i * 4 + 1]) * s;
			f.w = std::exp(bb[i * 4 + 2]) * s;
			f.h = std::exp(bb[i * 4 + 3]) * s;
			f.x = cx - f.w / 2;
			f.y = cy - f.h / 2;
			for (int n = 0; n < 5; n++) {
				f.kps[2 * n] = (kp[i * 10 + 2 * n] + col) * s;
				f.kps[2 * n + 1] = (kp[i * 10 + 2 * n + 1] + row) * s;
			}
			dets.push_back(f);
		}
	}

	std::sort(dets.begin(), dets.end(), [](const Face &a, const Face &b) { return a.score > b.score; });
	std::vector<Face> keep;
	for (const Face &d : dets)
		if (std::all_of(keep.begin(), keep.end(), [&](const Face &k) { return iou(d, k) < nms_iou; }))
			keep.push_back(d);
	return keep;
}
