// Finds and joins other machines the way games do. The announcements hold the machine's own address, as in
// the real ones. One line of output per event.
//   relay_test_app <port> <seconds> <name>
// Every machine announces itself by broadcast at UDP <port>. The one with the lower address connects to the
// other by TCP <port> and both exchange numbered lines; then it asks by UDP from a port of its own.
#include <winsock2.h>
#include <ws2tcpip.h>
#include <windows.h>
#include <iphlpapi.h>

#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <map>
#include <string>

struct Announcement {
	char mark[4];
	ULONG address; // network order
	char name[16];
};

static std::string text(ULONG address) {
	char buffer[16];
	in_addr ip;
	ip.s_addr = address;
	inet_ntop(AF_INET, &ip, buffer, sizeof buffer);
	return buffer;
}

static ULONG own_address() {
	static char buffer[64 * 1024];
	ULONG bytes = sizeof buffer;
	auto *list = (IP_ADAPTER_ADDRESSES *)buffer;
	if (GetAdaptersAddresses(AF_INET, 0, nullptr, list, &bytes)) return 0;
	for (; list; list = list->Next)
		if (list->OperStatus == IfOperStatusUp && list->IfType != IF_TYPE_SOFTWARE_LOOPBACK && list->FirstUnicastAddress)
			return ((sockaddr_in *)list->FirstUnicastAddress->Address.lpSockaddr)->sin_addr.s_addr;
	return 0;
}

// Tools that start a game may answer in the place of Windows, from a moment after XRCade's hook came in.
static decltype(&::GetAdaptersAddresses) real_addresses;
static ULONG WINAPI tool_addresses(ULONG family, ULONG flags, void *reserved, IP_ADAPTER_ADDRESSES *list, ULONG *bytes) {
	const ULONG result = real_addresses(family, flags, reserved, list, bytes);
	if (!result)
		for (; list; list = list->Next)
			for (auto *at = list->FirstUnicastAddress; at; at = at->Next)
				if (at->Address.lpSockaddr->sa_family == AF_INET) ((sockaddr_in *)at->Address.lpSockaddr)->sin_addr.s_addr = htonl(0xC0A88B0B);
	return result;
}

static void put_tool_in_place() {
	auto *base = (BYTE *)GetModuleHandleW(nullptr);
	const auto *headers = (IMAGE_NT_HEADERS *)(base + ((IMAGE_DOS_HEADER *)base)->e_lfanew);
	const auto &table = headers->OptionalHeader.DataDirectory[IMAGE_DIRECTORY_ENTRY_IAT];
	real_addresses = &::GetAdaptersAddresses;
	for (auto *entry = (void **)(base + table.VirtualAddress); (BYTE *)entry < base + table.VirtualAddress + table.Size; ++entry) {
		if (*entry != (void *)real_addresses) continue;
		DWORD before;
		VirtualProtect(entry, sizeof *entry, PAGE_READWRITE, &before);
		*entry = (void *)&tool_addresses;
		VirtualProtect(entry, sizeof *entry, before, &before);
		return;
	}
	printf("tool failed\n");
}

static bool readable(SOCKET s, int waitMs = 0) {
	fd_set set;
	FD_ZERO(&set);
	FD_SET(s, &set);
	timeval wait = { 0, waitMs * 1000 };
	return select(0, &set, nullptr, nullptr, &wait) > 0;
}

// A host may join its own session, through the address that every PC has for itself.
static void reach_myself(SOCKET listener, u_short port) {
	sockaddr_in to = {}, near_end = {}, from = {};
	to.sin_family = AF_INET;
	to.sin_port = htons(port);
	to.sin_addr.s_addr = htonl(INADDR_LOOPBACK);
	int length = sizeof near_end;
	SOCKET s = socket(AF_INET, SOCK_STREAM, 0);
	const bool connected = !connect(s, (sockaddr *)&to, sizeof to) && !getsockname(s, (sockaddr *)&near_end, &length);
	length = sizeof from;
	const SOCKET accepted = connected && readable(listener, 500) ? accept(listener, (sockaddr *)&from, &length) : INVALID_SOCKET;
	printf("own tcp port %s\n", accepted != INVALID_SOCKET && from.sin_port == near_end.sin_port ? "reached" : "failed");
	closesocket(accepted);
	closesocket(s);

	SOCKET ear = socket(AF_INET, SOCK_DGRAM, 0), mouth = socket(AF_INET, SOCK_DGRAM, 0);
	to.sin_port = htons(port + 1);
	to.sin_addr.s_addr = INADDR_ANY;
	bind(ear, (sockaddr *)&to, sizeof to);
	to.sin_addr.s_addr = htonl(INADDR_LOOPBACK);
	sendto(mouth, "SELF", 4, 0, (sockaddr *)&to, sizeof to);
	char buffer[8];
	length = sizeof from;
	bool good = readable(ear, 500) && recvfrom(ear, buffer, sizeof buffer, 0, (sockaddr *)&from, &length) == 4;
	good = good && sendto(ear, "BACK", 4, 0, (sockaddr *)&from, sizeof from) == 4 && readable(mouth, 500) && recv(mouth, buffer, sizeof buffer, 0) == 4;
	printf("own udp port %s\n", good ? "reached" : "failed");
	closesocket(ear);
	closesocket(mouth);
}

struct Connection {
	SOCKET socket;
	ULONG other;
	int sent = 0, got = 0;
	std::string rest;
	bool ended = false, said = false;
};

int main(int argc, char **argv) {
	if (argc < 4) return 2;
	setvbuf(stdout, nullptr, _IONBF, 0);
	Sleep(1000); // time to load the hook, like a game that is still starting
	put_tool_in_place();
	Sleep(500);
	WSADATA data;
	WSAStartup(0x202, &data);
	const u_short port = (u_short)atoi(argv[1]);
	const ULONGLONG end = GetTickCount64() + 1000 * atoi(argv[2]);
	const ULONG own = own_address();
	printf("own %s\n", text(own).c_str());

	sockaddr_in at = {};
	at.sin_family = AF_INET;
	at.sin_port = htons(port);
	at.sin_addr.s_addr = own;
	SOCKET udp = socket(AF_INET, SOCK_DGRAM, 0), out = socket(AF_INET, SOCK_DGRAM, 0), asking = socket(AF_INET, SOCK_DGRAM, 0);
	if (bind(udp, (sockaddr *)&at, sizeof at)) printf("bind failed %d\n", WSAGetLastError());
	SOCKET listener = socket(AF_INET, SOCK_STREAM, 0);
	at.sin_addr.s_addr = INADDR_ANY;
	if (bind(listener, (sockaddr *)&at, sizeof at) || listen(listener, 8)) printf("listen failed %d\n", WSAGetLastError());
	reach_myself(listener, port);
	BOOL yes = TRUE;
	setsockopt(out, SOL_SOCKET, SO_BROADCAST, (char *)&yes, sizeof yes);
	at.sin_addr.s_addr = own | htonl(0xFFFF);

	std::map<ULONG, Connection> connections;
	std::map<ULONG, int> answers;
	ULONGLONG next = 0;
	while (GetTickCount64() < end - 2000) {
		const bool tick = GetTickCount64() >= next;
		if (tick) {
			next = GetTickCount64() + 200;
			Announcement me = { { 'X', 'M', 'A', '1' }, own, {} };
			strncpy_s(me.name, argv[3], _TRUNCATE);
			sendto(out, (char *)&me, sizeof me, 0, (sockaddr *)&at, sizeof at);
		}
		while (readable(udp)) {
			char buffer[1500];
			sockaddr_in from = {};
			int length = sizeof from;
			const int bytes = recvfrom(udp, buffer, sizeof buffer, 0, (sockaddr *)&from, &length);
			if (bytes < 0) {
				printf("receive failed %d\n", WSAGetLastError());
				break;
			}
			if (bytes >= 4 && !memcmp(buffer, "ASK1", 4)) {
				sendto(udp, "ANS1", 4, 0, (sockaddr *)&from, sizeof from);
				continue;
			}
			const auto &it = *(const Announcement *)buffer;
			if (bytes != sizeof it || memcmp(it.mark, "XMA1", 4)) continue;
			if (it.address == own) {
				printf("heard myself\n");
				continue;
			}
			if (from.sin_addr.s_addr != it.address) printf("address differs %s\n", text(from.sin_addr.s_addr).c_str());
			if (ntohl(own) < ntohl(it.address) && !connections.count(it.address)) {
				printf("found %s\n", it.name);
				sockaddr_in to = {};
				to.sin_family = AF_INET;
				to.sin_port = htons(port);
				to.sin_addr.s_addr = it.address;
				SOCKET s = socket(AF_INET, SOCK_STREAM, 0);
				if (connect(s, (sockaddr *)&to, sizeof to)) printf("connect failed %d\n", WSAGetLastError());
				sockaddr_in near_end = {};
				length = sizeof near_end;
				getsockname(s, (sockaddr *)&near_end, &length);
				if (near_end.sin_addr.s_addr != own) printf("near end differs %s\n", text(near_end.sin_addr.s_addr).c_str());
				connections[it.address] = { s, it.address };
			}
			if (ntohl(own) < ntohl(it.address)) {
				sockaddr_in to = {};
				to.sin_family = AF_INET;
				to.sin_port = htons(port);
				to.sin_addr.s_addr = it.address;
				sendto(asking, "ASK1", 4, 0, (sockaddr *)&to, sizeof to);
			}
		}
		while (readable(asking)) {
			char buffer[64];
			sockaddr_in from = {};
			int length = sizeof from;
			if (recvfrom(asking, buffer, sizeof buffer, 0, (sockaddr *)&from, &length) != 4) break;
			if (++answers[from.sin_addr.s_addr] == 5) printf("answered %s\n", text(from.sin_addr.s_addr).c_str());
		}
		if (readable(listener)) {
			sockaddr_in from = {};
			int length = sizeof from;
			SOCKET s = accept(listener, (sockaddr *)&from, &length);
			printf("joined by %s\n", text(from.sin_addr.s_addr).c_str());
			connections[from.sin_addr.s_addr] = { s, from.sin_addr.s_addr };
		}
		for (auto &entry : connections) {
			auto &c = entry.second;
			// 200 lines, some of them long, then an orderly end.
			for (int i = 0; i < 10 && c.sent < 200; i++) {
				std::string line = std::to_string(c.sent) + ":" + std::string(c.sent % 7 * 500, 'x') + "\n";
				send(c.socket, line.data(), (int)line.size(), 0);
				if (++c.sent == 200) shutdown(c.socket, SD_SEND);
			}
			while (!c.ended && readable(c.socket)) {
				char buffer[8192];
				const int bytes = recv(c.socket, buffer, sizeof buffer, 0);
				if (bytes <= 0) {
					c.ended = true;
					printf("%s from %s after %d lines\n", bytes ? "broken" : "ended", text(c.other).c_str(), c.got);
					break;
				}
				c.rest.append(buffer, bytes);
				for (size_t cut; (cut = c.rest.find('\n')) != std::string::npos; c.rest.erase(0, cut + 1)) {
					const std::string expected = std::to_string(c.got) + ":" + std::string(c.got % 7 * 500, 'x');
					if (c.rest.compare(0, cut, expected)) printf("wrong line %d\n", c.got);
					c.got++;
				}
			}
		}
		Sleep(5);
	}
	// At last the machine that nobody joined gives up all its ports, as a game does that has found a session
	// and only talks to its host from then on.
	const bool leaves = !answers.empty() && answers.size() == connections.size();
	SOCKET chosen_by_windows = INVALID_SOCKET, never_bound = INVALID_SOCKET;
	bool said_first = false, said_second = false;
	if (leaves) {
		closesocket(udp);
		closesocket(asking);
		closesocket(out);
		closesocket(listener);
		Sleep(300);
		never_bound = socket(AF_INET, SOCK_DGRAM, 0);
	}
	const ULONGLONG second_part = end - 900;
	while (GetTickCount64() < end) {
		char buffer[1500];
		sockaddr_in from = {};
		int length = sizeof from;
		if (!leaves) {
			while (readable(udp) && recvfrom(udp, buffer, sizeof buffer, 0, (sockaddr *)&from, &length) >= 4)
				if (!memcmp(buffer, "ASK1", 4)) sendto(udp, "ANS1", 4, 0, (sockaddr *)&from, sizeof from);
			Sleep(5);
			continue;
		}
		if (GetTickCount64() > second_part && chosen_by_windows == INVALID_SOCKET) {
			sockaddr_in any = {};
			any.sin_family = AF_INET;
			chosen_by_windows = socket(AF_INET, SOCK_DGRAM, 0);
			if (bind(chosen_by_windows, (sockaddr *)&any, sizeof any)) printf("bind failed %d\n", WSAGetLastError());
		}
		const bool second = chosen_by_windows != INVALID_SOCKET;
		const SOCKET s = second ? chosen_by_windows : never_bound;
		sockaddr_in to = {};
		to.sin_family = AF_INET;
		to.sin_port = htons(port);
		to.sin_addr.s_addr = answers.begin()->first;
		sendto(s, "ASK1", 4, 0, (sockaddr *)&to, sizeof to);
		Sleep(50);
		if (!readable(s) || recvfrom(s, buffer, sizeof buffer, 0, (sockaddr *)&from, &length) != 4) continue;
		bool &said = second ? said_second : said_first;
		if (!said) printf("still answered, %s\n", second ? "port chosen by Windows" : "never bound");
		said = true;
	}
	printf("done\n");
	return 0;
}
