// Required .ini settings: temporary copy with only the listed value bytes replaced.
#include "test_support.h"

#include <algorithm>
#include <cstdio>
#include <cstring>
#include <string>

namespace {

std::wstring widen_arg(const char *text) {
	int n = MultiByteToWideChar(CP_ACP, 0, text, -1, nullptr, 0);
	if (n <= 1) return {};
	std::wstring s((size_t)n - 1, L'\0');
	MultiByteToWideChar(CP_ACP, 0, text, -1, s.data(), n);
	return s;
}

std::string narrow_wide(const std::wstring &s) {
	if (s.empty()) return {};
	int n = WideCharToMultiByte(CP_ACP, 0, s.c_str(), (int)s.size(), nullptr, 0, nullptr, nullptr);
	std::string out((size_t)n, '\0');
	if (n > 0) WideCharToMultiByte(CP_ACP, 0, s.c_str(), (int)s.size(), out.data(), n, nullptr, nullptr);
	return out;
}

std::wstring full_path_of(const char *text) {
	std::wstring given = widen_arg(text);
	if (given.empty()) return {};
	DWORD need = GetFullPathNameW(given.c_str(), 0, nullptr, nullptr);
	if (!need) return {};
	std::wstring out(need, L'\0');
	DWORD got = GetFullPathNameW(given.c_str(), need, out.data(), nullptr);
	if (!got || got >= need) return {};
	out.resize(got);
	return out;
}

std::string read_all(HANDLE h) {
	std::string out;
	char buf[4096];
	for (;;) {
		DWORD got = 0;
		if (!ReadFile(h, buf, sizeof(buf), &got, nullptr) || got == 0) break;
		out.append(buf, got);
	}
	return out;
}

std::wstring final_path(HANDLE h) {
	wchar_t buf[2048];
	DWORD n = GetFinalPathNameByHandleW(h, buf, (DWORD)std::size(buf), FILE_NAME_NORMALIZED | VOLUME_NAME_DOS);
	if (!n || n >= std::size(buf)) return {};
	return std::wstring(buf, n);
}

std::wstring strip_prefix(std::wstring p) {
	if (p.rfind(L"\\\\?\\", 0) == 0) p = p.substr(4);
	for (auto &c : p)
		if (c == L'/') c = L'\\';
	return p;
}

bool same_path(const std::wstring &a, const std::wstring &b) {
	return _wcsicmp(strip_prefix(a).c_str(), strip_prefix(b).c_str()) == 0;
}

bool in_temp_dir(const std::wstring &path) {
	wchar_t dir[MAX_PATH + 1];
	DWORD n = GetTempPathW(MAX_PATH + 1, dir);
	if (!n || n >= MAX_PATH + 1) return false;
	// TEMP may be a short name such as RUNNER~1, the path of a handle never is.
	wchar_t long_dir[MAX_PATH + 1];
	DWORD long_n = GetLongPathNameW(dir, long_dir, MAX_PATH + 1);
	if (!long_n || long_n >= MAX_PATH + 1) return false;
	std::wstring prefix = strip_prefix(std::wstring(long_dir, long_n));
	std::wstring p = strip_prefix(path);
	return p.size() > prefix.size() && _wcsnicmp(p.c_str(), prefix.c_str(), prefix.size()) == 0;
}

void expect_temp_gone(const std::wstring &path, const char *name) {
	BOOL gone = FALSE;
	for (int i = 0; i < 50; ++i) {
		gone = GetFileAttributesW(path.c_str()) == INVALID_FILE_ATTRIBUTES;
		if (gone) break;
		Sleep(10);
	}
	check(gone, name, "%s", narrow_wide(path).c_str());
}

std::string disk_content(const std::wstring &path) {
	HANDLE h = CreateFileW(path.c_str(), GENERIC_READ | GENERIC_WRITE, FILE_SHARE_READ | FILE_SHARE_WRITE, nullptr,
			OPEN_EXISTING, 0, nullptr);
	if (h == INVALID_HANDLE_VALUE) return "";
	std::string s = read_all(h);
	CloseHandle(h);
	return s;
}

HANDLE open_read_w(const std::wstring &path, DWORD disposition = OPEN_EXISTING) {
	return CreateFileW(path.c_str(), GENERIC_READ, FILE_SHARE_READ, nullptr, disposition, 0, nullptr);
}

HANDLE open_read_a(const std::wstring &path) {
	std::string a = narrow_wide(path);
	return CreateFileA(a.c_str(), GENERIC_READ, FILE_SHARE_READ, nullptr, OPEN_EXISTING, 0, nullptr);
}

HANDLE open_read_2(const std::wstring &path) {
	CREATEFILE2_EXTENDED_PARAMETERS params = {};
	params.dwSize = sizeof(params);
	params.dwFileAttributes = FILE_ATTRIBUTE_NORMAL;
	return CreateFile2(path.c_str(), GENERIC_READ, FILE_SHARE_READ, OPEN_EXISTING, &params);
}

void check_override_handle(HANDLE h, const std::wstring &real_path, const std::string &expected, const char *name) {
	bool ok = h != INVALID_HANDLE_VALUE;
	DWORD err = GetLastError();
	std::string content;
	std::wstring resolved;
	if (ok) {
		content = read_all(h);
		resolved = final_path(h);
	}
	check(ok, name, "open error=%lu", err);
	if (!ok) return;
	check(content == expected, name, "content differs: '%s'", content.substr(0, 80).c_str());
	check(in_temp_dir(resolved) && !same_path(resolved, real_path), name, "path=%s", narrow_wide(resolved).c_str());
	CloseHandle(h);
	expect_temp_gone(resolved, name);
}

void test_settings_copy(const char *ini_arg) {
	std::wstring ini = full_path_of(ini_arg);
	const std::string original = "[Input]\r\nFakePanel=1\r\nFakeLamp=1\r\n[Other]\r\nFakePanel=1\r\n";
	const std::string expected = "[Input]\r\nFakePanel=0\r\nFakeLamp=1\r\n[Other]\r\nFakePanel=1\r\n";
	check(disk_content(ini) == original, "fixture_original", "");

	check_override_handle(open_read_w(ini), ini, expected, "read_w_override");
	check_override_handle(open_read_a(ini), ini, expected, "read_a_override");
	check_override_handle(open_read_2(ini), ini, expected, "read_2_override");
	check_override_handle(open_read_w(ini, OPEN_ALWAYS), ini, expected, "open_always_override");

	check(disk_content(ini) == original, "disk_file_unchanged", "");

	// Write and delete access open the real file, never a copy.
	HANDLE h = CreateFileW(ini.c_str(), GENERIC_READ | GENERIC_WRITE, FILE_SHARE_READ | FILE_SHARE_WRITE, nullptr,
			OPEN_EXISTING, 0, nullptr);
	bool ok = h != INVALID_HANDLE_VALUE;
	std::wstring resolved = ok ? final_path(h) : L"";
	std::string content = ok ? read_all(h) : "";
	if (ok) CloseHandle(h);
	check(ok && same_path(resolved, ini) && content == original, "write_access_gets_real_file", "path=%s",
			narrow_wide(resolved).c_str());

	h = CreateFileW(ini.c_str(), GENERIC_READ | DELETE, FILE_SHARE_READ | FILE_SHARE_DELETE, nullptr, OPEN_EXISTING, 0,
			nullptr);
	ok = h != INVALID_HANDLE_VALUE;
	resolved = ok ? final_path(h) : L"";
	if (ok) CloseHandle(h);
	check(ok && same_path(resolved, ini), "delete_access_gets_real_file", "path=%s", narrow_wide(resolved).c_str());
}

void test_settings_text(const char *ini_arg, const char *utf16_arg, const char *outside_arg) {
	std::wstring ini = full_path_of(ini_arg);
	std::wstring utf16 = full_path_of(utf16_arg);
	std::wstring outside = full_path_of(outside_arg);
	const std::string expected = ";FakePanel=1\r\n#FakePanel=1\r\n[INPUT]\r\n  fakepanel = 0  \r\nFakeLamp=1\r\n[Other]\r\nFakePanel=1\r\n";
	// BOM stays at the start of the copy.
	std::string expected_bom = "\xEF\xBB\xBF" + expected;

	HANDLE h = open_read_w(ini);
	bool ok = h != INVALID_HANDLE_VALUE;
	std::string content = ok ? read_all(h) : "";
	std::wstring resolved = ok ? final_path(h) : L"";
	if (ok) CloseHandle(h);
	check(ok && content == expected_bom, "bom_case_comments_spacing", "content='%s'", content.c_str());
	check(ok && in_temp_dir(resolved) && !same_path(resolved, ini), "text_uses_temp_copy", "path=%s",
			narrow_wide(resolved).c_str());
	if (ok) expect_temp_gone(resolved, "text_temp_deleted");

	// UTF-16 files are left alone, even with the key present.
	HANDLE u = open_read_w(utf16);
	ok = u != INVALID_HANDLE_VALUE;
	resolved = ok ? final_path(u) : L"";
	content = ok ? read_all(u) : "";
	if (ok) CloseHandle(u);
	check(ok && same_path(resolved, utf16) && content == disk_content(utf16), "utf16_left_alone", "path=%s",
			narrow_wide(resolved).c_str());

	// A file outside the exe folder and the current directory is left alone.
	HANDLE o = open_read_w(outside);
	ok = o != INVALID_HANDLE_VALUE;
	resolved = ok ? final_path(o) : L"";
	content = ok ? read_all(o) : "";
	if (ok) CloseHandle(o);
	check(ok && same_path(resolved, outside) && content == "[Input]\r\nFakePanel=1\r\n", "outside_folder_left_alone",
			"path=%s", narrow_wide(resolved).c_str());
}

void test_settings_noclaim(const char *ini_arg) {
	std::wstring ini = full_path_of(ini_arg);
	const std::string original = "[Input]\r\nFakePanel=1\r\nFakeLamp=1\r\n";
	HANDLE h = open_read_w(ini);
	bool ok = h != INVALID_HANDLE_VALUE;
	std::string content = ok ? read_all(h) : "";
	std::wstring resolved = ok ? final_path(h) : L"";
	if (ok) CloseHandle(h);
	check(ok && same_path(resolved, ini) && content == original, "no_claim_gets_real_file", "content='%s'", content.c_str());
}

void test_settings_redirect(const char *ini_arg, const char *claimed) {
	std::wstring ini = full_path_of(ini_arg);
	const std::string original = "[Input]\r\nFakePanel=1\r\nFakeLamp=1\r\n[Other]\r\nFakePanel=1\r\n";
	const std::string expected = "[Input]\r\nFakePanel=0\r\nFakeLamp=1\r\n[Other]\r\nFakePanel=1\r\n";
	check_override_handle(open_read_w(ini), ini, expected, "redirect_read_w_override");
	check_override_handle(open_read_a(ini), ini, expected, "redirect_read_a_override");
	check_override_handle(open_read_2(ini), ini, expected, "redirect_read_2_override");
	check(disk_content(ini) == original, "redirect_disk_unchanged", "");

	// The loader redirect still lets XRCade serve the claimed port itself.
	std::string path = std::string("\\\\.\\") + claimed;
	HANDLE h = INVALID_HANDLE_VALUE;
	ULONGLONG start = now_ms();
	while (now_ms() - start < 5000) {
		long before = loader_dummy_calls();
		h = CreateFileA(path.c_str(), GENERIC_READ | GENERIC_WRITE, 0, nullptr, OPEN_EXISTING, 0, nullptr);
		if (h != INVALID_HANDLE_VALUE && loader_dummy_calls() == before) break;
		if (h != INVALID_HANDLE_VALUE) CloseHandle(h);
		h = INVALID_HANDLE_VALUE;
		Sleep(50);
	}
	check(h != INVALID_HANDLE_VALUE, "redirect_claimed_open", "[%s] error=%lu", claimed, GetLastError());
	if (h != INVALID_HANDLE_VALUE) {
		DWORD written = 0, got = 0;
		char buf[64] = {};
		COMMTIMEOUTS t = { MAXDWORD, MAXDWORD, 1000, 0, 0 };
		SetCommTimeouts(h, &t);
		WriteFile(h, "PING settings redirect\n", 23, &written, nullptr);
		ReadFile(h, buf, sizeof(buf) - 1, &got, nullptr);
		std::string reply(buf, got);
		while (!reply.empty() && (reply.back() == '\n' || reply.back() == '\r')) reply.pop_back();
		check(reply == "PONG settings redirect", "redirect_claimed_echoes", "reply='%s'", reply.c_str());
		CloseHandle(h);
	}
}

} // namespace

int run_settings(int argc, char **argv) {
	const char *mode = argv[2];
	if (!strcmp(mode, "copy") && argc > 3) test_settings_copy(argv[3]);
	else if (!strcmp(mode, "text") && argc > 5) test_settings_text(argv[3], argv[4], argv[5]);
	else if (!strcmp(mode, "noclaim") && argc > 3) test_settings_noclaim(argv[3]);
	else if (!strcmp(mode, "redirect") && argc > 4) test_settings_redirect(argv[3], argv[4]);
	else check(false, "known_settings_mode", "%s", mode);
	return g_failures;
}
