#include "settings-io.hpp"

#include "json-lite.hpp"

#include <cstdio>
#include <map>

namespace sound_guard {

namespace {

constexpr const char *kFormat = "sound-guard-settings";
constexpr int kVersion = 1;

#define NUM(k, member, lo, hi, unit, help) \
	Field{k, false, [](Settings &s) -> double & { return s.member; }, nullptr, lo, hi, unit, help}
#define FLAG(k, member, help) Field{k, true, nullptr, [](Settings &s) -> bool & { return s.member; }, 0, 1, "", help}

// Les bornes écartent les valeurs absurdes ou dangereuses (taux < 1, vitesse nulle…), pas les choix
// discutables : les bornes plus étroites des curseurs d'OBS viendront avec le filtre.
const std::vector<Field> kFields = {
	NUM("lookahead_ms", lookahead_ms, 2, 100, "ms", "Added latency; the reduction is in place before an attack arrives."),

	FLAG("rise_enabled", rise_enabled, "Limit sudden rises (startle)."),
	NUM("rise_db_per_s", rise_db_per_s, 10, 2000, "dB/s", "How fast the level may rise above the floor."),
	NUM("rise_floor_lu", rise_floor_lu, -40, 0, "LU", "Below this level, relative to the reference, rises are free."),
	NUM("rise_tolerance_db", rise_tolerance_db, 0, 12, "dB", "Fluctuations this close to the held level are not limited."),
	NUM("rise_hold_s", rise_hold_s, 0, 30, "s", "A level once reached stays allowed this long."),
	NUM("rise_fall_db_per_s", rise_fall_db_per_s, 0.5, 200, "dB/s", "Then the allowed level falls at this speed."),
	NUM("fast_window_ms", fast_window_ms, 2, 100, "ms", "Window of the fast level used against rises."),

	FLAG("ceiling_enabled", ceiling_enabled, "Cap loud passages relative to the reference."),
	NUM("ceiling_lu", ceiling_lu, 0, 30, "LU", "Ceiling above the reference."),
	NUM("ceiling_ratio", ceiling_ratio, 1, 100, ":1", "Ratio above the ceiling."),
	NUM("ceiling_release_db_per_s", ceiling_release_db_per_s, 0.1, 100, "dB/s", "How fast the gain comes back after a loud passage."),

	NUM("reference_window_s", reference_window_s, 10, 1800, "s", "Length of the sliding reference (median loudness)."),
	NUM("reference_gate_lufs", reference_gate_lufs, -90, -20, "LUFS", "Quieter moments do not enter the reference."),
	NUM("initial_reference_lufs", initial_reference_lufs, -60, 0, "LUFS", "Reference used until enough has been measured."),
	NUM("reference_warmup_s", reference_warmup_s, 0, 600, "s", "Measured time needed before the reference is trusted."),

	FLAG("highs_enabled", highs_enabled, "Dynamic EQ on harsh highs."),
	NUM("high_freq_1", high_freqs[0], 500, 16000, "Hz", "Centre of high band 1."),
	NUM("high_freq_2", high_freqs[1], 500, 16000, "Hz", "Centre of high band 2."),
	NUM("high_freq_3", high_freqs[2], 500, 16000, "Hz", "Centre of high band 3."),
	NUM("high_freq_4", high_freqs[3], 500, 16000, "Hz", "Centre of high band 4."),
	NUM("high_freq_5", high_freqs[4], 500, 20000, "Hz", "Centre of high band 5."),
	NUM("high_freq_6", high_freqs[5], 500, 20000, "Hz", "Centre of high band 6."),
	NUM("high_q", high_q, 0.5, 10, "", "Width of the high bands (higher is narrower)."),
	NUM("high_window_ms", high_window_ms, 5, 500, "ms", "Measurement window of the high bands."),
	NUM("high_margin_db", high_margin_db, -10, 30, "dB", "A band may stand out this much more than in pink noise."),
	NUM("high_gate_lu", high_gate_lu, -40, 10, "LU", "A band quieter than this, relative to the reference, is not judged on how much it stands out."),
	NUM("high_level_lu", high_level_lu, -30, 20, "LU", "A band louder than this, relative to the reference, is cut."),
	NUM("high_ratio", high_ratio, 1, 100, ":1", "Ratio of the high band cuts."),
	NUM("high_max_cut_db", high_max_cut_db, 0, 30, "dB", "Deepest cut in a high band."),
	NUM("high_attack_ms", high_attack_ms, 0.5, 200, "ms", "How fast a high band cut sets in."),
	NUM("high_release_ms", high_release_ms, 10, 5000, "ms", "How fast a high band cut goes away."),
};

#undef NUM
#undef FLAG

std::string fmt(double v)
{
	char buf[32];
	std::snprintf(buf, sizeof buf, "%.6g", v);
	return buf;
}

} // namespace

const std::vector<Field> &settings_fields()
{
	return kFields;
}

const char *preset_name(Preset p)
{
	return p == Preset::protect ? "protect" : p == Preset::balanced ? "balanced" : "gentle";
}

bool preset_from_name(const std::string &name, Preset &out)
{
	if (name == "gentle")
		out = Preset::gentle;
	else if (name == "balanced")
		out = Preset::balanced;
	else if (name == "protect")
		out = Preset::protect;
	else
		return false;
	return true;
}

std::string settings_to_json(const Settings &s, Preset base)
{
	Settings copy = s;
	std::string out = "{\n";
	out += "  \"format\": " + json::quote(kFormat) + ",\n";
	out += "  \"version\": " + std::to_string(kVersion) + ",\n";
	out += "  \"preset\": " + json::quote(preset_name(base));
	for (const Field &f : kFields) {
		out += ",\n  " + json::quote(f.key) + ": ";
		out += f.is_flag ? (f.flag(copy) ? "true" : "false") : fmt(f.number(copy));
	}
	return out + "\n}\n";
}

bool settings_from_json(const std::string &text, Settings &out, Preset &preset, std::string &error)
{
	std::map<std::string, json::Value> obj;
	if (!json::parse_flat(text, obj)) {
		error = "not a flat JSON object";
		return false;
	}
	auto it = obj.find("format");
	if (it != obj.end() && (it->second.type != json::Value::String || it->second.s != kFormat)) {
		error = "\"format\" must be \"" + std::string(kFormat) + "\"";
		return false;
	}
	it = obj.find("version");
	if (it != obj.end() && (it->second.type != json::Value::Number || it->second.n > kVersion)) {
		error = "unsupported \"version\" (this tool reads version " + std::to_string(kVersion) + ")";
		return false;
	}
	preset = Preset::gentle;
	it = obj.find("preset");
	if (it != obj.end() && (it->second.type != json::Value::String || !preset_from_name(it->second.s, preset))) {
		error = "\"preset\" must be \"gentle\", \"balanced\" or \"protect\"";
		return false;
	}
	Settings s = Settings::from_preset(preset);
	for (const auto &[key, v] : obj) {
		if (key == "format" || key == "version" || key == "preset")
			continue;
		const Field *field = nullptr;
		for (const Field &f : kFields)
			if (key == f.key)
				field = &f;
		if (!field) {
			error = "unknown setting \"" + key + "\"";
			return false;
		}
		if (field->is_flag) {
			if (v.type != json::Value::Bool) {
				error = "\"" + key + "\" must be true or false";
				return false;
			}
			field->flag(s) = v.n != 0;
		} else {
			if (v.type != json::Value::Number) {
				error = "\"" + key + "\" must be a number";
				return false;
			}
			if (v.n < field->min || v.n > field->max) {
				error = "\"" + key + "\" = " + fmt(v.n) + " is out of range [" + fmt(field->min) + ", " +
					fmt(field->max) + "]";
				return false;
			}
			field->number(s) = v.n;
		}
	}
	out = s;
	return true;
}

} // namespace sound_guard
