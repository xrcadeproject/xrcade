// Simulated touch-like reader: whole 36 byte frames with a header and checksum, read with a timeout.
// The harness pauses this process with GamePause 100 times for 0.2 to 6 s while it keeps sending frames.
#include "test_support.h"

#include <winioctl.h>
#pragma warning(push)
#pragma warning(disable : 4005) // ntddser.h repeats some winioctl.h serial defines
#include <ntddser.h>
#pragma warning(pop)

#include <cstdio>
#include <cstring>

namespace {

constexpr unsigned char kDataHeader = 0x81;
constexpr unsigned char kStopHeader = 0x82;
constexpr DWORD kFrameSize = 36;
constexpr unsigned char kMarker = 0xA5;
constexpr DWORD kReadTimeoutMs = 500;

unsigned int frame_seq(const unsigned char *frame) {
	return (unsigned int)frame[1] | ((unsigned int)frame[2] << 8) | ((unsigned int)frame[3] << 16) |
			((unsigned int)frame[4] << 24);
}

bool frame_checksum_ok(const unsigned char *frame) {
	unsigned char sum = 0;
	for (int i = 0; i < 35; ++i) sum ^= frame[i];
	return (sum & 0x7F) == frame[35];
}

} // namespace

int run_pause(const char *port) {
	Port p;
	bool opened = p.open(port, true);
	check(opened, "open", "[%s] error=%lu", port, p.open_error);
	if (!opened) return g_failures;
	p.timeouts(0, 0, kReadTimeoutMs);
	check(SetCommMask(p.h, EV_RXCHAR) != 0, "set_comm_mask", "[%s]", port);

	int frames = 0, corrupt = 0, short_reads = 0, read_timeouts = 0, unordered = 0;
	int comm_errors = 0, wait_failures = 0;
	long long last_seq = -1;

	printf("PAUSE_READY\n");
	fflush(stdout);

	for (;;) {
		DWORD errors = 0;
		COMSTAT stat = {};
		ClearCommError(p.h, &errors, &stat);
		if (errors != 0) ++comm_errors;

		if (stat.cbInQue == 0) {
			DWORD events = 0;
			OVERLAPPED wov = {};
			wov.hEvent = CreateEventW(nullptr, TRUE, FALSE, nullptr);
			BOOL waited = WaitCommEvent(p.h, &events, &wov);
			DWORD werr = waited ? 0 : GetLastError();
			if (!waited && werr == ERROR_IO_PENDING) {
				DWORD wedged = WaitForSingleObject(wov.hEvent, 15000);
				DWORD wgot = 0;
				if (wedged == WAIT_OBJECT_0 && GetOverlappedResult(p.h, &wov, &wgot, TRUE)) {
					waited = TRUE;
				} else {
					if (wedged == WAIT_TIMEOUT) CancelIoEx(p.h, &wov);
					++wait_failures;
				}
			} else if (!waited) {
				++wait_failures;
			}
			CloseHandle(wov.hEvent);
		}

		unsigned char frame[kFrameSize] = {};
		DWORD n = p.read(frame, kFrameSize);
		if (n == 0) {
			++read_timeouts;
			continue;
		}
		if (n != kFrameSize) {
			++short_reads;
			continue;
		}
		if (frame[0] == kStopHeader) break;
		if (frame[0] != kDataHeader || frame[34] != kMarker || !frame_checksum_ok(frame)) {
			++corrupt;
			continue;
		}
		long long seq = (long long)frame_seq(frame);
		if (last_seq >= 0 && seq <= last_seq) ++unordered;
		last_seq = seq;
		++frames;
		printf("F %lld\n", last_seq);
		fflush(stdout);
		if (frames + corrupt + short_reads + read_timeouts + wait_failures > 50000) break;
	}

	check(frames >= 50, "pause_frames_read", "[%s] %d frames", port, frames);
	check(corrupt == 0, "pause_frames_whole", "[%s] %d corrupt, %d short", port, corrupt, short_reads);
	check(short_reads == 0, "pause_no_short_reads", "[%s] %d", port, short_reads);
	check(read_timeouts == 0, "pause_no_read_timeouts", "[%s] %d", port, read_timeouts);
	check(unordered == 0, "pause_sequence_increasing", "[%s] %d, last=%lld", port, unordered, last_seq);
	check(comm_errors == 0, "pause_clear_comm_error_clean", "[%s] %d", port, comm_errors);
	check(wait_failures == 0, "pause_wait_comm_event", "[%s] %d", port, wait_failures);
	return g_failures;
}

// One blocking read with no data: the harness pauses the process during it and checks that the
// timeout is measured in active time, so the pause does not end the read early.
int run_pause_timeout(const char *port) {
	Port p;
	bool opened = p.open(port, true);
	check(opened, "open", "[%s] error=%lu", port, p.open_error);
	if (!opened) return g_failures;
	p.timeouts(0, 0, 600);
	printf("TIMEOUT_START %llu\n", now_ms());
	fflush(stdout);
	unsigned char buf[kFrameSize] = {};
	DWORD n = p.read(buf, kFrameSize);
	printf("TIMEOUT_END %llu %lu\n", now_ms(), (unsigned long)n);
	fflush(stdout);
	check(n == 0, "pause_timeout_read_returns_zero", "[%s] n=%lu", port, (unsigned long)n);
	return g_failures;
}
