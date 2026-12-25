// XRCade relay hook: loaded into a running game by XRCade. The game believes that it stands in one local
// network with the machines of the other players. Traffic to them goes to XRCade on this PC, which passes
// it on. All other traffic stays as it is.
#include "relay_block.h"

#include <MinHook.h>

#include <cstdio>

namespace xrelay {
Block *g_block = nullptr;

namespace {

using LockLoader = LONG(NTAPI *)(ULONG, ULONG *, ULONG_PTR *);
using UnlockLoader = LONG(NTAPI *)(ULONG, ULONG_PTR);

bool open_block() {
	wchar_t name[64];
	swprintf_s(name, L"Local\\xrcade-relay-%lu", GetCurrentProcessId());
	// The handle stays open for the life of the game, so XRCade can restart and connect again.
	HANDLE mapping = OpenFileMappingW(FILE_MAP_ALL_ACCESS, FALSE, name);
	if (!mapping) return false;
	g_block = (Block *)MapViewOfFile(mapping, FILE_MAP_ALL_ACCESS, 0, 0, sizeof(Block));
	if (g_block && g_block->version == kVersion && g_block->machine) return true;
	CloseHandle(mapping);
	return false;
}

// Modules must not come and go meanwhile, and XRCade's other hooks install themselves under the same
// lock: two of them suspending each other's threads at once would never end.
DWORD WINAPI watch_modules(void *) {
	HMODULE ntdll = GetModuleHandleW(L"ntdll.dll");
	const auto lock = (LockLoader)GetProcAddress(ntdll, "LdrLockLoaderLock");
	const auto unlock = (UnlockLoader)GetProcAddress(ntdll, "LdrUnlockLoaderLock");
	if (!lock || !unlock) return 0;
	const ULONGLONG start = GetTickCount64();
	for (;;) {
		Sleep(GetTickCount64() - start < 60000 ? 20 : 1000);
		ULONG_PTR cookie = 0;
		if (lock(0, nullptr, &cookie) < 0) continue;
		look_for_address_functions();
		unlock(0, cookie);
	}
}

} // namespace
} // namespace xrelay

extern "C" __declspec(dllexport) const char *xrcade_relay_hook_version() {
	return XRCADE_RELAY_HOOK_VERSION;
}

BOOL APIENTRY DllMain(HMODULE module, DWORD reason, LPVOID) {
	using namespace xrelay;
	if (reason != DLL_PROCESS_ATTACH) return TRUE;
	DisableThreadLibraryCalls(module);
	// Never unload: the hooks live as long as the process.
	HMODULE pinned;
	GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_PIN,
			(LPCWSTR)&xrcade_relay_hook_version, &pinned);
	if (!open_block() || MH_Initialize() != MH_OK) return TRUE;
	if (hook_sockets() && hook_own_address()) {
		look_for_address_functions();
		HANDLE thread = CreateThread(nullptr, 0, watch_modules, nullptr, 0, nullptr);
		if (thread) CloseHandle(thread);
		MemoryBarrier();
		g_block->magic = kMagic;
	}
	return TRUE;
}
