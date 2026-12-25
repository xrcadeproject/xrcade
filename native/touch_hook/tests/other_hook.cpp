// Stands for another tool that hooks the same functions: counts the calls and passes them on.
#ifndef UNICODE
#define UNICODE
#endif
#include <windows.h>

#include <MinHook.h>

namespace {
volatile LONG g_calls = 0;
decltype(&::GetTouchInputInfo) o_touch = nullptr;
decltype(&::GetPointerTouchInfo) o_pointer = nullptr;
decltype(&::GetPointerInfo) o_info = nullptr;

BOOL WINAPI h_touch(HTOUCHINPUT handle, UINT count, PTOUCHINPUT out, int size) {
	InterlockedIncrement(&g_calls);
	return o_touch(handle, count, out, size);
}
BOOL WINAPI h_pointer(UINT32 id, POINTER_TOUCH_INFO *out) {
	InterlockedIncrement(&g_calls);
	return o_pointer(id, out);
}
BOOL WINAPI h_info(UINT32 id, POINTER_INFO *out) {
	InterlockedIncrement(&g_calls);
	return o_info(id, out);
}
} // namespace

extern "C" __declspec(dllexport) long calls() { return g_calls; }

BOOL APIENTRY DllMain(HMODULE, DWORD reason, LPVOID) {
	if (reason == DLL_PROCESS_ATTACH) {
		HMODULE user32 = GetModuleHandleW(L"user32.dll");
		MH_Initialize();
		MH_CreateHook((void *)GetProcAddress(user32, "GetTouchInputInfo"), (void *)&h_touch, (void **)&o_touch);
		MH_CreateHook((void *)GetProcAddress(user32, "GetPointerTouchInfo"), (void *)&h_pointer, (void **)&o_pointer);
		MH_CreateHook((void *)GetProcAddress(user32, "GetPointerInfo"), (void *)&h_info, (void **)&o_info);
		MH_EnableHook(MH_ALL_HOOKS);
	}
	return TRUE;
}
