#include "redirects.h"
#include "hooked.h"
#include "imports.h"
#include "settings.h"

#include <MinHook.h>

#include <cstring>
#include <string>
#include <utility>
#include <vector>

namespace xsh {
namespace {

enum Function { kCreateFileW, kCreateFileA, kCreateFile2, kFunctions };
const char *const kNames[kFunctions] = { "CreateFileW", "CreateFileA", "CreateFile2" };
constexpr int kMaxTargets = 8;
constexpr size_t kMaxIgnored = 64;
constexpr DWORD kScanWindowMs = 60000;
constexpr DWORD kScanEveryMs = 100;

void *g_targets[kFunctions][kMaxTargets];
void *g_originals[kFunctions][kMaxTargets];
std::vector<void *> g_ignored[kFunctions];
HANDLE g_rescan_event = nullptr;

template <int N>
HANDLE WINAPI detour_create_file_w(LPCWSTR name, DWORD access, DWORD share, LPSECURITY_ATTRIBUTES sa, DWORD disposition,
		DWORD flags, HANDLE templ) {
	const CreateScope scope;
	if (scope.outermost) {
		HANDLE h;
		int port = parse_com_path(name);
		if (port && open_virtual(port, (flags & FILE_FLAG_OVERLAPPED) != 0, &h)) return h;
		HANDLE copy = try_settings_override_w(name, access, share, sa, disposition, flags, templ);
		if (copy != INVALID_HANDLE_VALUE) return copy;
	}
	return ((decltype(&::CreateFileW))g_originals[kCreateFileW][N])(name, access, share, sa, disposition, flags, templ);
}

template <int N>
HANDLE WINAPI detour_create_file_a(LPCSTR name, DWORD access, DWORD share, LPSECURITY_ATTRIBUTES sa, DWORD disposition,
		DWORD flags, HANDLE templ) {
	const CreateScope scope;
	if (scope.outermost) {
		HANDLE h;
		int port = 0;
		wchar_t wide[64];
		if (name && strlen(name) < 64 && MultiByteToWideChar(CP_ACP, 0, name, -1, wide, 64) > 0)
			port = parse_com_path(wide);
		if (port && open_virtual(port, (flags & FILE_FLAG_OVERLAPPED) != 0, &h)) return h;
		HANDLE copy = try_settings_override_a(name, access, share, sa, disposition, flags, templ);
		if (copy != INVALID_HANDLE_VALUE) return copy;
	}
	return ((decltype(&::CreateFileA))g_originals[kCreateFileA][N])(name, access, share, sa, disposition, flags, templ);
}

template <int N>
HANDLE WINAPI detour_create_file_2(LPCWSTR name, DWORD access, DWORD share, DWORD disposition,
		LPCREATEFILE2_EXTENDED_PARAMETERS params) {
	const CreateScope scope;
	if (scope.outermost) {
		HANDLE h;
		int port = parse_com_path(name);
		bool overlapped = params && (params->dwFileFlags & FILE_FLAG_OVERLAPPED);
		if (port && open_virtual(port, overlapped, &h)) return h;
		HANDLE copy = try_settings_override_2(name, access, share, disposition, params);
		if (copy != INVALID_HANDLE_VALUE) return copy;
	}
	return ((decltype(&::CreateFile2))g_originals[kCreateFile2][N])(name, access, share, disposition, params);
}

template <int... N>
void *detour(int function, int slot, std::integer_sequence<int, N...>) {
	static void *const table[kFunctions][kMaxTargets] = {
		{ (void *)&detour_create_file_w<N>... },
		{ (void *)&detour_create_file_a<N>... },
		{ (void *)&detour_create_file_2<N>... },
	};
	return table[function][slot];
}

std::wstring module_name(HMODULE module) {
	wchar_t path[MAX_PATH * 2];
	DWORD n = GetModuleFileNameW(module, path, (DWORD)std::size(path));
	if (n == 0) return L"unknown";
	std::wstring full(path, n < std::size(path) ? n : 0);
	size_t slash = full.find_last_of(L"\\/");
	return slash == std::wstring::npos ? full : full.substr(slash + 1);
}

bool known_target(int function, void *target) {
	for (int f = 0; f < kFunctions; ++f) {
		for (int i = 0; i < kMaxTargets; ++i)
			if (g_targets[f][i] == target) return true;
		for (void *ignored : g_ignored[f])
			if (ignored == target) return true;
	}
	(void)function;
	return false;
}

void found_redirect(const char *name, void *target) {
	int function = 0;
	while (function < kFunctions && strcmp(kNames[function], name) != 0) ++function;
	if (function == kFunctions || !target || known_target(function, target)) return;

	HMODULE self = nullptr;
	GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT,
			(LPCWSTR)&scan_redirects, &self);
	HMODULE owner = nullptr;
	if (!GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_PIN, (LPCWSTR)target,
				&owner))
		return;
	if (owner == self) return; // never hook a target inside this DLL

	int slot = -1;
	for (int i = 0; i < kMaxTargets; ++i)
		if (!g_targets[function][i]) {
			slot = i;
			break;
		}
	std::wstring target_module = module_name(owner);
	if (slot < 0) {
		if (g_ignored[function].size() < kMaxIgnored) {
			g_ignored[function].push_back(target);
			logf("redirect: %s target in %s left alone: limit of %d reached", name, narrow(target_module).c_str(),
					kMaxTargets);
		}
		return;
	}

	g_targets[function][slot] = target;
	void *replacement = detour(function, slot, std::make_integer_sequence<int, kMaxTargets>());
	void *original = nullptr;
	MH_STATUS st = MH_CreateHook(target, replacement, &original);
	if (st != MH_OK) {
		logf("could not hook redirected %s target in %s: %s", name, narrow(target_module).c_str(), MH_StatusToString(st));
		return;
	}
	g_originals[function][slot] = original;
	st = MH_EnableHook(target);
	if (st != MH_OK) {
		logf("could not enable redirected %s target in %s: %s", name, narrow(target_module).c_str(),
				MH_StatusToString(st));
		return;
	}
	logf("redirect: %s target in %s hooked", name, narrow(target_module).c_str());
}

struct DllNotificationData {
	ULONG flags;
	const void *full_dll_name;
	const void *base_dll_name;
	void *dll_base;
	ULONG size_of_image;
};
using DllNotificationCallback = void(CALLBACK *)(ULONG, const DllNotificationData *, void *);
using RegisterDllNotificationFn = LONG(NTAPI *)(ULONG, DllNotificationCallback, void *, void **);
using LockLoader = LONG(NTAPI *)(ULONG, ULONG *, ULONG_PTR *);
using UnlockLoader = LONG(NTAPI *)(ULONG, ULONG_PTR);

void CALLBACK on_dll_notification(ULONG, const DllNotificationData *, void *) {
	// Only marks that a rescan is due; patching never happens inside the notification.
	SetEvent(g_rescan_event);
}

DWORD WINAPI redirect_worker(void *) {
	HMODULE ntdll = GetModuleHandleW(L"ntdll.dll");
	auto lock = (LockLoader)GetProcAddress(ntdll, "LdrLockLoaderLock");
	auto unlock = (UnlockLoader)GetProcAddress(ntdll, "LdrUnlockLoaderLock");
	if (!lock || !unlock) return 0;
	if (auto register_notification = (RegisterDllNotificationFn)GetProcAddress(ntdll, "LdrRegisterDllNotification")) {
		void *cookie = nullptr;
		register_notification(0, &on_dll_notification, nullptr, &cookie);
	}
	const ULONGLONG start = GetTickCount64();
	for (;;) {
		DWORD wait = GetTickCount64() - start < kScanWindowMs ? kScanEveryMs : INFINITE;
		WaitForSingleObject(g_rescan_event, wait);
		ULONG_PTR cookie = 0;
		if (lock(0, nullptr, &cookie) < 0) continue;
		scan_redirects();
		unlock(0, cookie);
	}
}

} // namespace

void scan_redirects() { find_redirects(kNames, kFunctions, found_redirect); }

void start_redirect_worker() {
	if (!g_rescan_event) {
		g_rescan_event = CreateEventW(nullptr, FALSE, FALSE, nullptr);
		if (!g_rescan_event) return;
	}
	HANDLE thread = CreateThread(nullptr, 0, redirect_worker, nullptr, 0, nullptr);
	if (thread) CloseHandle(thread);
}

} // namespace xsh
