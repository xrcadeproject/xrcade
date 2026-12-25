// XRCade camera hook: loaded into a running game by XRCade (Scripts/GameCamera/CameraLink.cs).
// When the game asks Windows for the list of video cameras (DirectShow's system device enumerator), it
// gets the real ones plus those of XRCade. Nothing is registered on the PC; other programs see no change.
#include "camera_block.h"
#include "device_list.h"

#include <MinHook.h>

namespace {

using namespace xcam;

decltype(&::CoCreateInstance) g_CoCreateInstance = nullptr;
decltype(&::CoCreateInstanceEx) g_CoCreateInstanceEx = nullptr;

// Replaces the device list the game asked for by the extended one.
void extend(REFCLSID clsid, REFIID iid, void **out) {
	if (clsid != CLSID_SystemDeviceEnum || !out || !*out) return;
	ICreateDevEnum *system = nullptr;
	if (iid == IID_ICreateDevEnum) {
		system = (ICreateDevEnum *)*out;
	} else if (iid == IID_IUnknown) {
		if (FAILED(((IUnknown *)*out)->QueryInterface(IID_ICreateDevEnum, (void **)&system))) return;
		((IUnknown *)*out)->Release();
	} else {
		return;
	}
	*out = extend_device_list(system);
}

HRESULT STDAPICALLTYPE hook_CoCreateInstance(REFCLSID clsid, LPUNKNOWN outer, DWORD context, REFIID iid, LPVOID *out) {
	HRESULT result = g_CoCreateInstance(clsid, outer, context, iid, out);
	if (SUCCEEDED(result) && !outer) extend(clsid, iid, out);
	return result;
}

HRESULT STDAPICALLTYPE hook_CoCreateInstanceEx(REFCLSID clsid, IUnknown *outer, DWORD context, COSERVERINFO *server, DWORD count, MULTI_QI *results) {
	HRESULT result = g_CoCreateInstanceEx(clsid, outer, context, server, count, results);
	if (FAILED(result) || outer || !results) return result;
	for (DWORD i = 0; i < count; ++i)
		if (SUCCEEDED(results[i].hr) && results[i].pIID) extend(clsid, *results[i].pIID, (void **)&results[i].pItf);
	return result;
}

template <typename Function>
bool hook(const char *name, Function detour, Function *original) {
	// ole32 forwards both to combase, GetProcAddress follows that.
	void *target = (void *)GetProcAddress(GetModuleHandleW(L"ole32.dll"), name);
	return target && MH_CreateHook(target, (void *)detour, (void **)original) == MH_OK && MH_EnableHook(target) == MH_OK;
}

uint32_t install_hooks() {
	if (MH_Initialize() != MH_OK) return 0;
	uint32_t count = 0;
	count += hook("CoCreateInstance", &hook_CoCreateInstance, &g_CoCreateInstance);
	count += hook("CoCreateInstanceEx", &hook_CoCreateInstanceEx, &g_CoCreateInstanceEx);
	return count;
}

} // namespace

extern "C" __declspec(dllexport) const char *xrcade_camera_hook_version() {
	return XRCADE_CAMERA_HOOK_VERSION;
}

BOOL APIENTRY DllMain(HMODULE module, DWORD reason, LPVOID) {
	if (reason == DLL_PROCESS_ATTACH) {
		DisableThreadLibraryCalls(module);
		// Never unload: the hooks and the game's camera objects live as long as the process.
		HMODULE pinned;
		GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_PIN,
				(LPCWSTR)&xrcade_camera_hook_version, &pinned);
		if (open_block()) {
			g_block->version = kVersion;
			g_block->came_late = GetModuleHandleW(L"devenum.dll") != nullptr;
			// In DllMain on purpose, like the other hooks: the loader lock keeps two of them from patching at once.
			g_block->hooked = install_hooks();
			MemoryBarrier();
			g_block->magic = kMagic;
		}
	}
	return TRUE;
}
