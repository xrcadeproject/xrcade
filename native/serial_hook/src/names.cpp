#include "baud_config.h"

#include <cwctype>

namespace xsh {

const std::wstring &exe_name() {
	static const std::wstring name = [] {
		wchar_t path[MAX_PATH * 2];
		DWORD n = GetModuleFileNameW(nullptr, path, (DWORD)std::size(path));
		std::wstring p(path, n < std::size(path) ? n : 0);
		size_t slash = p.find_last_of(L"\\/");
		std::wstring file = slash == std::wstring::npos ? p : p.substr(slash + 1);
		for (auto &c : file) c = (wchar_t)towlower(c);
		return file;
	}();
	return name;
}

int parse_com_path(const wchar_t *path) {
	if (!path) return 0;
	const wchar_t *p = path;
	auto skip = [&p](const wchar_t *prefix) {
		size_t n = wcslen(prefix);
		if (_wcsnicmp(p, prefix, n) != 0) return false;
		p += n;
		return true;
	};
	// Device namespace prefixes: \\.\COM3, \\?\COM3 (also with forward slashes) and \??\COM3.
	if ((p[0] == L'\\' || p[0] == L'/') && (p[1] == L'\\' || p[1] == L'/') && (p[2] == L'.' || p[2] == L'?') &&
			(p[3] == L'\\' || p[3] == L'/')) {
		p += 4;
		// The object manager's own names, and the device name our port lists report.
		if (skip(L"GLOBALROOT\\") && !skip(L"??\\") && !skip(L"GLOBAL??\\") && !skip(L"DosDevices\\")) {
			if (!skip(kVirtualDevice)) return 0;
			int n = _wtoi(p);
			return n >= 1 && n <= 255 && std::to_wstring(n) == p ? n : 0;
		}
		skip(L"Global\\");
	} else {
		skip(L"\\??\\");
	}
	if (towupper(p[0]) != L'C' || towupper(p[1]) != L'O' || towupper(p[2]) != L'M') return 0;
	p += 3;
	int n = 0, digits = 0;
	while (*p >= L'0' && *p <= L'9') {
		n = n * 10 + (*p - L'0');
		++p;
		if (++digits > 3) return 0;
	}
	if (*p == L':') ++p; // "COM3:" is accepted by CreateFile as well
	if (*p != 0 || digits == 0 || n < 1 || n > 255) return 0;
	return n;
}

std::wstring pipe_name(int port) {
	return L"\\\\.\\pipe\\xrcade-serial-" + exe_name() + L"-COM" + std::to_wstring(port);
}

std::wstring claim_name(int port) {
	return L"Local\\xrcade-serial-" + exe_name() + L"-COM" + std::to_wstring(port);
}

std::wstring number_format_name() { return L"Local\\xrcade-number-format-" + exe_name(); }
std::wstring baud_name(int port) { return claim_name(port) + L"-baud"; }
std::wstring real_baud_name(int port) { return claim_name(port) + L"-realbaud"; }
std::wstring settings_name(int port) { return claim_name(port) + L"-settings"; }

bool BaudConfig::open(const std::wstring &name) {
	close();
	HANDLE m = OpenFileMappingW(FILE_MAP_READ, FALSE, name.c_str());
	if (!m) return false;
	auto *v = (const Shared *)MapViewOfFile(m, FILE_MAP_READ, 0, 0, sizeof(Shared));
	g_orig.CloseHandle(m);
	if (v && v->magic == kMagic) view_ = v;
	else if (v) UnmapViewOfFile(v);
	return view_ != nullptr;
}

void BaudConfig::close() {
	if (view_) UnmapViewOfFile(view_);
	view_ = nullptr;
}

bool is_port_claimed(int port) {
	HANDLE h = OpenEventW(SYNCHRONIZE, FALSE, claim_name(port).c_str());
	if (!h) return false;
	g_orig.CloseHandle(h);
	return true;
}

std::vector<int> claimed_ports() {
	std::vector<int> ports;
	for (int n = 1; n <= 255; ++n)
		if (is_port_claimed(n)) ports.push_back(n);
	return ports;
}

std::string narrow(const std::wstring &w) {
	if (w.empty()) return {};
	int n = WideCharToMultiByte(CP_UTF8, 0, w.c_str(), (int)w.size(), nullptr, 0, nullptr, nullptr);
	std::string s(n, '\0');
	WideCharToMultiByte(CP_UTF8, 0, w.c_str(), (int)w.size(), s.data(), n, nullptr, nullptr);
	return s;
}

} // namespace xsh
