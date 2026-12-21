-- Lance la musique du stream au chargement d'OBS : le moteur audio Pd (pd/stream.pd, via `bank pd`), puis
-- le serveur de musique (osc/, en F#), que le dock « Music » pilote (http://127.0.0.1:3000/music.html).
--
-- Pd est lancé depuis OBS parce que la source « Capture audio macOS » ne propose que les applications dont
-- une fenêtre est visible, et qu'une application qui démarre ouvre ses fenêtres sur le bureau actif : celui
-- d'OBS. Rien n'est relancé s'il tourne déjà (un second stream.pd se disputerait le port 9000, un second
-- serveur le port 3000). Le serveur n'est pas arrêté quand OBS se ferme. Une fois Pd ouvert, la capture audio
-- qui le vise est rafraîchie : sans ça, elle restait accrochée au Pd précédent (bouton « Refresh Pd audio capture »).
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
	-- stream.pd écoute l'OSC sur le port UDP 9000 : c'est lui qu'on cherche, pas un processus « pd »
	-- quelconque (un Pd sans patch, ou un test sans son, faisait croire que le moteur tournait)
	return shell("/usr/sbin/lsof -nP -iUDP:9000 -t", true)
end

local function server_running()
	return shell("/usr/bin/curl -sf -o /dev/null --max-time 1 http://127.0.0.1:" .. server_port .. "/health", true)
end

local function repo_root()
	-- script_path() : le dossier de ce script, avec la barre finale (…/obs/scripts/)
	return script_path() .. "../.."
end

-- Une capture audio d'application (ScreenCaptureKit) reste accrochée au Pd qu'elle a trouvé : relancé, Pd n'y
-- est plus entendu tant qu'on ne le resélectionne pas dans la source. On fait ce geste : remettre ses réglages à
-- toute capture audio qui vise Pd, ce qui la reconstruit sur le Pd en cours. Rend le nombre de sources.
local function refresh_pd_capture()
	local count = 0
	local sources = obs.obs_enum_sources()
	if sources ~= nil then
		for _, source in ipairs(sources) do
			if obs.obs_source_get_unversioned_id(source) == "sck_audio_capture" then
				local settings = obs.obs_source_get_settings(source)
				local app = obs.obs_data_get_string(settings, "application")
				if app:find("puredata", 1, true) then
					obs.obs_source_update(source, settings)
					count = count + 1
				end
				obs.obs_data_release(settings)
			end
		end
		obs.source_list_release(sources)
	end
	obs.script_log(obs.LOG_INFO, "Pd audio capture refreshed in " .. count .. " source(s)")
	return count
end

-- Après l'ouverture de Pd : attendre que stream.pd réponde (port 9000), au plus 60 s, puis rafraîchir la capture.
local wait_left = 0
local function wait_for_pd()
	wait_left = wait_left - 1
	if pd_running() then
		obs.remove_current_callback()
		refresh_pd_capture()
	elseif wait_left <= 0 then
		obs.remove_current_callback()
		obs.script_log(obs.LOG_WARNING, "stream.pd did not open within 60 s")
	end
end

-- Tampon audio de Pd réglé dans le dock (osc/state/audio-delay-ms, écrit par le serveur) : donné à Pd à son
-- ouverture, la partition est retardée d'autant. Jamais réglé : Pd garde ses propres réglages.
local function audio_delay_option()
	local file = io.open(repo_root() .. "/osc/state/audio-delay-ms", "r")
	if file == nil then return "" end
	local ms = tonumber(file:read("*l") or "")
	file:close()
	if ms == nil or ms < 10 or ms > 2000 then return "" end
	return string.format(" -audiobuf %d", ms)
end

local function open_pd()
	if pd_running() then
		obs.script_log(obs.LOG_INFO, "Pd is already running")
		return
	end
	local command = pd_command .. audio_delay_option()
	obs.script_log(obs.LOG_INFO, "opening Pd: " .. command)
	shell(command, false)
	wait_left = 60
	obs.timer_add(wait_for_pd, 1000)
end

-- Une source Navigateur ouverte avant que le serveur réponde (OBS démarre plus vite que lui) reste sur une page
-- d'erreur : la partition ne s'affichait pas. On recharge les sources qui visent ce poste, comme le bouton
-- « Actualiser le cache de la page actuelle » de leurs propriétés. Rend le nombre de sources.
local function refresh_local_pages()
	local count = 0
	local sources = obs.obs_enum_sources()
	if sources ~= nil then
		for _, source in ipairs(sources) do
			if obs.obs_source_get_unversioned_id(source) == "browser_source" then
				local settings = obs.obs_source_get_settings(source)
				local url = obs.obs_data_get_string(settings, "url")
				obs.obs_data_release(settings)
				if url:find("://127.0.0.1", 1, true) or url:find("://localhost", 1, true) then
					local props = obs.obs_source_properties(source)
					local button = obs.obs_properties_get(props, "refreshnocache")
					if button ~= nil then
						obs.obs_property_button_clicked(button, source)
						count = count + 1
					end
					obs.obs_properties_destroy(props)
				end
			end
		end
		obs.source_list_release(sources)
	end
	obs.script_log(obs.LOG_INFO, "local pages refreshed in " .. count .. " browser source(s)")
	return count
end

-- Attendre que le serveur réponde (compilation comprise), au plus 2 min, puis recharger les pages.
local server_wait_left = 0
local function wait_for_server()
	server_wait_left = server_wait_left - 1
	if server_running() then
		obs.remove_current_callback()
		refresh_local_pages()
	elseif server_wait_left <= 0 then
		obs.remove_current_callback()
		obs.script_log(obs.LOG_WARNING, "the music server did not answer within 2 min")
	end
end

local function start_server()
	server_wait_left = 60
	obs.timer_remove(wait_for_server)
	obs.timer_add(wait_for_server, 2000)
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
	obs.obs_properties_add_button(props, "refresh_capture", "Refresh Pd audio capture", function()
		refresh_pd_capture()
		return false
	end)
	obs.obs_properties_add_button(props, "refresh_pages", "Refresh local pages (score)", function()
		refresh_local_pages()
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
