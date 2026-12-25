// Shared memory Local\xrcade-touch-<pid>: XRCade writes the contacts, the DLL in the game reads them.
// Keep in step with Scripts/Touch/TouchBlock.cs.
#pragma once
#include <windows.h>

#include <cstdint>

namespace xth {

constexpr uint32_t kMagic = 0x48544F58; // "XOTH"
constexpr uint32_t kVersion = 1;
constexpr int kSlots = 40;

enum class Way : uint32_t { Automatic = 0, Touch = 1, Pointer = 2, Mouse = 3 };

struct Slot {
	volatile uint32_t downs; // counts presses, so a tap between two looks is not lost
	volatile uint32_t down;
	volatile float x, y; // 0..1 in the client area, y down
	volatile float size; // share of the shorter side of the client area
	volatile Way way;
	uint32_t reserved[2];
};

struct Block {
	volatile uint32_t magic; // set by the DLL once it is ready
	uint32_t version;
	volatile uint32_t hooked; // functions hooked
	volatile uint32_t sequence; // odd while XRCade writes
	volatile uint32_t heartbeat; // changes at least every 200 ms; 0: XRCade has left
	volatile uint32_t window; // 1: the game has a window that can be touched
	volatile Way way; // how the last contact was sent
	volatile uint32_t waiting; // messages the game has not fetched yet
	volatile uint32_t frames; // sent so far
	volatile uint32_t coalesced; // moves replaced by newer ones before the game fetched them
	volatile uint32_t errors; // PostMessage or SetWindowsHookEx failed
	uint32_t reserved[21];
	Slot slots[kSlots];
};
static_assert(sizeof(Block) == 128 + kSlots * 32);

} // namespace xth
