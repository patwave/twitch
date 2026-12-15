// Fichier de réglages de Sound Guard : un objet JSON plat, comme les réglages d'un filtre dans OBS.
// La table des champs est l'unique description des réglages : clé, type, bornes, aide en anglais.
// L'outil d'analyse et le filtre OBS la partagent, pour qu'un réglage passe de l'un à l'autre tel quel.
//
// Lecture : on part du préréglage nommé par "preset" (gentle par défaut), puis chaque clé présente
// remplace la valeur. Une clé inconnue, un mauvais type ou une valeur hors bornes est une erreur.

#pragma once

#include "sound-guard-core.hpp"

#include <string>
#include <vector>

namespace sound_guard {

struct Field {
	const char *key;
	bool is_flag;
	double &(*number)(Settings &); // si !is_flag
	bool &(*flag)(Settings &);     // si is_flag
	double min, max;
	const char *unit;
	const char *help;
};

const std::vector<Field> &settings_fields();

const char *preset_name(Preset p);
bool preset_from_name(const std::string &name, Preset &out);

// Écrit tous les champs, une clé par ligne, dans l'ordre de la table.
std::string settings_to_json(const Settings &s, Preset base);

// preset reçoit le préréglage de base lu dans le fichier.
bool settings_from_json(const std::string &text, Settings &out, Preset &preset, std::string &error);

} // namespace sound_guard
