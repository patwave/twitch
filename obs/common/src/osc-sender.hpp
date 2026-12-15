// Envoi OSC 1.0 minimal en UDP (arguments f, i et s), sans bibliothèque.
// open() se fait depuis le fil de l'interface, send() depuis le fil de rendu : protégé par un mutex.

#pragma once

#include <cstdint>
#include <mutex>
#include <string>
#include <vector>

class OscSender {
public:
	OscSender();
	~OscSender();
	OscSender(const OscSender &) = delete;
	OscSender &operator=(const OscSender &) = delete;

	// Résout l'hôte et ouvre la socket ; renvoie un message d'erreur, vide si tout va bien.
	std::string open(const std::string &host, int port);
	void close();
	void send_float(const std::string &address, float v);
	void send_int(const std::string &address, int32_t v);
	void send_string(const std::string &address, const std::string &v);

	// encodage seul, exposé pour les tests
	static std::vector<uint8_t> encode(const std::string &address, char tag, uint32_t bits);
	static std::vector<uint8_t> encode_string(const std::string &address, const std::string &v);

private:
	void send_raw(const std::vector<uint8_t> &packet);

	std::mutex mtx_;
	struct Impl;
	Impl *impl_;
};
