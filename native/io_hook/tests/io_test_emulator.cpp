// A foreign emulation of the I/O board, as games get it from their own tools: it replaces functions in
// the import tables of all modules and answers a made-up device path. The function it replaced first is
// its "original". Overlapped reads complete on a worker thread.
#include <windows.h>
#include <psapi.h>
#include <setupapi.h>

#include <cstdint>
#include <cstring>

static const wchar_t kPath[] = L"$board\\vid_0ca3";
static const GUID kHidClass = { 0x4D1E55B2, 0xF16F, 0x11CF, { 0x88, 0xCB, 0x00, 0x11, 0x11, 0x00, 0x00, 0x30 } };

static HANDLE g_board;
static HDEVINFO g_list;
static bool g_nameless = false;
static volatile LONG g_buttons, g_coins, g_written;

static decltype(&::CreateFileW) next_CreateFileW;
static decltype(&::ReadFile) next_ReadFile;
static decltype(&::WriteFile) next_WriteFile;
static decltype(&::DeviceIoControl) next_DeviceIoControl;
static decltype(&::CloseHandle) next_CloseHandle;
static decltype(&::GetProcAddress) next_GetProcAddress;
static decltype(&::SetupDiGetClassDevsW) next_SetupDiGetClassDevsW;
static decltype(&::SetupDiEnumDeviceInterfaces) next_SetupDiEnumDeviceInterfaces;
static decltype(&::SetupDiGetDeviceInterfaceDetailW) next_SetupDiGetDeviceInterfaceDetailW;

static void fill(uint8_t *report) {
	memset(report, 0, 64);
	report[0] = 1;
	auto *words = (uint16_t *)(report + 1);
	for (int i = 0; i < 8; ++i) words[i] = (uint16_t)(0x1000 * i + 7);
	for (int i = 0; i < 4; ++i) words[8 + i] = (uint16_t)(100 + i);
	words[12] = (uint16_t)(g_coins << 8 | 0x80);
	LONG buttons = g_buttons;
	words[14] = (uint16_t)buttons;
	words[15] = (uint16_t)(buttons >> 16);
}

struct Job {
	OVERLAPPED *overlapped;
	uint8_t *buffer;
};
static Job g_job;
static CRITICAL_SECTION g_lock;
static CONDITION_VARIABLE g_added, g_taken;

static DWORD WINAPI work(void *) {
	for (;;) {
		EnterCriticalSection(&g_lock);
		while (!g_job.overlapped) SleepConditionVariableCS(&g_added, &g_lock, INFINITE);
		Job job = g_job;
		g_job = {};
		WakeConditionVariable(&g_taken);
		fill(job.buffer);
		job.overlapped->InternalHigh = 64;
		HANDLE event = job.overlapped->hEvent;
		MemoryBarrier();
		job.overlapped->Internal = 0;
		if (event) SetEvent(event);
		LeaveCriticalSection(&g_lock);
	}
}

static HANDLE WINAPI my_CreateFileW(LPCWSTR path, DWORD access, DWORD share, SECURITY_ATTRIBUTES *sa, DWORD how, DWORD flags, HANDLE templ) {
	if (path && !wcscmp(path, kPath)) return g_board;
	return next_CreateFileW(path, access, share, sa, how, flags, templ);
}

static BOOL WINAPI my_ReadFile(HANDLE h, void *buffer, DWORD bytes, DWORD *read, OVERLAPPED *overlapped) {
	if (h != g_board) return next_ReadFile(h, buffer, bytes, read, overlapped);
	if (!overlapped) {
		fill((uint8_t *)buffer);
		*read = 64;
		return TRUE;
	}
	EnterCriticalSection(&g_lock);
	while (g_job.overlapped) SleepConditionVariableCS(&g_taken, &g_lock, INFINITE);
	// As Windows does. A program that saw the last read done before its event was set would find that event now.
	if (overlapped->hEvent) ResetEvent(overlapped->hEvent);
	overlapped->Internal = 0x103;
	g_job = { overlapped, (uint8_t *)buffer };
	WakeConditionVariable(&g_added);
	LeaveCriticalSection(&g_lock);
	SetLastError(ERROR_IO_PENDING);
	return FALSE;
}

static BOOL WINAPI my_WriteFile(HANDLE h, const void *buffer, DWORD bytes, DWORD *written, OVERLAPPED *overlapped) {
	if (h != g_board) return next_WriteFile(h, buffer, bytes, written, overlapped);
	LONG sum = 0;
	for (DWORD i = 0; i < bytes; ++i) sum = sum * 31 + ((const uint8_t *)buffer)[i];
	g_written = sum;
	if (written) *written = bytes;
	return TRUE;
}

static BOOL WINAPI my_DeviceIoControl(HANDLE h, DWORD code, void *in, DWORD in_bytes, void *out, DWORD out_bytes, DWORD *returned, OVERLAPPED *overlapped) {
	if (h != g_board) return next_DeviceIoControl(h, code, in, in_bytes, out, out_bytes, returned, overlapped);
	if (code == 0xB01A2 && out_bytes >= 64) {
		fill((uint8_t *)out);
		if (returned) *returned = 64;
		if (overlapped) {
			overlapped->Internal = 0;
			overlapped->InternalHigh = 64;
			if (overlapped->hEvent) SetEvent(overlapped->hEvent);
		}
		return TRUE;
	}
	static const wchar_t name[] = L"I/O CONTROL BD;test";
	if (code == 0xB01BE && !g_nameless && out_bytes >= sizeof name) {
		memcpy(out, name, sizeof name);
		if (returned) *returned = sizeof name;
		return TRUE;
	}
	if (code == 0xB0195) return my_WriteFile(h, in_bytes ? in : out, in_bytes ? in_bytes : out_bytes, returned, nullptr);
	SetLastError(ERROR_INVALID_FUNCTION);
	return FALSE;
}

static BOOL WINAPI my_CloseHandle(HANDLE h) {
	return h == g_board ? TRUE : next_CloseHandle(h);
}

static HDEVINFO WINAPI my_SetupDiGetClassDevsW(const GUID *type, PCWSTR name, HWND parent, DWORD flags) {
	HDEVINFO list = next_SetupDiGetClassDevsW(type, name, parent, flags);
	if (type && !memcmp(type, &kHidClass, sizeof(GUID))) g_list = list;
	return list;
}

static BOOL WINAPI my_SetupDiEnumDeviceInterfaces(HDEVINFO list, SP_DEVINFO_DATA *device, const GUID *type, DWORD index, SP_DEVICE_INTERFACE_DATA *data) {
	if (list != g_list) return next_SetupDiEnumDeviceInterfaces(list, device, type, index, data);
	if (index) return next_SetupDiEnumDeviceInterfaces(list, device, type, index - 1, data);
	data->Reserved = (ULONG_PTR)kPath;
	return TRUE;
}

static BOOL WINAPI my_SetupDiGetDeviceInterfaceDetailW(HDEVINFO list, SP_DEVICE_INTERFACE_DATA *data, SP_DEVICE_INTERFACE_DETAIL_DATA_W *detail,
		DWORD size, DWORD *required, SP_DEVINFO_DATA *device) {
	if (data->Reserved != (ULONG_PTR)kPath) return next_SetupDiGetDeviceInterfaceDetailW(list, data, detail, size, required, device);
	memcpy(detail->DevicePath, kPath, sizeof kPath);
	return TRUE;
}

static FARPROC WINAPI my_GetProcAddress(HMODULE module, LPCSTR name);

struct Symbol {
	const char *name;
	void *mine;
	void **next;
};
static const Symbol kSymbols[] = {
#define SYMBOL(name) { #name, (void *)&my_##name, (void **)&next_##name }
	SYMBOL(CreateFileW), SYMBOL(ReadFile), SYMBOL(WriteFile), SYMBOL(DeviceIoControl), SYMBOL(CloseHandle), SYMBOL(GetProcAddress),
	SYMBOL(SetupDiGetClassDevsW), SYMBOL(SetupDiEnumDeviceInterfaces), SYMBOL(SetupDiGetDeviceInterfaceDetailW),
#undef SYMBOL
};

static FARPROC WINAPI my_GetProcAddress(HMODULE module, LPCSTR name) {
	if ((uintptr_t)name > 0xFFFF && module == GetModuleHandleW(L"kernel32.dll"))
		for (const auto &s : kSymbols)
			if (!strcmp(name, s.name)) return (FARPROC)s.mine;
	return next_GetProcAddress(module, name);
}

static void patch(HMODULE module) {
	auto *base = (uint8_t *)module;
	auto *nt = (IMAGE_NT_HEADERS *)(base + ((IMAGE_DOS_HEADER *)base)->e_lfanew);
	DWORD at = nt->OptionalHeader.DataDirectory[IMAGE_DIRECTORY_ENTRY_IMPORT].VirtualAddress;
	if (!at) return;
	for (auto *dll = (IMAGE_IMPORT_DESCRIPTOR *)(base + at); dll->Name; ++dll) {
		const char *name = (const char *)base + dll->Name;
		if (_stricmp(name, "kernel32.dll") && _strnicmp(name, "api-ms-win-core-", 16) && _stricmp(name, "setupapi.dll")) continue;
		auto *names = (IMAGE_THUNK_DATA *)(base + dll->OriginalFirstThunk);
		auto *slots = (void **)(base + dll->FirstThunk);
		for (; names->u1.AddressOfData; ++names, ++slots) {
			if (IMAGE_SNAP_BY_ORDINAL(names->u1.Ordinal)) continue;
			for (const auto &s : kSymbols) {
				if (strcmp(((IMAGE_IMPORT_BY_NAME *)(base + names->u1.AddressOfData))->Name, s.name)) continue;
				if (!*s.next) *s.next = *slots;
				DWORD old;
				VirtualProtect(slots, sizeof(void *), PAGE_READWRITE, &old);
				*slots = s.mine;
				VirtualProtect(slots, sizeof(void *), old, &old);
			}
		}
	}
}

extern "C" __declspec(dllexport) void Start() {
	InitializeCriticalSection(&g_lock);
	g_board = CreateFileW(L"NUL", GENERIC_READ | GENERIC_WRITE, FILE_SHARE_READ | FILE_SHARE_WRITE, nullptr, OPEN_EXISTING, FILE_FLAG_OVERLAPPED, nullptr);
	CreateThread(nullptr, 0, work, nullptr, 0, nullptr);
	// Not imported by anything in the test program, so there is no original in an import table.
	next_SetupDiGetClassDevsW = (decltype(next_SetupDiGetClassDevsW))GetProcAddress(GetModuleHandleW(L"setupapi.dll"), "SetupDiGetClassDevsW");
	HMODULE modules[512];
	DWORD bytes = 0;
	K32EnumProcessModules(GetCurrentProcess(), modules, sizeof modules, &bytes);
	HMODULE kernel32 = GetModuleHandleW(L"kernel32.dll"), self = nullptr;
	GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT, (LPCWSTR)&Start, &self);
	for (DWORD i = 0; i < bytes / sizeof(HMODULE); ++i)
		if (modules[i] != kernel32 && modules[i] != self) patch(modules[i]);
}

extern "C" __declspec(dllexport) void Hold(LONG buttons, LONG coins) {
	g_buttons = buttons;
	g_coins = coins;
}

extern "C" __declspec(dllexport) void HideName() {
	g_nameless = true;
}

extern "C" __declspec(dllexport) LONG Written() {
	return g_written;
}
