// Opens COM ports the way games do and checks what comes back. Used by the serial hook test
// harness (native/serial_hook/tests/harness), which claims the ports, injects the hook into this
// process and answers on the other end of the pipe:
//   "PING <text>\n"   -> harness answers "PONG <text>\n"
//   "BURST <n>\n"     -> harness answers n bytes 0,1,2,...
//
//   serial_test_app suite COM3 [COM21 ...]   full API test per port, synchronous and overlapped
//   serial_test_app unclaimed COM250          the port must reach the real CreateFile
//   serial_test_app reconnect COM3            pings across an XRCade disconnect/reconnect
//   serial_test_app late COM5                 opens before the hook arrives, then again after
//   serial_test_app extended COM11            ReadFileEx, thread pool I/O, paths, handles
//   serial_test_app enumerate COM12 COM13     claimed ports appear in port lists
//   serial_test_app many                      ports 1-255 at once
//   serial_test_app pace COM30 19200 20 2000  baud override: rate, 2 x bits per byte, bytes
//   serial_test_app unpaced|live|tail COM33   no override / changed at runtime / closed while sending
//   serial_test_app real COM77 COM78 COM79    override on a real port (fake driver), untouched port,
//                                             control port
//   serial_test_app redirect before|after COM41 COM240
//                                             loader redirect answered by XRCade / left to the loader
//   serial_test_app settings copy|text|noclaim|redirect ...
//                                             required .ini settings override
//   serial_test_app ping COM9                 one PING/PONG
//   serial_test_app numbers en-US             the user's region this process sees
//   serial_test_app pause COM50               reads 36 byte frames (header, checksum, timeout) until a stop frame
//   serial_test_app pause-timeout COM51       one 600 ms read with no data, for a paused timeout check
// Before testing, the app waits (up to 15 s) until xrcade_serial_hook.dll is loaded, like a game
// that opens its ports a while after start-up. Exit code = number of failed checks.
#include "test_support.h"

#include <winioctl.h>
#pragma warning(push)
#pragma warning(disable : 4005) // ntddser.h repeats some winioctl.h serial defines
#include <ntddser.h>
#pragma warning(pop)

#include <cstdarg>
#include <cstdio>
#include <cstring>
#include <string>
#include <vector>

int g_failures = 0;

void check(bool ok, const char *name, const char *fmt, ...) {
	char detail[512] = {};
	va_list ap;
	va_start(ap, fmt);
	vsnprintf(detail, sizeof(detail), fmt, ap);
	va_end(ap);
	printf("%s %s %s\n", ok ? "PASS" : "FAIL", name, detail);
	fflush(stdout);
	if (!ok) ++g_failures;
}

ULONGLONG now_ms() { return GetTickCount64(); }

double now_precise_ms() {
	LARGE_INTEGER t, f;
	QueryPerformanceCounter(&t);
	QueryPerformanceFrequency(&f);
	return (double)t.QuadPart * 1000 / (double)f.QuadPart;
}

Port::~Port() {
	if (h != INVALID_HANDLE_VALUE) CloseHandle(h);
	if (ev) CloseHandle(ev);
}

bool Port::open(const char *name, bool ov) {
	overlapped = ov;
	std::string path = std::string("\\\\.\\") + name;
	h = CreateFileA(path.c_str(), GENERIC_READ | GENERIC_WRITE, 0, nullptr, OPEN_EXISTING,
			ov ? FILE_FLAG_OVERLAPPED : 0, nullptr);
	open_error = GetLastError();
	ev = CreateEventW(nullptr, TRUE, FALSE, nullptr);
	return h != INVALID_HANDLE_VALUE;
}

void Port::timeouts(DWORD interval, DWORD mult, DWORD constant) {
	COMMTIMEOUTS t = {};
	t.ReadIntervalTimeout = interval;
	t.ReadTotalTimeoutMultiplier = mult;
	t.ReadTotalTimeoutConstant = constant;
	SetCommTimeouts(h, &t);
}

// Mono's WinSerialStream style for overlapped handles: ReadFile + GetOverlappedResult(wait).
DWORD Port::read(void *buf, DWORD n) {
	DWORD got = 0;
	if (!overlapped) {
		if (!ReadFile(h, buf, n, &got, nullptr)) return (DWORD)-1;
		return got;
	}
	OVERLAPPED o = {};
	o.hEvent = ev;
	if (ReadFile(h, buf, n, &got, &o)) return got;
	if (GetLastError() != ERROR_IO_PENDING) return (DWORD)-1;
	if (!GetOverlappedResult(h, &o, &got, TRUE)) return (DWORD)-1;
	return got;
}

bool Port::write(const void *buf, DWORD n) {
	DWORD done = 0;
	if (!overlapped) return WriteFile(h, buf, n, &done, nullptr) && done == n;
	OVERLAPPED o = {};
	o.hEvent = ev;
	if (WriteFile(h, buf, n, &done, &o)) return done == n;
	if (GetLastError() != ERROR_IO_PENDING) return false;
	return GetOverlappedResult(h, &o, &done, TRUE) && done == n;
}

// Reads until '\n' or timeout_ms, with the "return as soon as anything arrived" timeouts.
std::string Port::read_line(DWORD timeout_ms) {
	timeouts(MAXDWORD, MAXDWORD, 100);
	std::string line;
	ULONGLONG end = now_ms() + timeout_ms;
	while (now_ms() < end) {
		char c[64];
		DWORD n = read(c, 1);
		if (n == (DWORD)-1) break;
		if (n == 1) {
			if (c[0] == '\n') return line;
			line += c[0];
		}
	}
	return line + "<timeout>";
}

bool wait_for_hook() {
	for (int i = 0; i < 300; ++i) {
		if (HMODULE m = GetModuleHandleW(L"xrcade_serial_hook.dll")) {
			auto ready = (int (*)())GetProcAddress(m, "xrcade_serial_hook_ready");
			if (ready && ready()) return true;
		}
		Sleep(50);
	}
	return false;
}

namespace {

void test_port(const char *name, bool ov) {
	char tag[64];
	snprintf(tag, sizeof(tag), "[%s %s]", name, ov ? "overlapped" : "sync");
	Port p;
	bool opened = p.open(name, ov);
	check(opened, "open", "%s error=%lu", tag, p.open_error);
	if (p.h == INVALID_HANDLE_VALUE) return;

	check(GetFileType(p.h) == FILE_TYPE_CHAR, "file_type", "%s", tag);

	// Second open of the same port fails like on a real driver.
	std::string path = std::string("\\\\.\\") + name;
	HANDLE again = CreateFileA(path.c_str(), GENERIC_READ | GENERIC_WRITE, 0, nullptr, OPEN_EXISTING, 0, nullptr);
	DWORD again_err = GetLastError();
	check(again == INVALID_HANDLE_VALUE && again_err == ERROR_ACCESS_DENIED, "second_open_denied", "%s error=%lu", tag, again_err);
	if (again != INVALID_HANDLE_VALUE) CloseHandle(again);

	check(SetupComm(p.h, 4096, 4096) != 0, "setup_comm", "%s", tag);
	DCB dcb = { sizeof(DCB) };
	check(GetCommState(p.h, &dcb) != 0, "get_comm_state", "%s", tag);
	dcb.BaudRate = 115200;
	dcb.ByteSize = 8;
	dcb.Parity = NOPARITY;
	dcb.StopBits = ONESTOPBIT;
	check(SetCommState(p.h, &dcb) != 0, "set_comm_state", "%s", tag);
	DCB back = { sizeof(DCB) };
	GetCommState(p.h, &back);
	check(back.BaudRate == 115200, "comm_state_roundtrip", "%s baud=%lu", tag, back.BaudRate);
	COMMPROP prop = {};
	check(GetCommProperties(p.h, &prop) && prop.dwProvSubType == PST_RS232, "get_comm_properties", "%s", tag);
	check(EscapeCommFunction(p.h, SETDTR) && EscapeCommFunction(p.h, SETRTS), "escape_comm_function", "%s", tag);
	DWORD modem = 0;
	BOOL modem_ok = GetCommModemStatus(p.h, &modem);
	check(modem_ok && (modem & MS_CTS_ON), "modem_status_connected", "%s status=0x%lx", tag, modem);
	check(PurgeComm(p.h, PURGE_RXCLEAR | PURGE_TXCLEAR | PURGE_RXABORT | PURGE_TXABORT) != 0, "purge", "%s", tag);

	// Immediate-return timeouts: nothing there, ReadFile returns at once with 0 bytes.
	p.timeouts(MAXDWORD, 0, 0);
	char buf[256];
	ULONGLONG t0 = now_ms();
	DWORD n = p.read(buf, sizeof(buf));
	ULONGLONG dt = now_ms() - t0;
	check(n == 0 && dt < 50, "read_immediate_empty", "%s n=%ld in %llu ms", tag, (long)n, dt);

	// Total timeout with no data: 0 bytes after about 300 ms.
	p.timeouts(0, 0, 300);
	t0 = now_ms();
	n = p.read(buf, 10);
	dt = now_ms() - t0;
	check(n == 0 && dt >= 280 && dt < 700, "read_total_timeout", "%s n=%ld in %llu ms (want ~300)", tag, (long)n, dt);

	// Round trip game -> XRCade -> game.
	std::string msg = std::string(name) + (ov ? " overlapped" : " sync");
	t0 = now_ms();
	check(p.write_str("PING " + msg + "\n"), "write", "%s", tag);
	std::string reply = p.read_line(2000);
	dt = now_ms() - t0;
	check(reply == "PONG " + msg, "ping_pong", "%s reply='%s' round trip %llu ms", tag, reply.c_str(), dt);

	// ClearCommError reports what XRCade sent before the game reads it.
	check(p.write_str("BURST 37\n"), "write_burst", "%s", tag);
	COMSTAT st = {};
	DWORD errors = 0;
	ULONGLONG end = now_ms() + 2000;
	while (now_ms() < end) {
		ClearCommError(p.h, &errors, &st);
		if (st.cbInQue >= 37) break;
		Sleep(5);
	}
	check(st.cbInQue == 37 && errors == 0, "clear_comm_error_in_queue", "%s cbInQue=%lu errors=%lu", tag, st.cbInQue, errors);
	p.timeouts(MAXDWORD, 0, 0);
	n = p.read(buf, sizeof(buf));
	bool pattern = n == 37;
	for (DWORD i = 0; pattern && i < n; ++i) pattern = (unsigned char)buf[i] == i;
	check(pattern, "read_burst_immediate", "%s n=%ld", tag, (long)n);

	// No timeouts at all: ReadFile waits until all requested bytes arrived.
	p.timeouts(0, 0, 0);
	p.write_str("BURST 5\n");
	t0 = now_ms();
	n = p.read(buf, 5);
	check(n == 5 && buf[4] == 4, "read_blocking_exact", "%s n=%ld in %llu ms", tag, (long)n, now_ms() - t0);

	// Interval timeout: ask for more than comes, get what came once the line goes quiet.
	p.timeouts(50, 0, 2000);
	p.write_str("BURST 7\n");
	t0 = now_ms();
	n = p.read(buf, 100);
	dt = now_ms() - t0;
	check(n == 7 && dt < 1000, "read_interval_timeout", "%s n=%ld in %llu ms", tag, (long)n, dt);

	// WaitCommEvent(EV_RXCHAR), synchronous or overlapped.
	DWORD mask = 0;
	check(SetCommMask(p.h, EV_RXCHAR) && GetCommMask(p.h, &mask) && mask == EV_RXCHAR, "set_comm_mask", "%s", tag);
	p.write_str("PING event\n");
	DWORD events = 0;
	bool waited;
	t0 = now_ms();
	if (ov) {
		OVERLAPPED o = {};
		o.hEvent = CreateEventW(nullptr, TRUE, FALSE, nullptr);
		DWORD dummy;
		if (WaitCommEvent(p.h, &events, &o)) {
			waited = true;
		} else {
			waited = GetLastError() == ERROR_IO_PENDING && WaitForSingleObject(o.hEvent, 2000) == WAIT_OBJECT_0 &&
					GetOverlappedResult(p.h, &o, &dummy, FALSE);
		}
		CloseHandle(o.hEvent);
	} else {
		waited = WaitCommEvent(p.h, &events, nullptr) != 0;
	}
	check(waited && (events & EV_RXCHAR), "wait_comm_event_rxchar", "%s events=0x%lx after %llu ms", tag, events, now_ms() - t0);
	reply = p.read_line(2000);
	check(reply == "PONG event", "read_after_event", "%s reply='%s'", tag, reply.c_str());
	SetCommMask(p.h, 0);

	if (ov) {
		// Cancel a read that would wait forever.
		p.timeouts(0, 0, 0);
		OVERLAPPED o = {};
		o.hEvent = CreateEventW(nullptr, TRUE, FALSE, nullptr);
		DWORD got = 0;
		BOOL r = ReadFile(p.h, buf, 10, &got, &o);
		DWORD err = GetLastError();
		check(!r && err == ERROR_IO_PENDING, "read_pending", "%s error=%lu", tag, err);
		check(HasOverlappedIoCompleted(&o) == FALSE, "read_still_pending", "%s", tag);
		check(CancelIoEx(p.h, &o) != 0, "cancel_io_ex", "%s", tag);
		BOOL res = GetOverlappedResult(p.h, &o, &got, TRUE);
		err = GetLastError();
		check(!res && err == ERROR_OPERATION_ABORTED, "cancelled_read_result", "%s error=%lu", tag, err);
		CloseHandle(o.hEvent);

		// Overlapped I/O with hEvent = NULL: completion signals the port handle itself.
		p.timeouts(MAXDWORD, MAXDWORD, 2000);
		p.write_str("PING handle\n");
		OVERLAPPED o2 = {};
		char line[32] = {};
		r = ReadFile(p.h, line, 12, &got, &o2);
		if (!r && GetLastError() == ERROR_IO_PENDING) r = GetOverlappedResult(p.h, &o2, &got, TRUE);
		check(r && got > 0 && line[0] == 'P', "overlapped_null_event", "%s got=%lu", tag, got);
		Sleep(100);
		PurgeComm(p.h, PURGE_RXCLEAR);

		// I/O completion port, like .NET's thread pool binding.
		HANDLE iocp = CreateIoCompletionPort(p.h, nullptr, 0x5EED, 0);
		check(iocp != nullptr, "iocp_bind", "%s", tag);
		p.write_str("PING iocp\n");
		Sleep(200);
		OVERLAPPED o3 = {};
		char tmp[64];
		ReadFile(p.h, tmp, sizeof(tmp), nullptr, &o3);
		DWORD bytes = 0;
		ULONG_PTR key = 0;
		OVERLAPPED *done = nullptr;
		// The write above completes through the port too; the read is the second packet.
		BOOL q = FALSE;
		int packets = 0;
		do {
			q = GetQueuedCompletionStatus(iocp, &bytes, &key, &done, 2000);
			++packets;
		} while (q && done != &o3 && packets < 4);
		check(q && key == 0x5EED && done == &o3 && bytes == 10 && packets == 2, "iocp_completion", "%s read bytes=%lu key=0x%llx packets=%d", tag, bytes, (unsigned long long)key, packets);
		if (iocp) CloseHandle(iocp);
	}

	BOOL closed = CloseHandle(p.h);
	p.h = INVALID_HANDLE_VALUE;
	check(closed != 0, "close", "%s", tag);
}

// Some callers (or loaders translating their comm API calls) talk to the port with
// DeviceIoControl only. Same checks as test_port, through the serial IOCTLs.
template <typename In>
bool ioctl_in(HANDLE h, DWORD code, const In &in) {
	DWORD n = 0;
	return DeviceIoControl(h, code, (void *)&in, sizeof(In), nullptr, 0, &n, nullptr) != 0;
}

template <typename Out>
bool ioctl_out(HANDLE h, DWORD code, Out &out) {
	DWORD n = 0;
	return DeviceIoControl(h, code, nullptr, 0, &out, sizeof(Out), &n, nullptr) && n == sizeof(Out);
}

void test_ioctls(const char *name, bool ov) {
	char tag[64];
	snprintf(tag, sizeof(tag), "[%s %s ioctl]", name, ov ? "overlapped" : "sync");
	Port p;
	bool opened = p.open(name, ov);
	check(opened, "open", "%s error=%lu", tag, p.open_error);
	if (!opened) return;
	HANDLE h = p.h;

	SERIAL_BAUD_RATE baud = { 115200 }, baud_back = {};
	bool baud_ok = ioctl_in(h, IOCTL_SERIAL_SET_BAUD_RATE, baud) && ioctl_out(h, IOCTL_SERIAL_GET_BAUD_RATE, baud_back);
	check(baud_ok &&
			baud_back.BaudRate == 115200, "ioctl_baud_rate", "%s %lu", tag, baud_back.BaudRate);
	SERIAL_LINE_CONTROL lc = { STOP_BIT_1, EVEN_PARITY, 7 }, lc_back = {};
	check(ioctl_in(h, IOCTL_SERIAL_SET_LINE_CONTROL, lc) && ioctl_out(h, IOCTL_SERIAL_GET_LINE_CONTROL, lc_back) &&
			lc_back.Parity == EVEN_PARITY && lc_back.WordLength == 7, "ioctl_line_control", "%s", tag);
	DCB dcb = { sizeof(DCB) };
	GetCommState(h, &dcb);
	check(dcb.BaudRate == 115200 && dcb.Parity == EVENPARITY && dcb.ByteSize == 7, "ioctl_state_matches_get_comm_state",
			"%s baud=%lu parity=%u bits=%u", tag, dcb.BaudRate, dcb.Parity, dcb.ByteSize);
	SERIAL_CHARS chars = { 0x1A, 0, 0, 0x0D, 0x11, 0x13 }, chars_back = {};
	check(ioctl_in(h, IOCTL_SERIAL_SET_CHARS, chars) && ioctl_out(h, IOCTL_SERIAL_GET_CHARS, chars_back) &&
			chars_back.EventChar == 0x0D && chars_back.XoffChar == 0x13, "ioctl_chars", "%s", tag);
	SERIAL_HANDFLOW hf = { SERIAL_DTR_CONTROL, SERIAL_RTS_CONTROL, 2048, 512 }, hf_back = {};
	check(ioctl_in(h, IOCTL_SERIAL_SET_HANDFLOW, hf) && ioctl_out(h, IOCTL_SERIAL_GET_HANDFLOW, hf_back) &&
			hf_back.XonLimit == 2048, "ioctl_handflow", "%s", tag);
	SERIAL_QUEUE_SIZE qs = { 4096, 4096 };
	check(ioctl_in(h, IOCTL_SERIAL_SET_QUEUE_SIZE, qs), "ioctl_queue_size", "%s", tag);
	ULONG purge = SERIAL_PURGE_RXCLEAR | SERIAL_PURGE_TXCLEAR;
	check(ioctl_in(h, IOCTL_SERIAL_PURGE, purge), "ioctl_purge", "%s", tag);
	check(DeviceIoControl(h, IOCTL_SERIAL_SET_DTR, nullptr, 0, nullptr, 0, nullptr, nullptr) &&
			DeviceIoControl(h, IOCTL_SERIAL_CLR_RTS, nullptr, 0, nullptr, 0, nullptr, nullptr) != 0, "ioctl_dtr_rts", "%s", tag);
	ULONG dtrrts = 0;
	bool dtrrts_ok = ioctl_out(h, IOCTL_SERIAL_GET_DTRRTS, dtrrts);
	check(dtrrts_ok && dtrrts == SERIAL_DTR_STATE, "ioctl_get_dtrrts", "%s 0x%lx", tag, dtrrts);
	ULONG modem = 0;
	bool modem_ok = ioctl_out(h, IOCTL_SERIAL_GET_MODEMSTATUS, modem);
	check(modem_ok && (modem & SERIAL_CTS_STATE), "ioctl_modem_status", "%s 0x%lx", tag, modem);
	COMMPROP prop = {};
	check(ioctl_out(h, IOCTL_SERIAL_GET_PROPERTIES, prop) && prop.dwProvSubType == PST_RS232, "ioctl_properties", "%s", tag);

	// Timeouts through the IOCTL drive ReadFile like SetCommTimeouts does.
	SERIAL_TIMEOUTS to = { MAXDWORD, 0, 0, 0, 0 }, to_back = {};
	check(ioctl_in(h, IOCTL_SERIAL_SET_TIMEOUTS, to) && ioctl_out(h, IOCTL_SERIAL_GET_TIMEOUTS, to_back) &&
			to_back.ReadIntervalTimeout == MAXDWORD, "ioctl_timeouts", "%s", tag);
	char buf[256];
	ULONGLONG t0 = now_ms();
	DWORD n = p.read(buf, sizeof(buf));
	check(n == 0 && now_ms() - t0 < 50, "ioctl_timeouts_drive_read", "%s n=%ld in %llu ms", tag, (long)n, now_ms() - t0);
	SERIAL_TIMEOUTS to300 = { 0, 0, 300, 0, 0 };
	ioctl_in(h, IOCTL_SERIAL_SET_TIMEOUTS, to300);
	t0 = now_ms();
	n = p.read(buf, 10);
	ULONGLONG dt = now_ms() - t0;
	check(n == 0 && dt >= 280 && dt < 700, "ioctl_total_timeout", "%s n=%ld in %llu ms", tag, (long)n, dt);

	// GET_COMMSTATUS sees what XRCade sent.
	ULONG clear = 0;
	ioctl_in(h, IOCTL_SERIAL_CLEAR_STATS, clear);
	p.write_str("BURST 23\n");
	SERIAL_STATUS st = {};
	ULONGLONG end = now_ms() + 2000;
	while (now_ms() < end) {
		ioctl_out(h, IOCTL_SERIAL_GET_COMMSTATUS, st);
		if (st.AmountInInQueue >= 23) break;
		Sleep(5);
	}
	check(st.AmountInInQueue == 23 && st.Errors == 0, "ioctl_commstatus_in_queue", "%s AmountInInQueue=%lu", tag, st.AmountInInQueue);
	SERIALPERF_STATS stats = {};
	check(ioctl_out(h, IOCTL_SERIAL_GET_STATS, stats) && stats.ReceivedCount == 23 && stats.TransmittedCount == 9,
			"ioctl_stats", "%s rx=%lu tx=%lu", tag, stats.ReceivedCount, stats.TransmittedCount);
	purge = SERIAL_PURGE_RXCLEAR;
	ioctl_in(h, IOCTL_SERIAL_PURGE, purge);
	ioctl_out(h, IOCTL_SERIAL_GET_COMMSTATUS, st);
	check(st.AmountInInQueue == 0, "ioctl_purge_clears", "%s AmountInInQueue=%lu", tag, st.AmountInInQueue);

	// WAIT_ON_MASK, the IOCTL behind WaitCommEvent.
	ULONG mask = SERIAL_EV_RXCHAR, mask_back = 0;
	check(ioctl_in(h, IOCTL_SERIAL_SET_WAIT_MASK, mask) && ioctl_out(h, IOCTL_SERIAL_GET_WAIT_MASK, mask_back) &&
			mask_back == SERIAL_EV_RXCHAR, "ioctl_wait_mask", "%s", tag);
	ULONG events = 0;
	DWORD got = 0;
	bool waited;
	if (ov) {
		OVERLAPPED o = {};
		o.hEvent = CreateEventW(nullptr, TRUE, FALSE, nullptr);
		BOOL r = DeviceIoControl(h, IOCTL_SERIAL_WAIT_ON_MASK, nullptr, 0, &events, sizeof(events), &got, &o);
		DWORD err = GetLastError();
		check(!r && err == ERROR_IO_PENDING, "ioctl_wait_on_mask_pending", "%s error=%lu", tag, err);
		p.write_str("PING mask\n");
		waited = WaitForSingleObject(o.hEvent, 2000) == WAIT_OBJECT_0 && GetOverlappedResult(h, &o, &got, FALSE);
		CloseHandle(o.hEvent);
	} else {
		p.write_str("PING mask\n");
		Sleep(100);
		waited = DeviceIoControl(h, IOCTL_SERIAL_WAIT_ON_MASK, nullptr, 0, &events, sizeof(events), &got, nullptr) != 0;
	}
	check(waited && (events & SERIAL_EV_RXCHAR) && got == sizeof(ULONG), "ioctl_wait_on_mask", "%s events=0x%lx bytes=%lu", tag, events, got);
	std::string reply = p.read_line(2000);
	check(reply == "PONG mask", "ioctl_read_after_mask", "%s reply='%s'", tag, reply.c_str());

	check(!DeviceIoControl(h, CTL_CODE(FILE_DEVICE_SERIAL_PORT, 200, METHOD_BUFFERED, FILE_ANY_ACCESS), nullptr, 0,
			nullptr, 0, &got, nullptr) && GetLastError() == ERROR_INVALID_FUNCTION, "ioctl_unknown_rejected", "%s", tag);
}
void test_reopen(const char *name);

int run_suite(int argc, char **argv) {
	for (int i = 2; i < argc; ++i) {
		test_port(argv[i], false);
		test_port(argv[i], true);
		test_ioctls(argv[i], false);
		test_ioctls(argv[i], true);
		test_reopen(argv[i]);
	}
	return g_failures;
}

int run_unclaimed(const char *name) {
	std::string path = std::string("\\\\.\\") + name;
	HANDLE h = CreateFileA(path.c_str(), GENERIC_READ | GENERIC_WRITE, 0, nullptr, OPEN_EXISTING, 0, nullptr);
	DWORD err = GetLastError();
	check(h == INVALID_HANDLE_VALUE && err == ERROR_FILE_NOT_FOUND, "unclaimed_goes_to_real_port",
			"[%s] error=%lu (want %d: no such port)", name, err, ERROR_FILE_NOT_FOUND);
	if (h != INVALID_HANDLE_VALUE) CloseHandle(h);
	return g_failures;
}

int run_reconnect(const char *name) {
	Port p;
	bool opened = p.open(name, false);
	check(opened, "open", "[%s reconnect] error=%lu", name, p.open_error);
	if (p.h == INVALID_HANDLE_VALUE) return g_failures;
	int phase = 0; // 0: replies before the drop, 1: silence while XRCade is gone, 2: replies again
	int before = 0, silent = 0, after = 0, write_failures = 0;
	ULONGLONG end = now_ms() + 15000;
	for (int seq = 0; now_ms() < end && phase < 3; ++seq) {
		char msg[64];
		snprintf(msg, sizeof(msg), "RPING %d\n", seq);
		if (!p.write(msg, (DWORD)strlen(msg))) ++write_failures;
		std::string reply = p.read_line(300);
		bool got = reply.rfind("PONG", 0) == 0;
		if (phase == 0 && got) ++before;
		if (phase == 0 && !got && before > 0) phase = 1;
		if (phase == 1 && !got) ++silent;
		if (phase == 1 && got) phase = 2;
		if (phase == 2 && got && ++after >= 3) phase = 3;
	}
	check(before >= 3 && silent >= 2 && after >= 3 && write_failures == 0, "reconnect",
			"[%s] replies before=%d, silent pings=%d, replies after=%d, failed writes=%d", name, before, silent, after, write_failures);
	return g_failures;
}

// Closes and reopens the port as fast as possible; the first bytes after each open must arrive.
void test_reopen(const char *name) {
	int answered = 0;
	for (int i = 0; i < 40; ++i) {
		{
			Port idle;
			idle.open(name, false);
		}
		Port p;
		std::string id = std::to_string(i);
		if (p.open(name, i % 2 == 0)) answered += p.ask("PING " + id, "PONG " + id);
	}
	check(answered == 40, "rapid_reopen", "[%s] %d of 40 answered", name, answered);
}

int run_ping(const char *name) {
	Port p;
	bool opened = p.open(name, true);
	check(opened, "open", "[%s] error=%lu", name, p.open_error);
	if (!opened) return g_failures;
	p.write_str("PING hello\n");
	std::string reply = p.read_line(2000);
	check(reply == "PONG hello", "ping_pong", "[%s] reply='%s'", name, reply.c_str());
	return g_failures;
}

// The game opened its port before XRCade loaded the hook (XRCade started after the game): that
// open goes to the real driver; a later open of the same port is served by XRCade.
int run_late(const char *name) {
	std::string path = std::string("\\\\.\\") + name;
	HANDLE h = CreateFileA(path.c_str(), GENERIC_READ | GENERIC_WRITE, 0, nullptr, OPEN_EXISTING, 0, nullptr);
	DWORD err = GetLastError();
	check(h == INVALID_HANDLE_VALUE && err == ERROR_FILE_NOT_FOUND, "open_before_hook_is_real", "[%s] error=%lu", name, err);
	if (h != INVALID_HANDLE_VALUE) CloseHandle(h);
	ULONGLONG t0 = now_ms();
	bool hooked = wait_for_hook();
	check(hooked, "hook_loaded_late", "after %llu ms", now_ms() - t0);
	Port p;
	bool opened = p.open(name, false);
	check(opened, "open_after_hook", "[%s] error=%lu", name, p.open_error);
	if (!opened) return g_failures;
	p.write_str("PING late\n");
	std::string reply = p.read_line(2000);
	check(reply == "PONG late", "ping_after_late_hook", "[%s] reply='%s'", name, reply.c_str());
	return g_failures;
}

} // namespace

static void run_numbers(const char *expected) {
	wchar_t name[LOCALE_NAME_MAX_LENGTH] = {}, by_id[8] = {}, by_name[8] = {}, wanted[8] = {};
	std::wstring region(expected, expected + strlen(expected));
	int n = GetUserDefaultLocaleName(name, LOCALE_NAME_MAX_LENGTH);
	check(region == name && n == (int)region.size() + 1, "region_name", "%ls", name);
	check(LocaleNameToLCID(region.c_str(), 0) == GetUserDefaultLCID(), "region_id", "%lx", GetUserDefaultLCID());
	GetLocaleInfoEx(region.c_str(), LOCALE_SDECIMAL, wanted, 8);
	GetLocaleInfoW(LOCALE_USER_DEFAULT, LOCALE_SDECIMAL, by_id, 8);
	GetLocaleInfoEx(LOCALE_NAME_USER_DEFAULT, LOCALE_SDECIMAL, by_name, 8);
	check(!wcscmp(wanted, by_id) && !wcscmp(wanted, by_name), "decimal_separator", "'%ls' '%ls'", by_id, by_name);
	GetLocaleInfoEx(L"de-DE", LOCALE_SDECIMAL, by_name, 8);
	check(!wcscmp(by_name, L","), "other_regions_unchanged", "de-DE '%ls'", by_name);
}

int main(int argc, char **argv) {
	std::string cmd = argc > 1 ? argv[1] : "";
	if (argc < 3 && cmd != "many") {
		fprintf(stderr, "usage: see the top of serial_test_app.cpp\n");
		return 100;
	}
	if (cmd == "real") install_fake_driver(); // before the hook arrives
	if ((cmd == "redirect" && argc > 2 && !strcmp(argv[2], "before")) ||
			(cmd == "settings" && argc > 2 && !strcmp(argv[2], "redirect")))
		install_loader_redirect(); // before the hook arrives
	if (cmd == "late") {
		run_late(argv[2]);
		printf("DONE failures=%d\n", g_failures);
		return g_failures;
	}
	// Baseline before the hook: what the real CreateFile says for an unclaimed port.
	if (cmd == "unclaimed") {
		std::string path = std::string("\\\\.\\") + argv[2];
		HANDLE h = CreateFileA(path.c_str(), GENERIC_READ | GENERIC_WRITE, 0, nullptr, OPEN_EXISTING, 0, nullptr);
		printf("INFO baseline before hook: [%s] error=%lu\n", argv[2], h == INVALID_HANDLE_VALUE ? GetLastError() : 0);
		if (h != INVALID_HANDLE_VALUE) CloseHandle(h);
	}
	ULONGLONG t0 = now_ms();
	bool hooked = wait_for_hook();
	check(hooked, "hook_loaded", "after %llu ms", now_ms() - t0);
	if (!hooked) return g_failures;

	if (cmd == "suite") run_suite(argc, argv);
	else if (cmd == "unclaimed") run_unclaimed(argv[2]);
	else if (cmd == "reconnect") run_reconnect(argv[2]);
	else if (cmd == "ping") run_ping(argv[2]);
	else if (cmd == "numbers") run_numbers(argv[2]);
	else if (cmd == "extended") run_extended(argv[2]);
	else if (cmd == "enumerate") run_enumerate(argc, argv);
	else if (cmd == "many") run_many();
	else if (cmd == "pace" && argc > 5) run_pace(argv[2], atoi(argv[3]), atoi(argv[4]), atoi(argv[5]));
	else if (cmd == "live") run_pace_live(argv[2]);
	else if (cmd == "tail") run_pace_tail(argv[2]);
	else if (cmd == "unpaced") run_unpaced(argv[2]);
	else if (cmd == "real" && argc > 4) run_real(argv[2], argv[3], argv[4]);
	else if (cmd == "redirect" && argc > 4) run_redirect(argv[2], argv[3], argv[4]);
	else if (cmd == "settings" && argc > 3) run_settings(argc, argv);
	else if (cmd == "pause" && argc > 2) run_pause(argv[2]);
	else if (cmd == "pause-timeout" && argc > 2) run_pause_timeout(argv[2]);
	else check(false, "known_command", "%s", cmd.c_str());
	printf("DONE failures=%d\n", g_failures);
	return g_failures;
}
