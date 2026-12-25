// Less common ways to open, use and look up a COM port.
#include "test_support.h"

#include <io.h>

#include <cstdio>
#include <memory>
#include <vector>

#pragma comment(lib, "advapi32")

namespace {

struct ExCall {
	OVERLAPPED ov = {};
	volatile LONG calls = 0;
	DWORD error = ~0u, bytes = 0, thread = 0;
};

VOID CALLBACK ex_done(DWORD error, DWORD bytes, LPOVERLAPPED ov) {
	auto *c = CONTAINING_RECORD(ov, ExCall, ov);
	c->error = error;
	c->bytes = bytes;
	c->thread = GetCurrentThreadId();
	InterlockedIncrement(&c->calls);
}

VOID CALLBACK pool_done(PTP_CALLBACK_INSTANCE, PVOID context, PVOID ov, ULONG error, ULONG_PTR bytes, PTP_IO) {
	*(int *)context += 1;
	ex_done(error, (DWORD)bytes, (LPOVERLAPPED)ov);
}

bool wait_calls(ExCall &c, bool alertable) {
	for (int i = 0; i < 400 && !c.calls; ++i) SleepEx(5, alertable);
	return c.calls == 1;
}

void test_apc(const char *name) {
	Port p;
	check(p.open(name, true), "ex_open", "[%s]", name);
	char buf[32] = {};
	ExCall w, r;
	int marker = 0;
	r.ov.hEvent = (HANDLE)&marker; // free for the caller's own use with extended I/O
	p.timeouts(MAXDWORD, MAXDWORD, 2000);
	BOOL ok = ReadFileEx(p.h, buf, 10, &r.ov, ex_done);
	check(ok, "read_file_ex_starts", "error=%lu", GetLastError());
	check(WriteFileEx(p.h, "PING apc1\n", 10, &w.ov, ex_done) != 0, "write_file_ex", "");
	Sleep(200);
	check(w.calls == 0 && r.calls == 0, "ex_waits_for_alertable", "write=%ld read=%ld", w.calls, r.calls);
	bool both = wait_calls(w, true) && wait_calls(r, true);
	check(both && w.error == 0 && w.bytes == 10 && r.error == 0 && r.bytes >= 1 && buf[0] == 'P', "ex_routines_called",
			"write=%lu bytes, read=%lu bytes", w.bytes, r.bytes);
	check(r.thread == GetCurrentThreadId() && r.ov.hEvent == (HANDLE)&marker, "ex_routine_on_caller_thread", "");
	Sleep(50);
	PurgeComm(p.h, PURGE_RXCLEAR);
	p.timeouts(0, 0, 0);
	ExCall c;
	ReadFileEx(p.h, buf, 10, &c.ov, ex_done);
	CancelIoEx(p.h, &c.ov);
	check(wait_calls(c, true) && c.error == ERROR_OPERATION_ABORTED && c.bytes == 0, "ex_cancelled", "error=%lu", c.error);
	Port sync;
	CloseHandle(p.h);
	p.h = INVALID_HANDLE_VALUE;
	sync.open(name, false);
	check(!ReadFileEx(sync.h, buf, 1, &c.ov, ex_done) && GetLastError() == ERROR_INVALID_PARAMETER, "ex_needs_overlapped_handle", "");
}

void test_pool(const char *name) {
	char buf[32] = {};
	{
		Port p;
		p.open(name, true);
		p.timeouts(MAXDWORD, MAXDWORD, 2000);
		ExCall w, r, c;
		check(BindIoCompletionCallback(p.h, ex_done, 0) != 0, "bind_completion_callback", "");
		ReadFile(p.h, buf, 1, nullptr, &r.ov);
		WriteFile(p.h, "PING bind\n", 10, nullptr, &w.ov);
		bool both = wait_calls(w, false) && wait_calls(r, false);
		check(both && w.bytes == 10 && r.bytes == 1 && buf[0] == 'P' && r.thread != GetCurrentThreadId(), "bound_callbacks", "write=%lu read=%lu", w.bytes, r.bytes);
		Sleep(50);
		PurgeComm(p.h, PURGE_RXCLEAR);
		p.timeouts(0, 0, 0);
		ReadFile(p.h, buf, 1, nullptr, &c.ov);
		CancelIoEx(p.h, &c.ov);
		check(wait_calls(c, false) && c.error == 0xC0000120, "bound_callback_cancelled", "status=0x%lx", c.error);
	}
	Port p;
	p.open(name, true);
	p.timeouts(MAXDWORD, MAXDWORD, 2000);
	int delivered = 0;
	PTP_IO io = CreateThreadpoolIo(p.h, pool_done, &delivered, nullptr);
	check(io != nullptr, "create_threadpool_io", "error=%lu", GetLastError());
	if (!io) return;
	ExCall w, r;
	StartThreadpoolIo(io);
	ReadFile(p.h, buf, 1, nullptr, &r.ov);
	StartThreadpoolIo(io);
	WriteFile(p.h, "PING pool\n", 10, nullptr, &w.ov);
	bool both = wait_calls(w, false) && wait_calls(r, false);
	WaitForThreadpoolIoCallbacks(io, FALSE);
	check(both && delivered == 2 && r.error == 0 && r.bytes == 1 && w.bytes == 10, "threadpool_io_callbacks", "delivered=%d", delivered);
	CloseThreadpoolIo(io);
}

void test_paths(const char *name) {
	std::string n = name, num = n.substr(3);
	const std::string paths[] = { n, n + ":", "\\\\.\\" + n, "\\\\?\\" + n, "\\??\\" + n, "\\\\.\\GLOBALROOT\\??\\" + n,
		"\\\\.\\GLOBALROOT\\DosDevices\\" + n, "\\\\.\\GLOBALROOT\\Device\\XRCadeSerial" + num, "\\\\.\\com" + num };
	for (auto &path : paths) {
		HANDLE h = CreateFileA(path.c_str(), GENERIC_READ | GENERIC_WRITE, 0, nullptr, OPEN_EXISTING, 0, nullptr);
		DWORD err = GetLastError();
		DCB dcb = { sizeof(DCB) };
		check(h != INVALID_HANDLE_VALUE && GetCommState(h, &dcb), "open_path", "%s error=%lu", path.c_str(), err);
		CloseHandle(h);
	}
	std::wstring w = L"\\\\.\\" + std::wstring(n.begin(), n.end());
	HANDLE h = CreateFile2(w.c_str(), GENERIC_READ | GENERIC_WRITE, 0, OPEN_EXISTING, nullptr);
	DCB dcb = { sizeof(DCB) };
	check(h != INVALID_HANDLE_VALUE && GetCommState(h, &dcb), "open_create_file2", "");
	CloseHandle(h);
	auto open_comm = (decltype(&OpenCommPort))GetProcAddress(GetModuleHandleW(L"kernelbase.dll"), "OpenCommPort");
	if (open_comm) {
		h = open_comm(std::stoul(num), GENERIC_READ | GENERIC_WRITE, 0);
		check(h != INVALID_HANDLE_VALUE && GetCommState(h, &dcb), "open_comm_port", "");
		CloseHandle(h);
	}
	// C runtime streams end up in CreateFile/ReadFile/WriteFile as well.
	FILE *f = fopen(("\\\\.\\" + n).c_str(), "r+b");
	bool ok = f != nullptr;
	char line[32] = {};
	if (f) {
		setvbuf(f, nullptr, _IONBF, 0);
		COMMTIMEOUTS t = { 0, 0, 2000, 0, 0 };
		SetCommTimeouts((HANDLE)_get_osfhandle(_fileno(f)), &t);
		fputs("PING crt\n", f);
		fseek(f, 0, SEEK_CUR);
		ok = fgets(line, 10, f) && std::string(line) == "PONG crt\n";
		fclose(f);
	}
	check(ok, "c_runtime_stream", "'%.8s'", line);
	// Documented limit: a direct NtCreateFile is below the hook and reaches the real driver.
	struct UString { USHORT len, max; const wchar_t *s; } us;
	std::wstring nt = L"\\??\\" + std::wstring(n.begin(), n.end());
	us = { (USHORT)(nt.size() * 2), (USHORT)(nt.size() * 2), nt.c_str() };
	struct ObjAttr { ULONG len; HANDLE root; UString *name; ULONG attr; void *sd, *qos; } oa = { sizeof(ObjAttr), nullptr, &us, 0x40, nullptr, nullptr };
	ULONG_PTR iosb[2] = {};
	using NtCreateFileFn = LONG(NTAPI *)(HANDLE *, ACCESS_MASK, ObjAttr *, void *, void *, ULONG, ULONG, ULONG, ULONG, void *, ULONG);
	auto nt_create = (NtCreateFileFn)GetProcAddress(GetModuleHandleW(L"ntdll.dll"), "NtCreateFile");
	HANDLE nh = nullptr;
	LONG st = nt_create(&nh, GENERIC_READ | SYNCHRONIZE, &oa, iosb, nullptr, 0, 0, 1, 0x20, nullptr, 0);
	check(st == (LONG)0xC0000034, "limit_native_open_reaches_real_driver", "status=0x%lx (no such port)", st);
}

void test_handles(const char *name) {
	Port p;
	p.open(name, false);
	HANDLE copy = nullptr;
	check(DuplicateHandle(GetCurrentProcess(), p.h, GetCurrentProcess(), &copy, 0, FALSE, DUPLICATE_SAME_ACCESS) != 0, "duplicate_handle", "");
	CloseHandle(p.h);
	p.h = copy;
	check(p.ask("PING dup", "PONG dup"), "duplicate_works_after_close", "");
	HANDLE moved = nullptr;
	DuplicateHandle(GetCurrentProcess(), p.h, GetCurrentProcess(), &moved, 0, FALSE, DUPLICATE_SAME_ACCESS | DUPLICATE_CLOSE_SOURCE);
	p.h = moved;
	check(p.ask("PING moved", "PONG moved"), "duplicate_close_source", "");

	// EV_RXFLAG: the event character ends a message.
	DCB dcb = { sizeof(DCB) };
	GetCommState(p.h, &dcb);
	dcb.EvtChar = '\n';
	SetCommState(p.h, &dcb);
	SetCommMask(p.h, EV_RXFLAG);
	p.write_str("PING flag\n");
	DWORD events = 0;
	check(WaitCommEvent(p.h, &events, nullptr) && events == EV_RXFLAG, "event_character", "events=0x%lx", events);
	SetCommMask(p.h, 0);
	PurgeComm(p.h, PURGE_RXCLEAR);

	// CancelSynchronousIo ends a blocking read of another thread.
	p.timeouts(0, 0, 0);
	struct Blocked { HANDLE h; DWORD ok, error; } b = { p.h, 1, 0 };
	HANDLE t = CreateThread(nullptr, 0, [](void *arg) -> DWORD {
		auto *b = (Blocked *)arg;
		char c;
		DWORD n;
		b->ok = ReadFile(b->h, &c, 1, &n, nullptr);
		b->error = GetLastError();
		return 0;
	}, &b, 0, nullptr);
	Sleep(150);
	BOOL cancelled = CancelSynchronousIo(t);
	bool ended = WaitForSingleObject(t, 2000) == WAIT_OBJECT_0;
	check(cancelled && ended && !b.ok && b.error == ERROR_OPERATION_ABORTED, "cancel_synchronous_io", "error=%lu", b.error);
	CloseHandle(t);
}

bool registry_lists(HKEY root, const wchar_t *path, const std::wstring &com, bool ansi, HKEY *out = nullptr) {
	HKEY k = nullptr;
	std::string narrow_path;
	for (const wchar_t *c = path; *c; ++c) narrow_path += (char)*c;
	LSTATUS st = ansi ? RegOpenKeyExA(root, narrow_path.c_str(), 0, KEY_READ, &k) : RegOpenKeyExW(root, path, 0, KEY_READ, &k);
	if (st != ERROR_SUCCESS) return false;
	bool found = false;
	int times = 0;
	wchar_t name[256], data[256];
	for (DWORD i = 0;; ++i) {
		DWORD n = 256, bytes = sizeof(data), type = 0;
		if (RegEnumValueW(k, i, name, &n, nullptr, &type, (BYTE *)data, &bytes) != ERROR_SUCCESS) break;
		if (type == REG_SZ && com == data) ++times;
	}
	found = times == 1;
	RegCloseKey(k);
	return found;
}

} // namespace

int run_extended(const char *name) {
	test_apc(name);
	test_pool(name);
	test_paths(name);
	test_handles(name);
	return g_failures;
}

// The ports in argv[2..] are claimed and must show up in every covered port list.
int run_enumerate(int argc, char **argv) {
	std::vector<ULONG> numbers(512);
	auto get_ports = (decltype(&GetCommPorts))GetProcAddress(GetModuleHandleW(L"kernelbase.dll"), "GetCommPorts");
	ULONG found = 0;
	if (get_ports) check(get_ports(numbers.data(), 512, &found) == ERROR_SUCCESS, "get_comm_ports", "found=%lu", found);
	std::vector<wchar_t> all(1 << 20);
	DWORD all_n = QueryDosDeviceW(nullptr, all.data(), (DWORD)all.size());
	check(all_n > 0, "query_dos_device_all", "%lu characters", all_n);
	for (int i = 2; i < argc; ++i) {
		std::string a = argv[i];
		std::wstring com(a.begin(), a.end());
		HKEY hardware = nullptr;
		RegOpenKeyExW(HKEY_LOCAL_MACHINE, L"HARDWARE", 0, KEY_READ, &hardware);
		check(registry_lists(HKEY_LOCAL_MACHINE, L"HARDWARE\\DEVICEMAP\\SERIALCOMM", com, false), "registry_list", "%s", argv[i]);
		check(registry_lists(HKEY_LOCAL_MACHINE, L"Hardware\\DeviceMap\\SerialComm", com, true), "registry_list_ansi", "%s", argv[i]);
		check(registry_lists(hardware, L"DEVICEMAP\\SERIALCOMM", com, false), "registry_list_relative", "%s", argv[i]);
		RegCloseKey(hardware);
		wchar_t target[128] = {};
		char target_a[128] = {};
		check(QueryDosDeviceW(com.c_str(), target, 128) > 0 && QueryDosDeviceA(a.c_str(), target_a, 128) > 0 && target_a[0] == '\\',
				"query_dos_device", "%s -> %ls", argv[i], target);
		check(QueryDosDeviceW(com.c_str(), target, 4) == 0 && GetLastError() == ERROR_INSUFFICIENT_BUFFER, "query_dos_device_small_buffer", "%s", argv[i]);
		int times = 0;
		for (const wchar_t *p = all.data(); *p; p += wcslen(p) + 1) times += com == p;
		check(times == 1, "query_dos_device_all_lists", "%s x%d", argv[i], times);
		times = 0;
		for (ULONG k = 0; k < found; ++k) times += numbers[k] == std::stoul(a.substr(3));
		if (get_ports) check(times == 1, "get_comm_ports_lists", "%s x%d", argv[i], times);
	}
	check(QueryDosDeviceW(L"COM251", all.data(), 100) == 0, "unclaimed_port_not_listed", "");
	return g_failures;
}

// Every port number, all open at the same time.
int run_many() {
	std::vector<std::unique_ptr<Port>> ports;
	int opened = 0, answered = 0;
	for (int n = 1; n <= 255; ++n) {
		ports.push_back(std::make_unique<Port>());
		opened += ports.back()->open(("COM" + std::to_string(n)).c_str(), n % 2 == 0);
	}
	check(opened == 255, "open_all_255_ports", "opened=%d", opened);
	for (int n = 1; n <= 255; ++n) {
		std::string id = std::to_string(n);
		answered += ports[n - 1]->ask("PING port " + id, "PONG port " + id);
	}
	check(answered == 255, "ping_all_255_ports", "answered=%d", answered);
	return g_failures;
}
