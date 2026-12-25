// Shared memory Local\xrcade-watch-<pid>: calls of the functions a profile or a cabinet watches.
// XRCade writes the requests and sets the event Local\xrcade-watch-<pid>-request, the DLL writes the
// rest (Scripts/GameState/WatchHook.cs). Keep both in step.
#pragma once

#include <windows.h>

#include <cstddef>
#include <cstdint>

namespace xst {

constexpr uint32_t kWatchMagic = 0x57574758; // "XGWW"
constexpr uint32_t kWatchVersion = 2; // of the shared memory as a whole; 1 had the LED block only
constexpr uint32_t kMaxWatches = 32;
constexpr uint32_t kMaxWatchArguments = 4;
constexpr uint32_t kWatchRingSlots = 1024;
constexpr uint32_t kMaxWatchBytes = 1024;
constexpr uint32_t kMaxWatchChars = 256;
constexpr uint32_t kWatchDataBytes = kMaxWatchArguments * kMaxWatchBytes;
constexpr uint16_t kNullArgument = 0xFFFF; // length of a null or unreadable pointer

enum WatchType : uint8_t {
	// The first eight are integers: the whole register is copied, XRCade keeps the bits of the type.
	kWatchU8, kWatchU16, kWatchU32, kWatchU64, kWatchI8, kWatchI16, kWatchI32, kWatchI64,
	kWatchBytes, kWatchText, kWatchWideText,
};

struct WatchArgument {
	uint8_t index; // 0 to 3
	uint8_t type; // WatchType
	uint16_t size; // bytes, or most characters of a text
};

struct WatchRequest {
	uint64_t id; // hash of the whole definition, never 0
	uint8_t argument_count;
	uint8_t when_argument; // 1 to 4, 0: every call
	uint8_t when_bits; // 8, 16 or 32
	uint8_t latest; // 1: only the newest call is kept
	uint32_t when_value;
	WatchArgument arguments[kMaxWatchArguments];
	wchar_t module[64];
	char function[128];
};

struct WatchStatus {
	volatile uint64_t id; // written after state
	volatile LONG state; // LedState
	uint32_t reserved;
};

struct WatchEvent {
	// In the ring: index of the event + 1 once complete, its negative while it is written.
	// In a "latest" slot: odd while written, goes up by 2 with every call.
	volatile LONG64 sequence;
	uint64_t id;
	uint64_t number; // of this watch's calls, so a reader can count what it lost
	uint16_t length[kMaxWatchArguments]; // bytes of each argument in data, one after the other
	uint8_t data[kWatchDataBytes];
};

struct WatchBlock {
	uint32_t magic; // written last
	uint32_t version;
	uint32_t pid;
	uint32_t reserved0;
	volatile LONG64 request_sequence; // odd while XRCade writes the requests
	uint32_t request_count;
	uint32_t reserved1;
	volatile LONG64 next; // number of events put into the ring so far
	// Cost of the hook without the game's own function, in QueryPerformanceCounter ticks.
	volatile LONG64 calls;
	volatile LONG64 total_ticks;
	volatile LONG64 worst_ticks;
	WatchStatus status[kMaxWatches];
	WatchRequest requests[kMaxWatches];
	uint8_t reserved2[2496];
	WatchEvent latest[kMaxWatches];
	WatchEvent ring[kWatchRingSlots];
};
static_assert(sizeof(WatchRequest) == 288);
static_assert(sizeof(WatchEvent) == 4128);
static_assert(offsetof(WatchBlock, status) == 64);
static_assert(offsetof(WatchBlock, requests) == 576);
static_assert(offsetof(WatchBlock, latest) == 12288);
static_assert(offsetof(WatchBlock, ring) == 144384);

} // namespace xst
