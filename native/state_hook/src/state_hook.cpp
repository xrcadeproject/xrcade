// XRCade state hook: loaded into a running game by XRCade (Scripts/GameState/GameStateWatcher.cs).
// Watches CreateFile* and notes the path of every file that was opened successfully. It only
// observes: arguments, results and the last error reach the game unchanged, and nothing else in the
// game is read or written, except the arguments of the functions that the game's profile or a cabinet
// names (led_hook.cpp, watch_hook.cpp). Those are copied, never changed.
#include "function_hooks.h"
#include "signal_ring.h"

#include <MinHook.h>

#include <cstdio>
#include <cstring>

namespace {

using namespace xst;

constexpr uint32_t kWindowMs = 16;

Header *g_header = nullptr;
Slot *g_slots = nullptr;
LONG64 g_window_ticks_length = 0;
volatile LONG64 g_window_id = 0;
volatile LONG64 g_window_ticks = 0;

decltype(&::CreateFileW) g_CreateFileW = nullptr;
decltype(&::CreateFileA) g_CreateFileA = nullptr;
decltype(&::CreateFile2) g_CreateFile2 = nullptr;

// Time since boot from KUSER_SHARED_DATA. Game loaders may hook the time functions of the process.
uint64_t interrupt_time() {
	struct KSystemTime {
		ULONG low;
		LONG high1, high2;
	};
	const auto *t = (const volatile KSystemTime *)0x7FFE0008;
	for (;;) {
		LONG hi = t->high1;
		ULONG lo = t->low;
		if (hi == t->high2) return ((uint64_t)(ULONG)hi << 32) | lo;
	}
}

LONG64 ticks() {
	LARGE_INTEGER t;
	QueryPerformanceCounter(&t);
	return t.QuadPart;
}

void raise_to(volatile LONG64 *target, LONG64 value) {
	for (LONG64 seen = *target; value > seen;) {
		LONG64 before = InterlockedCompareExchange64(target, value, seen);
		if (before == seen) return;
		seen = before;
	}
}

void count_cost(LONG64 start) {
	LONG64 end = ticks(), spent = end - start;
	InterlockedIncrement64(&g_header->calls);
	InterlockedAdd64(&g_header->total_ticks, spent);
	raise_to(&g_header->worst_call_ticks, spent);
	LONG64 window = end / g_window_ticks_length;
	if (InterlockedExchange64(&g_window_id, window) != window) InterlockedExchange64(&g_window_ticks, 0);
	raise_to(&g_header->worst_window_ticks, InterlockedAdd64(&g_window_ticks, spent));
}

// \\.\COM3, \\.\pipe\...: devices, not files. \\?\C:\... is a file.
template <typename Char>
bool is_device(const Char *path) {
	return path[0] == '\\' && path[1] == '\\' && path[2] == '.';
}

template <typename Char>
void note_open(const Char *path, HANDLE result) {
	if (result == INVALID_HANDLE_VALUE || !path || is_device(path)) return;
	DWORD last_error = GetLastError();
	LONG64 start = ticks();

	size_t length = 0;
	while (path[length]) ++length;
	if (length > kMaxChars) {
		path += length - kMaxChars;
		length = kMaxChars;
	}
	LONG64 index = InterlockedIncrement64(&g_header->next) - 1;
	Slot &slot = g_slots[index % kSlotCount];
	InterlockedExchange64(&slot.sequence, 0);
	slot.time_100ns = interrupt_time();
	slot.kind = kFileOpen;
	slot.length = (uint16_t)length;
	if constexpr (sizeof(Char) == sizeof(wchar_t))
		memcpy(slot.text, path, length * sizeof(wchar_t));
	else
		slot.length = (uint16_t)MultiByteToWideChar(CP_ACP, 0, path, (int)length, slot.text, kMaxChars);
	InterlockedExchange64(&slot.sequence, index + 1);

	count_cost(start);
	SetLastError(last_error);
}

HANDLE WINAPI hook_CreateFileW(LPCWSTR name, DWORD access, DWORD share, LPSECURITY_ATTRIBUTES sa, DWORD disposition,
		DWORD flags, HANDLE templ) {
	HANDLE h = g_CreateFileW(name, access, share, sa, disposition, flags, templ);
	note_open(name, h);
	return h;
}

HANDLE WINAPI hook_CreateFileA(LPCSTR name, DWORD access, DWORD share, LPSECURITY_ATTRIBUTES sa, DWORD disposition,
		DWORD flags, HANDLE templ) {
	HANDLE h = g_CreateFileA(name, access, share, sa, disposition, flags, templ);
	note_open(name, h);
	return h;
}

HANDLE WINAPI hook_CreateFile2(LPCWSTR name, DWORD access, DWORD share, DWORD disposition,
		LPCREATEFILE2_EXTENDED_PARAMETERS params) {
	HANDLE h = g_CreateFile2(name, access, share, disposition, params);
	note_open(name, h);
	return h;
}

bool create_ring() {
	wchar_t name[64];
	swprintf_s(name, L"Local\\xrcade-state-%lu", GetCurrentProcessId());
	constexpr DWORD size = sizeof(Header) + kSlotCount * sizeof(Slot);
	HANDLE mapping = CreateFileMappingW(INVALID_HANDLE_VALUE, nullptr, PAGE_READWRITE, 0, size, name);
	if (!mapping) return false;
	g_header = (Header *)MapViewOfFile(mapping, FILE_MAP_ALL_ACCESS, 0, 0, size);
	if (!g_header) {
		CloseHandle(mapping);
		return false;
	}
	// The handle stays open for the life of the game, so XRCade can restart and still read the past.
	g_slots = (Slot *)(g_header + 1);
	ZeroMemory(g_header, size); // touch every page now, not while the game runs
	g_header->version = kVersion;
	g_header->slot_count = kSlotCount;
	g_header->slot_size = sizeof(Slot);
	g_header->pid = GetCurrentProcessId();
	LARGE_INTEGER frequency;
	QueryPerformanceFrequency(&frequency);
	g_window_ticks_length = frequency.QuadPart * kWindowMs / 1000;
	return true;
}

// kernel32's CreateFile* only jump into kernelbase, so hooking kernelbase covers both.
template <typename Function>
bool hook(HMODULE module, const char *name, Function detour, Function *original) {
	void *target = (void *)GetProcAddress(module, name);
	return target && MH_CreateHook(target, (void *)detour, (void **)original) == MH_OK && MH_EnableHook(target) == MH_OK;
}

uint32_t install_hooks() {
	HMODULE kernelbase = GetModuleHandleW(L"kernelbase.dll");
	if (!kernelbase || MH_Initialize() != MH_OK) return 0;
	uint32_t count = 0;
	count += hook(kernelbase, "CreateFileW", &hook_CreateFileW, &g_CreateFileW);
	count += hook(kernelbase, "CreateFileA", &hook_CreateFileA, &g_CreateFileA);
	count += hook(kernelbase, "CreateFile2", &hook_CreateFile2, &g_CreateFile2);
	return count;
}

} // namespace

extern "C" __declspec(dllexport) const char *xrcade_state_hook_version() {
	return XRCADE_STATE_HOOK_VERSION;
}

BOOL APIENTRY DllMain(HMODULE module, DWORD reason, LPVOID) {
	if (reason == DLL_PROCESS_ATTACH) {
		DisableThreadLibraryCalls(module);
		// Never unload: the hooks live as long as the process.
		HMODULE pinned;
		GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_PIN,
				(LPCWSTR)&xrcade_state_hook_version, &pinned);
		if (create_ring()) {
			// In DllMain on purpose: the loader lock keeps this apart from the serial hook, which patches
			// CreateFile* in its own DllMain. Two hooks written at the same moment would lose one of them.
			g_header->hooked = install_hooks();
			start_function_hooks();
			MemoryBarrier();
			g_header->magic = kMagic;
		}
	}
	return TRUE;
}
