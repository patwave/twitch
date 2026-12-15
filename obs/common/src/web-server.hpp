// Petit serveur HTTP + WebSocket, sans bibliothèque, pour la page de contrôle servie par le plugin.
//
// - N'écoute que sur 127.0.0.1.
// - Refuse toute requête dont l'en-tête Host n'est pas 127.0.0.1:port ou localhost:port (rebinding DNS),
//   et toute connexion WebSocket dont l'Origin n'est pas la page elle-même ou celle d'un plugin voisin de la
//   suite (set_sibling_ports) : une page web quelconque ouverte dans le navigateur du streamer ne peut donc
//   pas piloter les filtres.
// - Un seul thread : accepte, lit, répond, et diffuse l'état toutes les `tick_ms` millisecondes.
// Pas de dépendance à OBS : se teste seul.

#pragma once

#include <atomic>
#include <cstdint>
#include <functional>
#include <string>
#include <thread>
#include <vector>

class WebServer {
public:
	struct File {
		std::string content;
		std::string content_type;
	};
	struct Handlers {
		// contenu d'un chemin HTTP (« / », « /overlay »…) ; false si introuvable
		std::function<bool(const std::string &path, File &out)> get_file;
		// message texte reçu d'un client WebSocket
		std::function<void(const std::string &text)> on_message;
		// texte diffusé à tous les clients WebSocket à chaque tick (vide : rien à envoyer)
		std::function<std::string()> on_tick;
		// texte envoyé à un client qui vient de se connecter (vide : rien)
		std::function<std::string()> on_connect;
	};

	WebServer() = default;
	~WebServer();
	WebServer(const WebServer &) = delete;
	WebServer &operator=(const WebServer &) = delete;

	// Essaie les ports first_port à first_port + tries − 1 ; renvoie un message d'erreur, vide si tout va bien.
	std::string start(int first_port, int tries, Handlers handlers, int tick_ms = 100);
	void stop();
	int port() const { return port_; }
	// Origines acceptées en plus de la page elle-même : pages servies par les plugins voisins (127.0.0.1 ou
	// localhost, ports lo à hi). À appeler avant start().
	void set_sibling_ports(int lo, int hi)
	{
		sibling_lo_ = lo;
		sibling_hi_ = hi;
	}
	bool running() const { return thread_.joinable(); }

	// exposés pour les tests
	static std::string websocket_accept(const std::string &key);
	static std::vector<uint8_t> websocket_frame(uint8_t opcode, const std::string &payload);

private:
	struct Client;
	void loop();
	bool handle_http(Client &c);
	bool handle_ws(Client &c);
	bool host_allowed(const std::string &host) const;
	bool origin_allowed(const std::string &origin) const;

	std::thread thread_;
	std::atomic<bool> stop_{false};
	intptr_t listen_sock_ = -1;
	int port_ = 0;
	int tick_ms_ = 100;
	int sibling_lo_ = 0, sibling_hi_ = -1;
	Handlers handlers_;
#ifdef _WIN32
	bool wsa_ = false;
#endif
};
