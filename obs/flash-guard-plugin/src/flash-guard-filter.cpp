// Filtre vidéo OBS « Flash Guard » : atténue les clignotements dangereux pour les personnes photosensibles.
//
// À chaque trame (une seule fois, même si la source est affichée à plusieurs endroits) :
// 1. la source est rendue dans une texture ;
// 2. une grille réduite (luminance et rouge saturé moyens par cellule) est copiée vers le CPU et lue à la
//    trame suivante ; le détecteur y compte les transitions et produit un masque d'atténuation ;
// 3. dans les zones masquées, l'image affichée ne peut varier que lentement : une transition de 0,1 en
//    luminance prend au moins 1 / (2 × flashes max) seconde, ce qui borne le rythme des flashes ;
// 4. l'état est publié en OSC (rythme, surfaces) pour que le reste du stream puisse réagir.

#include <obs-module.h>
#include <graphics/vec2.h>
#include <graphics/vec4.h>
#include <util/platform.h>

#include <plugin-support.h>

#include "flash-detector.hpp"
#include "osc-sender.hpp"

#include <algorithm>
#include <cmath>
#include <mutex>
#include <string>
#include <vector>

namespace {

enum class Mode : int { Auto = 0, Always = 1, Off = 2 };

constexpr int kGridCols = 48;        // largeur de la grille d'analyse ; la hauteur suit le format
constexpr double kOscPeriod = 0.1;   // secondes entre deux envois OSC
constexpr float kLumaRange = 0.1f;   // transition de luminance (WCAG)
constexpr float kRedRange = 20.f / 320.f;

struct Settings {
	Mode mode = Mode::Auto;
	float max_flash_rate = 2.f; // flashes par seconde tolérés dans les zones atténuées
	FlashParams params;
	bool debug = false;
	bool osc = false;
	std::string osc_prefix = "/obs/flash";
};

struct FlashGuard {
	obs_source_t *source = nullptr;

	gs_effect_t *effect = nullptr;
	gs_eparam_t *p_image = nullptr, *p_prev = nullptr, *p_mask = nullptr, *p_cell = nullptr;
	gs_eparam_t *p_luma_step = nullptr, *p_red_step = nullptr, *p_mask_amount = nullptr;
	gs_eparam_t *p_global = nullptr, *p_debug = nullptr;

	gs_texrender_t *input_tr = nullptr;
	gs_texrender_t *grid_tr = nullptr;
	gs_texrender_t *hist[2] = {nullptr, nullptr};
	int cur = 0;
	bool hist_valid = false;
	gs_stagesurf_t *stage = nullptr;
	bool staged = false;
	double staged_t = 0;
	gs_texture_t *mask_tex = nullptr;

	uint32_t width = 0, height = 0;
	int gw = 0, gh = 0;
	uint64_t last_frame_ts = 0;
	double last_t = 0;

	FlashDetector detector;
	std::vector<float> luma, red;

	std::mutex settings_mtx;
	Settings settings;

	OscSender osc;
	std::string osc_error;
	double last_osc_t = 0;
	int last_active = -1;
};

// ---------- ressources graphiques ----------

void free_buffers(FlashGuard *g)
{
	gs_stagesurface_destroy(g->stage);
	g->stage = nullptr;
	gs_texture_destroy(g->mask_tex);
	g->mask_tex = nullptr;
	g->staged = false;
	g->hist_valid = false;
}

void resize(FlashGuard *g, uint32_t W, uint32_t H)
{
	free_buffers(g);
	g->width = W;
	g->height = H;
	g->gw = kGridCols;
	g->gh = std::max(1, (int)std::lround((double)kGridCols * H / W));
	g->stage = gs_stagesurface_create(g->gw, g->gh, GS_RGBA);
	std::vector<uint8_t> zeros((size_t)g->gw * g->gh, 0);
	const uint8_t *init = zeros.data();
	g->mask_tex = gs_texture_create(g->gw, g->gh, GS_R8, 1, &init, GS_DYNAMIC);
	g->detector.reset(g->gw, g->gh);
	g->luma.assign((size_t)g->gw * g->gh, 0.f);
	g->red.assign((size_t)g->gw * g->gh, 0.f);
	g->last_t = 0;
}

// Rend la cible du filtre dans tr, comme obs_source_process_filter_begin.
bool render_target(FlashGuard *g, gs_texrender_t *tr, obs_source_t *target, obs_source_t *parent)
{
	gs_texrender_reset(tr);
	if (!gs_texrender_begin(tr, g->width, g->height))
		return false;
	struct vec4 clear;
	vec4_zero(&clear);
	gs_clear(GS_CLEAR_COLOR, &clear, 0.f, 0);
	gs_ortho(0.f, (float)g->width, 0.f, (float)g->height, -100.f, 100.f);
	gs_blend_state_push();
	gs_blend_function_separate(GS_BLEND_SRCALPHA, GS_BLEND_INVSRCALPHA, GS_BLEND_ONE, GS_BLEND_INVSRCALPHA);
	const uint32_t flags = obs_source_get_output_flags(target);
	const bool custom_draw = (flags & OBS_SOURCE_CUSTOM_DRAW) != 0;
	const bool async = (flags & OBS_SOURCE_ASYNC) != 0;
	if (target == parent && !custom_draw && !async)
		obs_source_default_render(target);
	else
		obs_source_video_render(target);
	gs_blend_state_pop();
	gs_texrender_end(tr);
	return true;
}

// Lit la grille copiée à la trame précédente et met à jour le détecteur et le masque.
void read_grid(FlashGuard *g, const Settings &s)
{
	if (!g->staged)
		return;
	g->staged = false;
	uint8_t *ptr;
	uint32_t linesize;
	if (!gs_stagesurface_map(g->stage, &ptr, &linesize))
		return;
	for (int y = 0; y < g->gh; y++) {
		const uint8_t *row = ptr + (size_t)y * linesize;
		for (int x = 0; x < g->gw; x++) {
			g->luma[(size_t)y * g->gw + x] = row[x * 4 + 0] / 255.f;
			g->red[(size_t)y * g->gw + x] = row[x * 4 + 1] / 255.f;
		}
	}
	gs_stagesurface_unmap(g->stage);
	g->detector.push(g->luma.data(), g->red.data(), g->staged_t, s.params);
	gs_texture_set_image(g->mask_tex, g->detector.mask().data(), (uint32_t)g->gw, false);
}

void analyze(FlashGuard *g, gs_texture_t *in_tex, double t)
{
	gs_texrender_reset(g->grid_tr);
	if (!gs_texrender_begin(g->grid_tr, g->gw, g->gh))
		return;
	gs_ortho(0.f, (float)g->gw, 0.f, (float)g->gh, -100.f, 100.f);
	gs_blend_state_push();
	gs_blend_function(GS_BLEND_ONE, GS_BLEND_ZERO);
	gs_effect_set_texture(g->p_image, in_tex);
	struct vec2 cell;
	vec2_set(&cell, 1.f / (float)g->gw, 1.f / (float)g->gh);
	gs_effect_set_vec2(g->p_cell, &cell);
	while (gs_effect_loop(g->effect, "Analyze"))
		gs_draw_sprite(in_tex, 0, g->gw, g->gh);
	gs_blend_state_pop();
	gs_texrender_end(g->grid_tr);
	gs_stage_texture(g->stage, gs_texrender_get_texture(g->grid_tr));
	g->staged = true;
	g->staged_t = t;
}

void mitigate(FlashGuard *g, gs_texture_t *in_tex, const Settings &s, double dt)
{
	gs_texrender_t *dst = g->hist[1 - g->cur];
	gs_texrender_reset(dst);
	if (!gs_texrender_begin(dst, g->width, g->height))
		return;
	gs_ortho(0.f, (float)g->width, 0.f, (float)g->height, -100.f, 100.f);
	gs_blend_state_push();
	gs_blend_function(GS_BLEND_ONE, GS_BLEND_ZERO);

	// transitions par seconde permises = 2 × flashes max ; chaque transition couvre kLumaRange
	const float per_second = 2.f * s.max_flash_rate * (float)dt;
	const bool first = !g->hist_valid;
	gs_effect_set_texture(g->p_image, in_tex);
	gs_effect_set_texture(g->p_prev, first ? in_tex : gs_texrender_get_texture(g->hist[g->cur]));
	gs_effect_set_texture(g->p_mask, g->mask_tex);
	gs_effect_set_float(g->p_luma_step, first ? 1e6f : kLumaRange * per_second);
	gs_effect_set_float(g->p_red_step, first ? 1e6f : kRedRange * per_second);
	gs_effect_set_float(g->p_mask_amount, s.mode == Mode::Auto ? 1.f : 0.f);
	gs_effect_set_float(g->p_global, s.mode == Mode::Always ? 1.f : 0.f);
	while (gs_effect_loop(g->effect, "Mitigate"))
		gs_draw_sprite(in_tex, 0, g->width, g->height);

	gs_blend_state_pop();
	gs_texrender_end(dst);
	g->cur = 1 - g->cur;
	g->hist_valid = true;
}

void publish(FlashGuard *g, const Settings &s, double t)
{
	if (!s.osc)
		return;
	const FlashReport &r = g->detector.report();
	const int active = (s.mode == Mode::Always || (s.mode == Mode::Auto && r.active_area > 0)) ? 1 : 0;
	if (active == g->last_active && t - g->last_osc_t < kOscPeriod)
		return;
	g->last_osc_t = t;
	g->last_active = active;
	g->osc.send_float(s.osc_prefix + "/rate", r.max_flash_rate);
	g->osc.send_float(s.osc_prefix + "/danger", r.danger_area);
	g->osc.send_float(s.osc_prefix + "/area", r.active_area);
	g->osc.send_int(s.osc_prefix + "/active", active);
}

// ---------- callbacks OBS ----------

const char *fg_get_name(void *)
{
	return obs_module_text("FlashGuard");
}

void fg_update(void *data, obs_data_t *settings)
{
	auto *g = static_cast<FlashGuard *>(data);
	Settings s;
	s.mode = (Mode)obs_data_get_int(settings, "mode");
	s.max_flash_rate = (float)obs_data_get_double(settings, "max_rate");
	s.params.trigger_rate = 2.f * (float)obs_data_get_double(settings, "trigger");
	s.params.hold_s = (float)obs_data_get_double(settings, "hold");
	s.debug = obs_data_get_bool(settings, "debug");
	s.osc = obs_data_get_bool(settings, "osc");
	s.osc_prefix = obs_data_get_string(settings, "osc_address");
	while (!s.osc_prefix.empty() && s.osc_prefix.back() == '/')
		s.osc_prefix.pop_back();
	if (s.osc_prefix.empty() || s.osc_prefix[0] != '/')
		s.osc_prefix = "/" + s.osc_prefix;

	g->osc_error.clear();
	if (s.osc) {
		const std::string host = obs_data_get_string(settings, "osc_host");
		const int port = (int)obs_data_get_int(settings, "osc_port");
		g->osc_error = g->osc.open(host, port);
		if (!g->osc_error.empty())
			obs_log(LOG_WARNING, "OSC: %s", g->osc_error.c_str());
	} else {
		g->osc.close();
	}

	std::lock_guard<std::mutex> lock(g->settings_mtx);
	g->settings = s;
	g->last_active = -1; // renvoie l'état au prochain rendu
}

void fg_defaults(obs_data_t *settings)
{
	obs_data_set_default_int(settings, "mode", (int)Mode::Auto);
	obs_data_set_default_double(settings, "max_rate", 2.0);
	obs_data_set_default_double(settings, "trigger", 2.0);
	obs_data_set_default_double(settings, "hold", 1.5);
	obs_data_set_default_bool(settings, "debug", false);
	obs_data_set_default_bool(settings, "osc", false);
	obs_data_set_default_string(settings, "osc_host", "127.0.0.1");
	obs_data_set_default_int(settings, "osc_port", 9000);
	obs_data_set_default_string(settings, "osc_address", "/obs/flash");
}

obs_properties_t *fg_properties(void *data)
{
	auto *g = static_cast<FlashGuard *>(data);
	obs_properties_t *props = obs_properties_create();

	if (g && !g->effect) {
		obs_property_t *p = obs_properties_add_text(props, "error", obs_module_text("EffectError"), OBS_TEXT_INFO);
		obs_property_text_set_info_type(p, OBS_TEXT_INFO_ERROR);
	}

	obs_property_t *mode = obs_properties_add_list(props, "mode", obs_module_text("Mode"), OBS_COMBO_TYPE_LIST,
						       OBS_COMBO_FORMAT_INT);
	obs_property_list_add_int(mode, obs_module_text("Mode.Auto"), (int)Mode::Auto);
	obs_property_list_add_int(mode, obs_module_text("Mode.Always"), (int)Mode::Always);
	obs_property_list_add_int(mode, obs_module_text("Mode.Off"), (int)Mode::Off);

	obs_properties_add_float_slider(props, "max_rate", obs_module_text("MaxRate"), 0.5, 3.0, 0.5);
	obs_properties_add_float_slider(props, "trigger", obs_module_text("Trigger"), 1.0, 3.0, 0.5);
	obs_properties_add_float_slider(props, "hold", obs_module_text("Hold"), 0.5, 5.0, 0.5);
	obs_properties_add_bool(props, "debug", obs_module_text("Debug"));

	obs_properties_t *osc = obs_properties_create();
	if (g && !g->osc_error.empty()) {
		obs_property_t *p = obs_properties_add_text(osc, "osc_error", g->osc_error.c_str(), OBS_TEXT_INFO);
		obs_property_text_set_info_type(p, OBS_TEXT_INFO_ERROR);
	}
	obs_properties_add_text(osc, "osc_host", obs_module_text("OscHost"), OBS_TEXT_DEFAULT);
	obs_properties_add_int(osc, "osc_port", obs_module_text("OscPort"), 1, 65535, 1);
	obs_properties_add_text(osc, "osc_address", obs_module_text("OscAddress"), OBS_TEXT_DEFAULT);
	obs_properties_add_group(props, "osc", obs_module_text("Osc"), OBS_GROUP_CHECKABLE, osc);

	obs_properties_add_text(props, "notice", obs_module_text("Notice"), OBS_TEXT_INFO);
	return props;
}

void *fg_create(obs_data_t *settings, obs_source_t *source)
{
	auto *g = new FlashGuard();
	g->source = source;

	char *path = obs_module_file("flash-guard.effect");
	obs_enter_graphics();
	char *errors = nullptr;
	g->effect = path ? gs_effect_create_from_file(path, &errors) : nullptr;
	if (!g->effect)
		obs_log(LOG_ERROR, "cannot load flash-guard.effect: %s", errors ? errors : "file not found");
	bfree(errors);
	if (g->effect) {
		g->p_image = gs_effect_get_param_by_name(g->effect, "image");
		g->p_prev = gs_effect_get_param_by_name(g->effect, "prev_image");
		g->p_mask = gs_effect_get_param_by_name(g->effect, "mask_image");
		g->p_cell = gs_effect_get_param_by_name(g->effect, "cell_size");
		g->p_luma_step = gs_effect_get_param_by_name(g->effect, "luma_step");
		g->p_red_step = gs_effect_get_param_by_name(g->effect, "red_step");
		g->p_mask_amount = gs_effect_get_param_by_name(g->effect, "mask_amount");
		g->p_global = gs_effect_get_param_by_name(g->effect, "global_amount");
		g->p_debug = gs_effect_get_param_by_name(g->effect, "debug_overlay");
	}
	g->input_tr = gs_texrender_create(GS_RGBA, GS_ZS_NONE);
	g->grid_tr = gs_texrender_create(GS_RGBA, GS_ZS_NONE);
	g->hist[0] = gs_texrender_create(GS_RGBA16F, GS_ZS_NONE);
	g->hist[1] = gs_texrender_create(GS_RGBA16F, GS_ZS_NONE);
	obs_leave_graphics();
	bfree(path);

	fg_update(g, settings);
	return g;
}

void fg_destroy(void *data)
{
	auto *g = static_cast<FlashGuard *>(data);
	obs_enter_graphics();
	free_buffers(g);
	gs_texrender_destroy(g->input_tr);
	gs_texrender_destroy(g->grid_tr);
	gs_texrender_destroy(g->hist[0]);
	gs_texrender_destroy(g->hist[1]);
	gs_effect_destroy(g->effect);
	obs_leave_graphics();
	g->osc.close();
	delete g;
}

void fg_render(void *data, gs_effect_t *)
{
	auto *g = static_cast<FlashGuard *>(data);
	obs_source_t *target = obs_filter_get_target(g->source);
	obs_source_t *parent = obs_filter_get_parent(g->source);
	if (!g->effect || !target || !parent) {
		obs_source_skip_video_filter(g->source);
		return;
	}
	const uint32_t W = obs_source_get_base_width(target);
	const uint32_t H = obs_source_get_base_height(target);
	if (!W || !H) {
		obs_source_skip_video_filter(g->source);
		return;
	}

	Settings s;
	{
		std::lock_guard<std::mutex> lock(g->settings_mtx);
		s = g->settings;
	}

	if (W != g->width || H != g->height)
		resize(g, W, H);

	// une source peut être dessinée plusieurs fois par trame (aperçu, projecteur…) : un seul traitement
	const uint64_t ts = obs_get_video_frame_time();
	if (ts != g->last_frame_ts || !g->hist_valid) {
		g->last_frame_ts = ts;
		const double t = (double)ts / 1e9;
		const double dt = g->last_t > 0 ? std::clamp(t - g->last_t, 1.0 / 240.0, 0.1) : 1.0 / 60.0;
		g->last_t = t;

		const bool prev_srgb = gs_framebuffer_srgb_enabled();
		gs_enable_framebuffer_srgb(false);
		if (render_target(g, g->input_tr, target, parent)) {
			gs_texture_t *in_tex = gs_texrender_get_texture(g->input_tr);
			read_grid(g, s);
			analyze(g, in_tex, t);
			mitigate(g, in_tex, s, dt);
		}
		gs_enable_framebuffer_srgb(prev_srgb);
		publish(g, s, t);
	}

	if (!g->hist_valid) {
		obs_source_skip_video_filter(g->source);
		return;
	}

	gs_texture_t *out = gs_texrender_get_texture(g->hist[g->cur]);
	const bool prev_srgb = gs_framebuffer_srgb_enabled();
	gs_enable_framebuffer_srgb(false);
	gs_effect_set_texture(g->p_image, out);
	gs_effect_set_texture(g->p_mask, g->mask_tex);
	gs_effect_set_float(g->p_debug, s.debug ? 1.f : 0.f);
	while (gs_effect_loop(g->effect, "Output"))
		gs_draw_sprite(out, 0, W, H);
	gs_enable_framebuffer_srgb(prev_srgb);
}

uint32_t fg_width(void *data)
{
	auto *g = static_cast<FlashGuard *>(data);
	obs_source_t *target = obs_filter_get_target(g->source);
	return target ? obs_source_get_base_width(target) : 0;
}

uint32_t fg_height(void *data)
{
	auto *g = static_cast<FlashGuard *>(data);
	obs_source_t *target = obs_filter_get_target(g->source);
	return target ? obs_source_get_base_height(target) : 0;
}

} // namespace

extern "C" struct obs_source_info flash_guard_filter_info;

struct obs_source_info flash_guard_filter_info = [] {
	struct obs_source_info info = {};
	info.id = "flash_guard_filter";
	info.type = OBS_SOURCE_TYPE_FILTER;
	info.output_flags = OBS_SOURCE_VIDEO;
	info.get_name = fg_get_name;
	info.create = fg_create;
	info.destroy = fg_destroy;
	info.update = fg_update;
	info.get_defaults = fg_defaults;
	info.get_properties = fg_properties;
	info.video_render = fg_render;
	info.get_width = fg_width;
	info.get_height = fg_height;
	return info;
}();
