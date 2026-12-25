// Shared memory Local\xrcade-state-<pid>: a ring of the last signals seen in the game.
// The DLL writes, XRCade reads (Scripts/GameState/SignalRing.cs). Keep both in step.
#pragma once

#include <windows.h>

#include <cstdint>

namespace xst {

constexpr uint32_t kMagic = 0x54534758; // "XGST"
constexpr uint32_t kVersion = 1;
constexpr uint32_t kSlotCount = 4096;
constexpr uint32_t kMaxChars = 244;

struct Header {
	uint32_t magic; // written last, once the ring is usable
	uint32_t version;
	uint32_t slot_count;
	uint32_t slot_size;
	uint32_t pid;
	uint32_t hooked; // number of functions hooked; 0: the hook could not be installed
	volatile LONG64 next; // number of signals so far
	// Cost of the hook, in QueryPerformanceCounter ticks.
	volatile LONG64 calls;
	volatile LONG64 total_ticks;
	volatile LONG64 worst_call_ticks;
	volatile LONG64 worst_window_ticks; // most time spent within one kWindowMs window, all threads together
};
static_assert(sizeof(Header) == 64);

enum SignalKind : uint16_t { kFileOpen = 1 };

struct Slot {
	volatile LONG64 sequence; // index of the signal + 1 once complete, 0 while it is being written
	uint64_t time_100ns; // interrupt time (time since boot), so XRCade can tell how old it is
	uint16_t kind;
	uint16_t length; // characters in text
	uint32_t reserved;
	wchar_t text[kMaxChars]; // not terminated; a longer path keeps its end
};
static_assert(sizeof(Slot) == 512);

} // namespace xst
