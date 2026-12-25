#include "common.h"

#include <cstdarg>
#include <cstdio>
#include <mutex>

namespace xsh {

namespace {
std::mutex g_log_mutex;
wchar_t g_log_path[MAX_PATH] = {};
constexpr LONGLONG kMaxLogBytes = 2 * 1024 * 1024;
// Local time read straight from KUSER_SHARED_DATA (system time and time zone bias, both kept
// up to date by the kernel). Games and their loaders may hook GetLocalTime/GetSystemTime*
// inside the process; log lines from one game run jumped between time zones.
SYSTEMTIME local_now() {
	struct KSystemTime {
		ULONG LowPart;
		LONG High1Time;
		LONG High2Time;
	};
	auto read = [](const volatile KSystemTime *t) {
		for (;;) {
			LONG hi = t->High1Time;
			ULONG lo = t->LowPart;
			if (hi == t->High2Time) return (LONGLONG)(((ULONGLONG)(ULONG)hi << 32) | lo);
		}
	};
	const auto *shared = (const volatile BYTE *)0x7FFE0000;
	LONGLONG system = read((const volatile KSystemTime *)(shared + 0x14)); // SystemTime
	LONGLONG bias = read((const volatile KSystemTime *)(shared + 0x20)); // TimeZoneBias
	LONGLONG local = system - bias;
	FILETIME ft = { (DWORD)local, (DWORD)((ULONGLONG)local >> 32) };
	SYSTEMTIME t = {};
	FileTimeToSystemTime(&ft, &t);
	return t;
}
} // namespace

bool g_verbose = false;

void log_init() {
	wchar_t flag[8];
	g_verbose = GetEnvironmentVariableW(L"XRCADE_SERIAL_HOOK_VERBOSE", flag, 8) > 0 && flag[0] == L'1';
	wchar_t dir[MAX_PATH];
	DWORD n = GetTempPathW(MAX_PATH, dir);
	if (n == 0 || n >= MAX_PATH - 32) return;
	swprintf_s(g_log_path, L"%sxrcade_serial_hook.log", dir);
	// Keep the shared log small: start over once it grew past the limit.
	WIN32_FILE_ATTRIBUTE_DATA fa;
	if (GetFileAttributesExW(g_log_path, GetFileExInfoStandard, &fa)) {
		LONGLONG size = ((LONGLONG)fa.nFileSizeHigh << 32) | fa.nFileSizeLow;
		if (size > kMaxLogBytes) DeleteFileW(g_log_path);
	}
}

void logf(const char *fmt, ...) {
	if (!g_log_path[0]) return;
	DWORD saved_error = GetLastError(); // callers often set the error the game sees right before logging

	char msg[1024];
	va_list ap;
	va_start(ap, fmt);
	vsnprintf(msg, sizeof(msg), fmt, ap);
	va_end(ap);

	SYSTEMTIME t = local_now();
	char line[1280];
	int len = snprintf(line, sizeof(line), "%04u-%02u-%02u %02u:%02u:%02u.%03u [%s pid %lu] %s\r\n",
			t.wYear, t.wMonth, t.wDay, t.wHour, t.wMinute, t.wSecond, t.wMilliseconds,
			narrow(exe_name()).c_str(), GetCurrentProcessId(), msg);
	if (len >= (int)sizeof(line)) len = (int)sizeof(line) - 1;
	if (len > 0) {
		std::lock_guard<std::mutex> lock(g_log_mutex);
		HANDLE f = g_orig.CreateFileW(g_log_path, FILE_APPEND_DATA, FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE,
				nullptr, OPEN_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr);
		if (f != INVALID_HANDLE_VALUE) {
			DWORD written;
			g_orig.WriteFile(f, line, (DWORD)len, &written, nullptr);
			g_orig.CloseHandle(f);
		}
	}
	SetLastError(saved_error);
}

} // namespace xsh
