-- Ouvre le moteur audio Pd (pd/stream.pd, via `bank pd`) au chargement d'OBS.
--
-- Pourquoi depuis OBS : la source « Capture audio macOS » ne propose que les applications dont une
-- fenêtre est visible à l'écran, et une application qui démarre ouvre ses fenêtres sur le bureau
-- actif. Lancé par OBS au démarrage, Pd s'ouvre sur le bureau d'OBS, et la source le retrouve.
-- Si Pd tourne déjà, rien n'est lancé : un second stream.pd se disputerait le port 9000.
--
-- Installation : OBS > Outils > Scripts > « + », choisir ce fichier. La commande se lance dans un
-- shell de connexion (zsh -l), pour trouver `bank` dans le PATH de l'utilisateur.

obs = obslua

local command = "bank pd"
local at_startup = true

local function pd_running()
	-- le moteur s'appelle « pd » (Contents/Resources/bin/pd), l'interface « Pd »
	-- LuaJIT (OBS) rend le code de sortie (0), Lua 5.2+ rend true
	local status = os.execute("/usr/bin/pgrep -x pd >/dev/null 2>&1")
	return status == 0 or status == true
end

local function open_pd()
	if pd_running() then
		obs.script_log(obs.LOG_INFO, "Pd is already running: nothing to open")
		return
	end
	obs.script_log(obs.LOG_INFO, "opening Pd: " .. command)
	-- en arrière-plan : OBS ne doit pas attendre
	os.execute("/bin/zsh -lc '" .. command:gsub("'", "'\\''") .. "' >/dev/null 2>&1 &")
end

function script_description()
	return "Opens the Pd audio engine (bank pd) when OBS starts, on OBS's desktop, "
		.. "so that macOS Audio Capture can list Pd. Does nothing if Pd is already running."
end

function script_properties()
	local props = obs.obs_properties_create()
	obs.obs_properties_add_text(props, "command", "Command", obs.OBS_TEXT_DEFAULT)
	obs.obs_properties_add_bool(props, "at_startup", "Open Pd when OBS starts")
	obs.obs_properties_add_button(props, "open_now", "Open Pd now", function()
		open_pd()
		return false
	end)
	return props
end

function script_defaults(settings)
	obs.obs_data_set_default_string(settings, "command", "bank pd")
	obs.obs_data_set_default_bool(settings, "at_startup", true)
end

function script_update(settings)
	command = obs.obs_data_get_string(settings, "command")
	at_startup = obs.obs_data_get_bool(settings, "at_startup")
end

function script_load(settings)
	script_update(settings)
	if at_startup then
		open_pd()
	end
end
