// Every way a game asks for the address of its own machine gets 10.77.<machine>.
#include "relay_block.h"

#include <MinHook.h>
#include <iphlpapi.h>
#include <psapi.h>

#include <cstdio>
#include <cstring>

namespace xrelay {

namespace {

constexpr int kVariants = 4; // the real function and what other tools put in its place
constexpr int kMaxModules = 1024, kMaxImports = 64;

using AdaptersAddresses = decltype(&::GetAdaptersAddresses);
using AdaptersInfo = decltype(&::GetAdaptersInfo);
AdaptersAddresses g_next_addresses[kVariants];
AdaptersInfo g_next_info[kVariants];
int g_address_variants = 0, g_info_variants = 0;

decltype(&::getaddrinfo) next_getaddrinfo;
decltype(&::GetAddrInfoW) next_getaddrinfo_w;
decltype(&::gethostbyname) next_gethostbyname;

using Text = const wchar_t *(*)(void *);
Text g_next_address = nullptr, g_next_mask = nullptr;
wchar_t g_own_text[16];
char g_own_bytes[16];

HMODULE g_known[kMaxModules];
int g_known_count = 0;

bool replace_v4(sockaddr *address) {
	if (!address || address->sa_family != AF_INET) return false;
	auto &ip = ((sockaddr_in *)address)->sin_addr.s_addr;
	if ((ntohl(ip) >> 24) == 127) return false;
	ip = htonl(own_seen());
	return true;
}

template <int N>
ULONG WINAPI my_adapters_addresses(ULONG family, ULONG flags, void *reserved, IP_ADAPTER_ADDRESSES *list, ULONG *bytes) {
	const ULONG result = g_next_addresses[N](family, flags, reserved, list, bytes);
	if (result != ERROR_SUCCESS || !list) return result;
	g_block->address_reads++;
	for (auto *adapter = list; adapter; adapter = adapter->Next)
		for (auto *unicast = adapter->FirstUnicastAddress; unicast; unicast = unicast->Next)
			if (replace_v4(unicast->Address.lpSockaddr) && unicast->Length >= sizeof(IP_ADAPTER_UNICAST_ADDRESS_LH)) unicast->OnLinkPrefixLength = 16;
	return result;
}

template <int N>
ULONG WINAPI my_adapters_info(IP_ADAPTER_INFO *list, ULONG *bytes) {
	const ULONG result = g_next_info[N](list, bytes);
	if (result != ERROR_SUCCESS || !list) return result;
	g_block->address_reads++;
	for (auto *adapter = list; adapter; adapter = adapter->Next) {
		strcpy_s(adapter->IpAddressList.IpAddress.String, g_own_bytes);
		strcpy_s(adapter->IpAddressList.IpMask.String, "255.255.0.0");
	}
	return result;
}

bool is_own_name(const char *name) {
	char own[256] = {};
	return name && !gethostname(own, sizeof own) && !_stricmp(own, name);
}

int WINAPI my_getaddrinfo(const char *name, const char *service, const ADDRINFOA *hints, ADDRINFOA **out) {
	const int result = next_getaddrinfo(name, service, hints, out);
	if (!result && is_own_name(name))
		for (auto *entry = *out; entry; entry = entry->ai_next) replace_v4(entry->ai_addr);
	return result;
}

int WINAPI my_getaddrinfo_w(const wchar_t *name, const wchar_t *service, const ADDRINFOW *hints, ADDRINFOW **out) {
	const int result = next_getaddrinfo_w(name, service, hints, out);
	char narrow[256] = {};
	if (!result && name && WideCharToMultiByte(CP_UTF8, 0, name, -1, narrow, sizeof narrow, nullptr, nullptr) && is_own_name(narrow))
		for (auto *entry = *out; entry; entry = entry->ai_next) replace_v4(entry->ai_addr);
	return result;
}

hostent *WINAPI my_gethostbyname(const char *name) {
	hostent *result = next_gethostbyname(name);
	if (result && result->h_addrtype == AF_INET && (!name || !*name || is_own_name(name)))
		for (char **entry = result->h_addr_list; *entry; ++entry) *(ULONG *)*entry = htonl(own_seen());
	return result;
}

bool is_v4_text(const wchar_t *text) {
	__try {
		IN_ADDR address;
		return text && InetPtonW(AF_INET, text, &address) == 1;
	} __except (EXCEPTION_EXECUTE_HANDLER) {
		return false;
	}
}

const wchar_t *my_address(void *object) {
	const wchar_t *original = g_next_address(object);
	if (!is_v4_text(original)) return original;
	g_block->address_reads++;
	return g_own_text;
}

const wchar_t *my_mask(void *object) {
	const wchar_t *original = g_next_mask(object);
	return is_v4_text(original) ? L"255.255.0.0" : original;
}

template <typename F>
bool hook_function(void *target, F mine, F &next) {
	return target && MH_CreateHook(target, (void *)mine, (void **)&next) == MH_OK && MH_EnableHook(target) == MH_OK;
}

bool ends_with(const char *text, const char *end) {
	const size_t a = strlen(text), b = strlen(end);
	return a >= b && !strcmp(text + a - b, end);
}

// Some machines ask a library of theirs instead of Windows. Such a library exports a function that returns
// the address as text.
void look_at_exports(HMODULE module) {
	const auto *base = (const BYTE *)module;
	const auto *headers = (const IMAGE_NT_HEADERS *)(base + ((const IMAGE_DOS_HEADER *)base)->e_lfanew);
	const auto &directory = headers->OptionalHeader.DataDirectory[IMAGE_DIRECTORY_ENTRY_EXPORT];
	if (!directory.Size) return;
	const auto *exports = (const IMAGE_EXPORT_DIRECTORY *)(base + directory.VirtualAddress);
	const auto *names = (const DWORD *)(base + exports->AddressOfNames);
	for (DWORD i = 0; i < exports->NumberOfNames; i++) {
		const char *name = (const char *)(base + names[i]);
		if (strncmp(name, "Network", 7)) continue;
		void *function = (void *)GetProcAddress(module, name);
		if (!g_next_address && ends_with(name, "_getAddress")) hook_function(function, my_address, g_next_address);
		else if (!g_next_mask && ends_with(name, "_getSubnetMask")) hook_function(function, my_mask, g_next_mask);
	}
}

struct Import {
	HMODULE module;
	const IMAGE_THUNK_DATA *function;
	bool info; // GetAdaptersInfo, else GetAdaptersAddresses
	void *seen;
};
Import g_imports[kMaxImports];
int g_import_count = 0;

// Another tool may point the game's imports at its own functions, also after this DLL was loaded; those are
// hooked as well.
void look_at(Import &import) {
	static const AdaptersAddresses mine_addresses[] = { my_adapters_addresses<0>, my_adapters_addresses<1>, my_adapters_addresses<2>, my_adapters_addresses<3> };
	static const AdaptersInfo mine_info[] = { my_adapters_info<0>, my_adapters_info<1>, my_adapters_info<2>, my_adapters_info<3> };
	void *target = (void *)import.function->u1.Function;
	if (target == import.seen) return;
	import.seen = target;
	// A function that is hooked already is refused, so nothing happens twice.
	if (import.info) {
		if (g_info_variants < kVariants && hook_function(target, mine_info[g_info_variants], g_next_info[g_info_variants])) g_info_variants++;
	} else if (g_address_variants < kVariants && hook_function(target, mine_addresses[g_address_variants], g_next_addresses[g_address_variants])) {
		g_address_variants++;
	}
}

void find_imports(HMODULE module) {
	auto *base = (BYTE *)module;
	const auto *headers = (const IMAGE_NT_HEADERS *)(base + ((const IMAGE_DOS_HEADER *)base)->e_lfanew);
	const auto &directory = headers->OptionalHeader.DataDirectory[IMAGE_DIRECTORY_ENTRY_IMPORT];
	if (!directory.Size) return;
	for (auto *library = (const IMAGE_IMPORT_DESCRIPTOR *)(base + directory.VirtualAddress); library->Name; ++library) {
		if (_stricmp((const char *)(base + library->Name), "iphlpapi.dll") || !library->OriginalFirstThunk) continue;
		const auto *name = (const IMAGE_THUNK_DATA *)(base + library->OriginalFirstThunk);
		const auto *function = (const IMAGE_THUNK_DATA *)(base + library->FirstThunk);
		for (; name->u1.AddressOfData; ++name, ++function) {
			if (IMAGE_SNAP_BY_ORDINAL(name->u1.Ordinal)) continue;
			const char *text = (const char *)((const IMAGE_IMPORT_BY_NAME *)(base + name->u1.AddressOfData))->Name;
			const bool info = !strcmp(text, "GetAdaptersInfo");
			if ((info || !strcmp(text, "GetAdaptersAddresses")) && g_import_count < kMaxImports) g_imports[g_import_count++] = { module, function, info, nullptr };
		}
	}
}

} // namespace

bool hook_own_address() {
	const uint32_t ip = own_seen();
	swprintf_s(g_own_text, L"%u.%u.%u.%u", ip >> 24, ip >> 16 & 255, ip >> 8 & 255, ip & 255);
	sprintf_s(g_own_bytes, "%u.%u.%u.%u", ip >> 24, ip >> 16 & 255, ip >> 8 & 255, ip & 255);
	// Used by name, so that Windows loads the library with this DLL. The game may not have done it yet.
	volatile auto imported = &::GetAdaptersAddresses;
	(void)imported;
	HMODULE helper = GetModuleHandleW(L"iphlpapi.dll"), sockets = GetModuleHandleW(L"ws2_32.dll");
	const bool all = hook_function((void *)GetProcAddress(helper, "GetAdaptersAddresses"), &my_adapters_addresses<0>, g_next_addresses[0])
			&& hook_function((void *)GetProcAddress(helper, "GetAdaptersInfo"), &my_adapters_info<0>, g_next_info[0])
			&& hook_function((void *)GetProcAddress(sockets, "getaddrinfo"), &my_getaddrinfo, next_getaddrinfo)
			&& hook_function((void *)GetProcAddress(sockets, "GetAddrInfoW"), &my_getaddrinfo_w, next_getaddrinfo_w)
			&& hook_function((void *)GetProcAddress(sockets, "gethostbyname"), &my_gethostbyname, next_gethostbyname);
	g_address_variants = g_info_variants = 1;
	return all;
}

void look_for_address_functions() {
	static HMODULE modules[kMaxModules];
	static wchar_t windows[MAX_PATH];
	static const UINT windows_length = GetWindowsDirectoryW(windows, MAX_PATH);
	DWORD bytes = 0;
	if (!K32EnumProcessModules(GetCurrentProcess(), modules, sizeof modules, &bytes)) return;
	const int count = (int)(bytes / sizeof(HMODULE)) < kMaxModules ? (int)(bytes / sizeof(HMODULE)) : kMaxModules;
	const auto is_in = [](HMODULE module, const HMODULE *list, int length) {
		for (int i = 0; i < length; i++)
			if (list[i] == module) return true;
		return false;
	};
	int kept = 0;
	for (int i = 0; i < g_import_count; i++)
		if (is_in(g_imports[i].module, modules, count)) g_imports[kept++] = g_imports[i];
	g_import_count = kept;
	for (int i = 0; i < count; i++) {
		if (is_in(modules[i], g_known, g_known_count)) continue;
		wchar_t path[MAX_PATH] = {};
		GetModuleFileNameW(modules[i], path, MAX_PATH);
		if (!_wcsnicmp(path, windows, windows_length)) continue;
		look_at_exports(modules[i]);
		find_imports(modules[i]);
	}
	for (int i = 0; i < g_import_count; i++) look_at(g_imports[i]);
	memcpy(g_known, modules, count * sizeof(HMODULE));
	g_known_count = count;
}

} // namespace xrelay
