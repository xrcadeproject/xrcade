// XRCade serial hook: loaded into a running game by XRCade (Scripts/Serial/SerialHookService.cs,
// CreateRemoteThread + LoadLibraryW). Installs the hooks right away in DllMain because games open
// their COM ports early; ports the game opened before the DLL arrived stay as they were.
#include "common.h"
#include "redirects.h"

namespace {
volatile LONG g_ready = 0;
}

extern "C" __declspec(dllexport) const char *xrcade_serial_hook_version() {
	return XRCADE_SERIAL_HOOK_VERSION;
}

// Non-zero once the hooks are active (the module is visible to GetModuleHandle a little earlier).
extern "C" __declspec(dllexport) int xrcade_serial_hook_ready() {
	return g_ready;
}

BOOL APIENTRY DllMain(HMODULE module, DWORD reason, LPVOID) {
	if (reason == DLL_PROCESS_ATTACH) {
		DisableThreadLibraryCalls(module);
		// Never unload: the hooks and the port worker threads live as long as the process.
		HMODULE pinned;
		GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_PIN,
				(LPCWSTR)&xrcade_serial_hook_version, &pinned);
		xsh::log_init();
		if (xsh::install_hooks()) {
			xsh::scan_redirects(); // DllMain holds the loader lock
			xsh::start_redirect_worker();
			InterlockedExchange(&g_ready, 1);
		}
	}
	return TRUE;
}
