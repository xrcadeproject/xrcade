// Shared memory Local\xrcade-io-<pid>: XRCade's inputs for the I/O board and what the game sends to it.
// XRCade maps the same layout in Scripts/IoBoard/IoBoardMemory.cs. Keep both in step.
#pragma once

#include <windows.h>

#include <cstddef>
#include <cstdint>

namespace xio {

constexpr uint32_t kMagic = 0x4F494758; // "XGIO"
constexpr uint32_t kVersion = 1;
constexpr LONG64 kHeartbeatTimeoutMs = 1000;

enum Mode : LONG { kNoBoard = 0, kMerge = 1, kVirtual = 2 };
enum OutputKind { kGeneralOutput = 0, kPwmOutput = 1, kUniqueOutput = 2, kOutputKinds = 3 };

struct IoBlock {
	uint32_t magic; // written last
	uint32_t version;
	uint32_t size;
	uint32_t pid;
	// Written by the DLL.
	volatile LONG mode; // Mode; set with the first report the program reads, back to 0 when it closes the board
	volatile LONG functions; // functions hooked
	volatile LONG redirected; // of those, functions of another tool
	volatile LONG worst_scan_us; // longest look at the import tables
	volatile LONG64 reports; // reports handed to the program
	volatile LONG64 seen_buttons; // newest report: buttons before (low half) and after (high half) XRCade's part
	volatile LONG64 last_report_ms; // time since boot
	uint8_t reserved1[8];
	// Written by XRCade.
	volatile LONG64 heartbeat_ms; // GetTickCount64; older than kHeartbeatTimeoutMs: nothing is held
	volatile LONG64 buttons; // four 16-bit masks: bits to set for player 1 and 2, bits to clear for player 1 and 2
	volatile LONG coins[2]; // coins inserted since the program started, never goes back
	volatile LONG claims; // bits 0-7: analog channels, bits 8-11: spinners whose value comes from XRCade
	uint32_t reserved2;
	volatile uint16_t analog[8];
	volatile uint16_t spinners[4];
	uint8_t reserved3[8];
	// Written by the DLL: the payload of the newest output report of each kind.
	volatile LONG64 output_sequence; // odd while being written
	uint8_t outputs[kOutputKinds][64];
	uint8_t reserved4[184];
};
static_assert(offsetof(IoBlock, reports) == 32);
static_assert(offsetof(IoBlock, heartbeat_ms) == 64);
static_assert(offsetof(IoBlock, analog) == 96);
static_assert(offsetof(IoBlock, output_sequence) == 128);
static_assert(offsetof(IoBlock, outputs) == 136);
static_assert(sizeof(IoBlock) == 512);

extern IoBlock *g_block;

} // namespace xio
