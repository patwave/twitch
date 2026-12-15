// Réception OSC 1.0 en UDP, sans bibliothèque : messages et bundles, arguments i, f, s, T, F.
// L'écoute tourne dans un thread ; le rappel est appelé depuis ce thread.

#pragma once

#include <atomic>
#include <cstddef>
#include <cstdint>
#include <functional>
#include <string>
#include <thread>
#include <vector>

struct OscArg {
	char type = 0; // 'i', 'f', 's' (T et F deviennent des 'i' valant 1 ou 0)
	int32_t i = 0;
	float f = 0;
	std::string s;

	// valeur numérique quel que soit le type (0 pour une chaîne)
	float number() const { return type == 'f' ? f : type == 'i' ? (float)i : 0.f; }
};

struct OscMessage {
	std::string address;
	std::vector<OscArg> args;
};

// Décode un paquet (message ou bundle, éventuellement imbriqué). Les éléments mal formés sont ignorés.
std::vector<OscMessage> osc_parse(const uint8_t *data, size_t size);

class OscReceiver {
public:
	using Callback = std::function<void(const OscMessage &)>;

	OscReceiver() = default;
	~OscReceiver();
	OscReceiver(const OscReceiver &) = delete;
	OscReceiver &operator=(const OscReceiver &) = delete;

	// Écoute sur le port donné : 127.0.0.1 seulement, ou toutes les interfaces si any_host.
	// Renvoie un message d'erreur, vide si tout va bien.
	std::string start(int port, bool any_host, Callback callback);
	void stop();
	bool running() const { return thread_.joinable(); }

private:
	void loop();

	std::thread thread_;
	std::atomic<bool> stop_{false};
	intptr_t sock_ = -1;
	Callback callback_;
#ifdef _WIN32
	bool wsa_ = false;
#endif
};
