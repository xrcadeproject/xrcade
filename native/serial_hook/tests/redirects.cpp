// A loader that replaces the program's CreateFileW/A/2 imports and answers COM ports itself.
#include "test_support.h"

#include <cstdio>
#include <cstring>
#include <string>

namespace {

volatile LONG g_dummy_calls = 0;

using CreateFileW_Fn = decltype(&::CreateFileW);
using CreateFileA_Fn = decltype(&::CreateFileA);
using CreateFile2_Fn = decltype(&::CreateFile2);
CreateFileW_Fn g_real_w = nullptr;
CreateFileA_Fn g_real_a = nullptr;
CreateFile2_Fn g_real_2 = nullptr;

long dummy_calls() { return (long)InterlockedCompareExchange(&g_dummy_calls, 0, 0); }

bool looks_like_com_w(const wchar_t *name) {
	if (!name) return false;
	if (!_wcsnicmp(name, L"\\\\.\\", 4) || !_wcsnicmp(name, L"\\\\?\\", 4)) name += 4;
	return _wcsnicmp(name, L"COM", 3) == 0;
}

bool looks_like_com_a(const char *name) {
	if (!name) return false;
	if (!_strnicmp(name, "\\\\.\\", 4) || !_strnicmp(name, "\\\\?\\", 4)) name += 4;
	return _strnicmp(name, "COM", 3) == 0;
}

HANDLE dummy_handle() {
	InterlockedIncrement(&g_dummy_calls);
	return CreateEventW(nullptr, TRUE, FALSE, nullptr);
}

HANDLE WINAPI dummy_create_file_w(LPCWSTR name, DWORD access, DWORD share, LPSECURITY_ATTRIBUTES sa, DWORD disposition,
		DWORD flags, HANDLE templ) {
	if (looks_like_com_w(name)) return dummy_handle();
	return g_real_w(name, access, share, sa, disposition, flags, templ);
}

HANDLE WINAPI dummy_create_file_a(LPCSTR name, DWORD access, DWORD share, LPSECURITY_ATTRIBUTES sa, DWORD disposition,
		DWORD flags, HANDLE templ) {
	if (looks_like_com_a(name)) return dummy_handle();
	return g_real_a(name, access, share, sa, disposition, flags, templ);
}

HANDLE WINAPI dummy_create_file_2(LPCWSTR name, DWORD access, DWORD share, DWORD disposition,
		LPCREATEFILE2_EXTENDED_PARAMETERS params) {
	if (looks_like_com_w(name)) return dummy_handle();
	return g_real_2(name, access, share, disposition, params);
}

void patch_iat(const char *function, void *replacement) {
	auto *base = (uint8_t *)GetModuleHandleW(nullptr);
	auto *nt = (IMAGE_NT_HEADERS *)(base + ((IMAGE_DOS_HEADER *)base)->e_lfanew);
	const auto &dir = nt->OptionalHeader.DataDirectory[IMAGE_DIRECTORY_ENTRY_IMPORT];
	if (!dir.VirtualAddress) return;
	for (auto *dll = (IMAGE_IMPORT_DESCRIPTOR *)(base + dir.VirtualAddress); dll->Name; ++dll) {
		if (!dll->OriginalFirstThunk) continue;
		auto *names = (IMAGE_THUNK_DATA *)(base + dll->OriginalFirstThunk);
		auto *slots = (IMAGE_THUNK_DATA *)(base + dll->FirstThunk);
		for (; names->u1.AddressOfData; ++names, ++slots) {
			if (IMAGE_SNAP_BY_ORDINAL(names->u1.Ordinal)) continue;
			auto *import = (IMAGE_IMPORT_BY_NAME *)(base + names->u1.AddressOfData);
			if (strcmp(import->Name, function) != 0) continue;
			DWORD old = 0;
			if (VirtualProtect(&slots->u1.Function, sizeof(void *), PAGE_READWRITE, &old)) {
				slots->u1.Function = (ULONG_PTR)replacement;
				VirtualProtect(&slots->u1.Function, sizeof(void *), old, &old);
			}
		}
	}
}

std::wstring wide_of(const char *text) {
	int n = MultiByteToWideChar(CP_ACP, 0, text, -1, nullptr, 0);
	if (n <= 1) return {};
	std::wstring s((size_t)n - 1, L'\0');
	MultiByteToWideChar(CP_ACP, 0, text, -1, s.data(), n);
	return s;
}

} // namespace

void install_loader_redirect() {
	if (!g_real_w) {
		HMODULE kernelbase = GetModuleHandleW(L"kernelbase.dll");
		g_real_w = (CreateFileW_Fn)(kernelbase ? GetProcAddress(kernelbase, "CreateFileW") : nullptr);
		g_real_a = (CreateFileA_Fn)(kernelbase ? GetProcAddress(kernelbase, "CreateFileA") : nullptr);
		g_real_2 = (CreateFile2_Fn)(kernelbase ? GetProcAddress(kernelbase, "CreateFile2") : nullptr);
		if (!g_real_w) g_real_w = &::CreateFileW;
		if (!g_real_a) g_real_a = &::CreateFileA;
		if (!g_real_2) g_real_2 = &::CreateFile2;
	}
	patch_iat("CreateFileW", (void *)&dummy_create_file_w);
	patch_iat("CreateFileA", (void *)&dummy_create_file_a);
	patch_iat("CreateFile2", (void *)&dummy_create_file_2);
}

long loader_dummy_calls() { return dummy_calls(); }

namespace {
// Patches before main, like a loader DLL that the game started with.
struct EarlyRedirectPatch {
	EarlyRedirectPatch() {
		const wchar_t *cmd = GetCommandLineW();
		if (cmd && (wcsstr(cmd, L"redirect before") || wcsstr(cmd, L"settings redirect")))
			install_loader_redirect();
	}
};
EarlyRedirectPatch g_early_redirect_patch;
} // namespace

int run_redirect(const char *mode, const char *claimed, const char *unclaimed) {
	if (strcmp(mode, "after") == 0) install_loader_redirect();

	std::string claimed_path = std::string("\\\\.\\") + claimed;
	ULONGLONG start = now_ms();
	bool served = false;
	int tries = 0;
	while (now_ms() - start < 5000) {
		++tries;
		long before = dummy_calls();
		HANDLE h = CreateFileA(claimed_path.c_str(), GENERIC_READ | GENERIC_WRITE, 0, nullptr, OPEN_EXISTING, 0, nullptr);
		bool virtual_handle = h != INVALID_HANDLE_VALUE && dummy_calls() == before;
		if (h != INVALID_HANDLE_VALUE) CloseHandle(h);
		if (virtual_handle) {
			served = true;
			break;
		}
		Sleep(50);
	}
	check(served, "claimed_served_by_xrcade", "[%s %s] tries=%d after %llu ms", mode, claimed, tries, now_ms() - start);

	if (served) {
		{
			long before = dummy_calls();
			Port p;
			bool opened = p.open(claimed, false);
			check(opened && dummy_calls() == before, "claimed_skips_loader", "[%s] error=%lu", claimed, p.open_error);
			if (opened) {
				p.write_str("PING redirect\n");
				std::string reply = p.read_line(3000);
				check(reply == "PONG redirect", "claimed_echoes", "[%s] reply='%s'", claimed, reply.c_str());
			}
		}
		std::wstring wp = L"\\\\.\\" + wide_of(claimed);
		long before_w = dummy_calls();
		HANDLE hw = CreateFileW(wp.c_str(), GENERIC_READ | GENERIC_WRITE, 0, nullptr, OPEN_EXISTING, 0, nullptr);
		check(hw != INVALID_HANDLE_VALUE && dummy_calls() == before_w, "claimed_w_skips_loader", "[%s] error=%lu",
				claimed, GetLastError());
		if (hw != INVALID_HANDLE_VALUE) CloseHandle(hw);
		long before_2 = dummy_calls();
		HANDLE h2 = CreateFile2(wp.c_str(), GENERIC_READ | GENERIC_WRITE, 0, OPEN_EXISTING, nullptr);
		check(h2 != INVALID_HANDLE_VALUE && dummy_calls() == before_2, "claimed_2_skips_loader", "[%s] error=%lu",
				claimed, GetLastError());
		if (h2 != INVALID_HANDLE_VALUE) CloseHandle(h2);
	}

	std::string unclaimed_path = std::string("\\\\.\\") + unclaimed;
	long before_a = dummy_calls();
	HANDLE ha = CreateFileA(unclaimed_path.c_str(), GENERIC_READ | GENERIC_WRITE, 0, nullptr, OPEN_EXISTING, 0, nullptr);
	check(ha != INVALID_HANDLE_VALUE && dummy_calls() == before_a + 1, "unclaimed_a_reaches_loader", "[%s]", unclaimed);
	if (ha != INVALID_HANDLE_VALUE) CloseHandle(ha);

	std::wstring up = L"\\\\.\\" + wide_of(unclaimed);
	long before_w = dummy_calls();
	HANDLE hw = CreateFileW(up.c_str(), GENERIC_READ | GENERIC_WRITE, 0, nullptr, OPEN_EXISTING, 0, nullptr);
	check(hw != INVALID_HANDLE_VALUE && dummy_calls() == before_w + 1, "unclaimed_w_reaches_loader", "[%s]", unclaimed);
	if (hw != INVALID_HANDLE_VALUE) CloseHandle(hw);

	long before_2 = dummy_calls();
	HANDLE h2 = CreateFile2(up.c_str(), GENERIC_READ | GENERIC_WRITE, 0, OPEN_EXISTING, nullptr);
	check(h2 != INVALID_HANDLE_VALUE && dummy_calls() == before_2 + 1, "unclaimed_2_reaches_loader", "[%s]", unclaimed);
	if (h2 != INVALID_HANDLE_VALUE) CloseHandle(h2);

	// Non-COM paths still reach Windows through the loader.
	wchar_t temp[MAX_PATH];
	GetTempPathW(MAX_PATH, temp);
	std::wstring file = std::wstring(temp) + L"xsh_redirect_forward_test.txt";
	DeleteFileW(file.c_str());
	HANDLE f = CreateFileW(file.c_str(), GENERIC_READ | GENERIC_WRITE, 0, nullptr, CREATE_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr);
	bool ok = f != INVALID_HANDLE_VALUE;
	if (ok) {
		DWORD written = 0;
		ok = WriteFile(f, "abc", 3, &written, nullptr) && written == 3;
		CloseHandle(f);
		char buf[4] = {};
		HANDLE r = CreateFileW(file.c_str(), GENERIC_READ, FILE_SHARE_READ, nullptr, OPEN_EXISTING, 0, nullptr);
		DWORD got = 0;
		ok = ok && r != INVALID_HANDLE_VALUE && ReadFile(r, buf, 3, &got, nullptr) && got == 3 && !memcmp(buf, "abc", 3);
		if (r != INVALID_HANDLE_VALUE) CloseHandle(r);
	}
	DeleteFileW(file.c_str());
	check(ok, "non_com_reaches_windows", "");
	return g_failures;
}
