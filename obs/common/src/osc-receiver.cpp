#include "osc-receiver.hpp"

#include <cstring>

#ifdef _WIN32
#include <winsock2.h>
#include <ws2tcpip.h>
using socket_t = SOCKET;
static const socket_t kNoSocket = INVALID_SOCKET;
static void close_socket(socket_t s)
{
	closesocket(s);
}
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
#endif

// ---------- décodage ----------

namespace {

size_t pad4(size_t n)
{
	return (n + 3) & ~size_t(3);
}

// Lit une chaîne OSC (terminée par un zéro, alignée sur 4) ; renvoie false si elle déborde.
bool read_string(const uint8_t *data, size_t size, size_t &pos, std::string &out)
{
	const size_t start = pos;
	while (pos < size && data[pos] != 0)
		pos++;
	if (pos >= size)
		return false;
	out.assign((const char *)data + start, pos - start);
	pos = pad4(pos + 1);
	return pos <= size;
}

bool read_u32(const uint8_t *data, size_t size, size_t &pos, uint32_t &out)
{
	if (pos + 4 > size)
		return false;
	out = (uint32_t)data[pos] << 24 | (uint32_t)data[pos + 1] << 16 | (uint32_t)data[pos + 2] << 8 |
	      (uint32_t)data[pos + 3];
	pos += 4;
	return true;
}

bool parse_message(const uint8_t *data, size_t size, OscMessage &msg)
{
	size_t pos = 0;
	if (!read_string(data, size, pos, msg.address) || msg.address.empty() || msg.address[0] != '/')
		return false;
	if (pos >= size)
		return true; // pas de liste de types : message sans argument (OSC 1.0 ancien)
	std::string tags;
	if (!read_string(data, size, pos, tags) || tags.empty() || tags[0] != ',')
		return false;
	for (size_t k = 1; k < tags.size(); k++) {
		OscArg a;
		uint32_t u;
		switch (tags[k]) {
		case 'i':
			if (!read_u32(data, size, pos, u))
				return false;
			a.type = 'i';
			a.i = (int32_t)u;
			break;
		case 'f':
			if (!read_u32(data, size, pos, u))
				return false;
			a.type = 'f';
			std::memcpy(&a.f, &u, 4);
			break;
		case 's':
		case 'S':
			if (!read_string(data, size, pos, a.s))
				return false;
			a.type = 's';
			break;
		case 'T':
		case 'F':
			a.type = 'i';
			a.i = tags[k] == 'T' ? 1 : 0;
			break;
		default:
			return false; // type non pris en charge : on laisse tomber le message
		}
		msg.args.push_back(std::move(a));
	}
	return true;
}

void parse_into(const uint8_t *data, size_t size, std::vector<OscMessage> &out, int depth)
{
	if (size < 4 || depth > 8)
		return;
	if (size >= 16 && std::memcmp(data, "#bundle", 8) == 0) {
		size_t pos = 16; // "#bundle\0" + étiquette de temps (ignorée : on applique tout de suite)
		while (pos + 4 <= size) {
			uint32_t len;
			read_u32(data, size, pos, len);
			if (len > size - pos || len % 4 != 0)
				return;
			parse_into(data + pos, len, out, depth + 1);
			pos += len;
		}
		return;
	}
	OscMessage msg;
	if (parse_message(data, size, msg))
		out.push_back(std::move(msg));
}

} // namespace

std::vector<OscMessage> osc_parse(const uint8_t *data, size_t size)
{
	std::vector<OscMessage> out;
	parse_into(data, size, out, 0);
	return out;
}

// ---------- écoute ----------

OscReceiver::~OscReceiver()
{
	stop();
}

std::string OscReceiver::start(int port, bool any_host, Callback callback)
{
	stop();
	if (port <= 0 || port > 65535)
		return "invalid port";
#ifdef _WIN32
	WSADATA wsa_data;
	if (WSAStartup(MAKEWORD(2, 2), &wsa_data) != 0)
		return "WSAStartup failed";
	wsa_ = true;
#endif
	socket_t s = socket(AF_INET, SOCK_DGRAM, IPPROTO_UDP);
	if (s == kNoSocket) {
		stop();
		return "cannot create socket";
	}
	sockaddr_in addr{};
	addr.sin_family = AF_INET;
	addr.sin_port = htons((uint16_t)port);
	addr.sin_addr.s_addr = htonl(any_host ? INADDR_ANY : INADDR_LOOPBACK);
	if (bind(s, (const sockaddr *)&addr, sizeof addr) != 0) {
		close_socket(s);
		stop();
		return "cannot listen on port " + std::to_string(port) + " (already in use?)";
	}
	sock_ = (intptr_t)s;
	callback_ = std::move(callback);
	stop_ = false;
	thread_ = std::thread(&OscReceiver::loop, this);
	return {};
}

void OscReceiver::stop()
{
	stop_ = true;
	if (thread_.joinable())
		thread_.join();
	if (sock_ != -1) {
		close_socket((socket_t)sock_);
		sock_ = -1;
	}
#ifdef _WIN32
	if (wsa_) {
		WSACleanup();
		wsa_ = false;
	}
#endif
}

void OscReceiver::loop()
{
	const socket_t s = (socket_t)sock_;
	std::vector<uint8_t> buf(65536);
	while (!stop_) {
		// attente bornée, pour voir passer la demande d'arrêt
		fd_set fds;
		FD_ZERO(&fds);
		FD_SET(s, &fds);
		timeval tv{0, 200000};
		const int ready = select((int)s + 1, &fds, nullptr, nullptr, &tv);
		if (ready <= 0)
			continue;
		const auto n = recv(s, (char *)buf.data(), (int)buf.size(), 0);
		if (n <= 0)
			continue;
		for (const OscMessage &msg : osc_parse(buf.data(), (size_t)n))
			callback_(msg);
	}
}
