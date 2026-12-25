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
	if (!t_noting) {
		t_noting = true;
		const uint64_t arguments[4] = { a, b, c, d };
		led_note(Slot, arguments);
		watch_note(Slot, arguments);
		t_noting = false;
	}
	return g_hooks[Slot].original(a, b, c, d);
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

// MinHook stops all other threads while it patches. Two DLLs doing that at once could stop each other
// for good, so this takes the loader lock, like the DllMain of the serial hook does.
bool install(void *target, int slot, volatile LONG *published) {
	using Lock = LONG(NTAPI *)(ULONG, ULONG *, ULONG_PTR *);
	using Unlock = LONG(NTAPI *)(ULONG, ULONG_PTR);
	HMODULE ntdll = GetModuleHandleW(L"ntdll.dll");
	auto lock = (Lock)GetProcAddress(ntdll, "LdrLockLoaderLock");
	auto unlock = (Unlock)GetProcAddress(ntdll, "LdrUnlockLoaderLock");
	ULONG_PTR cookie = 0;
	if (!lock || !unlock || lock(0, nullptr, &cookie) < 0) return false;
	void *detour = detour_of(slot, std::make_integer_sequence<int, kMaxHooks>());
	bool ok = MH_CreateHook(target, detour, (void **)&g_hooks[slot].original) == MH_OK;
	if (ok) {
		*published = slot;
		ok = MH_EnableHook(target) == MH_OK;
		if (!ok) *published = -1;
	}
	unlock(0, cookie);
	return ok;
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

xst::LedState xst::hook_function(const wchar_t *module_name, const char *function, volatile LONG *slot) {
	HMODULE module = GetModuleHandleW(module_name);
	if (!module) return kLedWaiting;
	void *target = (void *)game_get_proc_address()(module, function);
	if (!target) return kLedNoFunction;
	for (int i = 0; i < g_hook_count; ++i) {
		if (g_hooks[i].target != target) continue;
		*slot = i;
		return kLedHooked;
	}
	// The game may unload its driver, but the patched code has to stay where it is.
	HMODULE pinned;
	if (g_hook_count == kMaxHooks
			|| !GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_PIN, (LPCWSTR)target, &pinned)
			|| !install(target, g_hook_count, slot))
		return kLedFailed;
	g_hooks[g_hook_count++].target = target;
	return kLedHooked;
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
