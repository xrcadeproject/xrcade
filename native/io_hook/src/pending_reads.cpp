#include "pending_reads.h"
#include "reports.h"
#include "virtual_board.h"

#include <cstring>

namespace xio {

namespace {

constexpr ULONG_PTR kPending = 0x103; // STATUS_PENDING

struct Slot {
	volatile LONG busy;
	// Number of the read while it runs, 0 once somebody completes it: only one may.
	volatile LONG64 ticket;
	OVERLAPPED own;
	HANDLE event;
	bool is_virtual;
	OVERLAPPED *volatile program;
	HANDLE program_event;
	void *program_buffer;
	uint8_t data[kMaxReadBytes];
};

Slot g_slots[32];
volatile LONG64 g_ticket = 0;

bool claim(Slot &slot, LONG64 ticket) {
	return ticket && InterlockedCompareExchange64(&slot.ticket, 0, ticket) == ticket;
}

void release(Slot &slot) {
	slot.program = nullptr;
	InterlockedExchange(&slot.busy, 0);
}

// The caller has claimed the slot.
void complete(Slot &slot, ULONG_PTR status, ULONG_PTR bytes) {
	if (status == 0) {
		merge(slot.data, bytes, slot.is_virtual ? kVirtual : kMerge);
		memcpy(slot.program_buffer, slot.data, bytes);
	}
	OVERLAPPED *program = slot.program;
	HANDLE event = slot.program_event;
	release(slot);
	program->InternalHigh = bytes;
	MemoryBarrier();
	program->Internal = status; // from here on it belongs to the program again
	if (event) SetEvent(event);
}

DWORD WINAPI run(void *parameter) {
	Slot &slot = *(Slot *)parameter;
	for (;;) {
		WaitForSingleObject(slot.event, INFINITE);
		LONG64 ticket = slot.ticket;
		if (slot.is_virtual && ticket) {
			Sleep(1);
			virtual_report(slot.data);
			if (claim(slot, ticket)) complete(slot, 0, kReportBytes);
			continue;
		}
		ULONG_PTR status = slot.own.Internal;
		MemoryBarrier();
		ULONG_PTR bytes = slot.own.InternalHigh;
		// A left-over signal of the last read finds this one still pending.
		if (status != kPending && claim(slot, ticket)) complete(slot, status, bytes);
	}
}

Slot *acquire() {
	for (auto &slot : g_slots) {
		if (slot.busy || InterlockedExchange(&slot.busy, 1)) continue;
		if (slot.event) return &slot;
		slot.event = CreateEventW(nullptr, FALSE, FALSE, nullptr);
		HANDLE thread = slot.event ? CreateThread(nullptr, 0, run, &slot, 0, nullptr) : nullptr;
		if (thread) {
			SetThreadPriority(thread, THREAD_PRIORITY_ABOVE_NORMAL);
			CloseHandle(thread);
			return &slot;
		}
		if (slot.event) CloseHandle(slot.event);
		slot.event = nullptr;
		release(slot);
		return nullptr;
	}
	return nullptr;
}

} // namespace

BOOL begin_read(Read next, HANDLE h, void *buffer, DWORD bytes, DWORD *read, OVERLAPPED *overlapped) {
	Slot *slot = acquire();
	if (!slot) {
		if (next) return next(h, buffer, bytes, read, overlapped);
		SetLastError(ERROR_NO_SYSTEM_RESOURCES);
		return FALSE;
	}
	slot->is_virtual = !next;
	slot->program_event = (HANDLE)((ULONG_PTR)overlapped->hEvent & ~(ULONG_PTR)1);
	slot->program_buffer = buffer;
	slot->program = overlapped;
	slot->own = {};
	slot->own.Internal = kPending;
	// The low bit keeps the result away from a completion port of the program.
	slot->own.hEvent = (HANDLE)((ULONG_PTR)slot->event | 1);
	overlapped->InternalHigh = 0;
	overlapped->Internal = kPending;
	if (slot->program_event) ResetEvent(slot->program_event);
	if (read) *read = 0;
	const LONG64 ticket = InterlockedIncrement64(&g_ticket);
	InterlockedExchange64(&slot->ticket, ticket);

	if (!next) {
		SetEvent(slot->event);
		SetLastError(ERROR_IO_PENDING);
		return FALSE;
	}
	DWORD got = 0;
	const BOOL done = next(h, slot->data, bytes, &got, &slot->own);
	const DWORD error = done ? ERROR_SUCCESS : GetLastError();
	if (done) {
		// Not every emulation signals a read that is done at once.
		if (claim(*slot, ticket)) complete(*slot, 0, got ? got : slot->own.InternalHigh);
	} else if (error != ERROR_IO_PENDING && claim(*slot, ticket)) {
		overlapped->Internal = 0xC0000001; // STATUS_UNSUCCESSFUL
		release(*slot);
		SetLastError(error);
		return FALSE;
	}
	SetLastError(ERROR_IO_PENDING);
	return FALSE;
}

OVERLAPPED *running(OVERLAPPED *overlapped) {
	if (overlapped)
		for (auto &slot : g_slots)
			if (slot.busy && slot.program == overlapped) return &slot.own;
	return overlapped;
}

} // namespace xio
