#include "web-server.hpp"

#include <algorithm>
#include <cctype>
#include <chrono>
#include <cstring>
#include <map>
#include <memory>

#ifdef _WIN32
#include <winsock2.h>
#include <ws2tcpip.h>
using socket_t = SOCKET;
static const socket_t kNoSocket = INVALID_SOCKET;
static void close_socket(socket_t s)
{
	closesocket(s);
}
static const int kSendFlags = 0;
#else
#include <arpa/inet.h>
#include <netinet/in.h>
#include <sys/select.h>
#include <sys/socket.h>
#include <unistd.h>
using socket_t = int;
static const socket_t kNoSocket = -1;
static void close_socket(socket_t s)
{
	::close(s);
}
#ifdef MSG_NOSIGNAL
static const int kSendFlags = MSG_NOSIGNAL;
#else
static const int kSendFlags = 0; // macOS : SO_NOSIGPIPE sur chaque socket
#endif
#endif

namespace {

constexpr size_t kMaxHeader = 16 * 1024;
constexpr size_t kMaxMessage = 1024 * 1024;

// ---------- SHA-1 et base64 (poignée de main WebSocket) ----------

uint32_t rol(uint32_t v, int n)
{
	return (v << n) | (v >> (32 - n));
}

std::string sha1(const std::string &msg)
{
	uint32_t h[5] = {0x67452301, 0xEFCDAB89, 0x98BADCFE, 0x10325476, 0xC3D2E1F0};
	std::string data = msg;
	const uint64_t bits = (uint64_t)msg.size() * 8;
	data.push_back((char)0x80);
	while (data.size() % 64 != 56)
		data.push_back(0);
	for (int k = 7; k >= 0; k--)
		data.push_back((char)(bits >> (k * 8)));
	for (size_t off = 0; off < data.size(); off += 64) {
		uint32_t w[80];
		for (int t = 0; t < 16; t++)
			w[t] = (uint32_t)(uint8_t)data[off + t * 4] << 24 | (uint32_t)(uint8_t)data[off + t * 4 + 1] << 16 |
			       (uint32_t)(uint8_t)data[off + t * 4 + 2] << 8 | (uint32_t)(uint8_t)data[off + t * 4 + 3];
		for (int t = 16; t < 80; t++)
			w[t] = rol(w[t - 3] ^ w[t - 8] ^ w[t - 14] ^ w[t - 16], 1);
		uint32_t a = h[0], b = h[1], c = h[2], d = h[3], e = h[4];
		for (int t = 0; t < 80; t++) {
			uint32_t f, k;
			if (t < 20) {
				f = (b & c) | (~b & d);
				k = 0x5A827999;
			} else if (t < 40) {
				f = b ^ c ^ d;
				k = 0x6ED9EBA1;
			} else if (t < 60) {
				f = (b & c) | (b & d) | (c & d);
				k = 0x8F1BBCDC;
			} else {
				f = b ^ c ^ d;
				k = 0xCA62C1D6;
			}
			const uint32_t tmp = rol(a, 5) + f + e + k + w[t];
			e = d;
			d = c;
			c = rol(b, 30);
			b = a;
			a = tmp;
		}
		h[0] += a;
		h[1] += b;
		h[2] += c;
		h[3] += d;
		h[4] += e;
	}
	std::string out;
	for (uint32_t v : h)
		for (int k = 3; k >= 0; k--)
			out.push_back((char)(v >> (k * 8)));
	return out;
}

std::string base64(const std::string &in)
{
	static const char *tbl = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/";
	std::string out;
	size_t i = 0;
	for (; i + 2 < in.size(); i += 3) {
		const uint32_t v = (uint8_t)in[i] << 16 | (uint8_t)in[i + 1] << 8 | (uint8_t)in[i + 2];
		out += tbl[v >> 18];
		out += tbl[(v >> 12) & 63];
		out += tbl[(v >> 6) & 63];
		out += tbl[v & 63];
	}
	if (i + 1 == in.size()) {
		const uint32_t v = (uint8_t)in[i] << 16;
		out += tbl[v >> 18];
		out += tbl[(v >> 12) & 63];
		out += "==";
	} else if (i + 2 == in.size()) {
		const uint32_t v = (uint8_t)in[i] << 16 | (uint8_t)in[i + 1] << 8;
		out += tbl[v >> 18];
		out += tbl[(v >> 12) & 63];
		out += tbl[(v >> 6) & 63];
		out += '=';
	}
	return out;
}

std::string lower(std::string s)
{
	for (char &c : s)
		c = (char)std::tolower((unsigned char)c);
	return s;
}

std::string trim(const std::string &s)
{
	size_t a = 0, b = s.size();
	while (a < b && (s[a] == ' ' || s[a] == '\t'))
		a++;
	while (b > a && (s[b - 1] == ' ' || s[b - 1] == '\t' || s[b - 1] == '\r'))
		b--;
	return s.substr(a, b - a);
}

} // namespace

// ---------- clients ----------

struct WebServer::Client {
	socket_t sock = kNoSocket;
	std::string in;
	std::string fragment; // message WebSocket en cours de réassemblage
	bool ws = false;
	bool closed = false;

	void send_all(const char *data, size_t size)
	{
		while (size > 0 && !closed) {
			const auto n = send(sock, data, (int)size, kSendFlags);
			if (n <= 0) {
				closed = true;
				return;
			}
			data += n;
			size -= (size_t)n;
		}
	}
	void send_all(const std::string &s) { send_all(s.data(), s.size()); }
	void send_all(const std::vector<uint8_t> &v) { send_all((const char *)v.data(), v.size()); }
};

std::string WebServer::websocket_accept(const std::string &key)
{
	return base64(sha1(key + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11"));
}

std::vector<uint8_t> WebServer::websocket_frame(uint8_t opcode, const std::string &payload)
{
	std::vector<uint8_t> f;
	f.push_back((uint8_t)(0x80 | opcode));
	const uint64_t n = payload.size();
	if (n < 126) {
		f.push_back((uint8_t)n);
	} else if (n < 65536) {
		f.push_back(126);
		f.push_back((uint8_t)(n >> 8));
		f.push_back((uint8_t)n);
	} else {
		f.push_back(127);
		for (int k = 7; k >= 0; k--)
			f.push_back((uint8_t)(n >> (k * 8)));
	}
	f.insert(f.end(), payload.begin(), payload.end());
	return f;
}

// ---------- démarrage, arrêt ----------

WebServer::~WebServer()
{
	stop();
}

std::string WebServer::start(int first_port, int tries, Handlers handlers, int tick_ms)
{
	stop();
#ifdef _WIN32
	WSADATA wsa_data;
	if (WSAStartup(MAKEWORD(2, 2), &wsa_data) != 0)
		return "WSAStartup failed";
	wsa_ = true;
#endif
	for (int port = first_port; port < first_port + tries && port <= 65535; port++) {
		socket_t s = socket(AF_INET, SOCK_STREAM, IPPROTO_TCP);
		if (s == kNoSocket)
			break;
#ifndef _WIN32
		// relance rapide après un arrêt (sous Windows, SO_REUSEADDR permettrait de voler le port : non)
		int one = 1;
		setsockopt(s, SOL_SOCKET, SO_REUSEADDR, (const char *)&one, sizeof one);
#endif
		sockaddr_in addr{};
		addr.sin_family = AF_INET;
		addr.sin_port = htons((uint16_t)port);
		addr.sin_addr.s_addr = htonl(INADDR_LOOPBACK);
		if (bind(s, (const sockaddr *)&addr, sizeof addr) == 0 && listen(s, 8) == 0) {
			listen_sock_ = (intptr_t)s;
			port_ = port;
			handlers_ = std::move(handlers);
			tick_ms_ = std::max(10, tick_ms);
			stop_ = false;
			thread_ = std::thread(&WebServer::loop, this);
			return {};
		}
		close_socket(s);
	}
	stop();
	return "no free port between " + std::to_string(first_port) + " and " +
	       std::to_string(first_port + tries - 1);
}

void WebServer::stop()
{
	stop_ = true;
	if (thread_.joinable())
		thread_.join();
	if (listen_sock_ != -1) {
		close_socket((socket_t)listen_sock_);
		listen_sock_ = -1;
	}
	port_ = 0;
#ifdef _WIN32
	if (wsa_) {
		WSACleanup();
		wsa_ = false;
	}
#endif
}

bool WebServer::host_allowed(const std::string &host) const
{
	const std::string p = ":" + std::to_string(port_);
	return host == "127.0.0.1" + p || host == "localhost" + p;
}

bool WebServer::origin_allowed(const std::string &origin) const
{
	const std::string p = ":" + std::to_string(port_);
	if (origin == "http://127.0.0.1" + p || origin == "http://localhost" + p)
		return true;
	// page servie par un plugin voisin de la suite (même machine, port de la plage Gentle Stream)
	for (const char *h : {"http://127.0.0.1:", "http://localhost:"}) {
		const std::string prefix = h;
		if (origin.compare(0, prefix.size(), prefix) != 0)
			continue;
		const std::string rest = origin.substr(prefix.size());
		if (rest.empty() || rest.size() > 5 || rest.find_first_not_of("0123456789") != std::string::npos)
			return false;
		const int port = std::stoi(rest);
		return port >= sibling_lo_ && port <= sibling_hi_;
	}
	return false;
}

// ---------- boucle ----------

void WebServer::loop()
{
	using clock = std::chrono::steady_clock;
	const socket_t ls = (socket_t)listen_sock_;
	std::vector<std::unique_ptr<Client>> clients;
	auto next_tick = clock::now();
	char buf[8192];

	while (!stop_) {
		fd_set fds;
		FD_ZERO(&fds);
		FD_SET(ls, &fds);
		socket_t maxfd = ls;
		for (auto &c : clients) {
			FD_SET(c->sock, &fds);
			maxfd = std::max(maxfd, c->sock);
		}
		timeval tv{0, 20000};
		const int ready = select((int)maxfd + 1, &fds, nullptr, nullptr, &tv);

		if (ready > 0 && FD_ISSET(ls, &fds) && clients.size() < 32) {
			socket_t s = accept(ls, nullptr, nullptr);
			if (s != kNoSocket) {
#ifdef SO_NOSIGPIPE
				int one = 1;
				setsockopt(s, SOL_SOCKET, SO_NOSIGPIPE, &one, sizeof one);
#endif
				auto c = std::make_unique<Client>();
				c->sock = s;
				clients.push_back(std::move(c));
			}
		}

		for (auto &c : clients) {
			if (ready <= 0 || !FD_ISSET(c->sock, &fds))
				continue;
			const auto n = recv(c->sock, buf, (int)sizeof buf, 0);
			if (n <= 0) {
				c->closed = true;
				continue;
			}
			c->in.append(buf, (size_t)n);
			const bool keep = c->ws ? handle_ws(*c) : handle_http(*c);
			if (!keep)
				c->closed = true;
		}

		if (clock::now() >= next_tick) {
			next_tick = clock::now() + std::chrono::milliseconds(tick_ms_);
			const std::string text = handlers_.on_tick ? handlers_.on_tick() : std::string();
			if (!text.empty()) {
				const auto frame = websocket_frame(0x1, text);
				for (auto &c : clients)
					if (c->ws && !c->closed)
						c->send_all(frame);
			}
		}

		for (auto &c : clients)
			if (c->closed)
				close_socket(c->sock);
		clients.erase(std::remove_if(clients.begin(), clients.end(), [](auto &c) { return c->closed; }),
			      clients.end());
	}
	for (auto &c : clients)
		close_socket(c->sock);
}

// Renvoie false pour fermer la connexion.
bool WebServer::handle_http(Client &c)
{
	const size_t end = c.in.find("\r\n\r\n");
	if (end == std::string::npos) {
		if (c.in.size() > kMaxHeader) {
			c.send_all("HTTP/1.1 431 Request Header Fields Too Large\r\nConnection: close\r\n\r\n");
			return false;
		}
		return true; // en-têtes incomplets : on attend la suite
	}
	const std::string head = c.in.substr(0, end);
	c.in.erase(0, end + 4);

	// ligne de requête puis en-têtes
	size_t pos = head.find("\r\n");
	const std::string request_line = head.substr(0, pos);
	std::map<std::string, std::string> headers;
	while (pos != std::string::npos && pos < head.size()) {
		const size_t next = head.find("\r\n", pos + 2);
		const std::string line = head.substr(pos + 2, next == std::string::npos ? std::string::npos : next - pos - 2);
		const size_t colon = line.find(':');
		if (colon != std::string::npos)
			headers[lower(trim(line.substr(0, colon)))] = trim(line.substr(colon + 1));
		pos = next;
	}
	const size_t sp1 = request_line.find(' ');
	const size_t sp2 = request_line.find(' ', sp1 == std::string::npos ? 0 : sp1 + 1);
	if (sp1 == std::string::npos || sp2 == std::string::npos) {
		c.send_all("HTTP/1.1 400 Bad Request\r\nConnection: close\r\n\r\n");
		return false;
	}
	const std::string method = request_line.substr(0, sp1);
	std::string path = request_line.substr(sp1 + 1, sp2 - sp1 - 1);
	path = path.substr(0, path.find('?'));

	if (!host_allowed(headers["host"])) {
		c.send_all("HTTP/1.1 403 Forbidden\r\nConnection: close\r\n\r\n");
		return false;
	}
	if (method != "GET") {
		c.send_all("HTTP/1.1 405 Method Not Allowed\r\nConnection: close\r\n\r\n");
		return false;
	}

	if (path == "/ws") {
		const auto origin = headers.find("origin");
		// un navigateur envoie toujours Origin : on n'accepte que la page servie ici
		if (origin != headers.end() && !origin_allowed(origin->second)) {
			c.send_all("HTTP/1.1 403 Forbidden\r\nConnection: close\r\n\r\n");
			return false;
		}
		const std::string key = headers["sec-websocket-key"];
		if (lower(headers["upgrade"]) != "websocket" || key.empty()) {
			c.send_all("HTTP/1.1 400 Bad Request\r\nConnection: close\r\n\r\n");
			return false;
		}
		c.send_all("HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\n"
			   "Sec-WebSocket-Accept: " +
			   websocket_accept(key) + "\r\n\r\n");
		c.ws = true;
		if (handlers_.on_connect) {
			const std::string hello = handlers_.on_connect();
			if (!hello.empty())
				c.send_all(websocket_frame(0x1, hello));
		}
		return c.in.empty() ? true : handle_ws(c);
	}

	File file;
	if (!handlers_.get_file || !handlers_.get_file(path, file)) {
		c.send_all("HTTP/1.1 404 Not Found\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
		return false;
	}
	c.send_all("HTTP/1.1 200 OK\r\nContent-Type: " + file.content_type +
		   "\r\nContent-Length: " + std::to_string(file.content.size()) +
		   "\r\nCache-Control: no-store\r\nConnection: close\r\n\r\n");
	c.send_all(file.content);
	return false;
}

// Lit toutes les trames complètes du tampon ; renvoie false pour fermer.
bool WebServer::handle_ws(Client &c)
{
	for (;;) {
		if (c.in.size() < 2)
			return true;
		const uint8_t b0 = (uint8_t)c.in[0], b1 = (uint8_t)c.in[1];
		const bool fin = (b0 & 0x80) != 0;
		const uint8_t op = b0 & 0x0F;
		if (!(b1 & 0x80))
			return false; // une trame venant du client doit être masquée
		uint64_t len = b1 & 0x7F;
		size_t idx = 2;
		if (len == 126) {
			if (c.in.size() < 4)
				return true;
			len = (uint64_t)(uint8_t)c.in[2] << 8 | (uint8_t)c.in[3];
			idx = 4;
		} else if (len == 127) {
			if (c.in.size() < 10)
				return true;
			len = 0;
			for (int k = 0; k < 8; k++)
				len = len << 8 | (uint8_t)c.in[2 + k];
			idx = 10;
		}
		if (len > kMaxMessage)
			return false;
		if (c.in.size() < idx + 4 + len)
			return true; // trame incomplète
		const uint8_t *mask = (const uint8_t *)c.in.data() + idx;
		std::string payload = c.in.substr(idx + 4, (size_t)len);
		for (size_t k = 0; k < payload.size(); k++)
			payload[k] = (char)(payload[k] ^ mask[k % 4]);
		c.in.erase(0, idx + 4 + (size_t)len);

		switch (op) {
		case 0x0: // suite d'un message fragmenté
		case 0x1: // texte
			c.fragment += payload;
			if (c.fragment.size() > kMaxMessage)
				return false;
			if (fin) {
				if (handlers_.on_message)
					handlers_.on_message(c.fragment);
				c.fragment.clear();
			}
			break;
		case 0x8: // fermeture
			c.send_all(websocket_frame(0x8, payload.substr(0, 2)));
			return false;
		case 0x9: // ping
			c.send_all(websocket_frame(0xA, payload));
			break;
		case 0xA: // pong
			break;
		default: // binaire ou inconnu : non pris en charge
			return false;
		}
	}
}
