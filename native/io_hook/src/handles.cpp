#include "handles.h"
#include "reports.h"

#include <winioctl.h>
#include <winternl.h>

#include <cwctype>

namespace xio {

namespace {

constexpr LONG kReportsNeeded = 4, kAskAgainAfter = 64;
constexpr ULONG kDeviceNull = 0x15, kDeviceConsole = 0x50;
constexpr NTSTATUS kStatusSuccess = 0;
constexpr DWORD kGetCollectionInformation = 0xB01A8; // IOCTL_HID_GET_COLLECTION_INFORMATION
constexpr DWORD kGetProduct = 0xB01BE; // IOCTL_HID_GET_PRODUCT_STRING
constexpr USHORT kVendor = 0x0CA3, kProduct = 0x0021;

struct Board {
	HANDLE volatile handle;
	Mode mode;
	LONG opens;
};
struct Watched {
	HANDLE handle;
	OVERLAPPED *overlapped;
	void *buffer; // null once its result was looked at
	LONG reports;
	LONG reads; // since the emulation was asked last
};

SRWLOCK g_lock = SRWLOCK_INIT;
Board g_boards[8];
volatile LONG g_board_count = 0;
Watched g_watched[16];
volatile LONG g_watched_count = 0;
int g_next_watched = 0;

struct DeviceInformation {
	ULONG type, characteristics;
};
using QueryVolume = NTSTATUS(NTAPI *)(HANDLE, IO_STATUS_BLOCK *, void *, ULONG, int);
QueryVolume g_query_volume = nullptr;
IoControl g_io_control = nullptr;
IoControl g_their_controls[8];
volatile LONG g_their_control_count = 0;

struct Lock {
	Lock() { AcquireSRWLockExclusive(&g_lock); }
	~Lock() { ReleaseSRWLockExclusive(&g_lock); }
};

// False: not a file handle at all.
bool device_type(HANDLE h, ULONG &type) {
	IO_STATUS_BLOCK status = {};
	DeviceInformation information = {};
	if (!g_query_volume || g_query_volume(h, &status, &information, sizeof information, 4 /* FileFsDeviceInformation */) != kStatusSuccess)
		return false;
	type = information.type;
	return true;
}

struct IdQuery {
	OVERLAPPED overlapped;
	struct {
		ULONG descriptor_size;
		UCHAR polled, reserved;
		USHORT vendor, product, version;
	} answer;
};

bool has_board_ids(HANDLE h) {
	auto *query = (IdQuery *)HeapAlloc(GetProcessHeap(), HEAP_ZERO_MEMORY, sizeof(IdQuery));
	HANDLE event = CreateEventW(nullptr, TRUE, FALSE, nullptr);
	if (!query || !event) return false;
	// The low bit keeps the answer away from a completion port of the program.
	query->overlapped.hEvent = (HANDLE)((ULONG_PTR)event | 1);
	DWORD got = 0;
	bool ok = g_io_control(h, kGetCollectionInformation, nullptr, 0, &query->answer, sizeof query->answer, &got, &query->overlapped);
	if (!ok && GetLastError() == ERROR_IO_PENDING) {
		if (WaitForSingleObject(event, 200) != WAIT_OBJECT_0) return false; // leaked, the driver may still write to it
		ok = query->overlapped.Internal == 0;
	}
	ok = ok && query->answer.vendor == kVendor && query->answer.product == kProduct;
	CloseHandle(event);
	HeapFree(GetProcessHeap(), 0, query);
	return ok;
}

template <typename Char>
bool contains(const Char *text, const char *wanted) {
	for (; *text; ++text) {
		int i = 0;
		while (wanted[i] && towlower((wint_t)text[i]) == (wint_t)wanted[i]) ++i;
		if (!wanted[i]) return true;
	}
	return false;
}

// An emulation may leave the product out of its path.
template <typename Char>
bool names_board(const Char *path) {
	return path && contains(path, "vid_0ca3") && (!contains(path, "pid_") || contains(path, "pid_0021"));
}

void drop_watched(HANDLE h) {
	for (auto &w : g_watched) {
		if (w.handle != h) continue;
		w = {};
		--g_watched_count;
	}
}

void add_locked(HANDLE h, Mode mode) {
	drop_watched(h);
	Board *free = nullptr;
	for (auto &b : g_boards) {
		if (b.handle == h) {
			++b.opens; // an emulation may hand out the same handle again
			return;
		}
		if (!b.handle && !free) free = &b;
	}
	if (!free) return;
	free->mode = mode;
	free->opens = 1;
	MemoryBarrier();
	free->handle = h;
	++g_board_count;
}

// The buffer belongs to the program, which may have freed it.
bool holds_report(const Watched &w) {
	__try {
		return w.overlapped->Internal == 0 && looks_like_input(w.buffer, w.overlapped->InternalHigh);
	} __except (EXCEPTION_EXECUTE_HANDLER) {
		return false;
	}
}

Watched *find_watched(HANDLE h, OVERLAPPED *overlapped) {
	for (auto &w : g_watched)
		if (w.handle == h && w.overlapped == overlapped) return &w;
	return nullptr;
}

Watched &watch_locked(HANDLE h, OVERLAPPED *overlapped) {
	if (Watched *known = find_watched(h, overlapped)) return *known;
	Watched *entry = find_watched(nullptr, nullptr);
	if (entry) ++g_watched_count;
	else entry = &g_watched[g_next_watched++ % ARRAYSIZE(g_watched)];
	*entry = { h, overlapped, nullptr, 0, 0 };
	return *entry;
}

// Every board of this kind begins its product name like this. Emulated serial ports refuse the question.
bool says_it_is_the_board(HANDLE h) {
	for (LONG i = 0; i < g_their_control_count; ++i) {
		wchar_t name[256] = {};
		DWORD bytes = 0;
		if (g_their_controls[i](h, kGetProduct, nullptr, 0, name, sizeof name, &bytes, nullptr) && !wcsncmp(name, L"I/O CONTROL BD;", 15)) return true;
	}
	return false;
}

bool count_report(Watched &w, bool is_report) {
	w.buffer = nullptr;
	w.reports = is_report ? w.reports + 1 : 0;
	if (w.reports < kReportsNeeded) return false;
	add_locked(w.handle, kMerge);
	return true;
}

} // namespace

void init_handles(IoControl real_io_control) {
	g_io_control = real_io_control;
	g_query_volume = (QueryVolume)GetProcAddress(GetModuleHandleW(L"ntdll.dll"), "NtQueryVolumeInformationFile");
}

void add_io_control(IoControl theirs) {
	if (g_their_control_count == ARRAYSIZE(g_their_controls)) return;
	g_their_controls[g_their_control_count] = theirs;
	InterlockedIncrement(&g_their_control_count);
}

Mode board_mode(HANDLE h) {
	if (!g_board_count || !h || h == INVALID_HANDLE_VALUE) return kNoBoard;
	for (const auto &b : g_boards)
		if (b.handle == h) return b.mode;
	return kNoBoard;
}

void add_board(HANDLE h, Mode mode) {
	Lock lock;
	add_locked(h, mode);
}

void forget(HANDLE h) {
	if ((!g_board_count && !g_watched_count) || !h) return;
	Lock lock;
	drop_watched(h);
	for (auto &b : g_boards) {
		if (b.handle != h || --b.opens > 0) continue;
		b.handle = nullptr;
		if (--g_board_count == 0) InterlockedExchange(&g_block->mode, kNoBoard);
	}
}

bool is_board_path(const wchar_t *path) {
	return names_board(path);
}

bool is_board_path(const char *path) {
	return names_board(path);
}

bool is_real_device(HANDLE h) {
	ULONG type;
	return device_type(h, type) && type != kDeviceNull;
}

bool can_be_board(HANDLE h) {
	ULONG type;
	// Emulations hand out the null device, which by itself never returns a byte, or a made-up handle.
	if (!device_type(h, type) || type == kDeviceNull) return true;
	switch (type) {
		case FILE_DEVICE_DISK:
		case FILE_DEVICE_DISK_FILE_SYSTEM:
		case FILE_DEVICE_CD_ROM:
		case FILE_DEVICE_NETWORK_FILE_SYSTEM:
		case FILE_DEVICE_NAMED_PIPE:
		case FILE_DEVICE_SERIAL_PORT:
		case FILE_DEVICE_NETWORK:
		case kDeviceConsole:
			return false;
	}
	return has_board_ids(h);
}

bool watch_read(HANDLE h, OVERLAPPED *overlapped, void *buffer) {
	{
		Lock lock;
		if (Watched *known = find_watched(h, overlapped)) {
			if (known->buffer && count_report(*known, holds_report(*known))) return true;
			known->buffer = buffer;
			if (++known->reads < kAskAgainAfter) return false;
			known->reads = 0;
		}
	}
	if (!can_be_board(h)) return false;
	const bool sure = is_real_device(h) /* its ids already decided */ || says_it_is_the_board(h);
	Lock lock;
	if (sure) {
		add_locked(h, kMerge);
		return true;
	}
	watch_locked(h, overlapped).buffer = buffer;
	return false;
}

bool watch_result(HANDLE h, OVERLAPPED *overlapped, const void *data, size_t bytes) {
	if (!g_watched_count) return false;
	Lock lock;
	Watched *known = find_watched(h, overlapped);
	if (!known || !known->buffer) return false;
	if (!data) data = known->buffer;
	return count_report(*known, looks_like_input(data, bytes));
}

bool watch_write(HANDLE h, const void *data, size_t bytes) {
	if (!looks_like_output(data, bytes) || !can_be_board(h)) return false;
	add_board(h, kMerge);
	return true;
}

void remember_read(HANDLE h, OVERLAPPED *overlapped, void *buffer) {
	Lock lock;
	watch_locked(h, overlapped).buffer = buffer;
}

void *take_read(HANDLE h, OVERLAPPED *overlapped) {
	if (!g_watched_count) return nullptr;
	Lock lock;
	Watched *known = find_watched(h, overlapped);
	if (!known || !known->buffer) return nullptr;
	void *buffer = known->buffer;
	if (board_mode(h) != kNoBoard) known->buffer = nullptr;
	return buffer;
}

} // namespace xio
