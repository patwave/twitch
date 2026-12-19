-- Lance la musique du stream au chargement d'OBS : le moteur audio Pd (pd/stream.pd, via `bank pd`), puis
-- le serveur de musique (osc/, en F#), que le dock « Music » pilote (http://127.0.0.1:3000/music.html).
--
-- Pd est lancé depuis OBS parce que la source « Capture audio macOS » ne propose que les applications dont
-- une fenêtre est visible, et qu'une application qui démarre ouvre ses fenêtres sur le bureau actif : celui
-- d'OBS. Rien n'est relancé s'il tourne déjà (un second stream.pd se disputerait le port 9000, un second
-- serveur le port 3000). Le serveur n'est pas arrêté quand OBS se ferme.
--
-- Installation : OBS > Outils > Scripts > « + », choisir ce fichier. Les commandes passent par un shell de
-- connexion (zsh -l), pour trouver `bank` et `dotnet` dans le PATH de l'utilisateur. Le dépôt est retrouvé
-- depuis l'emplacement de ce script (obs/scripts/) ; journal du serveur : $TMPDIR/music-server.log.

obs = obslua

local pd_command = "bank pd"
local at_startup = true
local server_port = 3000

-- Lance une commande dans un shell de connexion, sans attendre ; rend le code de sortie si `wait`.
local function shell(command, wait)
	local quoted = "'" .. command:gsub("'", "'\\''") .. "'"
	local line = "/bin/zsh -lc " .. quoted .. (wait and " >/dev/null 2>&1" or " >/dev/null 2>&1 &")
	-- LuaJIT (OBS) rend le code de sortie (0), Lua 5.2+ rend true
	local status = os.execute(line)
	return status == 0 or status == true
end

local function pd_running()
	-- le moteur s'appelle « pd » (Contents/Resources/bin/pd), l'interface « Pd »
	return shell("/usr/bin/pgrep -x pd", true)
end

local function server_running()
	return shell("/usr/bin/curl -sf -o /dev/null --max-time 1 http://127.0.0.1:" .. server_port .. "/health", true)
end

local function repo_root()
	-- script_path() : le dossier de ce script, avec la barre finale (…/obs/scripts/)
	return script_path() .. "../.."
end

local function open_pd()
	if pd_running() then
		obs.script_log(obs.LOG_INFO, "Pd is already running")
		return
	end
	obs.script_log(obs.LOG_INFO, "opening Pd: " .. pd_command)
	shell(pd_command, false)
end

local function start_server()
	if server_running() then
		obs.script_log(obs.LOG_INFO, "music server already answers on port " .. server_port)
		return
	end
	-- depuis osc/ : le serveur y lit son .env
	local osc = repo_root() .. "/osc"
	obs.script_log(obs.LOG_INFO, "starting the music server in " .. osc)
	shell("cd \"" .. osc .. "\" && PORT=" .. server_port .. " dotnet run -c Release > \"$TMPDIR/music-server.log\" 2>&1", false)
end

function script_description()
	return "Starts the stream's music when OBS starts: Pd (bank pd), on OBS's desktop so that macOS Audio "
		.. "Capture lists it, then the music server, piloted by the Music dock (http://127.0.0.1:"
		.. server_port .. "/music.html). Nothing already running is started again."
end

function script_properties()
	local props = obs.obs_properties_create()
	obs.obs_properties_add_text(props, "pd_command", "Pd command", obs.OBS_TEXT_DEFAULT)
	obs.obs_properties_add_int(props, "server_port", "Server port", 1024, 65535, 1)
	obs.obs_properties_add_bool(props, "at_startup", "Start when OBS starts")
	obs.obs_properties_add_button(props, "open_pd", "Open Pd", function()
		open_pd()
		return false
	end)
	obs.obs_properties_add_button(props, "start_server", "Start server", function()
		start_server()
		return false
	end)
	return props
end

function script_defaults(settings)
	obs.obs_data_set_default_string(settings, "pd_command", "bank pd")
	obs.obs_data_set_default_int(settings, "server_port", 3000)
	obs.obs_data_set_default_bool(settings, "at_startup", true)
end

function script_update(settings)
	pd_command = obs.obs_data_get_string(settings, "pd_command")
	server_port = obs.obs_data_get_int(settings, "server_port")
	at_startup = obs.obs_data_get_bool(settings, "at_startup")
end

function script_load(settings)
	script_update(settings)
	if at_startup then
		open_pd()
		start_server()
	end
end
