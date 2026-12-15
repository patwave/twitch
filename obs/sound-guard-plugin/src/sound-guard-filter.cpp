// Filtre audio OBS « Sound Guard » : atténue les passages difficiles pour les personnes hyperacousiques
// (attaques brutales, excursions de niveau, aigus agressifs), sans toucher au reste. Le traitement est
// celui de sound-guard-core.cpp, le même que l'outil d'analyse hors ligne.
//
// Fils d'exécution :
// - filter_audio tourne dans le fil audio d'OBS : seul lui touche au Processor ;
// - update tourne au tick d'OBS : il prépare les réglages, que le fil audio reprend au bloc suivant ;
// - l'écoute OSC a son fil : elle ne touche à rien, elle passe par obs_source_update.
// Les réglages OBS portent les mêmes clés que le fichier de réglages (settings-io.cpp).

#include <obs-module.h>
#include <media-io/audio-io.h>

#include <plugin-support.h>

#include "gentle-web.hpp"
#include "json-lite.hpp"
#include "osc-receiver.hpp"
#include "osc-sender.hpp"
#include "settings-io.hpp"
#include "sound-guard-core.hpp"
#include "web-server.hpp"

#include <algorithm>
#include <atomic>
#include <cmath>
#include <map>
#include <memory>
#include <mutex>
#include <string>
#include <vector>

using namespace sound_guard;

namespace {

constexpr double kOscPeriod = 0.1; // secondes de son entre deux envois OSC
constexpr const char *kCustom = "custom";

// Curseurs principaux : bornes plus étroites que celles du fichier (qui écartent seulement l'absurde).
struct MainSlider {
	const char *key;
	double min, max, step;
};
const MainSlider kMain[] = {
	{"lookahead_ms", 10, 50, 1},
	{"rise_db_per_s", 40, 400, 10},
	{"ceiling_lu", 2, 14, 0.5},
	{"high_level_lu", -12, 3, 0.5},
};

bool is_main(const char *key)
{
	for (const MainSlider &m : kMain)
		if (std::string(key) == m.key)
			return true;
	return std::string(key) == "rise_enabled" || std::string(key) == "ceiling_enabled" ||
	       std::string(key) == "highs_enabled";
}

struct Meter { // agrégé sur une période d'envoi
	double gain = 0, rise = 0, ceiling = 0, highs = 0, momentary = -200, reference = 0;
	std::array<double, kHighBands> bands{};
	double t0 = 0;
	explicit Meter(double t) : t0(t) {}
};

struct SoundGuard {
	obs_source_t *source = nullptr;

	// Réglages préparés par update, repris par le fil audio
	std::mutex mtx;
	Settings pending;
	bool dirty = true;
	bool osc_on = false;
	std::string prefix = "/obs/sound";
	std::string last_preset;         // dernier préréglage vu par update
	std::string ui_preset;            // réglages en vigueur, lus par la page de contrôle
	Settings ui_core;
	Meter shown{0};                    // dernière période mesurée
	bool shown_valid = false;
	std::atomic<bool> refresh_ui{false}; // update est passé en « custom » : la liste doit le montrer
	obs_hotkey_id hotkeys[4] = {OBS_INVALID_HOTKEY_ID, OBS_INVALID_HOTKEY_ID, OBS_INVALID_HOTKEY_ID,
				    OBS_INVALID_HOTKEY_ID};

	// Fil audio seulement
	std::unique_ptr<Processor> proc;
	uint64_t next_ts = 0; // horodatage attendu du bloc suivant
	int gap_logs = 0;      // écarts d'horodatage déjà notés dans le journal
	Meter meter{0};
	bool meter_started = false;
	int last_active = -1;
	std::atomic<bool> force_publish{true}; // demandé par /query depuis le fil OSC

	// OSC : sortie partagée par le fil audio et update, d'où le verrou
	std::mutex osc_mtx;
	OscSender osc;
	std::string tx_host;
	int tx_port = 0;
	OscReceiver rx;
	int rx_port = 0;
	bool rx_any = false;
	std::string osc_error, rx_error; // sous mtx
};

// ---------- réglages ----------

Settings read_core(obs_data_t *d)
{
	Settings s;
	for (const Field &f : settings_fields()) {
		if (f.is_flag)
			f.flag(s) = obs_data_get_bool(d, f.key);
		else
			f.number(s) = std::clamp(obs_data_get_double(d, f.key), f.min, f.max);
	}
	return s;
}

void write_core(obs_data_t *d, const Settings &s)
{
	Settings copy = s;
	for (const Field &f : settings_fields()) {
		if (f.is_flag)
			obs_data_set_bool(d, f.key, f.flag(copy));
		else
			obs_data_set_double(d, f.key, f.number(copy));
	}
}

bool same_core(const Settings &a, const Settings &b)
{
	Settings x = a, y = b;
	for (const Field &f : settings_fields())
		if (f.is_flag ? f.flag(x) != f.flag(y) : f.number(x) != f.number(y))
			return false;
	return true;
}

// Préréglage choisi, ou rien si « custom ».
bool current_preset(obs_data_t *d, Preset &p)
{
	return preset_from_name(obs_data_get_string(d, "preset"), p);
}

// ---------- OSC ----------

void send_settings(SoundGuard *g, obs_data_t *d, const std::string &prefix)
{
	std::lock_guard<std::mutex> lock(g->osc_mtx);
	if (!g->tx_port)
		return;
	g->osc.send_string(prefix + "/preset", obs_data_get_string(d, "preset"));
	for (const Field &f : settings_fields()) {
		if (!is_main(f.key))
			continue;
		if (f.is_flag)
			g->osc.send_int(prefix + "/" + f.key, obs_data_get_bool(d, f.key) ? 1 : 0);
		else
			g->osc.send_float(prefix + "/" + f.key, (float)obs_data_get_double(d, f.key));
	}
}

void publish(SoundGuard *g, const Meter &m, bool force)
{
	std::string prefix;
	{
		std::lock_guard<std::mutex> lock(g->mtx);
		if (!g->osc_on)
			return;
		prefix = g->prefix;
	}
	const double reduction = std::max(-m.gain, -m.highs);
	const int active = reduction > 1.0 ? 1 : 0;
	std::lock_guard<std::mutex> lock(g->osc_mtx);
	if (!g->tx_port)
		return;
	g->osc.send_float(prefix + "/gain", (float)m.gain);
	g->osc.send_float(prefix + "/rise", (float)m.rise);
	g->osc.send_float(prefix + "/ceiling", (float)m.ceiling);
	g->osc.send_float(prefix + "/highs", (float)m.highs);
	g->osc.send_float(prefix + "/momentary", (float)m.momentary);
	g->osc.send_float(prefix + "/reference", (float)m.reference);
	if (force || active != g->last_active)
		g->osc.send_int(prefix + "/active", active);
	g->last_active = active;
}

// Applique une commande (OSC, plus tard la page de contrôle). Ne touche à rien directement : obs_source_update.
// Une valeur qui s'écarte du préréglage fait passer en « custom ».
bool apply_command(SoundGuard *g, const std::string &key, const std::string *str, double num)
{
	obs_data_t *cur = obs_source_get_settings(g->source);
	obs_data_t *d = obs_data_create();
	bool ok = false;
	if (key == "preset") {
		// nom (gentle, balanced, protect, custom) ou indice 0, 1, 2, 3
		Preset p = Preset::gentle;
		const long idx = std::lround(num);
		if (str ? *str == kCustom : idx == 3) {
			obs_data_set_string(d, "preset", kCustom); // update rappelle les réglages personnels
			ok = true;
		} else if (str ? preset_from_name(*str, p) : (idx >= 0 && idx <= 2)) {
			if (!str)
				p = (Preset)idx;
			obs_data_set_string(d, "preset", preset_name(p));
			write_core(d, Settings::from_preset(p));
			ok = true;
		}
	} else {
		for (const Field &f : settings_fields()) {
			if (key != f.key)
				continue;
			if (f.is_flag)
				obs_data_set_bool(d, f.key, num != 0);
			else
				obs_data_set_double(d, f.key, std::clamp(num, f.min, f.max));
			ok = true;
			Preset p;
			if (current_preset(cur, p)) {
				Settings ref = Settings::from_preset(p);
				const bool differs = f.is_flag ? f.flag(ref) != (num != 0)
							       : f.number(ref) != std::clamp(num, f.min, f.max);
				if (differs)
					obs_data_set_string(d, "preset", kCustom);
			}
		}
	}
	if (ok) {
		obs_source_update(g->source, d);
		obs_source_update_properties(g->source); // une fenêtre de propriétés ouverte montre le changement
	}
	obs_data_release(d);
	obs_data_release(cur);
	return ok;
}

void on_osc(SoundGuard *g, const OscMessage &m)
{
	std::string prefix;
	{
		std::lock_guard<std::mutex> lock(g->mtx);
		prefix = g->prefix;
	}
	if (m.address.size() <= prefix.size() + 1 || m.address.compare(0, prefix.size(), prefix) != 0 ||
	    m.address[prefix.size()] != '/')
		return;
	const std::string key = m.address.substr(prefix.size() + 1);
	if (key == "query") {
		obs_data_t *d = obs_source_get_settings(g->source);
		send_settings(g, d, prefix);
		obs_data_release(d);
		g->force_publish = true; // le prochain envoi d'état sera complet
		return;
	}
	if (m.args.empty())
		return;
	const OscArg &a = m.args[0];
	apply_command(g, key, a.type == 's' ? &a.s : nullptr, a.number());
}

// ---------- page de contrôle (serveur commun à tous les filtres du plugin) ----------
//
// Même protocole que Flash Guard (WebSocket /ws) :
//   reçu  : {"type":"state","plugin":"sound-guard","version":…,"filters":[{…}]}
//   envoi : {"type":"set","id":"<uuid>","key":"preset|<clé de réglage>","value":<nombre ou chaîne>}

std::mutex g_registry_mtx; // protège g_filters ; tenu pendant qu'on lit un filtre depuis le serveur
std::vector<SoundGuard *> g_filters;
std::mutex g_web_mtx;
WebServer g_web;
std::string g_web_error;

std::string bool_json(bool b)
{
	return b ? "true" : "false";
}

std::string filter_json(SoundGuard *g)
{
	std::string preset;
	Settings s;
	Meter m{0};
	bool valid;
	{
		std::lock_guard<std::mutex> lock(g->mtx);
		preset = g->ui_preset;
		s = g->ui_core;
		m = g->shown;
		valid = g->shown_valid;
	}
	obs_source_t *parent = obs_filter_get_parent(g->source);
	const char *uuid = obs_source_get_uuid(g->source);
	const char *name = obs_source_get_name(g->source);
	const char *pname = parent ? obs_source_get_name(parent) : nullptr;
	std::string bands = "[";
	for (int b = 0; b < kHighBands; ++b)
		bands += (b ? "," : "") + json::number(m.bands[size_t(b)]);
	bands += "]";
	std::string freqs = "[";
	for (int b = 0; b < kHighBands; ++b)
		freqs += (b ? "," : "") + json::number(s.high_freqs[size_t(b)]);
	freqs += "]";
	return "{\"id\":" + json::quote(uuid ? uuid : "") + ",\"name\":" + json::quote(name ? name : "") +
	       ",\"source\":" + json::quote(pname ? pname : "") + ",\"enabled\":" +
	       bool_json(obs_source_enabled(g->source)) + ",\"preset\":" + json::quote(preset) +
	       ",\"lookahead_ms\":" + json::number(s.lookahead_ms) + ",\"rise_db_per_s\":" +
	       json::number(s.rise_db_per_s) + ",\"ceiling_lu\":" + json::number(s.ceiling_lu) +
	       ",\"high_level_lu\":" + json::number(s.high_level_lu) + ",\"rise_enabled\":" +
	       bool_json(s.rise_enabled) + ",\"ceiling_enabled\":" + bool_json(s.ceiling_enabled) +
	       ",\"highs_enabled\":" + bool_json(s.highs_enabled) + ",\"live\":" + bool_json(valid) +
	       ",\"gain\":" + json::number(m.gain) + ",\"rise\":" + json::number(m.rise) +
	       ",\"ceiling\":" + json::number(m.ceiling) + ",\"highs\":" + json::number(m.highs) +
	       ",\"bands\":" + bands + ",\"band_freqs\":" + freqs + ",\"momentary\":" + json::number(m.momentary) +
	       ",\"reference\":" + json::number(m.reference) + "}";
}

// Bornes des curseurs principaux : la page les reçoit plutôt que de les recopier.
std::string sliders_json()
{
	std::string out = "[";
	bool first = true;
	for (const MainSlider &m : kMain) {
		for (const Field &f : settings_fields()) {
			if (std::string(m.key) != f.key)
				continue;
			out += std::string(first ? "" : ",") + "{\"key\":" + json::quote(f.key) +
			       ",\"min\":" + json::number(m.min) + ",\"max\":" + json::number(m.max) +
			       ",\"step\":" + json::number(m.step) + ",\"unit\":" + json::quote(f.unit) +
			       ",\"help\":" + json::quote(f.help) + "}";
			first = false;
		}
	}
	return out + "]";
}

std::string state_json()
{
	std::string out = std::string("{\"type\":\"state\",\"plugin\":\"sound-guard\",\"version\":") +
			  json::quote(PLUGIN_VERSION) + ",\"sliders\":" + sliders_json() + ",\"filters\":[";
	std::lock_guard<std::mutex> lock(g_registry_mtx);
	for (size_t i = 0; i < g_filters.size(); i++)
		out += (i ? "," : "") + filter_json(g_filters[i]);
	return out + "]}";
}

void on_web_message(const std::string &text)
{
	std::map<std::string, json::Value> msg;
	if (!json::parse_flat(text, msg) || msg["type"].s != "set")
		return;
	const json::Value &v = msg["value"];
	std::lock_guard<std::mutex> lock(g_registry_mtx);
	for (SoundGuard *g : g_filters) {
		const char *uuid = obs_source_get_uuid(g->source);
		if (uuid && msg["id"].s == uuid)
			apply_command(g, msg["key"].s, v.type == json::Value::String ? &v.s : nullptr, v.n);
	}
}

bool get_web_file(const std::string &path, WebServer::File &out)
{
	if (path != "/")
		return false;
	out.content.assign(gentle::web_page(), gentle::web_page_size());
	out.content_type = "text/html; charset=utf-8";
	return true;
}

void register_filter(SoundGuard *g)
{
	std::lock_guard<std::mutex> lock(g_registry_mtx);
	g_filters.push_back(g);
}

void unregister_filter(SoundGuard *g)
{
	std::lock_guard<std::mutex> lock(g_registry_mtx);
	g_filters.erase(std::remove(g_filters.begin(), g_filters.end(), g), g_filters.end());
}

// ---------- callbacks OBS ----------

const char *sg_get_name(void *)
{
	return obs_module_text("SoundGuard");
}

void sg_update(void *data, obs_data_t *settings)
{
	auto *g = static_cast<SoundGuard *>(data);

	// OBS appelle update dès qu'un contrôle change, avant les rappels « modified » : les champs peuvent
	// être en retard sur la liste (préréglage tout juste choisi), ou la liste en retard sur les champs (curseur
	// tout juste déplacé). On tranche ici, sans dépendre de l'ordre des rappels.
	Settings core = read_core(settings);
	std::string preset = obs_data_get_string(settings, "preset");
	{
		std::lock_guard<std::mutex> lock(g->mtx);
		Preset p;
		bool from_field = false;
		if (preset_from_name(preset, p)) {
			const Settings ref = Settings::from_preset(p);
			if (!same_core(core, ref)) {
				if (preset != g->last_preset) { // préréglage choisi : ses valeurs l'emportent
					core = ref;
					write_core(settings, ref);
				} else { // un champ s'en écarte
					preset = kCustom;
					from_field = true;
					obs_data_set_string(settings, "preset", kCustom);
					g->refresh_ui = true;
				}
			}
		}
		// « custom » est un préréglage à part entière : il garde les derniers réglages personnels
		// (custom_values, au format du fichier de réglages), rappelés quand on le choisit.
		if (preset == kCustom) {
			const bool chosen = g->last_preset != kCustom && !from_field;
			const char *saved = obs_data_get_string(settings, "custom_values");
			Settings restored;
			Preset base;
			std::string error;
			if (chosen && *saved && settings_from_json(saved, restored, base, error)) {
				core = restored;
				write_core(settings, core);
			} else {
				const std::string json = settings_to_json(core, Preset::gentle);
				if (json != saved)
					obs_data_set_string(settings, "custom_values", json.c_str());
			}
		}
		g->last_preset = preset;
		g->ui_preset = preset;
		g->ui_core = core;
	}
	const bool osc_on = obs_data_get_bool(settings, "osc");
	std::string prefix = obs_data_get_string(settings, "osc_address");
	while (!prefix.empty() && prefix.back() == '/')
		prefix.pop_back();
	if (prefix.empty() || prefix[0] != '/')
		prefix = "/" + prefix;

	// sortie OSC
	const std::string host = obs_data_get_string(settings, "osc_host");
	const int port = osc_on ? (int)obs_data_get_int(settings, "osc_port") : 0;
	std::string tx_error;
	bool tx_changed = false;
	{
		std::lock_guard<std::mutex> lock(g->osc_mtx);
		if (port != g->tx_port || host != g->tx_host) {
			tx_changed = true;
			if (port) {
				tx_error = g->osc.open(host, port);
				if (!tx_error.empty())
					obs_log(LOG_WARNING, "OSC output: %s", tx_error.c_str());
			} else {
				g->osc.close();
			}
			g->tx_host = host;
			g->tx_port = tx_error.empty() ? port : 0;
		}
	}

	// entrée OSC
	const bool rx_on = obs_data_get_bool(settings, "osc_in");
	const int rx_port = rx_on ? (int)obs_data_get_int(settings, "osc_in_port") : 0;
	const bool rx_any = obs_data_get_bool(settings, "osc_in_any");
	std::string rx_error;
	bool rx_changed = false;
	if (rx_port != g->rx_port || rx_any != g->rx_any) {
		rx_changed = true;
		g->rx.stop();
		if (rx_port) {
			rx_error = g->rx.start(rx_port, rx_any, [g](const OscMessage &m) { on_osc(g, m); });
			if (rx_error.empty())
				obs_log(LOG_INFO, "OSC input on %s:%d", rx_any ? "*" : "127.0.0.1", rx_port);
			else
				obs_log(LOG_WARNING, "OSC input: %s", rx_error.c_str());
		}
		g->rx_port = rx_error.empty() ? rx_port : 0;
		g->rx_any = rx_any;
	}

	{
		std::lock_guard<std::mutex> lock(g->mtx);
		g->pending = core;
		g->dirty = true;
		g->osc_on = osc_on;
		g->prefix = prefix;
		if (tx_changed)
			g->osc_error = tx_error;
		if (rx_changed)
			g->rx_error = rx_error;
	}
	send_settings(g, settings, prefix);
}

void sg_defaults(obs_data_t *settings)
{
	obs_data_set_default_string(settings, "preset", preset_name(Preset::gentle));
	Settings s = Settings::from_preset(Preset::gentle);
	for (const Field &f : settings_fields()) {
		if (f.is_flag)
			obs_data_set_default_bool(settings, f.key, f.flag(s));
		else
			obs_data_set_default_double(settings, f.key, f.number(s));
	}
	obs_data_set_default_bool(settings, "osc", false);
	obs_data_set_default_string(settings, "osc_host", "127.0.0.1");
	obs_data_set_default_int(settings, "osc_port", 9000);
	obs_data_set_default_string(settings, "osc_address", "/obs/sound");
	obs_data_set_default_bool(settings, "osc_in", false);
	obs_data_set_default_int(settings, "osc_in_port", 9004); // Flash Guard écoute sur 9001
	obs_data_set_default_bool(settings, "osc_in_any", false);
}

// Rappels d'affichage seulement : update a déjà tranché (voir sg_update). Choisir un préréglage recopie ses
// valeurs et rafraîchit les curseurs.
bool preset_modified(obs_properties_t *, obs_property_t *, obs_data_t *settings)
{
	Preset p;
	if (current_preset(settings, p)) {
		const Settings target = Settings::from_preset(p);
		if (!same_core(read_core(settings), target))
			write_core(settings, target);
	}
	return true; // « custom » aussi : update vient d'y rappeler les réglages personnels
}

// Toucher un champ à la main fait passer en « custom » s'il s'écarte du préréglage ; si update l'a déjà fait,
// il ne reste qu'à rafraîchir la liste.
bool field_modified(void *priv, obs_properties_t *, obs_property_t *, obs_data_t *settings)
{
	auto *g = static_cast<SoundGuard *>(priv);
	if (g && g->refresh_ui.exchange(false))
		return true;
	Preset p;
	if (!current_preset(settings, p))
		return false;
	if (same_core(read_core(settings), Settings::from_preset(p)))
		return false;
	obs_data_set_string(settings, "preset", kCustom);
	return true;
}

obs_property_t *add_field(SoundGuard *g, obs_properties_t *props, const Field &f, double min, double max, double step)
{
	const std::string label = obs_module_text((std::string("Field.") + f.key).c_str());
	obs_property_t *p;
	if (f.is_flag) {
		p = obs_properties_add_bool(props, f.key, label.c_str());
	} else {
		p = obs_properties_add_float_slider(props, f.key, label.c_str(), min, max, step);
		if (*f.unit)
			obs_property_float_set_suffix(p, (std::string(" ") + f.unit).c_str());
	}
	obs_property_set_long_description(p, f.help);
	obs_property_set_modified_callback2(p, field_modified, g);
	return p;
}

double step_for(const Field &f)
{
	const double span = f.max - f.min;
	return span > 1000 ? 10 : span > 100 ? 1 : span > 10 ? 0.5 : 0.05;
}

obs_properties_t *sg_properties(void *data)
{
	auto *g = static_cast<SoundGuard *>(data);
	obs_properties_t *props = obs_properties_create();

	obs_property_t *preset = obs_properties_add_list(props, "preset", obs_module_text("Preset"),
							 OBS_COMBO_TYPE_LIST, OBS_COMBO_FORMAT_STRING);
	obs_property_list_add_string(preset, obs_module_text("Preset.Gentle"), preset_name(Preset::gentle));
	obs_property_list_add_string(preset, obs_module_text("Preset.Balanced"), preset_name(Preset::balanced));
	obs_property_list_add_string(preset, obs_module_text("Preset.Protect"), preset_name(Preset::protect));
	obs_property_list_add_string(preset, obs_module_text("Preset.Custom"), kCustom);
	obs_property_set_modified_callback(preset, preset_modified);

	for (const char *key : {"rise_enabled", "ceiling_enabled", "highs_enabled"})
		for (const Field &f : settings_fields())
			if (std::string(key) == f.key)
				add_field(g, props, f, 0, 1, 1);
	for (const MainSlider &m : kMain)
		for (const Field &f : settings_fields())
			if (std::string(m.key) == f.key)
				add_field(g, props, f, m.min, m.max, m.step);
	obs_properties_add_text(props, "latency_notice", obs_module_text("LatencyNotice"), OBS_TEXT_INFO);

	// adresse de la page de contrôle, à ajouter comme dock dans OBS
	{
		std::lock_guard<std::mutex> lock(g_web_mtx);
		if (g_web.running()) {
			const std::string info = std::string(obs_module_text("ControlPage")) + " http://127.0.0.1:" +
						 std::to_string(g_web.port()) + "/";
			obs_properties_add_text(props, "control_page", info.c_str(), OBS_TEXT_INFO);
		} else if (!g_web_error.empty()) {
			const std::string info = std::string(obs_module_text("ControlPageError")) + " " + g_web_error;
			obs_property_t *p = obs_properties_add_text(props, "control_page", info.c_str(), OBS_TEXT_INFO);
			obs_property_text_set_info_type(p, OBS_TEXT_INFO_WARNING);
		}
	}

	obs_properties_t *adv = obs_properties_create();
	for (const Field &f : settings_fields())
		if (!is_main(f.key))
			add_field(g, adv, f, f.min, f.max, step_for(f));
	obs_properties_add_group(props, "advanced", obs_module_text("Advanced"), OBS_GROUP_NORMAL, adv);

	std::string osc_error, rx_error;
	if (g) {
		std::lock_guard<std::mutex> lock(g->mtx);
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

// Raccourcis clavier OBS, un par préréglage (Réglages → Raccourcis clavier, sous le nom du filtre). Un Stream
// Deck les déclenche par l'action Raccourci d'Elgato, ou par Companion. Appelé dans le fil des raccourcis.
void on_preset_hotkey(void *data, obs_hotkey_id id, obs_hotkey_t *, bool pressed)
{
	auto *g = static_cast<SoundGuard *>(data);
	if (!pressed)
		return;
	for (int i = 0; i < 4; ++i) {
		if (g->hotkeys[i] == id) {
			const std::string name = i == 3 ? kCustom : preset_name((Preset)i);
			apply_command(g, "preset", &name, 0);
		}
	}
}

void *sg_create(obs_data_t *settings, obs_source_t *source)
{
	auto *g = new SoundGuard();
	g->source = source;
	sg_update(g, settings);
	const char *keys[4] = {"Hotkey.Gentle", "Hotkey.Balanced", "Hotkey.Protect", "Hotkey.Custom"};
	for (int i = 0; i < 4; ++i) {
		const std::string id = std::string("sound_guard.preset.") + (i == 3 ? kCustom : preset_name((Preset)i));
		g->hotkeys[i] = obs_hotkey_register_source(source, id.c_str(), obs_module_text(keys[i]), on_preset_hotkey, g);
	}
	register_filter(g);
	return g;
}

void sg_destroy(void *data)
{
	auto *g = static_cast<SoundGuard *>(data);
	unregister_filter(g); // d'abord : le fil de la page lit ce filtre et appelle obs_source_update
	for (obs_hotkey_id id : g->hotkeys)
		if (id != OBS_INVALID_HOTKEY_ID)
			obs_hotkey_unregister(id);
	g->rx.stop(); // d'abord : le fil d'écoute appelle obs_source_update sur cette source
	{
		std::lock_guard<std::mutex> lock(g->osc_mtx);
		g->osc.close();
	}
	delete g;
}

struct obs_audio_data *sg_filter_audio(void *data, struct obs_audio_data *audio)
{
	auto *g = static_cast<SoundGuard *>(data);
	audio_t *out = obs_get_audio();
	const double sr = (double)audio_output_get_sample_rate(out);
	const int channels = (int)audio_output_get_channels(out);
	if (!audio->frames || channels <= 0 || sr <= 0)
		return audio;
	for (int c = 0; c < channels; ++c)
		if (!audio->data[c])
			return audio;

	{
		std::lock_guard<std::mutex> lock(g->mtx);
		if (!g->proc || g->proc->sample_rate() != sr || g->proc->channels() != channels) {
			g->proc = std::make_unique<Processor>(sr, channels, g->pending);
			g->proc->set_observer([g](const HopReport &h) {
				Meter &m = g->meter;
				if (!g->meter_started || h.time_s < m.t0) {
					m = Meter(h.time_s);
					g->meter_started = true;
				}
				m.gain = std::min(m.gain, h.gain_db);
				m.rise = std::min(m.rise, h.rise_db);
				m.ceiling = std::min(m.ceiling, h.ceiling_db);
				for (int b = 0; b < kHighBands; ++b) {
					m.bands[size_t(b)] = std::min(m.bands[size_t(b)], h.band_cut_db[size_t(b)]);
					m.highs = std::min(m.highs, h.band_cut_db[size_t(b)]);
				}
				m.momentary = std::max(m.momentary, h.momentary_lufs);
				m.reference = h.reference_lufs;
				if (h.time_s - m.t0 >= kOscPeriod) {
					{
						std::lock_guard<std::mutex> lock(g->mtx);
						g->shown = m; // pour la page de contrôle
						g->shown_valid = true;
					}
					publish(g, m, g->force_publish.exchange(false));
					m = Meter(h.time_s);
				}
			});
			g->dirty = false;
			obs_log(LOG_INFO, "processing %d channels at %.0f Hz, latency %.1f ms", channels, sr,
				1000.0 * (double)g->proc->latency_frames() / sr);
		} else if (g->dirty) {
			g->proc->set_settings(g->pending);
			g->dirty = false;
		}
	}

	// Coupure du flux (filtre réactivé, source relancée, pause) : après un silence, le niveau permis doit
	// repartir du plancher. Seulement au-delà d'une seconde : les horodatages d'une source comme VLC varient de
	// quelques dizaines de ms, et réinitialiser à chaque écart faisait baisser le son puis revenir (ligne à
	// retard vidée, niveau permis au plancher).
	const uint64_t block_ns = (uint64_t)((double)audio->frames * 1e9 / sr);
	if (g->next_ts) {
		const double gap_ms = ((double)audio->timestamp - (double)g->next_ts) / 1e6;
		const bool reset = std::fabs(gap_ms) > 1000.0;
		if (std::fabs(gap_ms) > 20.0 && g->gap_logs < 30) {
			++g->gap_logs;
			obs_log(LOG_INFO, "audio timestamp gap %.0f ms%s", gap_ms, reset ? ", reset" : "");
		}
		if (reset)
			g->proc->reset(true); // le niveau habituel reste valable
	}
	g->next_ts = audio->timestamp + block_ns;

	g->proc->process(reinterpret_cast<float *const *>(audio->data), audio->frames);
	return audio;
}

} // namespace

// Le serveur vit autant que le module : le dock reste joignable même sans filtre.
extern "C" void sound_guard_startup(void)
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
	g_web_error = g_web.start(gentle::kSoundGuardPort, gentle::kPortTries, h, 100);
	if (g_web_error.empty())
		obs_log(LOG_INFO, "control page on http://127.0.0.1:%d/", g_web.port());
	else
		obs_log(LOG_WARNING, "control page: %s", g_web_error.c_str());
}

extern "C" void sound_guard_shutdown(void)
{
	std::lock_guard<std::mutex> lock(g_web_mtx);
	g_web.stop();
}

extern "C" struct obs_source_info sound_guard_filter_info;

struct obs_source_info sound_guard_filter_info = [] {
	struct obs_source_info info = {};
	info.id = "sound_guard_filter";
	info.type = OBS_SOURCE_TYPE_FILTER;
	info.output_flags = OBS_SOURCE_AUDIO;
	info.get_name = sg_get_name;
	info.create = sg_create;
	info.destroy = sg_destroy;
	info.update = sg_update;
	info.get_defaults = sg_defaults;
	info.get_properties = sg_properties;
	info.filter_audio = sg_filter_audio;
	return info;
}();
