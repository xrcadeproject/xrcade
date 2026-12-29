#include "function_hooks.h"

#include <MinHook.h>

#include <cstring>
#include <utility>

namespace {

using namespace xst;

constexpr DWORD kModulePollMs = 100;

// Integer and pointer arguments only; the first four travel in registers.
using GameFunction = uint64_t(WINAPI *)(uint64_t, uint64_t, uint64_t, uint64_t);

struct Hooked {
	void *target;
	GameFunction original;
};
Hooked g_hooks[kMaxHooks];
int g_hook_count = 0;
HANDLE g_events[2];
// A watched function may be one that the copying itself calls.
thread_local bool t_noting = false;

template <int Slot>
uint64_t WINAPI detour(uint64_t a, uint64_t b, uint64_t c, uint64_t d) {
	uint64_t answer = 0;
	bool call_original = true;
	if (!t_noting) {
		t_noting = true;
		const uint64_t arguments[4] = { a, b, c, d };
		call_original = led_before_call(Slot, arguments, &answer);
		watch_note(Slot, arguments);
		t_noting = false;
	}
	if (!call_original) return answer;
	uint64_t result = g_hooks[Slot].original(a, b, c, d);
	return led_after_open(Slot, result);
}

template <int... Slots>
void *detour_of(int slot, std::integer_sequence<int, Slots...>) {
	static void *const detours[] = { (void *)&detour<Slots>... };
	return detours[slot];
}

using GetProcAddressFunction = decltype(&::GetProcAddress);

// The game's own import of GetProcAddress. A loader may have replaced it to hand the game another
// function than the driver's: asking the same way finds the function the game really calls.
GetProcAddressFunction game_get_proc_address() {
	auto *base = (uint8_t *)GetModuleHandleW(nullptr);
	auto *nt = (IMAGE_NT_HEADERS *)(base + ((IMAGE_DOS_HEADER *)base)->e_lfanew);
	const auto &directory = nt->OptionalHeader.DataDirectory[IMAGE_DIRECTORY_ENTRY_IMPORT];
	if (!directory.VirtualAddress) return &::GetProcAddress;
	for (auto *dll = (IMAGE_IMPORT_DESCRIPTOR *)(base + directory.VirtualAddress); dll->Name; ++dll) {
		if (!dll->OriginalFirstThunk) continue;
		auto *names = (IMAGE_THUNK_DATA *)(base + dll->OriginalFirstThunk);
		auto *functions = (IMAGE_THUNK_DATA *)(base + dll->FirstThunk);
		for (; names->u1.AddressOfData; ++names, ++functions) {
			if (IMAGE_SNAP_BY_ORDINAL(names->u1.Ordinal)) continue;
			auto *import = (IMAGE_IMPORT_BY_NAME *)(base + names->u1.AddressOfData);
			if (!strcmp(import->Name, "GetProcAddress")) return (GetProcAddressFunction)functions->u1.Function;
		}
	}
	return &::GetProcAddress;
}

using LockLoader = LONG(NTAPI *)(ULONG, ULONG *, ULONG_PTR *);
using UnlockLoader = LONG(NTAPI *)(ULONG, ULONG_PTR);

// MinHook stops all other threads while it patches. Two DLLs doing that at once could stop each other
// for good, so hooking takes the loader lock, like the DllMain of the serial hook does.
struct LoaderLock {
	UnlockLoader unlock = nullptr;
	ULONG_PTR cookie = 0;
	bool held = false;
	LoaderLock() {
		HMODULE ntdll = GetModuleHandleW(L"ntdll.dll");
		auto lock = ntdll ? (LockLoader)GetProcAddress(ntdll, "LdrLockLoaderLock") : nullptr;
		unlock = ntdll ? (UnlockLoader)GetProcAddress(ntdll, "LdrUnlockLoaderLock") : nullptr;
		held = lock && unlock && lock(0, nullptr, &cookie) >= 0;
	}
	~LoaderLock() {
		if (held) unlock(0, cookie);
	}
};

LedState hook_target(void *target, volatile LONG *slot) {
	if (!target) return kLedNoFunction;
	for (int i = 0; i < g_hook_count; ++i) {
		if (g_hooks[i].target != target) continue;
		*slot = i;
		return kLedHooked;
	}
	if (g_hook_count == kMaxHooks) return kLedFailed;
	// The game may unload its driver, but the patched code has to stay where it is.
	HMODULE pinned;
	if (!GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_PIN, (LPCWSTR)target, &pinned))
		return kLedFailed;
	int index = g_hook_count;
	if (MH_CreateHook(target, detour_of(index, std::make_integer_sequence<int, kMaxHooks>()),
			(void **)&g_hooks[index].original) != MH_OK)
		return kLedFailed;
	g_hooks[index].target = target;
	*slot = index;
	if (MH_EnableHook(target) != MH_OK) {
		*slot = -1;
		MH_RemoveHook(target);
		g_hooks[index].target = nullptr;
		return kLedFailed;
	}
	g_hook_count = index + 1;
	return kLedHooked;
}

using LoadLibraryExWFunction = HMODULE(WINAPI *)(LPCWSTR, HANDLE, DWORD);
LoadLibraryExWFunction g_original_load_library_ex_w = nullptr;
thread_local int t_load_depth = 0;

// MinHook suspends every other thread while it patches, which deadlocks inside the loader's own
// DLL notification (the loading thread never returns). LoadLibraryExW returns after the loader
// released its lock, so the requested module is hooked here, before the game gets its handle.
HMODULE WINAPI detour_load_library_ex_w(LPCWSTR name, HANDLE file, DWORD flags) {
	++t_load_depth;
	HMODULE module = g_original_load_library_ex_w(name, file, flags);
	--t_load_depth;
	DWORD error = GetLastError();
	if (t_load_depth == 0) led_poll();
	SetLastError(error);
	return module;
}

DWORD WINAPI serve(void *) {
	bool waiting = false;
	for (;;) {
		DWORD signalled = WaitForMultipleObjects(2, g_events, FALSE, waiting ? kModulePollMs : INFINITE);
		if (signalled == WAIT_OBJECT_0) led_request();
		else if (signalled == WAIT_OBJECT_0 + 1) watch_request();
		else if (signalled == WAIT_FAILED) return 0;
		bool led_waiting = led_poll();
		waiting = watch_poll() || led_waiting;
	}
}

} // namespace

xst::LedState xst::hook_function_in(HMODULE module, const char *function, volatile LONG *slot) {
	if (!module) return kLedFailed;
	LoaderLock lock;
	if (!lock.held) return kLedFailed;
	void *target = (void *)game_get_proc_address()(module, function);
	return hook_target(target, slot);
}

xst::LedState xst::hook_function(const wchar_t *module_name, const char *function, volatile LONG *slot) {
	HMODULE module = GetModuleHandleW(module_name);
	if (!module) return kLedWaiting;
	return hook_function_in(module, function, slot);
}

bool xst::start_function_hooks() {
	g_events[0] = led_open();
	g_events[1] = watch_open();
	if (!g_events[0] || !g_events[1]) return false;
	HANDLE thread = CreateThread(nullptr, 0, serve, nullptr, 0, nullptr);
	if (!thread) return false;
	CloseHandle(thread);
	return true;
}

void xst::hook_module_loads() {
	static LONG state = 0;
	if (InterlockedCompareExchange(&state, 1, 0) != 0) return;
	LoaderLock lock;
	HMODULE kernelbase = GetModuleHandleW(L"kernelbase.dll");
	void *target = kernelbase ? (void *)GetProcAddress(kernelbase, "LoadLibraryExW") : nullptr;
	if (!lock.held || !target
			|| MH_CreateHook(target, (void *)&detour_load_library_ex_w, (void **)&g_original_load_library_ex_w) != MH_OK
			|| MH_EnableHook(target) != MH_OK) {
		InterlockedExchange(&state, -1);
	}
}
