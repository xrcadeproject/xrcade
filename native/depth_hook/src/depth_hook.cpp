// XRCade depth hook: loaded into a running Direct3D 11 program. While XRCade keeps the block's
// heartbeat fresh it finds the depth buffer with the most draws per frame, copies it and sends a
// nearness picture through GPU Capture's shared textures. Otherwise it only forwards the game's
// Direct3D calls. It never changes the game's arguments, results or last error.
#include "depth_hook.h"
#include "depth_sender.h"

#include <MinHook.h>

#include <cstdarg>
#include <cstdio>
#include <cstring>
#include <cwchar>

namespace xdh {

xrcade::DepthBlock *g_block = nullptr;
HMODULE g_module = nullptr;

namespace {

CRITICAL_SECTION g_log_lock;
bool g_log_lock_ready = false;
DWORD g_last_failure_tick = 0;
xrcade::DepthStatus g_last_failure_status = xrcade::DepthStatus::Sleeping;

void log_time(char *out, size_t size) {
	SYSTEMTIME local;
	GetLocalTime(&local);
	snprintf(out, size, "%04u-%02u-%02u %02u:%02u:%02u.%03u", local.wYear, local.wMonth, local.wDay, local.wHour,
			local.wMinute, local.wSecond, local.wMilliseconds);
}

} // namespace

uint64_t now_ms() {
	return GetTickCount64();
}

bool awake() {
	if (!g_block) return false;
	int64_t heartbeat = g_block->heartbeat_ms;
	int64_t age = (int64_t)now_ms() - heartbeat;
	return heartbeat != 0 && age <= (int64_t)xrcade::kDepthAwakeMs;
}

void log_line(const char *format, ...) {
	wchar_t temp[MAX_PATH];
	DWORD length = GetTempPathW(MAX_PATH, temp);
	if (!length || length >= MAX_PATH) return;
	wcscat_s(temp, MAX_PATH, L"xrcade_depth_hook.log");

	char message[1200];
	char stamp[40];
	log_time(stamp, sizeof(stamp));
	int used = snprintf(message, sizeof(message), "%s ", stamp);
	if (used < 0 || used >= (int)sizeof(message)) return;
	va_list args;
	va_start(args, format);
	int added = vsnprintf(message + used, sizeof(message) - used, format, args);
	va_end(args);
	if (added < 0) return;
	size_t total = (size_t)used + (size_t)added;
	if (total > sizeof(message) - 3) total = sizeof(message) - 3;
	message[total++] = '\r';
	message[total++] = '\n';

	if (g_log_lock_ready) EnterCriticalSection(&g_log_lock);
	HANDLE file = CreateFileW(temp, FILE_APPEND_DATA, FILE_SHARE_READ | FILE_SHARE_WRITE, nullptr, OPEN_ALWAYS,
			FILE_ATTRIBUTE_NORMAL, nullptr);
	if (file != INVALID_HANDLE_VALUE) {
		DWORD written = 0;
		WriteFile(file, message, (DWORD)total, &written, nullptr);
		CloseHandle(file);
	}
	if (g_log_lock_ready) LeaveCriticalSection(&g_log_lock);
}

void report_failure(xrcade::DepthStatus status, const char *format, ...) {
	DWORD tick = (DWORD)now_ms();
	bool log = status != g_last_failure_status || tick - g_last_failure_tick > 2000;
	g_last_failure_status = status;
	g_last_failure_tick = tick;
	set_status(status);
	if (!log) return;
	char text[1024];
	va_list args;
	va_start(args, format);
	vsnprintf(text, sizeof(text), format, args);
	va_end(args);
	log_line("%s", text);
}

void set_status(xrcade::DepthStatus status) {
	if (g_block) InterlockedExchange((volatile LONG *)&g_block->status, (LONG)status);
}

} // namespace xdh

namespace {

bool create_block() {
	wchar_t name[64];
	swprintf_s(name, L"Local\\xrcade-depth-%lu", GetCurrentProcessId());
	// The handle stays open for the life of the game, so XRCade can restart and connect again.
	HANDLE mapping = CreateFileMappingW(INVALID_HANDLE_VALUE, nullptr, PAGE_READWRITE, 0,
			sizeof(xrcade::DepthBlock), name);
	if (!mapping) return false;
	xrcade::DepthBlock *block = (xrcade::DepthBlock *)MapViewOfFile(mapping, FILE_MAP_ALL_ACCESS, 0, 0,
			sizeof(xrcade::DepthBlock));
	if (!block) {
		CloseHandle(mapping);
		return false;
	}
	ZeroMemory(block, sizeof(*block));
	block->version = xrcade::kDepthVersion;
	block->status = (uint32_t)xrcade::DepthStatus::Sleeping;
	xdh::g_block = block;
	return true;
}

DWORD WINAPI start_hook(void *) {
	if (xdh::g_block) {
		bool installed = xdh::start_depth_capture();
		InterlockedExchange((volatile LONG *)&xdh::g_block->hook_ready, installed ? 1 : 0);
		if (!installed) xdh::report_failure(xrcade::DepthStatus::Failed, "Direct3D 11 hooks could not be installed");
		MemoryBarrier();
		InterlockedExchange((volatile LONG *)&xdh::g_block->magic, (LONG)xrcade::kDepthMagic);
	}
	return 0;
}

} // namespace

extern "C" __declspec(dllexport) const char *xrcade_depth_hook_version() {
	return XRCADE_DEPTH_HOOK_VERSION;
}

BOOL APIENTRY DllMain(HMODULE module, DWORD reason, LPVOID) {
	if (reason == DLL_PROCESS_ATTACH) {
		xdh::g_module = module;
		DisableThreadLibraryCalls(module);
		InitializeCriticalSection(&xdh::g_log_lock);
		xdh::g_log_lock_ready = true;
		// Never unload: the hooks live as long as the process.
		HMODULE pinned;
		GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_PIN,
				(LPCWSTR)&xrcade_depth_hook_version, &pinned);
		if (create_block()) {
			HANDLE thread = CreateThread(nullptr, 0, start_hook, nullptr, 0, nullptr);
			if (thread) CloseHandle(thread);
		}
	}
	return TRUE;
}
