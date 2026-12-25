// Winsock: addresses of other machines are replaced on the way in and out.
#include "relay_block.h"

#include <MinHook.h>
#include <mswsock.h>
#include <mstcpip.h>

namespace xrelay {

namespace {

__declspec(thread) int t_depth = 0;

struct Outermost {
	const bool yes = t_depth++ == 0;
	~Outermost() { --t_depth; }
};

decltype(&::bind) next_bind;
decltype(&::listen) next_listen;
decltype(&::connect) next_connect;
decltype(&::WSAConnect) next_wsa_connect;
decltype(&::sendto) next_sendto;
decltype(&::WSASendTo) next_wsa_sendto;
decltype(&::recvfrom) next_recvfrom;
decltype(&::WSARecvFrom) next_wsa_recvfrom;
decltype(&::accept) next_accept;
decltype(&::WSAAccept) next_wsa_accept;
decltype(&::getpeername) next_getpeername;
decltype(&::getsockname) next_getsockname;
decltype(&::closesocket) next_closesocket;

SRWLOCK g_ports_lock = SRWLOCK_INIT;

bool is_v4(const sockaddr *address, int length) {
	return address && length >= (int)sizeof(sockaddr_in) && address->sa_family == AF_INET;
}

uint32_t ip_of(const sockaddr *address) {
	return ntohl(((const sockaddr_in *)address)->sin_addr.s_addr);
}

bool is_tcp(SOCKET s) {
	int type = 0, length = sizeof type;
	return !getsockopt(s, SOL_SOCKET, SO_TYPE, (char *)&type, &length) && type == SOCK_STREAM;
}

void note_port(SOCKET s, uint32_t number, bool tcp) {
	if (!number) return;
	AcquireSRWLockExclusive(&g_ports_lock);
	for (auto &port : g_block->ports) {
		if (port.socket) continue;
		port.number = number;
		port.tcp = tcp;
		port.socket = s;
		g_block->ports_changed++;
		break;
	}
	ReleaseSRWLockExclusive(&g_ports_lock);
}

void forget_port(SOCKET s) {
	for (auto &port : g_block->ports) {
		if (port.socket != s) continue;
		AcquireSRWLockExclusive(&g_ports_lock);
		if (port.socket == s) {
			port.socket = 0;
			g_block->ports_changed++;
		}
		ReleaseSRWLockExclusive(&g_ports_lock);
	}
}

// Windows otherwise makes the next receive fail when nobody listened at an address sent to before.
void ignore_unreachable(SOCKET s) {
	BOOL report = FALSE;
	DWORD bytes = 0;
	WSAIoctl(s, SIO_UDP_CONNRESET, &report, sizeof report, nullptr, 0, &bytes, nullptr, nullptr);
}

// With two games on one PC the ports are not at 127.0.0.1, where a game may look for its own.
bool own_port(SOCKET s, const sockaddr_in *address) {
	if (!g_block->alone || ntohl(address->sin_addr.s_addr) != INADDR_LOOPBACK) return false;
	const bool tcp = is_tcp(s);
	bool found = false;
	AcquireSRWLockShared(&g_ports_lock);
	for (const auto &port : g_block->ports) found |= port.socket && !!port.tcp == tcp && port.number == ntohs(address->sin_port);
	ReleaseSRWLockShared(&g_ports_lock);
	return found;
}

// True when the address is another machine or all of them; out is then where XRCade receives that.
bool to_loopback(SOCKET s, const sockaddr *address, int length, bool datagram, sockaddr_in &out) {
	if (!is_v4(address, length)) return false;
	const uint32_t ip = ip_of(address);
	uint32_t to = 0;
	if ((ip & kNetwork) == kSeen) {
		if (ip == own_seen()) to = kOwnLoopback | g_block->machine;
		else to = others_loopback() | ((ip & ~kNetwork) == 0xFFFF ? kEveryone : ip & ~kNetwork);
	} else if (own_port(s, (const sockaddr_in *)address)) {
		to = kOwnLoopback | g_block->machine;
	} else if (datagram && (ip & 0xFF) == 0xFF && linked()) {
		to = others_loopback() | kEveryone;
	} else {
		return false;
	}
	out = *(const sockaddr_in *)address;
	out.sin_addr.s_addr = htonl(to);
	return true;
}

// The address as the game should see it. True when it is another machine.
bool to_seen(sockaddr *address) {
	if (!address || address->sa_family != AF_INET) return false;
	auto &ip = ((sockaddr_in *)address)->sin_addr.s_addr;
	const uint32_t from = ntohl(ip);
	const bool other = (from & kNetwork) == others_loopback();
	if (other || (from & kNetwork) == kOwnLoopback) ip = htonl(kSeen | (from & ~kNetwork));
	return other;
}

int WINAPI my_bind(SOCKET s, const sockaddr *address, int length) {
	const Outermost outermost;
	if (!outermost.yes || !is_v4(address, length)) return next_bind(s, address, length);
	const uint32_t ip = ip_of(address);
	sockaddr_in changed = *(const sockaddr_in *)address;
	const bool own = ip == own_seen() || (!ip && g_block->alone);
	if (own) changed.sin_addr.s_addr = htonl(kOwnLoopback | g_block->machine);
	const int result = next_bind(s, (const sockaddr *)&changed, sizeof changed);
	if (!result && (own || !ip) && !is_tcp(s)) {
		ignore_unreachable(s);
		// A game that leaves the choice of the port to Windows is reached there as well.
		int size = sizeof changed;
		next_getsockname(s, (sockaddr *)&changed, &size);
		note_port(s, ntohs(changed.sin_port), false);
		WSASetLastError(0);
	}
	return result;
}

int WINAPI my_listen(SOCKET s, int backlog) {
	const Outermost outermost;
	const int result = next_listen(s, backlog);
	if (outermost.yes && !result) {
		sockaddr_in local = {};
		int length = sizeof local;
		if (!next_getsockname(s, (sockaddr *)&local, &length) && local.sin_family == AF_INET) {
			const uint32_t ip = ntohl(local.sin_addr.s_addr);
			if (!ip || (ip & kNetwork) == kOwnLoopback) note_port(s, ntohs(local.sin_port), true);
		}
	}
	return result;
}

int WINAPI my_connect(SOCKET s, const sockaddr *address, int length) {
	const Outermost outermost;
	sockaddr_in changed;
	if (!outermost.yes || !to_loopback(s, address, length, false, changed)) return next_connect(s, address, length);
	g_block->sent++;
	return next_connect(s, (const sockaddr *)&changed, sizeof changed);
}

int WINAPI my_wsa_connect(SOCKET s, const sockaddr *address, int length, LPWSABUF in, LPWSABUF out, LPQOS qos, LPQOS group) {
	const Outermost outermost;
	sockaddr_in changed;
	if (!outermost.yes || !to_loopback(s, address, length, false, changed)) return next_wsa_connect(s, address, length, in, out, qos, group);
	g_block->sent++;
	return next_wsa_connect(s, (const sockaddr *)&changed, sizeof changed, in, out, qos, group);
}

int WINAPI my_sendto(SOCKET s, const char *data, int bytes, int flags, const sockaddr *address, int length) {
	const Outermost outermost;
	sockaddr_in changed;
	if (!outermost.yes || !to_loopback(s, address, length, true, changed)) return next_sendto(s, data, bytes, flags, address, length);
	g_block->sent++;
	return next_sendto(s, data, bytes, flags, (const sockaddr *)&changed, sizeof changed);
}

int WINAPI my_wsa_sendto(SOCKET s, LPWSABUF buffers, DWORD count, LPDWORD sent, DWORD flags, const sockaddr *address, int length,
		LPWSAOVERLAPPED overlapped, LPWSAOVERLAPPED_COMPLETION_ROUTINE done) {
	const Outermost outermost;
	sockaddr_in changed;
	if (!outermost.yes || !to_loopback(s, address, length, true, changed))
		return next_wsa_sendto(s, buffers, count, sent, flags, address, length, overlapped, done);
	g_block->sent++;
	return next_wsa_sendto(s, buffers, count, sent, flags, (const sockaddr *)&changed, sizeof changed, overlapped, done);
}

int WINAPI my_recvfrom(SOCKET s, char *data, int bytes, int flags, sockaddr *address, int *length) {
	const Outermost outermost;
	const int result = next_recvfrom(s, data, bytes, flags, address, length);
	if (outermost.yes && result >= 0 && to_seen(address)) g_block->received++;
	return result;
}

int WINAPI my_wsa_recvfrom(SOCKET s, LPWSABUF buffers, DWORD count, LPDWORD received, LPDWORD flags, sockaddr *address, LPINT length,
		LPWSAOVERLAPPED overlapped, LPWSAOVERLAPPED_COMPLETION_ROUTINE done) {
	const Outermost outermost;
	const int result = next_wsa_recvfrom(s, buffers, count, received, flags, address, length, overlapped, done);
	if (outermost.yes && !result && !overlapped && to_seen(address)) g_block->received++;
	return result;
}

SOCKET WINAPI my_accept(SOCKET s, sockaddr *address, int *length) {
	const Outermost outermost;
	const SOCKET result = next_accept(s, address, length);
	if (outermost.yes && result != INVALID_SOCKET && to_seen(address)) g_block->received++;
	return result;
}

SOCKET WINAPI my_wsa_accept(SOCKET s, sockaddr *address, LPINT length, LPCONDITIONPROC condition, DWORD_PTR data) {
	const Outermost outermost;
	const SOCKET result = next_wsa_accept(s, address, length, condition, data);
	if (outermost.yes && result != INVALID_SOCKET && to_seen(address)) g_block->received++;
	return result;
}

int WINAPI my_getpeername(SOCKET s, sockaddr *address, int *length) {
	const Outermost outermost;
	const int result = next_getpeername(s, address, length);
	if (outermost.yes && !result) to_seen(address);
	return result;
}

int WINAPI my_getsockname(SOCKET s, sockaddr *address, int *length) {
	const Outermost outermost;
	const int result = next_getsockname(s, address, length);
	if (!outermost.yes || result || !address || address->sa_family != AF_INET) return result;
	const int error = WSAGetLastError();
	sockaddr_in other = {};
	int size = sizeof other;
	// The near end of a connection to another machine.
	if (!next_getpeername(s, (sockaddr *)&other, &size) && to_seen((sockaddr *)&other)) ((sockaddr_in *)address)->sin_addr.s_addr = htonl(own_seen());
	else to_seen(address);
	WSASetLastError(error);
	return result;
}

int WINAPI my_closesocket(SOCKET s) {
	const Outermost outermost;
	if (outermost.yes) forget_port(s);
	return next_closesocket(s);
}

template <typename F>
bool hook(const char *name, F mine, F &next) {
	void *target = (void *)GetProcAddress(GetModuleHandleW(L"ws2_32.dll"), name);
	return target && MH_CreateHook(target, (void *)mine, (void **)&next) == MH_OK;
}

} // namespace

bool hook_sockets() {
	const bool all = hook("bind", my_bind, next_bind) && hook("listen", my_listen, next_listen)
			&& hook("connect", my_connect, next_connect) && hook("WSAConnect", my_wsa_connect, next_wsa_connect)
			&& hook("sendto", my_sendto, next_sendto) && hook("WSASendTo", my_wsa_sendto, next_wsa_sendto)
			&& hook("recvfrom", my_recvfrom, next_recvfrom) && hook("WSARecvFrom", my_wsa_recvfrom, next_wsa_recvfrom)
			&& hook("accept", my_accept, next_accept) && hook("WSAAccept", my_wsa_accept, next_wsa_accept)
			&& hook("getpeername", my_getpeername, next_getpeername) && hook("getsockname", my_getsockname, next_getsockname)
			&& hook("closesocket", my_closesocket, next_closesocket);
	return all && MH_EnableHook(MH_ALL_HOOKS) == MH_OK;
}

} // namespace xrelay
