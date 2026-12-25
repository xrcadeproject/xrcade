// Copies the LED frames a game sends to its LED driver. Which function that is comes from the game's
// profile through XRCade. The hook itself is in function_hooks.cpp.
#include "function_hooks.h"

#include <cstdio>
#include <cstring>
#include <new>

namespace {

using namespace xst;

LedBlock *g_block = nullptr;
HANDLE g_requested = nullptr;
volatile LONG g_slot = -1; // hook of the LED function
volatile LONG g_writing = 0;
LedRequest g_request = {};
LedState g_state = kLedIdle;

struct Layout {
	uint32_t argument, offset, bytes;
	uint32_t when_argument; // 1 to 4, 0: every call
	uint32_t when_mask, when_value;
};
// Null: do not copy. A replaced layout is never freed, a call in another thread may still read it.
Layout *volatile g_layout = nullptr;

bool same(const Layout &a, const Layout &b) {
	return a.argument == b.argument && a.offset == b.offset && a.bytes == b.bytes && a.when_argument == b.when_argument &&
			a.when_mask == b.when_mask && a.when_value == b.when_value;
}

bool valid(const LedRequest &r) {
	bool when = !r.when_argument || (r.when_argument <= 4 && (r.when_bits == 8 || r.when_bits == 16 || r.when_bits == 32));
	return r.argument < 4 && r.bytes > 0 && r.bytes <= kMaxLedBytes && when;
}

Layout to_layout(const LedRequest &r) {
	if (!r.when_argument) return { r.argument, r.offset, r.bytes, 0, 0, 0 };
	// A small argument leaves garbage in the rest of its register.
	return { r.argument, r.offset, r.bytes, r.when_argument, 0xFFFFFFFFu >> (32 - r.when_bits), r.when_value };
}

LONG64 ticks() {
	LARGE_INTEGER t;
	QueryPerformanceCounter(&t);
	return t.QuadPart;
}

bool copy_frame(const uint8_t *source, size_t bytes) {
	__try {
		memcpy(g_block->frame, source, bytes);
		return true;
	} __except (GetExceptionCode() == EXCEPTION_ACCESS_VIOLATION ? EXCEPTION_EXECUTE_HANDLER : EXCEPTION_CONTINUE_SEARCH) {
		return false;
	}
}

void note_frame(const uint64_t (&arguments)[4]) {
	Layout *layout = g_layout;
	if (!layout) return;
	if (layout->when_argument && ((uint32_t)arguments[layout->when_argument - 1] & layout->when_mask) != layout->when_value) return;
	const auto *buffer = (const uint8_t *)arguments[layout->argument];
	if (!buffer) return;
	// A second thread drops its frame instead of waiting.
	if (InterlockedExchange(&g_writing, 1)) return;
	if (g_layout != layout) { // replaced in the meantime, its frame would be taken for one of the new layout
		InterlockedExchange(&g_writing, 0);
		return;
	}
	LONG64 start = ticks();
	InterlockedIncrement64(&g_block->sequence);
	bool copied = copy_frame(buffer + layout->offset, layout->bytes);
	g_block->frame_bytes = copied ? (LONG)layout->bytes : 0;
	InterlockedIncrement64(&g_block->sequence);
	if (!copied) {
		InterlockedCompareExchangePointer((void *volatile *)&g_layout, nullptr, layout);
		g_block->state = kLedBadBuffer;
	}
	LONG64 spent = ticks() - start;
	g_block->calls += 1;
	g_block->total_ticks += spent;
	if (spent > g_block->worst_ticks) g_block->worst_ticks = spent;
	InterlockedExchange(&g_writing, 0);
}

// The same layout again (XRCade was restarted) keeps the last frame: a game may send the next one
// only when a colour changes. Another layout drops it.
bool set_layout(const Layout *wanted) {
	Layout *now = g_layout;
	if (wanted && now && same(*wanted, *now)) return true;
	Layout *next = wanted ? new (std::nothrow) Layout(*wanted) : nullptr;
	InterlockedExchangePointer((void *volatile *)&g_layout, nullptr);
	while (InterlockedExchange(&g_writing, 1)) Sleep(0);
	InterlockedIncrement64(&g_block->sequence);
	g_block->frame_bytes = 0;
	InterlockedIncrement64(&g_block->sequence);
	InterlockedExchange(&g_writing, 0);
	InterlockedExchangePointer((void *volatile *)&g_layout, next);
	return next != nullptr;
}

} // namespace

void xst::led_note(LONG slot, const uint64_t (&arguments)[4]) {
	if (slot == g_slot) note_frame(arguments);
}

void xst::led_request() {
	g_request = g_block->request;
	g_request.module[ARRAYSIZE(g_request.module) - 1] = 0;
	g_request.function[ARRAYSIZE(g_request.function) - 1] = 0;
	Layout layout = valid(g_request) ? to_layout(g_request) : Layout{};
	bool usable = set_layout(layout.bytes ? &layout : nullptr);
	if (g_state != kLedHooked) g_state = usable ? kLedWaiting : kLedFailed;
	g_block->state = g_state;
}

bool xst::led_poll() {
	if (g_state != kLedWaiting) return false;
	g_state = hook_function(g_request.module, g_request.function, &g_slot);
	// A first call may already have reported a bad buffer.
	InterlockedCompareExchange(&g_block->state, g_state, kLedWaiting);
	return g_state == kLedWaiting;
}

HANDLE xst::led_open() {
	wchar_t name[64];
	swprintf_s(name, L"Local\\xrcade-leds-%lu", GetCurrentProcessId());
	// Mapping and event stay for the life of the game, so XRCade can restart and connect again.
	HANDLE mapping = CreateFileMappingW(INVALID_HANDLE_VALUE, nullptr, PAGE_READWRITE, 0, sizeof(LedBlock), name);
	if (!mapping) return nullptr;
	g_block = (LedBlock *)MapViewOfFile(mapping, FILE_MAP_ALL_ACCESS, 0, 0, sizeof(LedBlock));
	if (!g_block) return nullptr;
	ZeroMemory(g_block, sizeof(LedBlock));
	swprintf_s(name, L"Local\\xrcade-leds-%lu-request", GetCurrentProcessId());
	g_requested = CreateEventW(nullptr, FALSE, FALSE, name);
	if (!g_requested) return nullptr;
	g_block->version = kLedVersion;
	g_block->features = kFeatureWhen;
	g_block->pid = GetCurrentProcessId();
	MemoryBarrier();
	g_block->magic = kLedMagic;
	return g_requested;
}
