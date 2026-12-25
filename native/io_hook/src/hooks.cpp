// An emulation of the board (or any other tool) points the program's imports at its own functions, and
// those answer the board without calling Windows. Taking the import back would make the two chase each
// other: whichever comes second saves the first as "original", and the first one, coming back, would then
// call itself in a circle. So nothing in the import tables is changed here. Instead the functions found
// there get an inline hook of their own, just like Windows' functions. That works in any order, for
// pointers handed out by a replaced GetProcAddress and for modules loaded later. A call that passes
// through several hooked functions is handled in the outermost one only.
#include "hooks.h"
#include "handles.h"
#include "imports.h"
#include "pending_reads.h"
#include "reports.h"
#include "virtual_board.h"

#include <MinHook.h>

#include <cstring>
#include <utility>

namespace xio {

namespace {

enum Function { kCreateFileW, kCreateFileA, kReadFile, kWriteFile, kDeviceIoControl, kGetResult, kGetResultEx, kCancelIoEx, kCloseHandle, kFunctions, kListW = kFunctions, kListA, kSearched };
// The last two are only looked for: whoever replaced them answers the program's device search.
const char *const kNames[kSearched] = { "CreateFileW", "CreateFileA", "ReadFile", "WriteFile", "DeviceIoControl", "GetOverlappedResult",
	"GetOverlappedResultEx", "CancelIoEx", "CloseHandle", "SetupDiGetClassDevsW", "SetupDiGetClassDevsA" };

constexpr int kMaxTargets = 8;
constexpr DWORD kGetInputReport = 0xB01A2, kSetOutputReport = 0xB0195;

void *g_targets[kFunctions][kMaxTargets];
void *g_originals[kFunctions][kMaxTargets]; // [..][0] is Windows' own function

__declspec(thread) int t_depth = 0;

struct Outermost {
	const bool yes = t_depth++ == 0;
	~Outermost() { --t_depth; }
};

template <typename Char>
void note_open(const Char *path, HANDLE h) {
	if (h == INVALID_HANDLE_VALUE || !is_board_path(path)) return;
	const DWORD error = GetLastError();
	if (can_be_board(h)) add_board(h, kMerge);
	SetLastError(error);
}

HANDLE open_virtual(DWORD access, DWORD share, SECURITY_ATTRIBUTES *security) {
	HANDLE h = ((decltype(&::CreateFileW))g_originals[kCreateFileW][0])(L"NUL", access, share | FILE_SHARE_READ | FILE_SHARE_WRITE,
			security, OPEN_EXISTING, FILE_FLAG_OVERLAPPED, nullptr);
	if (h != INVALID_HANDLE_VALUE) add_board(h, kVirtual);
	return h;
}

template <int N>
HANDLE WINAPI create_file_w(LPCWSTR path, DWORD access, DWORD share, SECURITY_ATTRIBUTES *security, DWORD disposition, DWORD flags, HANDLE templ) {
	const Outermost outermost;
	if (outermost.yes && is_virtual_path(path)) return open_virtual(access, share, security);
	HANDLE h = ((decltype(&::CreateFileW))g_originals[kCreateFileW][N])(path, access, share, security, disposition, flags, templ);
	if (outermost.yes) note_open(path, h);
	return h;
}

template <int N>
HANDLE WINAPI create_file_a(LPCSTR path, DWORD access, DWORD share, SECURITY_ATTRIBUTES *security, DWORD disposition, DWORD flags, HANDLE templ) {
	const Outermost outermost;
	if (outermost.yes && is_virtual_path(path)) return open_virtual(access, share, security);
	HANDLE h = ((decltype(&::CreateFileA))g_originals[kCreateFileA][N])(path, access, share, security, disposition, flags, templ);
	if (outermost.yes) note_open(path, h);
	return h;
}

BOOL read_board(Read next, Mode mode, HANDLE h, void *buffer, DWORD bytes, DWORD *read, OVERLAPPED *overlapped) {
	if (overlapped) {
		// Without an event the program may wait for the device itself, which our own read would signal too early.
		if (mode == kVirtual || overlapped->hEvent || !is_real_device(h))
			return begin_read(mode == kVirtual ? nullptr : next, h, buffer, bytes, read, overlapped);
		remember_read(h, overlapped, buffer);
		return next(h, buffer, bytes, read, overlapped);
	}
	if (mode == kVirtual) {
		if (!read) {
			SetLastError(ERROR_INVALID_PARAMETER);
			return FALSE;
		}
		Sleep(1);
		virtual_report(buffer);
		*read = kReportBytes;
		merge(buffer, *read, mode);
		return TRUE;
	}
	const BOOL ok = next(h, buffer, bytes, read, nullptr);
	const DWORD error = GetLastError();
	if (ok && read) merge(buffer, *read, mode);
	SetLastError(error);
	return ok;
}

template <int N>
BOOL WINAPI read_file(HANDLE h, void *buffer, DWORD bytes, DWORD *read, OVERLAPPED *overlapped) {
	const Outermost outermost;
	const auto next = (Read)g_originals[kReadFile][N];
	if (!outermost.yes || !buffer || bytes < kReportBytes || bytes > kMaxReadBytes) return next(h, buffer, bytes, read, overlapped);

	const DWORD error_before = GetLastError();
	Mode mode = board_mode(h);
	if (mode == kNoBoard && bytes == kReportBytes && watch_read(h, overlapped, buffer)) mode = kMerge;
	SetLastError(error_before);
	if (mode != kNoBoard) return read_board(next, mode, h, buffer, bytes, read, overlapped);

	const BOOL ok = next(h, buffer, bytes, read, overlapped);
	if (ok && !overlapped && read) {
		const DWORD error = GetLastError();
		watch_result(h, nullptr, buffer, *read);
		SetLastError(error);
	}
	return ok;
}

template <int N>
BOOL WINAPI write_file(HANDLE h, const void *buffer, DWORD bytes, DWORD *written, OVERLAPPED *overlapped) {
	const Outermost outermost;
	if (outermost.yes && buffer && bytes == kReportBytes) {
		const DWORD error = GetLastError();
		const Mode mode = board_mode(h);
		if (mode == kVirtual) {
			virtual_write(buffer, bytes);
			if (written) *written = bytes;
			if (overlapped) {
				overlapped->Internal = 0;
				overlapped->InternalHigh = bytes;
				if (overlapped->hEvent) SetEvent(overlapped->hEvent);
			}
			return TRUE;
		}
		if (mode != kNoBoard || watch_write(h, buffer, bytes)) note_output(buffer, bytes);
		SetLastError(error);
	}
	return ((decltype(&::WriteFile))g_originals[kWriteFile][N])(h, buffer, bytes, written, overlapped);
}

template <int N>
BOOL WINAPI device_io_control(HANDLE h, DWORD code, void *in, DWORD in_bytes, void *out, DWORD out_bytes, DWORD *returned, OVERLAPPED *overlapped) {
	const Outermost outermost;
	const auto next = (decltype(&::DeviceIoControl))g_originals[kDeviceIoControl][N];
	const Mode mode = outermost.yes ? board_mode(h) : kNoBoard;
	if (mode == kVirtual) return virtual_control(code, in, in_bytes, out, out_bytes, returned, overlapped);
	if (outermost.yes && code == kSetOutputReport) {
		const void *report = in && in_bytes ? in : out;
		const DWORD bytes = in && in_bytes ? in_bytes : out_bytes;
		if (mode != kNoBoard || watch_write(h, report, bytes)) note_output(report, bytes);
	}
	const bool wanted = mode != kNoBoard && code == kGetInputReport && out;
	if (wanted && overlapped) remember_read(h, overlapped, out);
	const BOOL ok = next(h, code, in, in_bytes, out, out_bytes, returned, overlapped);
	if (wanted && ok) {
		const DWORD error = GetLastError();
		// hid.dll does not always pass on how many bytes came back.
		if (!overlapped || take_read(h, overlapped)) merge(out, out_bytes < kReportBytes ? out_bytes : kReportBytes, kMerge);
		SetLastError(error);
	}
	return ok;
}

void before_result(HANDLE h, OVERLAPPED *overlapped, DWORD milliseconds) {
	if (!overlapped || overlapped->hEvent || !milliseconds || board_mode(h) == kNoBoard || is_real_device(h)) return;
	// Windows would wait for the handle, which says nothing about a read that we complete.
	const ULONGLONG start = GetTickCount64();
	while (overlapped->Internal == 0x103 && (milliseconds == INFINITE || GetTickCount64() - start < milliseconds)) Sleep(1);
}

void after_result(HANDLE h, OVERLAPPED *overlapped, BOOL ok, const DWORD *bytes) {
	if (!ok || !bytes) return;
	const DWORD error = GetLastError();
	if (board_mode(h) == kNoBoard) watch_result(h, overlapped, nullptr, *bytes);
	else if (void *buffer = take_read(h, overlapped)) merge(buffer, *bytes, kMerge);
	SetLastError(error);
}

template <int N>
BOOL WINAPI get_result(HANDLE h, OVERLAPPED *overlapped, DWORD *bytes, BOOL wait) {
	const Outermost outermost;
	if (outermost.yes) before_result(h, overlapped, wait ? INFINITE : 0);
	const BOOL ok = ((decltype(&::GetOverlappedResult))g_originals[kGetResult][N])(h, overlapped, bytes, wait);
	if (outermost.yes) after_result(h, overlapped, ok, bytes);
	return ok;
}

template <int N>
BOOL WINAPI get_result_ex(HANDLE h, OVERLAPPED *overlapped, DWORD *bytes, DWORD milliseconds, BOOL alertable) {
	const Outermost outermost;
	if (outermost.yes) before_result(h, overlapped, milliseconds);
	const BOOL ok = ((decltype(&::GetOverlappedResultEx))g_originals[kGetResultEx][N])(h, overlapped, bytes, milliseconds, alertable);
	if (outermost.yes) after_result(h, overlapped, ok, bytes);
	return ok;
}

template <int N>
BOOL WINAPI cancel_io_ex(HANDLE h, OVERLAPPED *overlapped) {
	const Outermost outermost;
	if (outermost.yes && board_mode(h) != kNoBoard) overlapped = running(overlapped);
	return ((decltype(&::CancelIoEx))g_originals[kCancelIoEx][N])(h, overlapped);
}

template <int N>
BOOL WINAPI close_handle(HANDLE h) {
	const Outermost outermost;
	if (outermost.yes) forget(h);
	return ((decltype(&::CloseHandle))g_originals[kCloseHandle][N])(h);
}

template <int... N>
void *detour(int function, int target, std::integer_sequence<int, N...>) {
	static void *const table[kFunctions][kMaxTargets] = {
		{ (void *)&create_file_w<N>... },
		{ (void *)&create_file_a<N>... },
		{ (void *)&read_file<N>... },
		{ (void *)&write_file<N>... },
		{ (void *)&device_io_control<N>... },
		{ (void *)&get_result<N>... },
		{ (void *)&get_result_ex<N>... },
		{ (void *)&cancel_io_ex<N>... },
		{ (void *)&close_handle<N>... },
	};
	return table[function][target];
}

bool queue_hook(int function, void *target) {
	for (int n = 0; n < kMaxTargets; ++n) {
		if (g_targets[function][n] == target) return false;
		if (g_targets[function][n]) continue;
		void *replacement = detour(function, n, std::make_integer_sequence<int, kMaxTargets>());
		g_targets[function][n] = target; // also after a failure, so that it is tried once
		if (MH_CreateHook(target, replacement, &g_originals[function][n]) != MH_OK || MH_QueueEnableHook(target) != MH_OK) return false;
		InterlockedIncrement(&g_block->functions);
		return true;
	}
	return false;
}

bool g_queued = false, g_search_replaced = false;

void found_redirect(const char *name, void *target) {
	if (name == kNames[kListW] || name == kNames[kListA]) {
		g_search_replaced = true;
		return;
	}
	int function = 0;
	while (kNames[function] != name) ++function;
	for (void *known : g_targets[function])
		if (known == target) return;
	// The patched code has to stay where it is. Code outside of any module cannot be held in place.
	HMODULE owner;
	if (!GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_PIN, (LPCWSTR)target, &owner)) return;
	if (!queue_hook(function, target)) return;
	if (function == kDeviceIoControl) add_io_control((IoControl)target);
	InterlockedIncrement(&g_block->redirected);
	g_queued = true;
}

} // namespace

bool install_hooks() {
	HMODULE kernelbase = GetModuleHandleW(L"kernelbase.dll");
	if (!kernelbase || MH_Initialize() != MH_OK) return false;
	init_handles(&::DeviceIoControl);
	bool all = true;
	for (int f = 0; f < kFunctions; ++f) {
		void *target = (void *)GetProcAddress(kernelbase, kNames[f]);
		all &= target && queue_hook(f, target);
	}
	if (g_originals[kDeviceIoControl][0]) init_handles((IoControl)g_originals[kDeviceIoControl][0]);
	return MH_ApplyQueued() == MH_OK && all;
}

void look_for_redirects() {
	find_redirects(kNames, kSearched, found_redirect);
	if (g_search_replaced) retire_virtual_board();
}

void hook_redirects() {
	if (g_queued) MH_ApplyQueued();
	g_queued = false;
}

} // namespace xio
