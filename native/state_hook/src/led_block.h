// Shared memory Local\xrcade-leds-<pid>: the newest LED frame the game sent to its LED driver.
// XRCade writes the request and sets the event Local\xrcade-leds-<pid>-request, the DLL writes the
// rest (Scripts/GameState/LedHook.cs). Keep both in step.
#pragma once

#include <windows.h>

#include <cstddef>
#include <cstdint>

namespace xst {

constexpr uint32_t kLedMagic = 0x444C4758; // "XGLD"
constexpr uint32_t kLedVersion = 1;
constexpr uint32_t kMaxLedBytes = 4096;
constexpr uint32_t kFeatureWhen = 1; // the DLL obeys LedRequest::when_*

enum LedState : LONG {
	kLedIdle = 0, // nothing requested yet
	kLedWaiting = 1, // the module is not loaded yet
	kLedHooked = 2,
	kLedNoFunction = 3, // the module has no such function
	kLedFailed = 4, // the function could not be hooked
	kLedBadBuffer = 5, // hooked, but the argument does not point to that many bytes
};

struct LedRequest {
	uint8_t argument; // 0 to 3: which argument points to the buffer
	// Only calls whose argument when_argument (1 to 4, 0: every call) equals when_value count; when_bits
	// of it are compared. These bytes were the upper part of a 32-bit "argument": an older XRCade
	// leaves them 0, and an older DLL refuses the request instead of copying the wrong calls.
	uint8_t when_argument;
	uint8_t when_bits; // 8, 16 or 32
	uint8_t reserved;
	uint32_t offset; // bytes in front of the first LED
	uint32_t bytes; // size of all LEDs
	uint32_t when_value;
	wchar_t module[64];
	char function[128];
};

struct LedBlock {
	uint32_t magic; // written last
	uint32_t version;
	uint32_t pid;
	volatile LONG state;
	volatile LONG64 sequence; // odd while a frame is being written, goes up by 2 with every frame
	volatile LONG frame_bytes; // 0: the last frame is not usable
	uint32_t features; // kFeature*, 0 from an older DLL
	// Cost of the hook without the game's own function, in QueryPerformanceCounter ticks.
	volatile LONG64 calls;
	volatile LONG64 total_ticks;
	volatile LONG64 worst_ticks;
	uint8_t reserved1[8];
	LedRequest request;
	uint8_t reserved2[176];
	uint8_t frame[kMaxLedBytes];
};
static_assert(offsetof(LedBlock, request) == 64);
static_assert(offsetof(LedRequest, module) == 16);
static_assert(offsetof(LedBlock, frame) == 512);

} // namespace xst
