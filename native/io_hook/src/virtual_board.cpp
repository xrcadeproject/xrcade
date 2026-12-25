#include "virtual_board.h"
#include "handles.h"
#include "reports.h"

#include <MinHook.h>
#include <setupapi.h>

#include <cstdio>
#include <cstring>

namespace xio {

namespace {

const wchar_t kPathW[] = L"\\\\?\\hid#vid_0ca3&pid_0021#xrcade";
const char kPathA[] = "\\\\?\\hid#vid_0ca3&pid_0021#xrcade";
const GUID kHidClass = { 0x4D1E55B2, 0xF16F, 0x11CF, { 0x88, 0xCB, 0x00, 0x11, 0x11, 0x00, 0x00, 0x30 } };
constexpr DWORD kGetInputReport = 0xB01A2, kSetOutputReport = 0xB0195, kGetCollectionInformation = 0xB01A8,
		kGetManufacturer = 0xB01BA, kGetProduct = 0xB01BE;
// What the board tells about its type and its number of inputs and outputs. Games check it.
const wchar_t kProduct[] = L"I/O CONTROL BD;15257;01;90;1831;6679A;00;GOUT=14_ADIN=8,E_ROTIN=4_COININ=2_SWIN=2,E_UQ1=41,6";
const wchar_t kManufacturer[] = L"XRCade";

bool g_wanted = false;
volatile LONG g_retired = 0;
volatile LONG g_status = 0x02; // after power-on, before the program has set the board up
HDEVINFO volatile g_list = nullptr; // the program's newest list of USB input devices
// Real entries the program is shown before ours.
volatile LONG g_real_devices = 0;

decltype(&::SetupDiGetClassDevsW) g_list_w;
decltype(&::SetupDiGetClassDevsA) g_list_a;
decltype(&::SetupDiEnumDeviceInterfaces) g_enumerate;
decltype(&::SetupDiGetDeviceInterfaceDetailW) g_detail_w;
decltype(&::SetupDiGetDeviceInterfaceDetailA) g_detail_a;
decltype(&::SetupDiDestroyDeviceInfoList) g_destroy;

// Counts the devices; -1 when a real board is among them.
int count_devices(HDEVINFO list) {
	SP_DEVICE_INTERFACE_DATA device = { sizeof device };
	alignas(8) uint8_t memory[1024];
	auto *detail = (SP_DEVICE_INTERFACE_DETAIL_DATA_W *)memory;
	int count = 0;
	for (; g_enumerate(list, nullptr, &kHidClass, count, &device); ++count) {
		detail->cbSize = sizeof *detail;
		if (g_detail_w(list, &device, detail, sizeof memory, nullptr, nullptr) && is_board_path(detail->DevicePath)) return -1;
	}
	return count;
}

void note_list(HDEVINFO list, const GUID *type) {
	if (list == INVALID_HANDLE_VALUE || !type || memcmp(type, &kHidClass, sizeof(GUID)) || g_retired) return;
	DWORD error = GetLastError();
	int devices = count_devices(list);
	g_real_devices = devices;
	g_list = devices < 0 ? nullptr : list;
	SetLastError(error);
}

HDEVINFO WINAPI list_w(const GUID *type, PCWSTR enumerator, HWND parent, DWORD flags) {
	HDEVINFO list = g_list_w(type, enumerator, parent, flags);
	note_list(list, type);
	return list;
}

HDEVINFO WINAPI list_a(const GUID *type, PCSTR enumerator, HWND parent, DWORD flags) {
	HDEVINFO list = g_list_a(type, enumerator, parent, flags);
	note_list(list, type);
	return list;
}

BOOL WINAPI enumerate(HDEVINFO list, SP_DEVINFO_DATA *device, const GUID *type, DWORD index, SP_DEVICE_INTERFACE_DATA *data) {
	if (!g_list || list != g_list || device || !data || data->cbSize != sizeof *data || index != (DWORD)g_real_devices)
		return g_enumerate(list, device, type, index, data);
	data->InterfaceClassGuid = kHidClass;
	data->Flags = SPINT_ACTIVE;
	data->Reserved = (ULONG_PTR)kPathW;
	return TRUE;
}

template <typename Detail, typename Char>
BOOL detail_of_ours(const Char *path, size_t path_bytes, Detail *detail, DWORD size, DWORD *required, SP_DEVINFO_DATA *device) {
	const DWORD needed = (DWORD)(offsetof(Detail, DevicePath) + path_bytes);
	if (required) *required = needed;
	if (!detail || size < needed) {
		SetLastError(ERROR_INSUFFICIENT_BUFFER);
		return FALSE;
	}
	if (detail->cbSize != sizeof *detail) {
		SetLastError(ERROR_INVALID_USER_BUFFER);
		return FALSE;
	}
	memcpy(detail->DevicePath, path, path_bytes);
	if (device) {
		device->ClassGuid = kHidClass;
		device->DevInst = 0;
		device->Reserved = 0;
	}
	return TRUE;
}

BOOL WINAPI detail_w(HDEVINFO list, SP_DEVICE_INTERFACE_DATA *data, SP_DEVICE_INTERFACE_DETAIL_DATA_W *detail, DWORD size,
		DWORD *required, SP_DEVINFO_DATA *device) {
	if (data && data->Reserved == (ULONG_PTR)kPathW) return detail_of_ours(kPathW, sizeof kPathW, detail, size, required, device);
	return g_detail_w(list, data, detail, size, required, device);
}

BOOL WINAPI detail_a(HDEVINFO list, SP_DEVICE_INTERFACE_DATA *data, SP_DEVICE_INTERFACE_DETAIL_DATA_A *detail, DWORD size,
		DWORD *required, SP_DEVINFO_DATA *device) {
	if (data && data->Reserved == (ULONG_PTR)kPathW) return detail_of_ours(kPathA, sizeof kPathA, detail, size, required, device);
	return g_detail_a(list, data, detail, size, required, device);
}

BOOL WINAPI destroy(HDEVINFO list) {
	if (list == g_list) g_list = nullptr;
	return g_destroy(list);
}

template <typename Function>
bool hook(HMODULE module, const char *name, Function detour, Function *original) {
	void *target = (void *)GetProcAddress(module, name);
	return target && MH_CreateHook(target, (void *)detour, (void **)original) == MH_OK && MH_QueueEnableHook(target) == MH_OK;
}

} // namespace

bool init_virtual_board() {
	wchar_t name[64];
	swprintf_s(name, L"Local\\xrcade-io-%lu-virtual", GetCurrentProcessId());
	HANDLE wanted = OpenEventW(SYNCHRONIZE, FALSE, name);
	if (!wanted) return false;
	CloseHandle(wanted);
	return g_wanted = true;
}

void retire_virtual_board() {
	InterlockedExchange(&g_retired, 1);
	g_list = nullptr;
}

bool hook_device_search() {
	HMODULE setup = GetModuleHandleW(L"setupapi.dll");
	if (!setup) return false;
	return hook(setup, "SetupDiGetClassDevsW", &list_w, &g_list_w) && hook(setup, "SetupDiGetClassDevsA", &list_a, &g_list_a)
			&& hook(setup, "SetupDiEnumDeviceInterfaces", &enumerate, &g_enumerate)
			&& hook(setup, "SetupDiGetDeviceInterfaceDetailW", &detail_w, &g_detail_w)
			&& hook(setup, "SetupDiGetDeviceInterfaceDetailA", &detail_a, &g_detail_a)
			&& hook(setup, "SetupDiDestroyDeviceInfoList", &destroy, &g_destroy) && MH_ApplyQueued() == MH_OK;
}

bool is_virtual_path(const wchar_t *path) {
	return g_wanted && path && !_wcsicmp(path, kPathW);
}

bool is_virtual_path(const char *path) {
	return g_wanted && path && !_stricmp(path, kPathA);
}

void virtual_report(void *data) {
	InputReport report = {};
	report.id = kInputReport;
	report.system_status = (uint8_t)g_status;
	memcpy(data, &report, sizeof report);
}

void virtual_write(const void *data, size_t bytes) {
	if (!looks_like_output(data, bytes)) return;
	const uint8_t command = ((const uint8_t *)data)[1];
	// The board reports that its timeout and sampling were set until its status is cleared.
	if (command == kSetTimeout || command == kSetSampling) g_status = 0x30;
	if (command == kClearStatus) g_status = 0;
	note_output(data, bytes);
}

BOOL virtual_control(DWORD code, void *in, DWORD in_bytes, void *out, DWORD out_bytes, DWORD *returned, OVERLAPPED *overlapped) {
	uint8_t report[kReportBytes];
	struct {
		ULONG descriptor_size;
		UCHAR polled, reserved;
		USHORT vendor, product, version;
	} ids = { 0, 0, 0, 0x0CA3, 0x0021, 0x0100 };
	const void *answer = nullptr;
	DWORD bytes = 0;
	switch (code) {
		case kGetProduct:
			answer = kProduct;
			bytes = sizeof kProduct;
			break;
		case kGetManufacturer:
			answer = kManufacturer;
			bytes = sizeof kManufacturer;
			break;
		case kGetCollectionInformation:
			answer = &ids;
			bytes = sizeof ids;
			break;
		case kGetInputReport:
			virtual_report(report);
			merge(report, sizeof report, kVirtual);
			answer = report;
			bytes = sizeof report;
			break;
		case kSetOutputReport:
			if (in && in_bytes) virtual_write(in, in_bytes);
			else virtual_write(out, out_bytes);
			break;
		default:
			SetLastError(ERROR_INVALID_FUNCTION);
			return FALSE;
	}
	if (bytes && (!out || out_bytes < bytes)) {
		SetLastError(ERROR_INSUFFICIENT_BUFFER);
		return FALSE;
	}
	if (bytes) memcpy(out, answer, bytes);
	if (returned) *returned = bytes;
	if (overlapped) {
		overlapped->Internal = 0;
		overlapped->InternalHigh = bytes;
		if (overlapped->hEvent) SetEvent(overlapped->hEvent);
	}
	return TRUE;
}

} // namespace xio
