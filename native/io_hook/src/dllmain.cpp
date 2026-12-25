// XRCade I/O board hook: loaded by XRCade (Scripts/IoBoard/IoBoardService.cs) into the program that reads
// the arcade USB I/O board. It adds XRCade's buttons, coins and analog values to the reports, whoever
// answers them (the real board or an emulation), and copies the outputs. Handles of anything else pass
// through untouched. Without XRCade nothing is held down.
#include "handles.h"
#include "hooks.h"
#include "io_block.h"
#include "reports.h"
#include "virtual_board.h"

namespace {

using namespace xio;

bool g_virtual_wanted = false, g_search_hooked = false;

using LockLoader = LONG(NTAPI *)(ULONG, ULONG *, ULONG_PTR *);
using UnlockLoader = LONG(NTAPI *)(ULONG, ULONG_PTR);

LONG64 ticks() {
	LARGE_INTEGER t;
	QueryPerformanceCounter(&t);
	return t.QuadPart;
}

// Modules must not come and go meanwhile, and XRCade's other hooks install themselves under the same
// lock: two of them suspending each other's threads at once would never end.
void look_again() {
	const LONG64 start = ticks();
	look_for_redirects();
	const LONG64 end = ticks();
	hook_redirects();
	if (g_virtual_wanted && !g_search_hooked) g_search_hooked = hook_device_search();
	LARGE_INTEGER frequency;
	QueryPerformanceFrequency(&frequency);
	const LONG spent = (LONG)((end - start) * 1000000 / frequency.QuadPart);
	if (spent > g_block->worst_scan_us) g_block->worst_scan_us = spent;
}

// An emulation usually starts working shortly after the program was started.
DWORD WINAPI watch_imports(void *) {
	HMODULE ntdll = GetModuleHandleW(L"ntdll.dll");
	const auto lock = (LockLoader)GetProcAddress(ntdll, "LdrLockLoaderLock");
	const auto unlock = (UnlockLoader)GetProcAddress(ntdll, "LdrUnlockLoaderLock");
	if (!lock || !unlock) return 0;
	const ULONGLONG start = GetTickCount64();
	for (;;) {
		const ULONGLONG age = GetTickCount64() - start;
		Sleep(age < 5000 ? 50 : age < 60000 ? 250 : 2000);
		ULONG_PTR cookie = 0;
		if (lock(0, nullptr, &cookie) < 0) continue;
		look_again();
		unlock(0, cookie);
	}
}

} // namespace

extern "C" __declspec(dllexport) const char *xrcade_io_hook_version() {
	return XRCADE_IO_HOOK_VERSION;
}

BOOL APIENTRY DllMain(HMODULE module, DWORD reason, LPVOID) {
	if (reason != DLL_PROCESS_ATTACH) return TRUE;
	DisableThreadLibraryCalls(module);
	// Never unload: the hooks live as long as the process.
	HMODULE pinned;
	GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_PIN, (LPCWSTR)&xrcade_io_hook_version, &pinned);
	if (!create_block()) return TRUE;
	g_virtual_wanted = init_virtual_board();
	if (install_hooks()) {
		look_again();
		HANDLE thread = CreateThread(nullptr, 0, watch_imports, nullptr, 0, nullptr);
		if (thread) CloseHandle(thread);
		MemoryBarrier();
		g_block->magic = kMagic;
	}
	return TRUE;
}
