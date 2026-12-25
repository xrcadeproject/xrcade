// Copies the arguments of watched functions into shared memory. Nothing here waits, allocates or
// opens files on the game's threads, and a bad pointer gives an empty argument instead of a crash.
#include "function_hooks.h"
#include "watch_block.h"

#include <cstdio>
#include <cstring>
#include <new>

namespace {

using namespace xst;

struct Watch {
	WatchRequest request;
	volatile LONG slot; // hook of its function, -1 until there is one
	LedState state;
	uint32_t when_mask;
	volatile LONG64 *number;
};
struct Table {
	uint32_t count;
	Watch watches[kMaxWatches];
};
// Never freed, a call in another thread may still read it. A new one only when the watches change.
Table *volatile g_table = nullptr;

// Calls counted per definition, kept when the table is replaced.
struct Counter {
	uint64_t id;
	volatile LONG64 number;
};
Counter g_counters[256];

WatchBlock *g_block = nullptr;
HANDLE g_requested = nullptr;
WatchRequest g_requests[kMaxWatches];
bool g_touched = false;

volatile LONG64 *counter_of(uint64_t id) {
	for (size_t i = 0; i < ARRAYSIZE(g_counters); ++i) {
		Counter &counter = g_counters[(id + i) % ARRAYSIZE(g_counters)];
		if (!counter.id) counter.id = id;
		if (counter.id == id) return &counter.number;
	}
	return &g_counters[id % ARRAYSIZE(g_counters)].number;
}

LONG64 ticks() {
	LARGE_INTEGER t;
	QueryPerformanceCounter(&t);
	return t.QuadPart;
}

int bad_pointer(DWORD code) {
	return code == EXCEPTION_ACCESS_VIOLATION || code == EXCEPTION_IN_PAGE_ERROR || code == STATUS_GUARD_PAGE_VIOLATION
			? EXCEPTION_EXECUTE_HANDLER
			: EXCEPTION_CONTINUE_SEARCH;
}

uint16_t copy_bytes(uint8_t *to, const uint8_t *from, uint16_t size) {
	__try {
		memcpy(to, from, size);
		return size;
	} __except (bad_pointer(GetExceptionCode())) {
		return kNullArgument;
	}
}

// Character by character: nothing behind the terminating zero may be read.
template <typename Char>
uint16_t copy_text(uint8_t *to, const Char *from, uint16_t most) {
	__try {
		uint16_t length = 0;
		for (; length < most; ++length) {
			Char c = from[length];
			if (!c) break;
			memcpy(to + length * sizeof(Char), &c, sizeof(Char));
		}
		return (uint16_t)(length * sizeof(Char));
	} __except (bad_pointer(GetExceptionCode())) {
		return kNullArgument;
	}
}

void fill(WatchEvent &event, const WatchRequest &request, const uint64_t (&arguments)[4]) {
	size_t at = 0;
	for (uint32_t i = 0; i < kMaxWatchArguments; ++i) {
		uint16_t length = 0;
		if (i < request.argument_count) {
			const WatchArgument &argument = request.arguments[i];
			uint64_t value = arguments[argument.index];
			if (argument.type < kWatchBytes) {
				memcpy(event.data + at, &value, sizeof value);
				length = sizeof value;
			} else if (!value) {
				length = kNullArgument;
			} else if (argument.type == kWatchBytes) {
				length = copy_bytes(event.data + at, (const uint8_t *)value, argument.size);
			} else if (argument.type == kWatchText) {
				length = copy_text(event.data + at, (const char *)value, argument.size);
			} else {
				length = copy_text(event.data + at, (const wchar_t *)value, argument.size);
			}
		}
		event.length[i] = length;
		if (length != kNullArgument) at += length;
	}
}

// A slot that another thread is still writing is left to it: the event is dropped instead of waiting.
void record(const Watch &watch, uint32_t position, const uint64_t (&arguments)[4]) {
	uint64_t number = InterlockedIncrement64(watch.number);
	WatchEvent *event;
	LONG64 claim, done, seen;
	if (watch.request.latest) {
		event = &g_block->latest[position];
		seen = event->sequence;
		if (seen & 1) return;
		claim = seen + 1;
		done = seen + 2;
	} else {
		LONG64 index = InterlockedIncrement64(&g_block->next) - 1;
		event = &g_block->ring[index % kWatchRingSlots];
		seen = event->sequence;
		if (seen < 0 || seen > index) return;
		claim = -(index + 1);
		done = index + 1;
	}
	if (InterlockedCompareExchange64(&event->sequence, claim, seen) != seen) return;
	event->id = watch.request.id;
	event->number = number;
	fill(*event, watch.request, arguments);
	InterlockedExchange64(&event->sequence, done);
}

bool valid(const WatchRequest &r) {
	if (!r.id || r.argument_count > kMaxWatchArguments || r.when_argument > 4) return false;
	if (r.when_argument && r.when_bits != 8 && r.when_bits != 16 && r.when_bits != 32) return false;
	for (uint32_t i = 0; i < r.argument_count; ++i) {
		const WatchArgument &a = r.arguments[i];
		if (a.index > 3 || a.type > kWatchWideText) return false;
		if (a.type == kWatchBytes && (!a.size || a.size > kMaxWatchBytes)) return false;
		if (a.type > kWatchBytes && (!a.size || a.size > kMaxWatchChars)) return false;
	}
	return true;
}

void report(uint32_t position, const Watch &watch) {
	WatchStatus &status = g_block->status[position];
	status.id = 0;
	status.state = watch.state;
	MemoryBarrier();
	status.id = watch.request.id;
}

} // namespace

void xst::watch_note(LONG slot, const uint64_t (&arguments)[4]) {
	const Table *table = g_table;
	if (!table) return;
	LONG64 start = 0;
	for (uint32_t i = 0; i < table->count; ++i) {
		const Watch &watch = table->watches[i];
		const WatchRequest &request = watch.request;
		if (watch.slot != slot) continue;
		if (request.when_argument && ((uint32_t)arguments[request.when_argument - 1] & watch.when_mask) != request.when_value) continue;
		if (!start) start = ticks();
		record(watch, i, arguments);
	}
	if (!start) return;
	LONG64 spent = ticks() - start;
	InterlockedIncrement64(&g_block->calls);
	InterlockedAdd64(&g_block->total_ticks, spent);
	if (spent > g_block->worst_ticks) g_block->worst_ticks = spent;
}

// XRCade sends the whole list every time. The same list again changes nothing.
void xst::watch_request() {
	LONG64 sequence = g_block->request_sequence;
	if (sequence & 1) return; // the event that follows the finished list brings us back
	MemoryBarrier();
	uint32_t count = g_block->request_count;
	if (count > kMaxWatches) count = kMaxWatches;
	memcpy(g_requests, g_block->requests, count * sizeof(WatchRequest));
	MemoryBarrier();
	if (g_block->request_sequence != sequence) return;

	const Table *old = g_table;
	bool same = old && old->count == count;
	for (uint32_t i = 0; same && i < count; ++i) same = old->watches[i].request.id == g_requests[i].id;
	if (same) return;
	if (!g_touched) { // every page now, not while the game runs
		ZeroMemory(g_block->latest, sizeof g_block->latest);
		ZeroMemory(g_block->ring, sizeof g_block->ring);
		g_touched = true;
	}
	Table *next = new (std::nothrow) Table();
	if (!next) return;
	next->count = count;
	for (uint32_t i = 0; i < count; ++i) {
		Watch &watch = next->watches[i];
		watch.request = g_requests[i];
		watch.request.module[ARRAYSIZE(watch.request.module) - 1] = 0;
		watch.request.function[ARRAYSIZE(watch.request.function) - 1] = 0;
		watch.slot = -1;
		watch.state = valid(watch.request) ? kLedWaiting : kLedFailed;
		watch.when_mask = watch.request.when_argument ? 0xFFFFFFFFu >> (32 - watch.request.when_bits) : 0;
		watch.number = counter_of(watch.request.id);
		// Watches that were there before go on without a gap.
		for (uint32_t j = 0; old && j < old->count; ++j) {
			if (old->watches[j].request.id != watch.request.id) continue;
			watch.slot = old->watches[j].slot;
			watch.state = old->watches[j].state;
		}
		report(i, watch);
	}
	for (uint32_t i = count; i < kMaxWatches; ++i) g_block->status[i].id = 0;
	InterlockedExchangePointer((void *volatile *)&g_table, next);
}

bool xst::watch_poll() {
	Table *table = g_table;
	bool waiting = false;
	for (uint32_t i = 0; table && i < table->count; ++i) {
		Watch &watch = table->watches[i];
		if (watch.state != kLedWaiting) continue;
		watch.state = hook_function(watch.request.module, watch.request.function, &watch.slot);
		waiting |= watch.state == kLedWaiting;
		report(i, watch);
	}
	return waiting;
}

HANDLE xst::watch_open() {
	wchar_t name[64];
	swprintf_s(name, L"Local\\xrcade-watch-%lu", GetCurrentProcessId());
	// Mapping and event stay for the life of the game, so XRCade can restart and connect again.
	HANDLE mapping = CreateFileMappingW(INVALID_HANDLE_VALUE, nullptr, PAGE_READWRITE, 0, sizeof(WatchBlock), name);
	if (!mapping) return nullptr;
	g_block = (WatchBlock *)MapViewOfFile(mapping, FILE_MAP_ALL_ACCESS, 0, 0, sizeof(WatchBlock));
	if (!g_block) return nullptr;
	swprintf_s(name, L"Local\\xrcade-watch-%lu-request", GetCurrentProcessId());
	g_requested = CreateEventW(nullptr, FALSE, FALSE, name);
	if (!g_requested) return nullptr;
	g_block->version = kWatchVersion;
	g_block->pid = GetCurrentProcessId();
	MemoryBarrier();
	g_block->magic = kWatchMagic;
	return g_requested;
}
