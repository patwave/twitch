// JSON minimal (copie de celui de Flash Guard) : écriture de chaînes, lecture d'un objet plat
// ({"clé": chaîne | nombre | booléen, …}). Les réglages de Sound Guard sont de cette forme, comme ceux d'OBS.

#pragma once

#include <cstdio>
#include <cstdlib>
#include <map>
#include <string>

namespace json {

inline std::string quote(const std::string &s)
{
	std::string out = "\"";
	for (unsigned char c : s) {
		switch (c) {
		case '"':
			out += "\\\"";
			break;
		case '\\':
			out += "\\\\";
			break;
		case '\n':
			out += "\\n";
			break;
		case '\r':
			out += "\\r";
			break;
		case '\t':
			out += "\\t";
			break;
		default:
			if (c < 0x20) {
				char buf[8];
				snprintf(buf, sizeof buf, "\\u%04x", c);
				out += buf;
			} else {
				out += (char)c;
			}
		}
	}
	return out + "\"";
}

inline std::string number(double v)
{
	char buf[32];
	snprintf(buf, sizeof buf, "%.4g", v);
	return buf;
}

struct Value {
	enum Type { String, Number, Bool } type = String;
	std::string s;
	double n = 0;
};

// Lit un objet plat ; renvoie false si le texte n'en est pas un.
inline bool parse_flat(const std::string &text, std::map<std::string, Value> &out)
{
	size_t i = 0;
	auto ws = [&] {
		while (i < text.size() && (text[i] == ' ' || text[i] == '\n' || text[i] == '\r' || text[i] == '\t'))
			i++;
	};
	auto str = [&](std::string &s) -> bool {
		if (i >= text.size() || text[i] != '"')
			return false;
		i++;
		while (i < text.size() && text[i] != '"') {
			if (text[i] == '\\') {
				if (++i >= text.size())
					return false;
				const char e = text[i];
				s += e == 'n' ? '\n' : e == 't' ? '\t' : e == 'r' ? '\r' : e; // \uXXXX non géré : inutile ici
			} else {
				s += text[i];
			}
			i++;
		}
		if (i >= text.size())
			return false;
		i++;
		return true;
	};
	ws();
	if (i >= text.size() || text[i] != '{')
		return false;
	i++;
	ws();
	if (i < text.size() && text[i] == '}')
		return true;
	for (;;) {
		ws();
		std::string key;
		if (!str(key))
			return false;
		ws();
		if (i >= text.size() || text[i] != ':')
			return false;
		i++;
		ws();
		Value v;
		if (i < text.size() && text[i] == '"') {
			if (!str(v.s))
				return false;
		} else if (text.compare(i, 4, "true") == 0) {
			v.type = Value::Bool;
			v.n = 1;
			i += 4;
		} else if (text.compare(i, 5, "false") == 0) {
			v.type = Value::Bool;
			i += 5;
		} else {
			const char *start = text.c_str() + i;
			char *end = nullptr;
			v.n = std::strtod(start, &end);
			if (end == start)
				return false;
			v.type = Value::Number;
			i += (size_t)(end - start);
		}
		out[key] = v;
		ws();
		if (i < text.size() && text[i] == ',') {
			i++;
			continue;
		}
		if (i < text.size() && text[i] == '}')
			return true;
		return false;
	}
}

} // namespace json
