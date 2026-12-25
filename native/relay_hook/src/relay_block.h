// Shared memory Local\xrcade-relay-<pid>: made by XRCade before it loads the DLL, kept open by the DLL.
// Keep in step with addons/xrcade_relay/RelayBlock.cs.
#pragma once
#include <winsock2.h>
#include <ws2tcpip.h>
#include <windows.h>

#include <cstdint>

namespace xrelay {

constexpr uint32_t kMagic = 0x4C525258; // "XRRL"
constexpr uint32_t kVersion = 1;
constexpr int kPorts = 32;
constexpr uint64_t kBeatMs = 3000;

// The game sees every machine, also its own, as 10.77.<machine>. On this PC the game itself listens at
// 127.77.<own>, and XRCade stands in for the others at 127.<128 + own low bits>.<machine>: two games on
// one PC then do not get into each other's way.
constexpr uint32_t kSeen = 0x0A4D0000, kOwnLoopback = 0x7F4D0000, kNetwork = 0xFFFF0000;
constexpr uint32_t kEveryone = 0xFFFE; // the machine number XRCade receives broadcasts at

struct Port {
	volatile uint32_t number;
	volatile uint32_t tcp; // else UDP
	volatile uint64_t socket; // 0: free
};

struct Block {
	volatile uint32_t magic; // set by the DLL once it is ready
	uint32_t version;
	uint32_t machine; // this PC's machine number, 1 to 65533
	uint32_t alone; // 1: the game listens at 127.77.<own> only, for two games on one PC
	volatile uint64_t beat; // GetTickCount64() of XRCade while the game is linked with others
	volatile uint32_t ports_changed; // goes up with every change below
	volatile uint32_t address_reads; // how often the game asked for its own address
	volatile uint64_t sent, received; // datagrams and connections to and from other machines
	uint64_t reserved[2];
	Port ports[kPorts];
};
static_assert(sizeof(Block) == 64 + kPorts * 16);

extern Block *g_block;

inline uint32_t own_seen() { return kSeen | g_block->machine; }
inline uint32_t others_loopback() { return 0x7F800000 | (g_block->machine & 127) << 16; }
inline bool linked() { return GetTickCount64() - g_block->beat < kBeatMs; }

bool hook_sockets();
bool hook_own_address();
// Looks for functions of modules that were loaded since the last call.
void look_for_address_functions();

} // namespace xrelay
