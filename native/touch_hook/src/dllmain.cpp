// XRCade touch hook: loaded into a running game by XRCade (Scripts/Touch/HookTouchLink.cs). It gives the
// game's window the touches of XRCade as WM_TOUCH, WM_POINTER* or mouse messages and answers the
// functions the game reads them with. Real touches and the mouse stay as they are.
#include "frames.h"

#include <cstdio>

namespace xth {
Block *g_block = nullptr;

namespace {
bool create_block() {
	wchar_t name[64];
	swprintf_s(name, L"Local\\xrcade-touch-%lu", GetCurrentProcessId());
	// The handle stays open for the life of the game, so XRCade can restart and connect again.
	HANDLE mapping = CreateFileMappingW(INVALID_HANDLE_VALUE, nullptr, PAGE_READWRITE, 0, sizeof(Block), name);
	if (!mapping) return false;
	g_block = (Block *)MapViewOfFile(mapping, FILE_MAP_ALL_ACCESS, 0, 0, sizeof(Block));
	if (!g_block) CloseHandle(mapping);
	return g_block != nullptr;
}
} // namespace
} // namespace xth

extern "C" __declspec(dllexport) const char *xrcade_touch_hook_version() {
	return XRCADE_TOUCH_HOOK_VERSION;
}

BOOL APIENTRY DllMain(HMODULE module, DWORD reason, LPVOID) {
	using namespace xth;
	if (reason == DLL_PROCESS_ATTACH) {
		DisableThreadLibraryCalls(module);
		// Never unload: the hooks live as long as the process.
		HMODULE pinned;
		GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_PIN,
				(LPCWSTR)&xrcade_touch_hook_version, &pinned);
		if (create_block()) {
			g_block->version = kVersion;
			// Under the loader lock like XRCade's other hooks, so two of them never patch at the same moment.
			g_block->hooked = install_answers();
			start_worker();
			MemoryBarrier();
			g_block->magic = kMagic;
		}
	}
	return TRUE;
}
