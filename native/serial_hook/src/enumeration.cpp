// Many programs look a COM port up in a port list before they open it. These hooks add the ports
// XRCade claims to the lists; real ports stay in them. While nothing is claimed, every call goes
// straight to the original function.
//   HKLM\HARDWARE\DEVICEMAP\SERIALCOMM   (.NET and Mono SerialPort.GetPortNames, most C/C++ code)
//   QueryDosDevice                       (one port, or the list of all devices)
//   GetCommPorts / OpenCommPort          (Windows 10 1803+)
// Not covered: SetupAPI / Configuration Manager device lists and WMI.
#include "hooked.h"
#include "real_port.h"

#include <algorithm>
#include <mutex>

namespace xsh {

namespace {

decltype(&::RegOpenKeyExW) o_RegOpenKeyExW = nullptr;
decltype(&::RegOpenKeyExA) o_RegOpenKeyExA = nullptr;
decltype(&::QueryDosDeviceW) o_QueryDosDeviceW = nullptr;
decltype(&::QueryDosDeviceA) o_QueryDosDeviceA = nullptr;
decltype(&::GetCommPorts) o_GetCommPorts = nullptr;
decltype(&::OpenCommPort) o_OpenCommPort = nullptr;

constexpr wchar_t kSerialComm[] = L"HARDWARE\\DEVICEMAP\\SERIALCOMM";

void log_once(const char *what) {
	static std::mutex mutex;
	static std::vector<std::string> seen;
	std::lock_guard<std::mutex> lock(mutex);
	if (std::find(seen.begin(), seen.end(), what) != seen.end()) return;
	seen.push_back(what);
	logf("the game lists COM ports (%s); claimed ports are included", what);
}

// ---- registry --------------------------------------------------------------------------------

bool ends_with(const std::wstring &s, const wchar_t *tail) {
	size_t n = wcslen(tail);
	return s.size() >= n && _wcsicmp(s.c_str() + s.size() - n, tail) == 0;
}

// Is key\sub the SERIALCOMM key? Only the last name is looked at before anything expensive runs.
bool is_serialcomm(HKEY key, const wchar_t *sub) {
	size_t n = sub ? wcslen(sub) : 0;
	while (n && sub[n - 1] == L'\\') --n;
	if (n < 10 || _wcsnicmp(sub + n - 10, L"SERIALCOMM", 10) != 0) return false;
	std::wstring path(sub, n);
	if (key == HKEY_LOCAL_MACHINE) return _wcsicmp(path.c_str(), kSerialComm) == 0;
	if ((ULONG_PTR)key & 0x80000000) return false; // another predefined root
	// Opened step by step: ask the kernel for the parent's name (NtQueryKey, KeyNameInformation).
	using NtQueryKeyFn = LONG(NTAPI *)(HANDLE, int, void *, ULONG, ULONG *);
	static auto query = (NtQueryKeyFn)GetProcAddress(GetModuleHandleW(L"ntdll.dll"), "NtQueryKey");
	struct { ULONG bytes; wchar_t name[512]; } info = {};
	ULONG got = 0;
	if (!query || query(key, 3, &info, sizeof(info), &got) < 0) return false;
	std::wstring full(info.name, info.bytes / sizeof(wchar_t));
	return ends_with(full + L"\\" + path, L"\\REGISTRY\\MACHINE\\HARDWARE\\DEVICEMAP\\SERIALCOMM");
}

// Opens a private copy of the SERIALCOMM key: the real values plus the claimed ports. The copy is
// volatile (memory only, gone at sign-out) and belongs to this process.
LSTATUS open_port_list(HKEY *out, REGSAM access) {
	static std::mutex mutex;
	std::lock_guard<std::mutex> lock(mutex);
	auto ports = claimed_ports();
	if (ports.empty()) return ERROR_FILE_NOT_FOUND;

	constexpr wchar_t kRoot[] = L"Software\\XRCadeSerialPorts";
	HKEY root = nullptr, mine = nullptr, real = nullptr;
	LSTATUS st = RegCreateKeyExW(HKEY_CURRENT_USER, kRoot, 0, nullptr, REG_OPTION_VOLATILE, KEY_ALL_ACCESS, nullptr, &root, nullptr);
	if (st != ERROR_SUCCESS) return st;
	// Remove the copies of processes that are gone.
	wchar_t name[256];
	for (DWORD i = 0, n = 256; RegEnumKeyExW(root, i, name, &n, nullptr, nullptr, nullptr, nullptr) == ERROR_SUCCESS; n = 256) {
		HANDLE p = OpenProcess(SYNCHRONIZE, FALSE, _wtoi(name));
		bool gone = p ? WaitForSingleObject(p, 0) == WAIT_OBJECT_0 : GetLastError() == ERROR_INVALID_PARAMETER;
		if (p) g_orig.CloseHandle(p);
		if (!gone || RegDeleteKeyW(root, name) != ERROR_SUCCESS) ++i;
	}
	std::wstring id = std::to_wstring(GetCurrentProcessId());
	st = RegCreateKeyExW(root, id.c_str(), 0, nullptr, REG_OPTION_VOLATILE, KEY_ALL_ACCESS, nullptr, &mine, nullptr);
	if (st == ERROR_SUCCESS) {
		for (DWORD n = 256; RegEnumValueW(mine, 0, name, &n, nullptr, nullptr, nullptr, nullptr) == ERROR_SUCCESS; n = 256)
			if (RegDeleteValueW(mine, name) != ERROR_SUCCESS) break;
		if (o_RegOpenKeyExW(HKEY_LOCAL_MACHINE, kSerialComm, 0, KEY_READ, &real) == ERROR_SUCCESS) {
			wchar_t data[256];
			for (DWORD i = 0;; ++i) {
				DWORD n = 256, type = 0, bytes = sizeof(data) - sizeof(wchar_t);
				memset(data, 0, sizeof(data));
				if (RegEnumValueW(real, i, name, &n, nullptr, &type, (BYTE *)data, &bytes) != ERROR_SUCCESS) break;
				// A real port that XRCade claims is listed once, as ours.
				if (std::find(ports.begin(), ports.end(), parse_com_path(data)) == ports.end())
					RegSetValueExW(mine, name, 0, type, (const BYTE *)data, bytes);
			}
			RegCloseKey(real);
		}
		for (int port : ports) {
			std::wstring value = L"\\" + (kVirtualDevice + std::to_wstring(port)), com = L"COM" + std::to_wstring(port);
			RegSetValueExW(mine, value.c_str(), 0, REG_SZ, (const BYTE *)com.c_str(), (DWORD)((com.size() + 1) * sizeof(wchar_t)));
		}
		RegCloseKey(mine);
		st = o_RegOpenKeyExW(root, id.c_str(), 0, access & ~(KEY_WOW64_32KEY | KEY_WOW64_64KEY), out);
	}
	RegCloseKey(root);
	if (st == ERROR_SUCCESS) log_once("registry");
	return st;
}

bool wants_read_only(REGSAM access) {
	return (access & (KEY_SET_VALUE | KEY_CREATE_SUB_KEY | KEY_CREATE_LINK | DELETE | WRITE_DAC | WRITE_OWNER | GENERIC_ALL | GENERIC_WRITE)) == 0;
}

LSTATUS APIENTRY hook_RegOpenKeyExW(HKEY key, LPCWSTR sub, DWORD options, REGSAM access, PHKEY out) {
	if (out && wants_read_only(access) && is_serialcomm(key, sub) && open_port_list(out, access) == ERROR_SUCCESS)
		return ERROR_SUCCESS;
	return o_RegOpenKeyExW(key, sub, options, access, out);
}

LSTATUS APIENTRY hook_RegOpenKeyExA(HKEY key, LPCSTR sub, DWORD options, REGSAM access, PHKEY out) {
	wchar_t wide[256];
	if (sub && out && wants_read_only(access) && MultiByteToWideChar(CP_ACP, 0, sub, -1, wide, 256) > 0 &&
			is_serialcomm(key, wide) && open_port_list(out, access) == ERROR_SUCCESS)
		return ERROR_SUCCESS;
	return o_RegOpenKeyExA(key, sub, options, access, out);
}

// ---- QueryDosDevice --------------------------------------------------------------------------

// Fills buf with the answer for name (null = list of all devices) if claimed ports are involved.
// False: the original function has the answer.
bool query_ports(const wchar_t *name, wchar_t *buf, DWORD size, DWORD *result) {
	std::wstring text;
	if (name) {
		int port = parse_com_path(name);
		if (!port || !is_port_claimed(port)) return false;
		text = L"\\" + (kVirtualDevice + std::to_wstring(port));
		text += L'\0';
		text += L'\0';
	} else {
		auto ports = claimed_ports();
		if (ports.empty()) return false;
		DWORD n = o_QueryDosDeviceW(nullptr, buf, size);
		if (n == 0) return false; // same failure (usually: buffer too small) from the original
		std::vector<bool> listed(256);
		for (const wchar_t *p = buf; p < buf + n && *p; p += wcslen(p) + 1) listed[parse_com_path(p)] = true;
		text.assign(buf, n - 1);
		for (int port : ports)
			if (!listed[port]) (text += L"COM" + std::to_wstring(port)) += L'\0';
		text += L'\0';
	}
	if (!buf || text.size() > size) {
		SetLastError(ERROR_INSUFFICIENT_BUFFER);
		*result = 0;
	} else {
		memcpy(buf, text.data(), text.size() * sizeof(wchar_t));
		*result = (DWORD)text.size();
		SetLastError(ERROR_SUCCESS);
	}
	if (!name) log_once("QueryDosDevice");
	return true;
}

DWORD WINAPI hook_QueryDosDeviceW(LPCWSTR name, LPWSTR buf, DWORD size) {
	DWORD n;
	return query_ports(name, buf, size, &n) ? n : o_QueryDosDeviceW(name, buf, size);
}

DWORD WINAPI hook_QueryDosDeviceA(LPCSTR name, LPSTR buf, DWORD size) {
	wchar_t wide[64];
	if (name && MultiByteToWideChar(CP_ACP, 0, name, -1, wide, 64) == 0) return o_QueryDosDeviceA(name, buf, size);
	std::vector<wchar_t> answer(buf ? size : 0);
	DWORD n;
	if (!query_ports(name ? wide : nullptr, answer.data(), (DWORD)answer.size(), &n)) return o_QueryDosDeviceA(name, buf, size);
	if (n == 0) return 0;
	n = WideCharToMultiByte(CP_ACP, 0, answer.data(), (int)n, buf, (int)size, nullptr, nullptr);
	SetLastError(n ? ERROR_SUCCESS : ERROR_INSUFFICIENT_BUFFER);
	return n;
}

// ---- GetCommPorts / OpenCommPort ---------------------------------------------------------------

ULONG WINAPI hook_GetCommPorts(PULONG numbers, ULONG count, PULONG found) {
	auto ports = claimed_ports();
	if (ports.empty() || !found) return o_GetCommPorts(numbers, count, found);
	ULONG real[256], n = 0;
	ULONG st = o_GetCommPorts(real, 256, &n);
	std::vector<ULONG> all(ports.begin(), ports.end());
	if (st == ERROR_SUCCESS) all.insert(all.end(), real, real + std::min<ULONG>(n, 256));
	std::sort(all.begin(), all.end());
	all.erase(std::unique(all.begin(), all.end()), all.end());
	*found = (ULONG)all.size();
	log_once("GetCommPorts");
	if (!numbers || count < all.size()) return ERROR_MORE_DATA;
	std::copy(all.begin(), all.end(), numbers);
	return ERROR_SUCCESS;
}

HANDLE WINAPI hook_OpenCommPort(ULONG port, DWORD access, DWORD flags) {
	HANDLE h;
	bool valid = port >= 1 && port <= 255;
	if (valid && open_virtual((int)port, (flags & FILE_FLAG_OVERLAPPED) != 0, &h)) return h;
	h = o_OpenCommPort(port, access, flags);
	if (valid && h != INVALID_HANDLE_VALUE) track_real_port((int)port, h);
	return h;
}

} // namespace

int install_enumeration_hooks() {
	int n = 0;
#define XSH_HOOK(name) n += hook_export(#name, (void *)&hook_##name, (void **)&o_##name)
	XSH_HOOK(RegOpenKeyExW);
	XSH_HOOK(RegOpenKeyExA);
	XSH_HOOK(QueryDosDeviceW);
	XSH_HOOK(QueryDosDeviceA);
	XSH_HOOK(GetCommPorts);
	XSH_HOOK(OpenCommPort);
#undef XSH_HOOK
	return n;
}

} // namespace xsh
