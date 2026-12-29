#include "settings.h"
#include "settings_text.h"

#include <algorithm>
#include <string>
#include <vector>

namespace xsh {
namespace {

constexpr DWORD kMaxIniBytes = 1024 * 1024;
constexpr DWORD kSettingsBytes = 4096;

bool is_read_only_open(DWORD access, DWORD disposition) {
	if (disposition != OPEN_EXISTING && disposition != OPEN_ALWAYS) return false;
	constexpr DWORD kWriteOrDelete = GENERIC_WRITE | GENERIC_ALL | MAXIMUM_ALLOWED | FILE_WRITE_DATA | FILE_APPEND_DATA |
			FILE_WRITE_ATTRIBUTES | FILE_WRITE_EA | DELETE | WRITE_DAC | WRITE_OWNER;
	return (access & kWriteOrDelete) == 0;
}

void normalize_slashes(std::wstring *path) {
	for (auto &c : *path)
		if (c == L'/') c = L'\\';
}

std::wstring trim_trailing_slashes(std::wstring dir) {
	while (dir.size() > 3 && (dir.back() == L'\\' || dir.back() == L'/')) dir.pop_back();
	return dir;
}

std::wstring exe_folder() {
	wchar_t path[MAX_PATH * 2];
	DWORD n = GetModuleFileNameW(nullptr, path, (DWORD)std::size(path));
	if (n == 0 || n >= std::size(path)) return {};
	std::wstring full(path, n);
	normalize_slashes(&full);
	size_t slash = full.find_last_of(L'\\');
	return slash == std::wstring::npos ? std::wstring() : trim_trailing_slashes(full.substr(0, slash));
}

std::wstring current_folder() {
	DWORD n = GetCurrentDirectoryW(0, nullptr);
	if (!n) return {};
	std::wstring dir(n, L'\0');
	DWORD got = GetCurrentDirectoryW(n, dir.data());
	if (!got || got >= n) return {};
	dir.resize(got);
	normalize_slashes(&dir);
	return trim_trailing_slashes(dir);
}

bool lies_under(const std::wstring &path, const std::wstring &folder) {
	if (folder.empty() || path.size() <= folder.size()) return false;
	if (_wcsnicmp(path.c_str(), folder.c_str(), folder.size()) != 0) return false;
	if (folder.back() == L'\\') return true;
	return path[folder.size()] == L'\\';
}

bool full_path_of(const wchar_t *name, std::wstring *out) {
	if (!name || !name[0]) return false;
	DWORD need = GetFullPathNameW(name, 0, nullptr, nullptr);
	if (!need) return false;
	out->resize(need);
	DWORD got = GetFullPathNameW(name, need, out->data(), nullptr);
	if (!got || got >= need) return false;
	out->resize(got);
	normalize_slashes(out);
	return true;
}

bool ends_with_ini(const wchar_t *name) {
	if (!name) return false;
	size_t n = wcslen(name);
	return n >= 4 && _wcsicmp(name + n - 4, L".ini") == 0;
}

bool read_ini(const std::wstring &path, std::string *data) {
	HANDLE f = g_orig.CreateFileW(path.c_str(), GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE,
			nullptr, OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL, nullptr);
	if (f == INVALID_HANDLE_VALUE) return false;
	LARGE_INTEGER size = {};
	bool ok = GetFileSizeEx(f, &size) && size.QuadPart >= 0 && size.QuadPart <= (LONGLONG)kMaxIniBytes;
	if (ok) {
		data->resize((size_t)size.QuadPart);
		size_t done = 0;
		while (done < data->size()) {
			DWORD got = 0;
			DWORD ask = (DWORD)std::min<size_t>(data->size() - done, 1024 * 1024);
			if (!g_orig.ReadFile(f, data->data() + done, ask, &got, nullptr) || got == 0) {
				ok = false;
				break;
			}
			done += got;
		}
	}
	g_orig.CloseHandle(f);
	return ok;
}

std::vector<RequiredSetting> claimed_settings() {
	std::vector<RequiredSetting> all;
	for (int port : claimed_ports()) {
		HANDLE mapping = OpenFileMappingW(FILE_MAP_READ, FALSE, settings_name(port).c_str());
		if (!mapping) continue;
		const char *view = (const char *)MapViewOfFile(mapping, FILE_MAP_READ, 0, 0, kSettingsBytes);
		g_orig.CloseHandle(mapping);
		if (!view) continue;
		size_t n = 0;
		while (n < kSettingsBytes && view[n]) ++n;
		auto parsed = parse_required_settings(view, n);
		UnmapViewOfFile(view);
		all.insert(all.end(), parsed.begin(), parsed.end());
	}
	return all;
}

std::wstring make_temp_copy(const std::string &data) {
	wchar_t dir[MAX_PATH + 1];
	DWORD n = GetTempPathW((DWORD)std::size(dir), dir);
	if (n == 0 || n >= std::size(dir)) return {};
	wchar_t tmp[MAX_PATH + 1];
	if (!GetTempFileNameW(dir, L"xrc", 0, tmp)) return {};
	std::wstring path = tmp;
	HANDLE f = g_orig.CreateFileW(path.c_str(), GENERIC_WRITE, 0, nullptr, TRUNCATE_EXISTING, FILE_ATTRIBUTE_TEMPORARY,
			nullptr);
	if (f == INVALID_HANDLE_VALUE) {
		DeleteFileW(path.c_str());
		return {};
	}
	size_t done = 0;
	bool ok = true;
	while (done < data.size()) {
		DWORD wrote = 0;
		DWORD ask = (DWORD)std::min<size_t>(data.size() - done, 1024 * 1024);
		if (!g_orig.WriteFile(f, data.data() + done, ask, &wrote, nullptr) || wrote == 0) {
			ok = false;
			break;
		}
		done += wrote;
	}
	g_orig.CloseHandle(f);
	if (!ok) {
		DeleteFileW(path.c_str());
		return {};
	}
	return path;
}

HANDLE open_temp_w(const std::wstring &path, DWORD access, DWORD share, LPSECURITY_ATTRIBUTES sa, DWORD disposition,
		DWORD flags, HANDLE templ) {
	DWORD final_flags = (flags & ~FILE_ATTRIBUTE_NORMAL) | FILE_FLAG_DELETE_ON_CLOSE | FILE_ATTRIBUTE_TEMPORARY;
	return g_orig.CreateFileW(path.c_str(), access, share, sa, disposition, final_flags, templ);
}

bool widen_ansi(const char *name, std::wstring *out) {
	if (!name) return false;
	int len = (int)strlen(name);
	if (len <= 0) return false;
	int need = MultiByteToWideChar(CP_ACP, 0, name, len, nullptr, 0);
	if (need <= 0) return false;
	out->resize((size_t)need);
	return MultiByteToWideChar(CP_ACP, 0, name, len, out->data(), need) == need;
}

std::string describe(const std::vector<AppliedSetting> &changed) {
	struct Shown {
		std::string section, key, value;
	};
	std::vector<Shown> lines;
	for (const auto &c : changed) {
		bool merged = false;
		for (auto &line : lines) {
			if (text_equal_ignore_case(line.section, c.section) && text_equal_ignore_case(line.key, c.key)) {
				line.section = c.section;
				line.key = c.key;
				line.value = c.value;
				merged = true;
				break;
			}
		}
		if (!merged) lines.push_back({ c.section, c.key, c.value });
	}
	std::string text;
	for (size_t i = 0; i < lines.size(); ++i) {
		if (i) text += ", ";
		text += "[" + lines[i].section + "] " + lines[i].key + "=" + lines[i].value;
	}
	return text;
}

bool prepare_override(const wchar_t *name, DWORD access, DWORD disposition, std::wstring *full,
		std::wstring *temp_path, std::vector<AppliedSetting> *changed) {
	if (!is_read_only_open(access, disposition) || !ends_with_ini(name)) return false;
	if (!full_path_of(name, full)) return false;
	if (!lies_under(*full, exe_folder()) && !lies_under(*full, current_folder())) return false;
	auto required = claimed_settings();
	if (required.empty()) return false;
	std::string data;
	if (!read_ini(*full, &data)) return false;
	std::string replaced;
	if (!apply_required_settings(data, required, &replaced, changed) || changed->empty()) return false;
	*temp_path = make_temp_copy(replaced);
	return !temp_path->empty();
}

} // namespace

HANDLE try_settings_override_w(LPCWSTR name, DWORD access, DWORD share, LPSECURITY_ATTRIBUTES sa, DWORD disposition,
		DWORD flags, HANDLE templ) {
	DWORD saved = GetLastError();
	std::wstring full, temp;
	std::vector<AppliedSetting> changed;
	if (prepare_override(name, access, disposition, &full, &temp, &changed)) {
		HANDLE h = open_temp_w(temp, access, share, sa, disposition, flags, templ);
		if (h != INVALID_HANDLE_VALUE) {
			logf("settings: %s: %s", narrow(full).c_str(), describe(changed).c_str());
			SetLastError(ERROR_SUCCESS);
			return h;
		}
		DeleteFileW(temp.c_str());
	}
	SetLastError(saved);
	return INVALID_HANDLE_VALUE;
}

HANDLE try_settings_override_a(LPCSTR name, DWORD access, DWORD share, LPSECURITY_ATTRIBUTES sa, DWORD disposition,
		DWORD flags, HANDLE templ) {
	DWORD saved = GetLastError();
	std::wstring wide;
	if (widen_ansi(name, &wide)) {
		HANDLE h = try_settings_override_w(wide.c_str(), access, share, sa, disposition, flags, templ);
		if (h != INVALID_HANDLE_VALUE) return h;
	}
	SetLastError(saved);
	return INVALID_HANDLE_VALUE;
}

HANDLE try_settings_override_2(LPCWSTR name, DWORD access, DWORD share, DWORD disposition,
		LPCREATEFILE2_EXTENDED_PARAMETERS params) {
	DWORD saved = GetLastError();
	std::wstring full, temp;
	std::vector<AppliedSetting> changed;
	if (prepare_override(name, access, disposition, &full, &temp, &changed)) {
		CREATEFILE2_EXTENDED_PARAMETERS local = {};
		if (params) {
			local = *params;
		} else {
			local.dwSize = sizeof(local);
			local.dwFileAttributes = FILE_ATTRIBUTE_NORMAL;
		}
		local.dwFileAttributes = (local.dwFileAttributes & ~FILE_ATTRIBUTE_NORMAL) | FILE_ATTRIBUTE_TEMPORARY;
		local.dwFileFlags |= FILE_FLAG_DELETE_ON_CLOSE;
		HANDLE h = g_orig.CreateFile2 ? g_orig.CreateFile2(temp.c_str(), access, share, disposition, &local)
									  : INVALID_HANDLE_VALUE;
		if (h != INVALID_HANDLE_VALUE) {
			logf("settings: %s: %s", narrow(full).c_str(), describe(changed).c_str());
			SetLastError(ERROR_SUCCESS);
			return h;
		}
		DeleteFileW(temp.c_str());
	}
	SetLastError(saved);
	return INVALID_HANDLE_VALUE;
}

} // namespace xsh
