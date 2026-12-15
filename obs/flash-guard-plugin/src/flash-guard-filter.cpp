// Filtre vidéo OBS « Flash Guard » : atténue les clignotements dangereux pour les personnes photosensibles.
//
// À chaque trame (une seule fois, même si la source est affichée à plusieurs endroits) :
// 1. la source est rendue dans une texture ;
// 2. une grille réduite (luminance et rouge saturé moyens par cellule) est copiée vers le CPU et lue à la
//    trame suivante ; le détecteur y compte les transitions et produit un masque d'atténuation ;
// 3. dans les zones masquées, l'image affichée ne peut varier que lentement : une transition de 0,1 en
//    luminance prend au moins 1 / (2 × flashes max) seconde, ce qui borne le rythme des flashes ;
// 4. l'état est publié en OSC (rythme, surfaces) pour que le reste du stream puisse réagir.
//
// Les réglages se pilotent aussi en OSC (client, Pd, TouchOSC, Companion…) : chaque message reçu passe par
// obs_source_update, qu'OBS applique au tick vidéo ; les réglages sont renvoyés après chaque changement.

#include <obs-module.h>
#include <graphics/vec2.h>
#include <graphics/vec4.h>
#include <util/platform.h>

#include <plugin-support.h>

#include "flash-detector.hpp"
#include "osc-receiver.hpp"
#include "osc-sender.hpp"
#include "gentle-web.hpp"
#include "json-lite.hpp"
#include "web-server.hpp"

#include <algorithm>
#include <atomic>
#include <cmath>
#include <map>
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
	gs_eparam_t *p_global = nullptr, *p_debug = nullptr, *p_hold = nullptr;

	gs_texrender_t *input_tr = nullptr;
	gs_texrender_t *grid_tr = nullptr;
	gs_texrender_t *hist[2] = {nullptr, nullptr};
	int cur = 0;
	bool hist_valid = false;
	// luminance moyenne tenue par cellule (r) et gain (g), en ping-pong sur la grille
	gs_texrender_t *hold[2] = {nullptr, nullptr};
	int hold_cur = 0;
	bool hold_valid = false;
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

	// sortie OSC : rouverte seulement si l'hôte ou le port change
	OscSender osc;
	std::string tx_host;
	int tx_port = 0; // 0 : fermée
	double last_osc_t = 0;
	int last_active = -1;
	std::atomic<bool> force_publish{false};

	// entrée OSC : relancée seulement si le port ou l'interface change
	OscReceiver rx;
	int rx_port = 0; // 0 : arrêtée
	bool rx_any = false;

	std::string osc_error, rx_error; // protégés par settings_mtx (lus par l'interface)
	FlashReport report;             // dernier rapport du détecteur, protégé par settings_mtx (page de contrôle)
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
	g->hold_valid = false;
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

// Passe Hold, sur la grille : met à jour la luminance moyenne tenue de chaque cellule et son gain.
void hold_means(FlashGuard *g, const Settings &s, double dt)
{
	gs_texrender_t *dst = g->hold[1 - g->hold_cur];
	gs_texrender_reset(dst);
	if (!gs_texrender_begin(dst, g->gw, g->gh))
		return;
	gs_ortho(0.f, (float)g->gw, 0.f, (float)g->gh, -100.f, 100.f);
	gs_blend_state_push();
	gs_blend_function(GS_BLEND_ONE, GS_BLEND_ZERO);

	// seules les montées sont ralenties : une transition montante de kLumaRange prend 1 / flashes max
	// seconde, donc au plus flashes max cycles par seconde
	const float rise = kLumaRange * s.max_flash_rate * (float)dt;
	gs_texture_t *grid = gs_texrender_get_texture(g->grid_tr);
	const bool first = !g->hold_valid;
	gs_effect_set_texture(g->p_image, grid);
	gs_effect_set_texture(g->p_prev, first ? grid : gs_texrender_get_texture(g->hold[g->hold_cur]));
	gs_effect_set_texture(g->p_mask, g->mask_tex);
	gs_effect_set_float(g->p_luma_step, first ? 1e6f : rise);
	gs_effect_set_float(g->p_mask_amount, s.mode == Mode::Auto ? 1.f : 0.f);
	gs_effect_set_float(g->p_global, s.mode == Mode::Always ? 1.f : 0.f);
	while (gs_effect_loop(g->effect, "Hold"))
		gs_draw_sprite(grid, 0, g->gw, g->gh);

	gs_blend_state_pop();
	gs_texrender_end(dst);
	g->hold_cur = 1 - g->hold_cur;
	g->hold_valid = true;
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
	gs_effect_set_texture(g->p_hold, gs_texrender_get_texture(g->hold[g->hold_cur]));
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
	const bool forced = g->force_publish.exchange(false);
	if (!forced && active == g->last_active && t - g->last_osc_t < kOscPeriod)
		return;
	g->last_osc_t = t;
	g->last_active = active;
	g->osc.send_float(s.osc_prefix + "/rate", r.max_flash_rate);
	g->osc.send_float(s.osc_prefix + "/danger", r.danger_area);
	g->osc.send_float(s.osc_prefix + "/area", r.active_area);
	g->osc.send_int(s.osc_prefix + "/active", active);
}

// Renvoie les réglages courants : un client affiche ainsi l'état réel, quelle que soit l'origine du changement.
void send_settings(FlashGuard *g, const Settings &s)
{
	if (!s.osc)
		return;
	g->osc.send_int(s.osc_prefix + "/mode", (int)s.mode);
	g->osc.send_float(s.osc_prefix + "/max_rate", s.max_flash_rate);
	g->osc.send_float(s.osc_prefix + "/trigger", s.params.trigger_rate / 2.f);
	g->osc.send_float(s.osc_prefix + "/hold", s.params.hold_s);
	g->osc.send_int(s.osc_prefix + "/debug", s.debug ? 1 : 0);
	g->osc.send_int(s.osc_prefix + "/small_spots", s.params.min_area <= 0.f ? 1 : 0);
}

// Applique une commande venue de l'OSC ou de la page de contrôle. Appelée depuis leurs threads : ne touche
// à rien directement, passe par obs_source_update (appliqué par OBS au tick vidéo). str est non nul quand la
// valeur reçue est une chaîne (mode « auto », « always », « off »). Renvoie false si la clé est inconnue.
bool apply_command(FlashGuard *g, const std::string &key, const std::string *str, double num)
{
	obs_data_t *d = obs_data_create();
	bool ok = true;
	if (key == "mode") {
		int mode = -1;
		if (str)
			mode = *str == "auto" ? 0 : *str == "always" ? 1 : *str == "off" ? 2 : -1;
		else
			mode = (int)std::lround(num);
		ok = mode >= 0 && mode <= 2;
		if (ok)
			obs_data_set_int(d, "mode", mode);
	} else if (key == "max_rate") {
		obs_data_set_double(d, "max_rate", std::clamp(num, 0.5, 3.0));
	} else if (key == "trigger") {
		obs_data_set_double(d, "trigger", std::clamp(num, 1.0, 3.0));
	} else if (key == "hold") {
		obs_data_set_double(d, "hold", std::clamp(num, 0.5, 5.0));
	} else if (key == "small_spots") {
		obs_data_set_bool(d, "small_spots", num != 0.0);
	} else if (key == "debug") {
		obs_data_set_bool(d, "debug", num != 0.0);
	} else {
		ok = false; // clé inconnue, ou l'une de nos propres sorties (rate, area…) : ignorée
	}
	if (ok)
		obs_source_update(g->source, d);
	obs_data_release(d);
	return ok;
}

// Appelé depuis le thread d'écoute OSC.
void on_osc(FlashGuard *g, const OscMessage &m)
{
	Settings s;
	{
		std::lock_guard<std::mutex> lock(g->settings_mtx);
		s = g->settings;
	}
	const std::string &prefix = s.osc_prefix;
	if (m.address.size() <= prefix.size() + 1 || m.address.compare(0, prefix.size(), prefix) != 0 ||
	    m.address[prefix.size()] != '/')
		return;
	const std::string key = m.address.substr(prefix.size() + 1);

	if (key == "query") {
		send_settings(g, s);
		g->force_publish = true;
		return;
	}
	if (m.args.empty())
		return;
	const OscArg &a = m.args[0];
	apply_command(g, key, a.type == 's' ? &a.s : nullptr, a.number());
}

// ---------- page de contrôle (serveur commun à tous les filtres du plugin) ----------

constexpr int kWebPort = gentle::kFlashGuardPort; // puis les suivants si le port est pris
constexpr int kWebTries = gentle::kPortTries;

std::mutex g_registry_mtx; // protège g_filters ; tenu pendant qu'on lit un filtre depuis le serveur
std::vector<FlashGuard *> g_filters;
std::mutex g_web_mtx; // démarrage et arrêt du serveur
WebServer g_web;
std::string g_web_error;

std::string filter_json(FlashGuard *g)
{
	Settings s;
	FlashReport r;
	{
		std::lock_guard<std::mutex> lock(g->settings_mtx);
		s = g->settings;
		r = g->report;
	}
	const int active = (s.mode == Mode::Always || (s.mode == Mode::Auto && r.active_area > 0)) ? 1 : 0;
	obs_source_t *parent = obs_filter_get_parent(g->source);
	const char *uuid = obs_source_get_uuid(g->source);
	const char *name = obs_source_get_name(g->source);
	const char *pname = parent ? obs_source_get_name(parent) : nullptr;
	return "{\"id\":" + json::quote(uuid ? uuid : "") + ",\"name\":" + json::quote(name ? name : "") +
	       ",\"source\":" + json::quote(pname ? pname : "") + ",\"mode\":" + std::to_string((int)s.mode) +
	       ",\"max_rate\":" + json::number(s.max_flash_rate) +
	       ",\"trigger\":" + json::number(s.params.trigger_rate / 2.f) + ",\"hold\":" + json::number(s.params.hold_s) +
	       ",\"small_spots\":" + (s.params.min_area <= 0.f ? "true" : "false") +
	       ",\"debug\":" + (s.debug ? "true" : "false") + ",\"rate\":" + json::number(r.max_flash_rate) +
	       ",\"danger\":" + json::number(r.danger_area) + ",\"area\":" + json::number(r.active_area) +
	       ",\"active\":" + std::to_string(active) + "}";
}

std::string state_json()
{
	std::string out = std::string("{\"type\":\"state\",\"plugin\":\"flash-guard\",\"version\":") +
			  json::quote(PLUGIN_VERSION) + ",\"filters\":[";
	std::lock_guard<std::mutex> lock(g_registry_mtx);
	for (size_t i = 0; i < g_filters.size(); i++) {
		if (i)
			out += ',';
		out += filter_json(g_filters[i]);
	}
	return out + "]}";
}

// {"type":"set","id":"<uuid du filtre>","key":"mode","value":1}
void on_web_message(const std::string &text)
{
	std::map<std::string, json::Value> msg;
	if (!json::parse_flat(text, msg) || msg["type"].s != "set")
		return;
	const json::Value &v = msg["value"];
	std::lock_guard<std::mutex> lock(g_registry_mtx);
	for (FlashGuard *g : g_filters) {
		const char *uuid = obs_source_get_uuid(g->source);
		if (uuid && msg["id"].s == uuid)
			apply_command(g, msg["key"].s, v.type == json::Value::String ? &v.s : nullptr, v.n);
	}
}

// La page commune de Gentle Stream, intégrée au binaire.
bool get_web_file(const std::string &path, WebServer::File &out)
{
	if (path != "/")
		return false;
	out.content.assign(gentle::web_page(), gentle::web_page_size());
	out.content_type = "text/html; charset=utf-8";
	return true;
}

void register_filter(FlashGuard *g)
{
	std::lock_guard<std::mutex> lock(g_registry_mtx);
	g_filters.push_back(g);
}

void unregister_filter(FlashGuard *g)
{
	std::lock_guard<std::mutex> lock(g_registry_mtx);
	g_filters.erase(std::remove(g_filters.begin(), g_filters.end(), g), g_filters.end());
}

// Le serveur vit autant que le plugin : la page reste joignable même sans filtre (elle affiche alors comment
// en ajouter un), sinon le dock afficherait une erreur et ne réessaierait jamais.
void start_web()
{
	std::lock_guard<std::mutex> lock(g_web_mtx);
	if (g_web.running())
		return;
	WebServer::Handlers h;
	h.get_file = get_web_file;
	h.on_message = on_web_message;
	h.on_tick = state_json;
	h.on_connect = state_json;
	g_web.set_sibling_ports(gentle::kSiblingLo, gentle::kSiblingHi);
	g_web_error = g_web.start(kWebPort, kWebTries, h, 100);
	if (g_web_error.empty())
		obs_log(LOG_INFO, "control page on http://127.0.0.1:%d/", g_web.port());
	else
		obs_log(LOG_WARNING, "control page: %s", g_web_error.c_str());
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
	// par défaut, critère de surface de la WCAG ; « small_spots » atténue aussi les petites zones
	s.params.min_area = obs_data_get_bool(settings, "small_spots") ? 0.f : 0.25f;
	s.debug = obs_data_get_bool(settings, "debug");
	s.osc = obs_data_get_bool(settings, "osc");
	s.osc_prefix = obs_data_get_string(settings, "osc_address");
	while (!s.osc_prefix.empty() && s.osc_prefix.back() == '/')
		s.osc_prefix.pop_back();
	if (s.osc_prefix.empty() || s.osc_prefix[0] != '/')
		s.osc_prefix = "/" + s.osc_prefix;

	// sortie
	const std::string host = obs_data_get_string(settings, "osc_host");
	const int port = s.osc ? (int)obs_data_get_int(settings, "osc_port") : 0;
	if (port != g->tx_port || host != g->tx_host) {
		std::string error;
		if (port) {
			error = g->osc.open(host, port);
			if (!error.empty())
				obs_log(LOG_WARNING, "OSC output: %s", error.c_str());
		} else {
			g->osc.close();
		}
		g->tx_host = host;
		g->tx_port = error.empty() ? port : 0;
		std::lock_guard<std::mutex> lock(g->settings_mtx);
		g->osc_error = error;
	}

	// entrée
	const bool rx_on = obs_data_get_bool(settings, "osc_in");
	const int rx_port = rx_on ? (int)obs_data_get_int(settings, "osc_in_port") : 0;
	const bool rx_any = obs_data_get_bool(settings, "osc_in_any");
	if (rx_port != g->rx_port || rx_any != g->rx_any) {
		std::string error;
		g->rx.stop();
		if (rx_port) {
			error = g->rx.start(rx_port, rx_any, [g](const OscMessage &m) { on_osc(g, m); });
			if (error.empty())
				obs_log(LOG_INFO, "OSC input on %s:%d", rx_any ? "*" : "127.0.0.1", rx_port);
			else
				obs_log(LOG_WARNING, "OSC input: %s", error.c_str());
		}
		g->rx_port = error.empty() ? rx_port : 0;
		g->rx_any = rx_any;
		std::lock_guard<std::mutex> lock(g->settings_mtx);
		g->rx_error = error;
	}

	{
		std::lock_guard<std::mutex> lock(g->settings_mtx);
		g->settings = s;
	}
	send_settings(g, s);
	g->force_publish = true; // renvoie aussi l'état au prochain rendu
}

void fg_defaults(obs_data_t *settings)
{
	obs_data_set_default_int(settings, "mode", (int)Mode::Auto);
	obs_data_set_default_double(settings, "max_rate", 2.0);
	obs_data_set_default_double(settings, "trigger", 2.0);
	obs_data_set_default_double(settings, "hold", 1.5);
	obs_data_set_default_bool(settings, "small_spots", false);
	obs_data_set_default_bool(settings, "debug", false);
	obs_data_set_default_bool(settings, "osc", false);
	obs_data_set_default_string(settings, "osc_host", "127.0.0.1");
	obs_data_set_default_int(settings, "osc_port", 9000);
	obs_data_set_default_string(settings, "osc_address", "/obs/flash");
	obs_data_set_default_bool(settings, "osc_in", false);
	obs_data_set_default_int(settings, "osc_in_port", 9001);
	obs_data_set_default_bool(settings, "osc_in_any", false);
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
	// adresse de la page de contrôle, à ajouter comme dock dans OBS
	{
		std::lock_guard<std::mutex> lock(g_web_mtx);
		if (g_web.running()) {
			const std::string url = "http://127.0.0.1:" + std::to_string(g_web.port()) + "/";
			const std::string info = std::string(obs_module_text("ControlPage")) + " " + url;
			obs_properties_add_text(props, "control_page", info.c_str(), OBS_TEXT_INFO);
		} else if (!g_web_error.empty()) {
			const std::string info = std::string(obs_module_text("ControlPageError")) + " " + g_web_error;
			obs_property_t *p = obs_properties_add_text(props, "control_page", info.c_str(), OBS_TEXT_INFO);
			obs_property_text_set_info_type(p, OBS_TEXT_INFO_WARNING);
		}
	}

	obs_property_list_add_int(mode, obs_module_text("Mode.Off"), (int)Mode::Off);

	obs_properties_add_float_slider(props, "max_rate", obs_module_text("MaxRate"), 0.5, 3.0, 0.5);
	obs_properties_add_float_slider(props, "trigger", obs_module_text("Trigger"), 1.0, 3.0, 0.5);
	obs_properties_add_float_slider(props, "hold", obs_module_text("Hold"), 0.5, 5.0, 0.5);
	obs_properties_add_bool(props, "small_spots", obs_module_text("SmallSpots"));
	obs_properties_add_bool(props, "debug", obs_module_text("Debug"));

	std::string osc_error, rx_error;
	if (g) {
		std::lock_guard<std::mutex> lock(g->settings_mtx);
		osc_error = g->osc_error;
		rx_error = g->rx_error;
	}

	obs_properties_add_text(props, "osc_address", obs_module_text("OscAddress"), OBS_TEXT_DEFAULT);

	obs_properties_t *osc = obs_properties_create();
	if (!osc_error.empty()) {
		obs_property_t *p = obs_properties_add_text(osc, "osc_error", osc_error.c_str(), OBS_TEXT_INFO);
		obs_property_text_set_info_type(p, OBS_TEXT_INFO_ERROR);
	}
	obs_properties_add_text(osc, "osc_host", obs_module_text("OscHost"), OBS_TEXT_DEFAULT);
	obs_properties_add_int(osc, "osc_port", obs_module_text("OscPort"), 1, 65535, 1);
	obs_properties_add_group(props, "osc", obs_module_text("Osc"), OBS_GROUP_CHECKABLE, osc);

	obs_properties_t *in = obs_properties_create();
	if (!rx_error.empty()) {
		obs_property_t *p = obs_properties_add_text(in, "osc_in_error", rx_error.c_str(), OBS_TEXT_INFO);
		obs_property_text_set_info_type(p, OBS_TEXT_INFO_ERROR);
	}
	obs_properties_add_int(in, "osc_in_port", obs_module_text("OscPort"), 1, 65535, 1);
	obs_properties_add_bool(in, "osc_in_any", obs_module_text("OscInAny"));
	obs_properties_add_group(props, "osc_in", obs_module_text("OscIn"), OBS_GROUP_CHECKABLE, in);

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
		g->p_hold = gs_effect_get_param_by_name(g->effect, "hold_image");
	}
	g->input_tr = gs_texrender_create(GS_RGBA, GS_ZS_NONE);
	g->grid_tr = gs_texrender_create(GS_RGBA, GS_ZS_NONE);
	g->hist[0] = gs_texrender_create(GS_RGBA16F, GS_ZS_NONE);
	g->hist[1] = gs_texrender_create(GS_RGBA16F, GS_ZS_NONE);
	g->hold[0] = gs_texrender_create(GS_RGBA16F, GS_ZS_NONE);
	g->hold[1] = gs_texrender_create(GS_RGBA16F, GS_ZS_NONE);
	obs_leave_graphics();
	bfree(path);

	fg_update(g, settings);
	register_filter(g);
	return g;
}

void fg_destroy(void *data)
{
	auto *g = static_cast<FlashGuard *>(data);
	// d'abord : les threads de la page et de l'OSC appellent obs_source_update sur cette source
	unregister_filter(g);
	g->rx.stop();
	obs_enter_graphics();
	free_buffers(g);
	gs_texrender_destroy(g->input_tr);
	gs_texrender_destroy(g->grid_tr);
	gs_texrender_destroy(g->hist[0]);
	gs_texrender_destroy(g->hist[1]);
	gs_texrender_destroy(g->hold[0]);
	gs_texrender_destroy(g->hold[1]);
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
			hold_means(g, s, dt);
			mitigate(g, in_tex, s, dt);
		}
		gs_enable_framebuffer_srgb(prev_srgb);
		{
			std::lock_guard<std::mutex> lock(g->settings_mtx);
			g->report = g->detector.report();
		}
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

// Appelé au déchargement du module : le serveur ne doit pas survivre au code qu'il exécute.
extern "C" void flash_guard_startup(void)
{
	start_web();
}

extern "C" void flash_guard_shutdown(void)
{
	std::lock_guard<std::mutex> lock(g_web_mtx);
	g_web.stop();
}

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
