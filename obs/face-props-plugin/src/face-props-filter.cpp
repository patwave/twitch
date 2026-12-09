// Filtre vidéo OBS « Face Props » : pose des lunettes, un chapeau… sur les visages détectés.
//
// À chaque image : la source est dessinée normalement, puis les accessoires par-dessus.
// La détection tourne dans un thread à part sur une copie réduite (≤ 640 px) de l'image,
// récupérée du GPU avec une image de retard pour ne pas bloquer le rendu.

#include <obs-module.h>
#include <graphics/image-file.h>
#include <graphics/matrix4.h>
#include <util/platform.h>

#include <plugin-support.h>

#include "yunet.hpp"

#include <atomic>
#include <cmath>
#include <condition_variable>
#include <mutex>
#include <string>
#include <thread>
#include <vector>
#include <algorithm>

namespace {

// Point du visage sur lequel l'accessoire est posé (l'orientation vient toujours des yeux).
enum class Anchor { Eyes, Nose, Mouth };

// Placement de chaque accessoire, en distances inter-yeux, réglé sur un portrait de test :
// largeur, décalage vers le haut depuis l'ancre, point de l'image posé sur l'ancre.
struct PropSpec {
	const char *key;          // préfixe des réglages
	const char *title;        // clé de traduction
	const char *default_file; // dans data/props/
	Anchor anchor;
	bool default_on;
	float width_factor, up_factor, pivot_x, pivot_y;
};

const PropSpec kProps[] = {
	{"glasses", "Glasses", "props/glasses.png", Anchor::Eyes, true, 2.15f, 0.0f, 0.5f, 0.40f},
	{"hat", "Hat", "props/hat.png", Anchor::Eyes, true, 2.6f, 0.70f, 0.5f, 0.90f},
	{"nose", "ClownNose", "props/clown-nose.png", Anchor::Nose, false, 0.6f, 0.0f, 0.5f, 0.5f},
	{"pacifier", "Pacifier", "props/pacifier.png", Anchor::Mouth, false, 1.3f, 0.0f, 0.5f, 0.34f},
};
constexpr int kNumProps = sizeof(kProps) / sizeof(kProps[0]);

// ordre de dessin (indices dans kProps) : le chapeau d'abord, le nez par-dessus les lunettes
constexpr int kDrawOrder[] = {1, 3, 0, 2};
static_assert(sizeof(kDrawOrder) / sizeof(kDrawOrder[0]) == kNumProps, "kDrawOrder incomplet");

constexpr uint64_t kHoldNs = 400'000'000ULL; // garde les accessoires 0,4 s si le visage disparaît

struct PropSlot {
	bool enabled = true;
	float scale = 1.f, offset = 0.f;
	std::string path;        // fichier demandé (vide = image par défaut)
	std::string loaded_path; // fichier réellement chargé
	gs_image_file_t image = {};
	bool loaded = false;
};

struct Landmarks {
	float p[10]; // mêmes points que Face::kps, pixels de la source
};

struct FaceProps {
	obs_source_t *source = nullptr;

	// capture pour la détection
	gs_texrender_t *texrender = nullptr;
	gs_stagesurf_t *stagesurf = nullptr;
	uint32_t stage_w = 0, stage_h = 0;
	bool staged = false;     // une image attend d'être lue sur le GPU
	float staged_scale = 1;  // pixels source par pixel de détection

	// thread de détection
	std::thread worker;
	std::mutex mtx;
	std::condition_variable cv;
	bool stop = false;
	bool frame_ready = false;
	std::atomic<bool> busy{false};
	std::vector<uint8_t> frame;
	int frame_w = 0, frame_h = 0;
	float frame_scale = 1;
	std::vector<Face> faces; // en pixels de la source
	uint64_t faces_time = 0;
	std::string error;
	float threshold = 0.6f;

	// affichage
	PropSlot slots[kNumProps];
	float smoothing = 0.5f;
	bool debug = false;
	std::vector<Landmarks> smoothed;
	uint64_t last_seen = 0;
};

void worker_loop(FaceProps *f)
{
	std::unique_ptr<YuNet> net;
	bool net_failed = false;
	std::vector<uint8_t> local;
	for (;;) {
		int w, h;
		float scale, threshold;
		{
			std::unique_lock<std::mutex> lock(f->mtx);
			f->cv.wait(lock, [f] { return f->stop || f->frame_ready; });
			if (f->stop)
				return;
			local.swap(f->frame);
			w = f->frame_w;
			h = f->frame_h;
			scale = f->frame_scale;
			threshold = f->threshold;
			f->frame_ready = false;
		}
		if (!net && !net_failed) {
			char *model = obs_module_file("models/face_detection_yunet_2023mar.onnx");
			try {
				net = std::make_unique<YuNet>(model ? model : "");
				obs_log(LOG_INFO, "détecteur YuNet chargé");
			} catch (const std::exception &e) {
				net_failed = true;
				obs_log(LOG_ERROR, "impossible de charger le détecteur : %s", e.what());
				std::lock_guard<std::mutex> lock(f->mtx);
				f->error = e.what();
			}
			bfree(model);
		}
		std::vector<Face> faces;
		if (net) {
			try {
				faces = net->detect(local.data(), w, h, w * 4, threshold);
			} catch (const std::exception &e) {
				obs_log(LOG_WARNING, "détection : %s", e.what());
			}
		}
		for (Face &fc : faces) {
			fc.x *= scale;
			fc.y *= scale;
			fc.w *= scale;
			fc.h *= scale;
			for (float &k : fc.kps)
				k *= scale;
		}
		// ordre stable de gauche à droite, pour que le lissage suive le bon visage
		std::sort(faces.begin(), faces.end(), [](const Face &a, const Face &b) { return a.x < b.x; });
		{
			std::lock_guard<std::mutex> lock(f->mtx);
			f->faces.swap(faces);
			f->faces_time = os_gettime_ns();
		}
		f->busy = false;
	}
}

// ---------- images des accessoires ----------

void load_slot_image(PropSlot &slot, const PropSpec &spec)
{
	std::string want = slot.path;
	if (want.empty()) {
		char *def = obs_module_file(spec.default_file);
		want = def ? def : "";
		bfree(def);
	}
	if (slot.loaded && want == slot.loaded_path)
		return;
	obs_enter_graphics();
	gs_image_file_free(&slot.image);
	obs_leave_graphics();
	slot.loaded = false;
	slot.loaded_path = want;
	if (want.empty())
		return;
	gs_image_file_init(&slot.image, want.c_str());
	obs_enter_graphics();
	gs_image_file_init_texture(&slot.image);
	obs_leave_graphics();
	slot.loaded = slot.image.loaded && slot.image.texture;
	if (!slot.loaded)
		obs_log(LOG_WARNING, "image d'accessoire illisible : %s", want.c_str());
}

// ---------- callbacks OBS ----------

const char *fp_get_name(void *)
{
	return obs_module_text("FaceProps");
}

void fp_update(void *data, obs_data_t *settings)
{
	auto *f = static_cast<FaceProps *>(data);
	for (int i = 0; i < kNumProps; i++) {
		const std::string k = kProps[i].key;
		PropSlot &s = f->slots[i];
		s.enabled = obs_data_get_bool(settings, k.c_str());
		s.path = obs_data_get_string(settings, (k + "_file").c_str());
		s.scale = (float)obs_data_get_double(settings, (k + "_scale").c_str());
		s.offset = (float)obs_data_get_double(settings, (k + "_offset").c_str());
		load_slot_image(s, kProps[i]);
	}
	f->smoothing = (float)obs_data_get_double(settings, "smoothing");
	f->debug = obs_data_get_bool(settings, "debug");
	std::lock_guard<std::mutex> lock(f->mtx);
	f->threshold = (float)obs_data_get_double(settings, "threshold");
}

void fp_defaults(obs_data_t *settings)
{
	for (const PropSpec &p : kProps) {
		const std::string k = p.key;
		obs_data_set_default_bool(settings, k.c_str(), p.default_on);
		obs_data_set_default_string(settings, (k + "_file").c_str(), "");
		obs_data_set_default_double(settings, (k + "_scale").c_str(), 1.0);
		obs_data_set_default_double(settings, (k + "_offset").c_str(), 0.0);
	}
	obs_data_set_default_double(settings, "smoothing", 0.5);
	obs_data_set_default_double(settings, "threshold", 0.6);
	obs_data_set_default_bool(settings, "debug", false);
}

// Le champ chemin d'OBS est en lecture seule : ce bouton est le seul moyen de revenir à l'image par défaut.
template<int I> bool reset_image(obs_properties_t *, obs_property_t *, void *data)
{
	auto *f = static_cast<FaceProps *>(data);
	if (!f)
		return false;
	obs_data_t *settings = obs_source_get_settings(f->source);
	obs_data_set_string(settings, (std::string(kProps[I].key) + "_file").c_str(), "");
	obs_source_update(f->source, settings);
	obs_data_release(settings);
	return true; // rafraîchit l'affichage du champ
}
constexpr obs_property_clicked_t kResetImage[] = {reset_image<0>, reset_image<1>, reset_image<2>, reset_image<3>};
static_assert(sizeof(kResetImage) / sizeof(kResetImage[0]) == kNumProps, "kResetImage incomplet");

obs_properties_t *fp_properties(void *data)
{
	auto *f = static_cast<FaceProps *>(data);
	obs_properties_t *props = obs_properties_create();

	if (f) {
		std::lock_guard<std::mutex> lock(f->mtx);
		if (!f->error.empty()) {
			obs_property_t *p = obs_properties_add_text(props, "error", f->error.c_str(), OBS_TEXT_INFO);
			obs_property_text_set_info_type(p, OBS_TEXT_INFO_ERROR);
		}
	}

	for (int i = 0; i < kNumProps; i++) {
		const std::string k = kProps[i].key;
		obs_properties_t *g = obs_properties_create();
		obs_properties_add_path(g, (k + "_file").c_str(), obs_module_text("Image"), OBS_PATH_FILE,
					"Images (*.png *.jpg *.jpeg *.gif *.webp *.bmp)", nullptr);
		obs_properties_add_button(g, (k + "_reset").c_str(), obs_module_text("DefaultImage"), kResetImage[i]);
		obs_properties_add_float_slider(g, (k + "_scale").c_str(), obs_module_text("Size"), 0.3, 3.0, 0.05);
		obs_properties_add_float_slider(g, (k + "_offset").c_str(), obs_module_text("Height"), -2.0, 2.0,
						0.05);
		obs_properties_add_group(props, k.c_str(), obs_module_text(kProps[i].title), OBS_GROUP_CHECKABLE, g);
	}

	obs_properties_add_float_slider(props, "smoothing", obs_module_text("Smoothing"), 0.0, 0.95, 0.05);
	obs_properties_add_float_slider(props, "threshold", obs_module_text("Threshold"), 0.3, 0.95, 0.05);
	obs_properties_add_bool(props, "debug", obs_module_text("Debug"));
	return props;
}

void *fp_create(obs_data_t *settings, obs_source_t *source)
{
	auto *f = new FaceProps();
	f->source = source;
	obs_enter_graphics();
	f->texrender = gs_texrender_create(GS_BGRA, GS_ZS_NONE);
	obs_leave_graphics();
	fp_update(f, settings);
	f->worker = std::thread(worker_loop, f);
	return f;
}

void fp_destroy(void *data)
{
	auto *f = static_cast<FaceProps *>(data);
	{
		std::lock_guard<std::mutex> lock(f->mtx);
		f->stop = true;
	}
	f->cv.notify_all();
	if (f->worker.joinable())
		f->worker.join();
	obs_enter_graphics();
	gs_texrender_destroy(f->texrender);
	gs_stagesurface_destroy(f->stagesurf);
	for (PropSlot &s : f->slots)
		gs_image_file_free(&s.image);
	obs_leave_graphics();
	delete f;
}

// Lit l'image copiée à l'image précédente, puis copie l'image actuelle si le détecteur est libre.
void capture_for_detection(FaceProps *f, obs_source_t *target, uint32_t W, uint32_t H)
{
	if (f->staged) {
		uint8_t *ptr;
		uint32_t linesize;
		if (gs_stagesurface_map(f->stagesurf, &ptr, &linesize)) {
			{
				std::lock_guard<std::mutex> lock(f->mtx);
				f->frame.resize((size_t)f->stage_w * f->stage_h * 4);
				for (uint32_t y = 0; y < f->stage_h; y++)
					memcpy(f->frame.data() + (size_t)y * f->stage_w * 4, ptr + (size_t)y * linesize,
					       (size_t)f->stage_w * 4);
				f->frame_w = (int)f->stage_w;
				f->frame_h = (int)f->stage_h;
				f->frame_scale = f->staged_scale;
				f->frame_ready = true;
			}
			gs_stagesurface_unmap(f->stagesurf);
			f->busy = true;
			f->cv.notify_one();
		}
		f->staged = false;
		return;
	}
	if (f->busy)
		return;

	const float scale = std::min(1.f, (float)YuNet::kSize / (float)std::max(W, H));
	const uint32_t sw = std::max(1u, (uint32_t)std::lround(W * scale));
	const uint32_t sh = std::max(1u, (uint32_t)std::lround(H * scale));

	gs_texrender_reset(f->texrender);
	if (!gs_texrender_begin(f->texrender, sw, sh))
		return;
	struct vec4 clear;
	vec4_zero(&clear);
	gs_clear(GS_CLEAR_COLOR, &clear, 0.f, 0);
	gs_ortho(0.f, (float)W, 0.f, (float)H, -100.f, 100.f);
	gs_blend_state_push();
	gs_blend_function(GS_BLEND_ONE, GS_BLEND_ZERO);
	obs_source_video_render(target);
	gs_blend_state_pop();
	gs_texrender_end(f->texrender);

	if (!f->stagesurf || f->stage_w != sw || f->stage_h != sh) {
		gs_stagesurface_destroy(f->stagesurf);
		f->stagesurf = gs_stagesurface_create(sw, sh, GS_BGRA);
		f->stage_w = sw;
		f->stage_h = sh;
	}
	gs_stage_texture(f->stagesurf, gs_texrender_get_texture(f->texrender));
	f->staged_scale = (float)W / (float)sw;
	f->staged = true;
}

void update_smoothing(FaceProps *f)
{
	std::vector<Face> faces;
	uint64_t t;
	{
		std::lock_guard<std::mutex> lock(f->mtx);
		faces = f->faces;
		t = f->faces_time;
	}
	const uint64_t now = os_gettime_ns();
	if (faces.empty()) {
		if (now - f->last_seen > kHoldNs)
			f->smoothed.clear();
		return;
	}
	(void)t;
	f->last_seen = now;
	const float k = 1.f - std::clamp(f->smoothing, 0.f, 0.95f);
	if (f->smoothed.size() != faces.size()) {
		f->smoothed.resize(faces.size());
		for (size_t i = 0; i < faces.size(); i++)
			std::copy(faces[i].kps, faces[i].kps + 10, f->smoothed[i].p);
		return;
	}
	for (size_t i = 0; i < faces.size(); i++)
		for (int n = 0; n < 10; n++)
			f->smoothed[i].p[n] += (faces[i].kps[n] - f->smoothed[i].p[n]) * k;
}

void draw_prop(const PropSlot &s, const PropSpec &spec, const Landmarks &lm)
{
	const float *p = lm.p;
	const float dx = p[2] - p[0], dy = p[3] - p[1];
	const float d = std::sqrt(dx * dx + dy * dy);
	if (d < 2.f)
		return;
	const float a = std::atan2(dy, dx);
	const float upx = std::sin(a), upy = -std::cos(a);
	const float up = (spec.up_factor + s.offset) * d;
	float bx, by;
	switch (spec.anchor) {
	case Anchor::Nose:
		bx = p[4];
		by = p[5];
		break;
	case Anchor::Mouth:
		bx = (p[6] + p[8]) / 2;
		by = (p[7] + p[9]) / 2;
		break;
	default:
		bx = (p[0] + p[2]) / 2;
		by = (p[1] + p[3]) / 2;
	}
	const float ax = bx + upx * up, ay = by + upy * up;
	const float w = spec.width_factor * s.scale * d;
	const float h = w * (float)s.image.cy / (float)s.image.cx;

	gs_matrix_push();
	gs_matrix_translate3f(ax, ay, 0.f);
	gs_matrix_rotaa4f(0.f, 0.f, 1.f, a);
	gs_matrix_translate3f(-spec.pivot_x * w, -spec.pivot_y * h, 0.f);
	gs_matrix_scale3f(w / (float)s.image.cx, h / (float)s.image.cy, 1.f);

	gs_effect_t *eff = obs_get_base_effect(OBS_EFFECT_DEFAULT);
	gs_effect_set_texture_srgb(gs_effect_get_param_by_name(eff, "image"), s.image.texture);
	while (gs_effect_loop(eff, "Draw"))
		gs_draw_sprite(s.image.texture, 0, s.image.cx, s.image.cy);
	gs_matrix_pop();
}

void draw_debug(FaceProps *f)
{
	std::vector<Face> faces;
	{
		std::lock_guard<std::mutex> lock(f->mtx);
		faces = f->faces;
	}
	gs_effect_t *solid = obs_get_base_effect(OBS_EFFECT_SOLID);
	struct vec4 green;
	vec4_set(&green, 0.f, 1.f, 0.f, 1.f);
	gs_effect_set_vec4(gs_effect_get_param_by_name(solid, "color"), &green);
	while (gs_effect_loop(solid, "Solid")) {
		for (const Face &fc : faces) {
			gs_render_start(true);
			gs_vertex2f(fc.x, fc.y);
			gs_vertex2f(fc.x + fc.w, fc.y);
			gs_vertex2f(fc.x + fc.w, fc.y + fc.h);
			gs_vertex2f(fc.x, fc.y + fc.h);
			gs_vertex2f(fc.x, fc.y);
			gs_render_stop(GS_LINESTRIP);
			const float r = std::max(2.f, fc.w / 40.f);
			for (int n = 0; n < 5; n++) {
				gs_matrix_push();
				gs_matrix_translate3f(fc.kps[2 * n] - r, fc.kps[2 * n + 1] - r, 0.f);
				gs_draw_sprite(nullptr, 0, (uint32_t)(2 * r), (uint32_t)(2 * r));
				gs_matrix_pop();
			}
		}
	}
}

void fp_render(void *data, gs_effect_t *)
{
	auto *f = static_cast<FaceProps *>(data);
	obs_source_t *target = obs_filter_get_target(f->source);
	const uint32_t W = target ? obs_source_get_base_width(target) : 0;
	const uint32_t H = target ? obs_source_get_base_height(target) : 0;
	if (!W || !H) {
		obs_source_skip_video_filter(f->source);
		return;
	}

	capture_for_detection(f, target, W, H);

	if (!obs_source_process_filter_begin(f->source, GS_RGBA, OBS_ALLOW_DIRECT_RENDERING))
		return;
	obs_source_process_filter_end(f->source, obs_get_base_effect(OBS_EFFECT_DEFAULT), W, H);

	update_smoothing(f);

	const bool prev_srgb = gs_framebuffer_srgb_enabled();
	gs_enable_framebuffer_srgb(true);
	gs_blend_state_push();
	gs_enable_blending(true);
	gs_blend_function(GS_BLEND_SRCALPHA, GS_BLEND_INVSRCALPHA);

	for (int i : kDrawOrder) {
		const PropSlot &s = f->slots[i];
		if (!s.enabled || !s.loaded)
			continue;
		for (const Landmarks &lm : f->smoothed)
			draw_prop(s, kProps[i], lm);
	}
	if (f->debug)
		draw_debug(f);

	gs_blend_state_pop();
	gs_enable_framebuffer_srgb(prev_srgb);
}

} // namespace

extern "C" struct obs_source_info face_props_filter_info;

struct obs_source_info face_props_filter_info = [] {
	struct obs_source_info info = {};
	info.id = "face_props_filter";
	info.type = OBS_SOURCE_TYPE_FILTER;
	info.output_flags = OBS_SOURCE_VIDEO | OBS_SOURCE_SRGB;
	info.get_name = fp_get_name;
	info.create = fp_create;
	info.destroy = fp_destroy;
	info.update = fp_update;
	info.get_defaults = fp_defaults;
	info.get_properties = fp_properties;
	info.video_render = fp_render;
	return info;
}();
