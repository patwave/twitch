#include "osc-sender.hpp"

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
#include <netdb.h>
#include <sys/socket.h>
#include <unistd.h>
using socket_t = int;
static const socket_t kNoSocket = -1;
static void close_socket(socket_t s)
{
	::close(s);
}
#endif

struct OscSender::Impl {
	socket_t sock = kNoSocket;
	sockaddr_storage addr{};
	socklen_t addr_len = 0;
#ifdef _WIN32
	bool wsa = false;
#endif
};

OscSender::OscSender() : impl_(new Impl) {}

OscSender::~OscSender()
{
	close();
	delete impl_;
}

std::string OscSender::open(const std::string &host, int port)
{
	close();
	std::lock_guard<std::mutex> lock(mtx_);
#ifdef _WIN32
	WSADATA wsa_data;
	if (WSAStartup(MAKEWORD(2, 2), &wsa_data) != 0)
		return "WSAStartup failed";
	impl_->wsa = true;
#endif
	if (port <= 0 || port > 65535)
		return "invalid port";
	addrinfo hints{};
	hints.ai_family = AF_UNSPEC;
	hints.ai_socktype = SOCK_DGRAM;
	addrinfo *res = nullptr;
	const std::string service = std::to_string(port);
	if (getaddrinfo(host.c_str(), service.c_str(), &hints, &res) != 0 || !res)
		return "cannot resolve host " + host;
	std::string error;
	socket_t s = socket(res->ai_family, res->ai_socktype, res->ai_protocol);
	if (s == kNoSocket) {
		error = "cannot create socket";
	} else {
		impl_->sock = s;
		std::memcpy(&impl_->addr, res->ai_addr, res->ai_addrlen);
		impl_->addr_len = (socklen_t)res->ai_addrlen;
	}
	freeaddrinfo(res);
	return error;
}

void OscSender::close()
{
	std::lock_guard<std::mutex> lock(mtx_);
	if (impl_->sock != kNoSocket) {
		close_socket(impl_->sock);
		impl_->sock = kNoSocket;
	}
#ifdef _WIN32
	if (impl_->wsa) {
		WSACleanup();
		impl_->wsa = false;
	}
#endif
}

static void pad4(std::vector<uint8_t> &out)
{
	do
		out.push_back(0);
	while (out.size() % 4 != 0);
}

std::vector<uint8_t> OscSender::encode(const std::string &address, char tag, uint32_t bits)
{
	std::vector<uint8_t> out(address.begin(), address.end());
	pad4(out); // au moins un zéro terminal
	out.push_back(',');
	out.push_back((uint8_t)tag);
	pad4(out);
	for (int shift = 24; shift >= 0; shift -= 8) // gros-boutiste
		out.push_back((uint8_t)(bits >> shift));
	return out;
}

void OscSender::send_raw(const std::vector<uint8_t> &packet)
{
	std::lock_guard<std::mutex> lock(mtx_);
	if (impl_->sock == kNoSocket)
		return;
	sendto(impl_->sock, (const char *)packet.data(), (int)packet.size(), 0, (const sockaddr *)&impl_->addr,
	       impl_->addr_len);
}

void OscSender::send_float(const std::string &address, float v)
{
	uint32_t bits;
	std::memcpy(&bits, &v, 4);
	send_raw(encode(address, 'f', bits));
}

void OscSender::send_int(const std::string &address, int32_t v)
{
	send_raw(encode(address, 'i', (uint32_t)v));
}

std::vector<uint8_t> OscSender::encode_string(const std::string &address, const std::string &v)
{
	std::vector<uint8_t> out(address.begin(), address.end());
	pad4(out);
	out.push_back(',');
	out.push_back('s');
	pad4(out);
	out.insert(out.end(), v.begin(), v.end());
	pad4(out); // au moins un zéro terminal
	return out;
}

void OscSender::send_string(const std::string &address, const std::string &v)
{
	send_raw(encode_string(address, v));
}
