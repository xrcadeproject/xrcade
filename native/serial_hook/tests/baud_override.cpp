// Experimental baud override: pacing of served ports, and real ports through a fake serial driver.
#include "test_support.h"

#include <winioctl.h>
#pragma warning(push)
#pragma warning(disable : 4005) // ntddser.h repeats some winioctl.h serial defines
#include <ntddser.h>
#pragma warning(pop)

#include <MinHook.h>

#include <cmath>
#include <cstdio>
#include <vector>

namespace {

void set_line(HANDLE h, DWORD baud, int bits_x2 = 20) {
	DCB dcb = { sizeof(DCB) };
	GetCommState(h, &dcb);
	dcb.BaudRate = baud;
	dcb.ByteSize = 8;
	dcb.Parity = bits_x2 >= 22 ? EVENPARITY : NOPARITY;
	dcb.StopBits = bits_x2 == 24 ? TWOSTOPBITS : ONESTOPBIT;
	check(SetCommState(h, &dcb) != 0, "set_comm_state", "baud=%lu", baud);
}

DWORD dcb_baud(HANDLE h) {
	DCB dcb = { sizeof(DCB) };
	return GetCommState(h, &dcb) ? dcb.BaudRate : 0;
}

DWORD ioctl_baud(HANDLE h) {
	DWORD baud = 0, n = 0;
	return DeviceIoControl(h, IOCTL_SERIAL_GET_BAUD_RATE, nullptr, 0, &baud, sizeof(baud), &n, nullptr) ? baud : 0;
}

void check_readback(HANDLE h, DWORD want) {
	COMMCONFIG cc = { sizeof(COMMCONFIG) };
	DWORD size = sizeof(cc);
	GetCommConfig(h, &cc, &size);
	check(dcb_baud(h) == want && ioctl_baud(h) == want && cc.dcb.BaudRate == want, "game_reads_its_own_rate",
			"GetCommState=%lu IOCTL=%lu GetCommConfig=%lu want=%lu", dcb_baud(h), ioctl_baud(h), cc.dcb.BaudRate, want);
}

struct Burst {
	bool intact;
	double span_ms; // first to last delivery
	DWORD first; // bytes in the first delivery
	double total_ms; // request to last delivery
};

// Requests n bytes and takes them as they come.
Burst burst(Port &p, int n) {
	p.timeouts(MAXDWORD, MAXDWORD, 3000);
	std::vector<unsigned char> buf(65536);
	Burst b = { true, 0, 0, 0 };
	double t0 = now_precise_ms(), first = 0, last = 0;
	p.write_str("BURST " + std::to_string(n) + "\n");
	int got = 0;
	while (got < n) {
		DWORD k = p.read(buf.data(), (DWORD)buf.size());
		if (k == 0 || k == (DWORD)-1) break;
		last = now_precise_ms();
		if (!got) {
			first = last;
			b.first = k;
		}
		for (DWORD i = 0; i < k; ++i) b.intact &= buf[i] == (unsigned char)(got + i);
		got += k;
	}
	b.intact &= got == n;
	b.span_ms = last - first;
	b.total_ms = last - t0;
	return b;
}

std::string sink_message(int n) {
	std::string s = "SINK " + std::to_string(n) + "\n";
	for (int i = 0; i < n; ++i) s += (char)(unsigned char)i;
	return s;
}

void check_rate(const char *name, double ms, double want) {
	// 2 % and 4 ms for the granularity of a single delivery.
	check(std::fabs(ms - want) <= want * 0.02 + 4, name, "%.1f ms, want %.1f ms (%+.2f %%)", ms, want, (ms / want - 1) * 100);
}

} // namespace

int run_pace(const char *name, int baud, int bits_x2, int bytes) {
	Port p;
	check(p.open(name, true), "open", "%s", name);
	set_line(p.h, 9600, bits_x2);
	check_readback(p.h, 9600);
	double byte_ms = bits_x2 / 2.0 * 1000 / baud;
	Burst b = burst(p, bytes);
	check(b.intact, "paced_receive_intact", "%d bytes at %d", bytes, baud);
	check_rate("paced_receive_rate", b.span_ms, (bytes - (double)b.first) * byte_ms);

	std::string msg = sink_message(bytes);
	double t0 = now_precise_ms();
	bool ok = p.write_str(msg);
	double call_ms = now_precise_ms() - t0;
	DWORD errors;
	COMSTAT st = {};
	ClearCommError(p.h, &errors, &st);
	if (bytes < 60000) check(ok && call_ms < 30 && st.cbOutQue > 0, "paced_write_returns_at_once", "%.1f ms, %lu bytes queued", call_ms, st.cbOutQue);
	else check(ok, "paced_write_beyond_queue", "%.1f ms", call_ms);
	FlushFileBuffers(p.h);
	check_rate("paced_flush_waits", now_precise_ms() - t0, msg.size() * byte_ms);
	std::string reply = p.read_line(3000);
	double ms = 0;
	int first = 0, intact = 0;
	sscanf(reply.c_str(), "SUNK %lf %d %d", &ms, &first, &intact);
	check(intact == 1, "paced_send_intact", "%s", reply.c_str());
	check_rate("paced_send_rate", ms, (bytes - (double)first) * byte_ms);
	check_readback(p.h, 9600);
	return g_failures;
}

int run_pace_live(const char *name) {
	Port p;
	check(p.open(name, true), "open", "%s", name);
	set_line(p.h, 115200);
	Burst b = burst(p, 60000);
	check(b.intact && b.total_ms < 1500, "off_is_unpaced", "60000 bytes in %.0f ms", b.total_ms);
	check(p.ask("BAUD 9600 0", "BAUDOK"), "switch_on_live", "");
	b = burst(p, 480);
	check(b.intact, "on_intact", "");
	check_rate("on_rate", b.span_ms, (480 - (double)b.first) / 0.96);
	check(p.write_str("BAUD 0 300\n") && p.read_line(3000) == "BAUDOK", "switch_off_scheduled", "");
	b = burst(p, 6000);
	check(b.intact && b.total_ms > 150 && b.total_ms < 1500, "switch_off_mid_transfer", "6000 bytes in %.0f ms (6250 ms if still paced)", b.total_ms);
	check(p.write_str("BAUD 9600 0\n") && p.read_line(3000) == "BAUDOK", "switch_on_again", "");
	check(p.write_str("BAUD 38400 250\n") && p.read_line(3000) == "BAUDOK", "faster_scheduled", "");
	b = burst(p, 960);
	check(b.intact && b.total_ms > 350 && b.total_ms < 650, "change_rate_mid_transfer", "%.0f ms (1000 at 9600, 250 at 38400)", b.total_ms);
	check(p.write_str("BAUD 10 0\n") && p.read_line(3000) == "BAUDOK", "out_of_range_rate", "");
	b = burst(p, 60000);
	check(b.intact && b.total_ms < 1500, "out_of_range_is_unpaced", "60000 bytes in %.0f ms", b.total_ms);
	check_readback(p.h, 115200);
	return g_failures;
}

int run_unpaced(const char *name) {
	Port p;
	check(p.open(name, true), "open", "%s", name);
	set_line(p.h, 9600);
	Burst b = burst(p, 60000);
	check(b.intact && b.total_ms < 1500, "default_is_unpaced", "60000 bytes in %.0f ms at a nominal 9600 baud", b.total_ms);
	double t0 = now_precise_ms();
	bool ok = p.write_str(sink_message(60000));
	COMSTAT st = {};
	DWORD errors;
	ClearCommError(p.h, &errors, &st);
	std::string reply = p.read_line(3000);
	double ms = now_precise_ms() - t0;
	check(ok && st.cbOutQue == 0 && reply.size() > 2 && reply.back() == '1' && ms < 1500, "default_send_unpaced", "%.0f ms, %s", ms, reply.c_str());
	check_readback(p.h, 9600);
	return g_failures;
}

// Closing the port with bytes still on the line must not lose them; the harness checks.
int run_pace_tail(const char *name) {
	Port p;
	check(p.open(name, false), "open", "%s", name);
	set_line(p.h, 9600);
	check(p.write_str(sink_message(2000)), "write_before_close", "");
	double t0 = now_precise_ms();
	CloseHandle(p.h);
	p.h = INVALID_HANDLE_VALUE;
	check(now_precise_ms() - t0 < 500, "close_does_not_wait", "%.0f ms", now_precise_ms() - t0);
	Sleep(300);
	return g_failures;
}

// ---- fake serial driver ------------------------------------------------------------------------
// There may be no COM port on the test PC. install_fake_driver() hooks the Win32 functions of this
// process *before* XRCade's hook arrives, so the hook's "original" functions lead here. The hook DLL
// itself is the unmodified release build.

namespace {

struct FakeDriver {
	const wchar_t *path;
	HANDLE h; // the open handle
	DCB dcb;
	std::vector<DWORD> rates; // every rate the driver was given, in order
};
constexpr DWORD kFakeMaxBaud = 3000000;
FakeDriver g_fakes[2] = { { L"\\\\.\\COM77", nullptr, {} }, { L"\\\\.\\COM78", nullptr, {} } };
decltype(&CreateFileW) o_CreateFileW;
decltype(&GetCommState) o_GetCommState;
decltype(&SetCommState) o_SetCommState;
decltype(&GetCommConfig) o_GetCommConfig;
decltype(&SetCommConfig) o_SetCommConfig;
decltype(&DeviceIoControl) o_DeviceIoControl;

FakeDriver *fake_of(HANDLE h) {
	for (auto &f : g_fakes)
		if (f.h && f.h == h) return &f;
	return nullptr;
}

BOOL fake_set(FakeDriver &f, DWORD baud) {
	f.rates.push_back(baud);
	if (baud > kFakeMaxBaud) {
		SetLastError(ERROR_INVALID_PARAMETER);
		return FALSE;
	}
	f.dcb.BaudRate = baud;
	return TRUE;
}

HANDLE WINAPI fake_CreateFileW(LPCWSTR name, DWORD a, DWORD s, LPSECURITY_ATTRIBUTES sa, DWORD d, DWORD fl, HANDLE t) {
	for (auto &f : g_fakes) {
		if (!name || _wcsicmp(name, f.path) != 0) continue;
		if (!f.dcb.BaudRate) f.dcb.BaudRate = 9600;
		HANDLE h = CreateEventW(nullptr, TRUE, FALSE, nullptr);
		for (auto &other : g_fakes)
			if (other.h == h) other.h = nullptr; // closed, the handle value is in use again
		return f.h = h;
	}
	return o_CreateFileW(name, a, s, sa, d, fl, t);
}
BOOL WINAPI fake_GetCommState(HANDLE h, LPDCB dcb) {
	auto *f = fake_of(h);
	if (!f) return o_GetCommState(h, dcb);
	*dcb = f->dcb;
	return TRUE;
}
BOOL WINAPI fake_SetCommState(HANDLE h, LPDCB dcb) {
	auto *f = fake_of(h);
	return f ? fake_set(*f, dcb->BaudRate) : o_SetCommState(h, dcb);
}
BOOL WINAPI fake_GetCommConfig(HANDLE h, LPCOMMCONFIG cc, LPDWORD size) {
	auto *f = fake_of(h);
	if (!f) return o_GetCommConfig(h, cc, size);
	cc->dcb = f->dcb;
	return TRUE;
}
BOOL WINAPI fake_SetCommConfig(HANDLE h, LPCOMMCONFIG cc, DWORD size) {
	auto *f = fake_of(h);
	return f ? fake_set(*f, cc->dcb.BaudRate) : o_SetCommConfig(h, cc, size);
}
BOOL WINAPI fake_DeviceIoControl(HANDLE h, DWORD code, LPVOID in, DWORD in_n, LPVOID out, DWORD out_n, LPDWORD ret, LPOVERLAPPED ov) {
	auto *f = fake_of(h);
	if (!f) return o_DeviceIoControl(h, code, in, in_n, out, out_n, ret, ov);
	BOOL ok = TRUE;
	DWORD n = 0;
	if (code == IOCTL_SERIAL_SET_BAUD_RATE) {
		ok = fake_set(*f, *(DWORD *)in);
	} else if (code == IOCTL_SERIAL_GET_BAUD_RATE && !ov) {
		*(DWORD *)out = f->dcb.BaudRate;
		n = 4;
	}
	if (!ov) {
		if (ret) *ret = n;
		return ok;
	}
	// Overlapped: finish a little later, like a busy driver.
	struct Later { OVERLAPPED *ov; DWORD *out; DWORD value; };
	auto *l = new Later{ ov, code == IOCTL_SERIAL_GET_BAUD_RATE ? (DWORD *)out : nullptr, f->dcb.BaudRate };
	ov->Internal = 0x103;
	ResetEvent(ov->hEvent);
	CloseHandle(CreateThread(nullptr, 0, [](void *arg) -> DWORD {
		auto *l = (Later *)arg;
		Sleep(30);
		if (l->out) *l->out = l->value;
		l->ov->InternalHigh = l->out ? 4 : 0;
		MemoryBarrier();
		l->ov->Internal = 0;
		SetEvent(l->ov->hEvent);
		delete l;
		return 0;
	}, l, 0, nullptr));
	SetLastError(ERROR_IO_PENDING);
	return FALSE;
}

bool overlapped_ioctl(HANDLE h, DWORD code, DWORD *value) {
	OVERLAPPED ov = {};
	ov.hEvent = CreateEventW(nullptr, FALSE, FALSE, nullptr); // auto-reset: the hook must not consume it
	bool in = code == IOCTL_SERIAL_SET_BAUD_RATE;
	BOOL r = DeviceIoControl(h, code, in ? value : nullptr, in ? 4 : 0, in ? nullptr : value, in ? 0 : 4, nullptr, &ov);
	bool pending = !r && GetLastError() == ERROR_IO_PENDING;
	bool done = WaitForSingleObject(ov.hEvent, 2000) == WAIT_OBJECT_0;
	CloseHandle(ov.hEvent);
	return pending && done && ov.Internal == 0;
}

BOOL set_state(HANDLE h, DWORD baud) {
	DCB dcb = { sizeof(DCB) };
	dcb.BaudRate = baud;
	return SetCommState(h, &dcb);
}

HANDLE open_real(const char *name) {
	std::string n = name;
	return CreateFileW((L"\\\\.\\" + std::wstring(n.begin(), n.end())).c_str(), GENERIC_READ | GENERIC_WRITE, 0, nullptr, OPEN_EXISTING, 0, nullptr);
}

} // namespace

void install_fake_driver() {
	MH_Initialize();
	int ok = 0;
#define FAKE(name) ok += MH_CreateHook((void *)GetProcAddress(GetModuleHandleW(L"kernelbase.dll"), #name), (void *)&fake_##name, (void **)&o_##name) == MH_OK
	FAKE(CreateFileW);
	FAKE(GetCommState);
	FAKE(SetCommState);
	FAKE(GetCommConfig);
	FAKE(SetCommConfig);
	FAKE(DeviceIoControl);
#undef FAKE
	check(ok == 6 && MH_EnableHook(MH_ALL_HOOKS) == MH_OK, "fake_driver_installed", "%d functions", ok);
	printf("FAKE READY\n");
	fflush(stdout);
}

// real: configured with 250000 by the harness. plain: not configured. control: served port that
// takes "REALBAUD <n>" commands.
int run_real(const char *real, const char *plain, const char *control) {
	FakeDriver &d = g_fakes[0], &u = g_fakes[1];
	Port c;
	check(c.open(control, false), "control_port", "%s", control);
	BOOL r;
	HANDLE h = open_real(real);
	check(h == d.h, "real_port_opened", "%s", real);
	check(dcb_baud(h) == 9600 && d.rates.empty(), "open_changes_nothing", "driver=%lu", d.dcb.BaudRate);
	r = set_state(h, 115200);
	check(r && d.dcb.BaudRate == 250000, "override_reaches_driver", "driver=%lu", d.dcb.BaudRate);
	check_readback(h, 115200);
	DWORD v = 57600, n = 0;
	check(DeviceIoControl(h, IOCTL_SERIAL_SET_BAUD_RATE, &v, 4, nullptr, 0, &n, nullptr) && d.dcb.BaudRate == 250000, "override_after_ioctl", "driver=%lu", d.dcb.BaudRate);
	check_readback(h, 57600);
	COMMCONFIG cc = { sizeof(COMMCONFIG) };
	cc.dcb.BaudRate = 38400;
	check(SetCommConfig(h, &cc, sizeof(cc)) && d.dcb.BaudRate == 250000, "override_after_comm_config", "driver=%lu", d.dcb.BaudRate);
	check_readback(h, 38400);
	v = 19200;
	check(overlapped_ioctl(h, IOCTL_SERIAL_SET_BAUD_RATE, &v) && d.dcb.BaudRate == 250000, "override_after_overlapped_ioctl", "driver=%lu", d.dcb.BaudRate);
	v = 0;
	check(overlapped_ioctl(h, IOCTL_SERIAL_GET_BAUD_RATE, &v) && v == 19200, "overlapped_readback", "%lu", v);

	HANDLE copy = nullptr;
	DuplicateHandle(GetCurrentProcess(), h, GetCurrentProcess(), &copy, 0, FALSE, DUPLICATE_SAME_ACCESS);
	d.h = copy; // the fake knows one handle at a time
	check(dcb_baud(copy) == 19200, "duplicate_reads_game_rate", "%lu", dcb_baud(copy));
	CloseHandle(copy);
	d.h = h;

	// A rate the driver refuses from the game fails the same way as without an override.
	r = set_state(h, 9000000);
	DWORD err = GetLastError();
	check(!r && err == ERROR_INVALID_PARAMETER && dcb_baud(h) == 19200, "game_sees_its_own_rejection", "error=%lu", err);

	// Changing the override applies when the game sets its line next.
	check(c.ask("REALBAUD 500000", "BAUDOK") && d.dcb.BaudRate == 250000, "live_change_waits", "driver=%lu", d.dcb.BaudRate);
	r = set_state(h, 115200);
	check(r && d.dcb.BaudRate == 500000, "live_change_on_next_set", "driver=%lu", d.dcb.BaudRate);
	check_readback(h, 115200);
	c.ask("REALBAUD 5000000", "BAUDOK");
	SetLastError(1234);
	r = set_state(h, 115200);
	check(r && GetLastError() == 1234 && d.dcb.BaudRate == 115200, "rejected_override_falls_back", "driver=%lu", d.dcb.BaudRate);
	check_readback(h, 115200);

	c.ask("REALBAUD 250000", "BAUDOK");
	set_state(h, 57600);
	CloseHandle(h);
	h = open_real(real);
	check(d.dcb.BaudRate == 250000 && dcb_baud(h) == 57600, "reopened_port_hides_override", "driver=%lu game=%lu", d.dcb.BaudRate, dcb_baud(h));
	c.ask("REALBAUD 0", "BAUDOK");
	d.rates.clear();
	r = set_state(h, 115200);
	check(r && d.rates == std::vector<DWORD>{ 115200 }, "off_passes_through", "%zu driver calls", d.rates.size());
	check_readback(h, 115200);
	CloseHandle(h);

	h = open_real(plain);
	r = set_state(h, 115200);
	check(r && h == u.h && u.rates == std::vector<DWORD>{ 115200 } && dcb_baud(h) == 115200, "unconfigured_port_untouched",
			"%zu driver calls", u.rates.size());
	CloseHandle(h);
	return g_failures;
}
