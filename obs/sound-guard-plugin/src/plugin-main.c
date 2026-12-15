/*
Sound Guard — atténuation des passages difficiles pour les personnes hyperacousiques (filtre OBS)
Copyright (C) 2026 patwave

This program is free software; you can redistribute it and/or modify
it under the terms of the GNU General Public License as published by
the Free Software Foundation; either version 2 of the License, or
(at your option) any later version.

This program is distributed in the hope that it will be useful,
but WITHOUT ANY WARRANTY; without even the implied warranty of
MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
GNU General Public License for more details.

You should have received a copy of the GNU General Public License along
with this program. If not, see <https://www.gnu.org/licenses/>
*/

#include <obs-module.h>
#include <plugin-support.h>

OBS_DECLARE_MODULE()
OBS_MODULE_USE_DEFAULT_LOCALE(PLUGIN_NAME, "en-US")

extern struct obs_source_info sound_guard_filter_info;
extern void sound_guard_startup(void);
extern void sound_guard_shutdown(void);

bool obs_module_load(void)
{
	obs_register_source(&sound_guard_filter_info);
	sound_guard_startup();
	obs_log(LOG_INFO, "plugin loaded successfully (version %s)", PLUGIN_VERSION);
	return true;
}

void obs_module_unload(void)
{
	sound_guard_shutdown();
	obs_log(LOG_INFO, "plugin unloaded");
}
