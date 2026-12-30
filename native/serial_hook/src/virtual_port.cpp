#include "virtual_port.h"

#include <algorithm>
#include <cstring>

namespace xsh {

namespace {

constexpr LONG kStatusSuccess = 0;
constexpr LONG kStatusPending = 0x00000103;
constexpr LONG kStatusCancelled = (LONG)0xC0000120;
constexpr size_t kMinRxBuffer = 64 * 1024;
constexpr DWORD kReconnectMs = 100; // retry interval while XRCade claims the port
constexpr DWORD kIdleReconnectMs = 250; // retry interval while nobody claims it
constexpr DWORD kOpenConnectMs = 500; // longest an open waits for XRCade's pipe
constexpr DWORD kPipeWriteTimeoutMs = 1000;
// Baud override: how much may wait on each simulated line before the sender is held back.
constexpr size_t kMaxWireBytes = 64 * 1024;
constexpr DWORD kMinPacedBaud = 50, kMaxPacedBaud = 20000000;
constexpr LONGLONG kPacingStep100ns = 5000; // the worker wakes at most every 0.5 ms
constexpr DWORD kModemLinesConnected = MS_CTS_ON | MS_DSR_ON | MS_RLSD_ON;
constexpr DWORD kFileDeviceSerialPort = 0x1b; // FILE_DEVICE_SERIAL_PORT (winioctl.h)

HANDLE event_of(OVERLAPPED *ov) {
	// The low bit of hEvent asks not to queue a completion packet; it is not part of the handle.
	return (HANDLE)((ULONG_PTR)ov->hEvent & ~(ULONG_PTR)1);
}

bool skips_completion_port(OVERLAPPED *ov) {
	return ((ULONG_PTR)ov->hEvent & 1) != 0;
}

LONGLONG ticks_per_second() {
	static const LONGLONG f = [] {
		LARGE_INTEGER t;
		QueryPerformanceFrequency(&t);
		return t.QuadPart;
	}();
	return f;
}

DWORD win32_error(LONG status) {
	return status == kStatusSuccess ? ERROR_SUCCESS : status == kStatusCancelled ? ERROR_OPERATION_ABORTED : ERROR_GEN_FAILURE;
}

// Runs an extended-I/O completion routine on the thread that started the request.
void queue_routine(HANDLE thread, LPOVERLAPPED_COMPLETION_ROUTINE routine, LONG status, DWORD bytes, OVERLAPPED *ov) {
	struct Call {
		LPOVERLAPPED_COMPLETION_ROUTINE routine;
		DWORD error, bytes;
		OVERLAPPED *ov;
	};
	auto *call = new Call{ routine, win32_error(status), bytes, ov };
	if (!QueueUserAPC([](ULONG_PTR arg) {
			Call c = *(Call *)arg;
			delete (Call *)arg;
			c.routine(c.error, c.bytes, c.ov);
		}, thread, (ULONG_PTR)call))
		delete call; // the thread is gone, nobody is left to call
}

} // namespace

struct VirtualPort::Request {
	enum Kind { Read, Wait } kind = Read;
	// Read
	uint8_t *buf = nullptr;
	DWORD want = 0, got = 0;
	bool immediate = false; // ReadIntervalTimeout = MAXDWORD, totals 0: return what is there
	bool any_byte = false; // MAXDWORD/MAXDWORD/constant: return as soon as anything arrived
	ULONGLONG deadline = 0; // total timeout, 0 = none
	ULONGLONG interval = 0; // inter-byte timeout, 0 = none
	ULONGLONG last_byte = 0;
	// Wait
	DWORD *mask_out = nullptr;
	DWORD mask_result = 0;
	// Completion
	OVERLAPPED *ov = nullptr; // asynchronous request when set (heap allocated, deleted on completion)
	HANDLE done = nullptr; // synchronous request: signalled on completion
	DWORD thread_id = 0;
	LONG status = kStatusPending;
	LPOVERLAPPED_COMPLETION_ROUTINE routine = nullptr; // ReadFileEx: APC on thread instead of an event
	HANDLE thread = nullptr;
};

std::shared_ptr<VirtualPort> VirtualPort::create(int port, bool overlapped) {
	std::shared_ptr<VirtualPort> p(new VirtualPort(port, overlapped));
	p->handle_ = CreateEventW(nullptr, TRUE, FALSE, nullptr);
	p->wake_ = CreateEventW(nullptr, FALSE, FALSE, nullptr);
	if (!p->handle_ || !p->wake_) {
		logf("COM%d: could not create handles (error %lu)", port, GetLastError());
		return nullptr;
	}
	p->try_connect(true);

	auto *self = new std::shared_ptr<VirtualPort>(p);
	p->thread_ = CreateThread(nullptr, 0, [](void *arg) -> DWORD {
		auto *sp = (std::shared_ptr<VirtualPort> *)arg;
		(*sp)->worker();
		delete sp;
		return 0;
	}, self, 0, nullptr);
	if (!p->thread_) {
		delete self;
		logf("COM%d: could not start worker thread (error %lu)", port, GetLastError());
		return nullptr;
	}
	return p;
}

VirtualPort::VirtualPort(int port, bool overlapped) : number_(port), overlapped_(overlapped) {
	rx_.resize(kMinRxBuffer);
	dcb_.DCBlength = sizeof(DCB);
	dcb_.BaudRate = CBR_9600;
	dcb_.fBinary = TRUE;
	dcb_.ByteSize = 8;
	dcb_.Parity = NOPARITY;
	dcb_.StopBits = ONESTOPBIT;
	dcb_.XonChar = 0x11;
	dcb_.XoffChar = 0x13;
}

VirtualPort::~VirtualPort() {
	if (thread_) g_orig.CloseHandle(thread_);
	if (wake_) g_orig.CloseHandle(wake_);
	if (handle_) g_orig.CloseHandle(handle_);
}

HANDLE VirtualPort::new_handle() const {
	HANDLE h = nullptr;
	g_orig.DuplicateHandle(GetCurrentProcess(), handle_, GetCurrentProcess(), &h, 0, FALSE, DUPLICATE_SAME_ACCESS);
	return h;
}

// ---- connection -------------------------------------------------------------------------------

bool VirtualPort::try_connect(bool first) {
	if (!is_port_claimed(number_)) return false;
	std::wstring name = pipe_name(number_);
	// Between two connections (the game reopens its port quickly, or XRCade has just claimed it) there
	// is a moment without a free pipe instance. Wait it out when the game opens the port: what it
	// writes next would be lost otherwise.
	ULONGLONG give_up = now_ms() + (first ? kOpenConnectMs : 0);
	HANDLE h;
	for (;;) {
		h = g_orig.CreateFileW(name.c_str(), GENERIC_READ | GENERIC_WRITE, 0, nullptr, OPEN_EXISTING, FILE_FLAG_OVERLAPPED, nullptr);
		if (h != INVALID_HANDLE_VALUE) break;
		DWORD err = GetLastError();
		if ((err != ERROR_PIPE_BUSY && err != ERROR_FILE_NOT_FOUND) || now_ms() >= give_up || !is_port_claimed(number_)) {
			SetLastError(err);
			break;
		}
		if (err != ERROR_PIPE_BUSY || !WaitNamedPipeW(name.c_str(), 20)) Sleep(2);
	}
	if (h == INVALID_HANDLE_VALUE) {
		if (first) logf("COM%d: XRCade claims the port but its pipe is not ready (error %lu); retrying in the background",
				number_, GetLastError());
		return false;
	}
	{
		std::lock_guard<std::mutex> resume_lock(resume_mutex_);
		{
			std::lock_guard<std::mutex> lock(pipe_mutex_);
			pipe_ = h;
			XSH_VLOG("COM%d: pipe handle %p connected", number_, h);
		}
		seen_resume_.store(pause_clock_.resume_seq(), std::memory_order_release);
		pause_clock_.acknowledge(number_);
	}
	std::lock_guard<std::mutex> lock(mutex_);
	baud_config_.open(baud_name(number_)); // a restarted XRCade publishes a new block
	connected_ = true;
	raise_events(EV_CTS | EV_DSR | EV_RLSD, now_ms());
	logf("COM%d: connected to XRCade", number_);
	return true;
}

void VirtualPort::disconnect(const char *why, DWORD err) {
	{
		std::lock_guard<std::mutex> lock(pipe_mutex_);
		if (pipe_ == INVALID_HANDLE_VALUE) return;
		XSH_VLOG("COM%d: closing pipe handle %p (%s, error %lu)", number_, pipe_, why, err);
		cancel_pipe_read();
		g_orig.CloseHandle(pipe_);
		pipe_ = INVALID_HANDLE_VALUE;
	}
	if (!closing_) {
		std::lock_guard<std::mutex> resume_lock(resume_mutex_);
		pause_clock_.clear_if_paused();
	}
	std::lock_guard<std::mutex> lock(mutex_);
	connected_ = false;
	raise_events(EV_CTS | EV_DSR | EV_RLSD, now_ms());
	if (!closing_) logf("COM%d: disconnected from XRCade (%s, error %lu); the port stays open and idle until XRCade is back", number_, why, err);
}

void VirtualPort::send_to_pipe(const void *buf, DWORD n) {
	std::lock_guard<std::mutex> lock(pipe_mutex_);
	if (pipe_ == INVALID_HANDLE_VALUE || n == 0) return; // like a cable with nobody on the other end
	XSH_VLOG("COM%d: %lu bytes to XRCade via %p", number_, n, pipe_);
	OVERLAPPED ov = {};
	ov.hEvent = CreateEventW(nullptr, TRUE, FALSE, nullptr);
	if (!ov.hEvent) return;
	DWORD written = 0;
	if (!g_orig.WriteFile(pipe_, buf, n, &written, &ov)) {
		if (GetLastError() == ERROR_IO_PENDING) {
			if (WaitForSingleObject(ov.hEvent, kPipeWriteTimeoutMs) != WAIT_OBJECT_0) {
				// XRCade stopped reading: drop the bytes instead of stalling the game.
				g_orig.CancelIoEx(pipe_, &ov);
			}
			g_orig.GetOverlappedResult(pipe_, &ov, &written, TRUE);
		}
		// Other errors (broken pipe) are noticed and handled by the worker's pending read.
	}
	g_orig.CloseHandle(ov.hEvent);
}

void VirtualPort::on_data(const uint8_t *data, DWORD n, unsigned drains) {
	XSH_VLOG("COM%d: %lu bytes from XRCade", number_, n);
	std::lock_guard<std::mutex> lock(mutex_);
	if (closing_ || drains != drains_) return; // read before a stop that has been drained since
	double ticks = byte_ticks();
	if (ticks > 0 || !rx_wire_.empty()) {
		LONGLONG now = now_ticks();
		rx_wire_.set_byte_ticks(ticks, now);
		rx_wire_.push(data, n, now);
		return; // pump_wires delivers
	}
	receive(data, n);
}

void VirtualPort::receive(const uint8_t *data, DWORD n) {
	size_t cap = rx_.size();
	DWORD dropped = 0;
	for (DWORD i = 0; i < n; ++i) {
		if (rx_count_ == cap) {
			dropped = n - i; // buffer overrun, like a UART nobody reads
			break;
		}
		rx_[(rx_head_ + rx_count_) % cap] = data[i];
		++rx_count_;
	}
	rx_total_ += n - dropped;
	if (dropped) {
		++overruns_;
		errors_ |= CE_RXOVER;
		if (!logged_overflow_) {
			logged_overflow_ = true;
			logf("COM%d: input buffer full, dropped %lu bytes (the game does not read the port)", number_, dropped);
		}
	}
	DWORD events = EV_RXCHAR;
	if ((mask_ & EV_RXFLAG) && memchr(data, (uint8_t)dcb_.EvtChar, n - dropped)) events |= EV_RXFLAG;
	raise_events(events, now_ms());
}

ULONGLONG VirtualPort::now_ms() {
	return pause_clock_.active_ms();
}

LONGLONG VirtualPort::now_ticks() {
	return pause_clock_.active_ticks();
}

void VirtualPort::sync_pause() {
	if (!pause_clock_.open_if_due()) return;
	int seq = pause_clock_.resume_seq();
	if (seq <= seen_resume_.load(std::memory_order_acquire)) return;
	std::lock_guard<std::mutex> resume_lock(resume_mutex_);
	seq = pause_clock_.resume_seq();
	if (seq <= seen_resume_.load(std::memory_order_relaxed)) return;
	drain_pipe();
	seen_resume_.store(seq, std::memory_order_release);
	pause_clock_.acknowledge(number_);
}

// pipe_mutex_ held. Whatever the read already took from the pipe is dropped with it.
void VirtualPort::cancel_pipe_read() {
	if (!read_pending_) return;
	DWORD n;
	g_orig.CancelIoEx(pipe_, &pipe_read_);
	g_orig.GetOverlappedResult(pipe_, &pipe_read_, &n, TRUE);
	read_pending_ = false;
}

// The game was stopped while bytes were in flight. Drop everything the pipe buffered during the
// stop before a single fresh frame is accepted; XRCade waits for this port's acknowledgement.
void VirtualPort::drain_pipe() {
	{
		std::lock_guard<std::mutex> lock(pipe_mutex_);
		if (pipe_ != INVALID_HANDLE_VALUE) {
			cancel_pipe_read();
			uint8_t sink[1024];
			OVERLAPPED ov = {};
			ov.hEvent = CreateEventW(nullptr, TRUE, FALSE, nullptr);
			if (ov.hEvent) {
				for (int guard = 0; guard < 4096; ++guard) {
					DWORD avail = 0;
					if (!PeekNamedPipe(pipe_, nullptr, 0, nullptr, &avail, nullptr) || avail == 0) break;
					DWORD want = std::min<DWORD>(avail, sizeof(sink));
					ResetEvent(ov.hEvent);
					DWORD n = 0;
					BOOL ok = g_orig.ReadFile(pipe_, sink, want, nullptr, &ov);
					if (!ok) {
						DWORD err = GetLastError();
						if (err != ERROR_IO_PENDING) break;
						if (WaitForSingleObject(ov.hEvent, 50) != WAIT_OBJECT_0) {
							g_orig.CancelIoEx(pipe_, &ov);
							g_orig.GetOverlappedResult(pipe_, &ov, &n, TRUE);
							break;
						}
					}
					if (!g_orig.GetOverlappedResult(pipe_, &ov, &n, TRUE) || n == 0) break;
				}
				g_orig.CloseHandle(ov.hEvent);
			}
		}
	}
	std::lock_guard<std::mutex> lock(mutex_);
	++drains_;
	rx_head_ = rx_count_ = 0;
	rx_wire_.clear();
	history_ = 0;
	for (Request *r : reads_) {
		if (r->got > 0 && r->got < r->want) {
			r->got = 0;
			r->last_byte = 0;
		}
	}
}

// ---- experimental baud override -----------------------------------------------------------------

double VirtualPort::byte_ticks() {
	DWORD baud = baud_config_.value();
	bool valid = baud >= kMinPacedBaud && baud <= kMaxPacedBaud;
	if (baud != logged_baud_) {
		if (baud && !valid) logf("COM%d: experimental baud override %lu is out of range (%lu-%lu), ignored", number_, baud, kMinPacedBaud, kMaxPacedBaud);
		else if (baud) logf("COM%d: experimental baud override: line paced at %lu baud (the game set %lu)", number_, baud, dcb_.BaudRate);
		else logf("COM%d: experimental baud override off, line not paced", number_);
		logged_baud_ = baud;
	}
	if (!valid) return 0;
	// Start bit + data bits + parity bit + stop bits, as the game set them.
	double stop = dcb_.StopBits == ONE5STOPBITS ? 1.5 : dcb_.StopBits == TWOSTOPBITS ? 2 : 1;
	double bits = 1 + dcb_.ByteSize + (dcb_.Parity != NOPARITY ? 1 : 0) + stop;
	return bits * (double)ticks_per_second() / baud;
}

void VirtualPort::pump_wires() {
	double ticks;
	{
		std::lock_guard<std::mutex> lock(mutex_);
		ticks = byte_ticks();
		if (!rx_wire_.empty()) {
			LONGLONG now = now_ticks();
			rx_wire_.set_byte_ticks(ticks, now);
			if (size_t n = rx_wire_.due(now)) {
				receive(rx_wire_.data(), (DWORD)n);
				rx_wire_.pop(n);
			}
		}
	}
	if (tx_queued_ == 0) return;
	bool drained = false;
	{
		std::lock_guard<std::mutex> lock(tx_mutex_);
		LONGLONG now = now_ticks();
		tx_wire_.set_byte_ticks(ticks, now);
		if (size_t n = tx_wire_.due(now)) {
			send_to_pipe(tx_wire_.data(), (DWORD)n);
			tx_wire_.pop(n);
			tx_queued_ = tx_wire_.size();
			drained = tx_wire_.empty();
			tx_moved_.notify_all();
		}
	}
	if (drained) {
		std::lock_guard<std::mutex> lock(mutex_);
		raise_events(EV_TXEMPTY, now_ms());
	}
}

bool VirtualPort::pacing_timeout(LONGLONG *relative_100ns) {
	double next = 0;
	{
		std::lock_guard<std::mutex> lock(mutex_);
		if (!rx_wire_.empty()) next = rx_wire_.next_due();
	}
	if (tx_queued_ != 0) {
		std::lock_guard<std::mutex> lock(tx_mutex_);
		if (!tx_wire_.empty() && (next == 0 || tx_wire_.next_due() < next)) next = tx_wire_.next_due();
	}
	if (next == 0) return false;
	double wait = (next - (double)now_ticks()) * 1e7 / (double)ticks_per_second();
	// Never sleep long: a changed or removed override must reach the queued bytes soon.
	*relative_100ns = -(LONGLONG)std::min(std::max(wait, (double)kPacingStep100ns), 200000.0);
	return true;
}

void VirtualPort::worker() {
	uint8_t tmp[4096];
	pipe_read_ = {};
	pipe_read_.hEvent = CreateEventW(nullptr, TRUE, FALSE, nullptr);
	ULONGLONG next_connect = now_ms();
	HANDLE pipe = INVALID_HANDLE_VALUE; // the worker's copy; only the worker closes pipe_
	HANDLE pace_timer = nullptr; // created when a baud override is first used

	for (;;) {
		sync_pause();
		ULONGLONG now = now_ms();
		{
			std::lock_guard<std::mutex> lock(mutex_);
			if (closing_) break;
		}
		{
			std::lock_guard<std::mutex> lock(pipe_mutex_);
			pipe = pipe_;
		}
		if (pipe == INVALID_HANDLE_VALUE && now >= next_connect) {
			bool claimed = try_connect(false);
			next_connect = now_ms() + (claimed || is_port_claimed(number_) ? kReconnectMs : kIdleReconnectMs);
			continue;
		}
		pump_wires();
		bool rx_full;
		{
			std::lock_guard<std::mutex> lock(mutex_);
			rx_full = rx_wire_.size() >= kMaxWireBytes; // holds XRCade back through the pipe
		}
		if (pipe != INVALID_HANDLE_VALUE) {
			DWORD n = 0, err = 0;
			unsigned drains;
			{
				std::lock_guard<std::mutex> lock(pipe_mutex_);
				drains = drains_;
				if (!read_pending_ && !rx_full) {
					ResetEvent(pipe_read_.hEvent);
					if (g_orig.ReadFile(pipe, tmp, sizeof(tmp), nullptr, &pipe_read_) || (err = GetLastError()) == ERROR_IO_PENDING) {
						read_pending_ = true;
						err = 0;
					}
				}
				if (read_pending_) {
					if (g_orig.GetOverlappedResult(pipe, &pipe_read_, &n, FALSE)) read_pending_ = false;
					else if ((err = GetLastError()) == ERROR_IO_INCOMPLETE) err = 0;
					else read_pending_ = false;
				}
			}
			if (err != 0 && err != ERROR_MORE_DATA) {
				disconnect(err == ERROR_BROKEN_PIPE ? "pipe closed" : "pipe read failed", err);
				next_connect = now_ms() + kReconnectMs;
				continue;
			}
			if (n) {
				on_data(tmp, n, drains);
				continue;
			}
		}

		DWORD timeout;
		{
			std::lock_guard<std::mutex> lock(mutex_);
			timeout = next_timeout(now_ms());
		}
		if (pipe == INVALID_HANDLE_VALUE) {
			ULONGLONG now2 = now_ms();
			timeout = std::min<DWORD>(timeout, (DWORD)(next_connect > now2 ? next_connect - now2 : 0));
		}
		// A resume wakes nobody: look for it often enough that XRCade is not kept waiting.
		timeout = std::min<DWORD>(timeout, pause_clock_.is_open() ? 20 : 100);
		HANDLE waits[3] = { wake_ };
		DWORD count = 1;
		if (pipe != INVALID_HANDLE_VALUE && !rx_full) waits[count++] = pipe_read_.hEvent;
		LARGE_INTEGER pace;
		if (pacing_timeout(&pace.QuadPart)) {
			if (!pace_timer) {
				pace_timer = CreateWaitableTimerExW(nullptr, nullptr, CREATE_WAITABLE_TIMER_HIGH_RESOLUTION, TIMER_ALL_ACCESS);
				if (!pace_timer) pace_timer = CreateWaitableTimerExW(nullptr, nullptr, 0, TIMER_ALL_ACCESS); // before Windows 10 1803
			}
			if (pace_timer && SetWaitableTimer(pace_timer, &pace, 0, nullptr, nullptr, FALSE)) waits[count++] = pace_timer;
			else timeout = std::min<DWORD>(timeout, 1);
		}
		WaitForMultipleObjects(count, waits, FALSE, timeout);
		{
			std::lock_guard<std::mutex> lock(mutex_);
			pump(now_ms());
		}
	}

	disconnect("port closed", 0);
	g_orig.CloseHandle(pipe_read_.hEvent);
	if (pace_timer) g_orig.CloseHandle(pace_timer);
}

// ---- request bookkeeping (mutex_ held) ----------------------------------------------------------

bool VirtualPort::service_read(Request *r, ULONGLONG now) {
	DWORD take = (DWORD)std::min<size_t>(rx_count_, r->want - r->got);
	if (take) {
		size_t cap = rx_.size();
		size_t first = std::min<size_t>(take, cap - rx_head_);
		memcpy(r->buf + r->got, rx_.data() + rx_head_, first);
		if (take > first) memcpy(r->buf + r->got + first, rx_.data(), take - first);
		rx_head_ = (rx_head_ + take) % cap;
		rx_count_ -= take;
		r->got += take;
		r->last_byte = now;
	}
	return r->got == r->want || r->immediate || (r->any_byte && r->got > 0) ||
			(r->deadline && now >= r->deadline) ||
			(r->interval && r->got > 0 && now - r->last_byte >= r->interval);
}

void VirtualPort::pump(ULONGLONG now) {
	while (!reads_.empty()) {
		Request *r = reads_.front();
		if (!service_read(r, now)) break;
		reads_.pop_front();
		complete(r, kStatusSuccess, false);
	}
	if (history_) {
		while (!waits_.empty()) {
			Request *w = waits_.front();
			waits_.pop_front();
			w->mask_result = history_;
			history_ = 0;
			complete(w, kStatusSuccess, false);
			break; // one event wakes one waiter
		}
	}
}

void VirtualPort::raise_events(DWORD events, ULONGLONG now) {
	history_ |= events & mask_;
	pump(now);
}

DWORD VirtualPort::next_timeout(ULONGLONG now) const {
	ULONGLONG next = ~0ull;
	for (const Request *r : reads_) {
		if (r->deadline) next = std::min(next, r->deadline);
		if (r->interval && r->got > 0) next = std::min(next, r->last_byte + r->interval);
	}
	if (next == ~0ull) return INFINITE;
	return next <= now ? 0 : (DWORD)std::min<ULONGLONG>(next - now, INFINITE - 1);
}

void VirtualPort::complete_overlapped_now(OVERLAPPED *ov, DWORD bytes, LPOVERLAPPED_COMPLETION_ROUTINE routine) {
	ov->InternalHigh = bytes;
	MemoryBarrier();
	ov->Internal = kStatusSuccess;
	if (routine) {
		queue_routine(GetCurrentThread(), routine, kStatusSuccess, bytes, ov);
		return;
	}
	HANDLE ev = event_of(ov);
	if ((notification_modes_ & FILE_SKIP_SET_EVENT_ON_HANDLE) == 0 || ev) SetEvent(ev ? ev : handle_);
	if (!skips_completion_port(ov) && (notification_modes_ & FILE_SKIP_COMPLETION_PORT_ON_SUCCESS) == 0) {
		if (iocp_) PostQueuedCompletionStatus(iocp_, bytes, iocp_key_, ov);
		if (sink_) sink_(kStatusSuccess, bytes, ov);
	}
}

void VirtualPort::complete(Request *r, LONG status, bool synchronous) {
	r->status = status;
	if (r->kind == Request::Wait && r->mask_out) *r->mask_out = r->mask_result;
	if (!r->ov) {
		SetEvent(r->done);
		return;
	}
	OVERLAPPED *ov = r->ov;
	DWORD bytes = r->kind == Request::Read ? r->got : (DWORD)sizeof(DWORD);
	ov->InternalHigh = bytes;
	MemoryBarrier();
	ov->Internal = (ULONG_PTR)(LONG_PTR)status;
	if (r->routine) {
		queue_routine(r->thread, r->routine, status, bytes, ov);
		g_orig.CloseHandle(r->thread);
		delete r;
		return;
	}
	HANDLE ev = event_of(ov);
	SetEvent(ev ? ev : handle_);
	bool skip = synchronous && status == kStatusSuccess && (notification_modes_ & FILE_SKIP_COMPLETION_PORT_ON_SUCCESS);
	if (!skips_completion_port(ov) && !skip) {
		if (iocp_) PostQueuedCompletionStatus(iocp_, bytes, iocp_key_, ov);
		if (sink_) sink_(status, bytes, ov);
	}
	delete r;
}

// Queues r (which service_read could not complete yet) and either returns ERROR_IO_PENDING
// (asynchronous) or waits for it (synchronous).
BOOL VirtualPort::finish_sync_or_pending(Request *r, std::unique_lock<std::mutex> &lock, DWORD *done) {
	if (r->ov) {
		lock.unlock();
		SetEvent(wake_); // recompute deadlines
		SetLastError(ERROR_IO_PENDING);
		return FALSE;
	}
	lock.unlock();
	SetEvent(wake_);
	WaitForSingleObject(r->done, INFINITE);
	lock.lock();
	g_orig.CloseHandle(r->done);
	if (r->status != kStatusSuccess) {
		SetLastError(ERROR_OPERATION_ABORTED);
		return FALSE;
	}
	if (done) *done = r->kind == Request::Read ? r->got : 0;
	SetLastError(ERROR_SUCCESS);
	return TRUE;
}

// ---- API ------------------------------------------------------------------------------------------

BOOL VirtualPort::read(void *buf, DWORD n, DWORD *done, OVERLAPPED *ov, LPOVERLAPPED_COMPLETION_ROUTINE routine) {
	sync_pause();
	ULONGLONG now = now_ms();
	bool async = overlapped_ && ov;
	if (done) *done = 0;
	if (!buf && n) {
		SetLastError(ERROR_INVALID_USER_BUFFER);
		return FALSE;
	}

	Request local;
	Request *r = async ? new Request() : &local;
	r->kind = Request::Read;
	r->buf = (uint8_t *)buf;
	r->want = n;
	r->thread_id = GetCurrentThreadId();
	r->ov = async ? ov : nullptr;

	std::unique_lock<std::mutex> lock(mutex_);
	const COMMTIMEOUTS &t = timeouts_;
	if (t.ReadIntervalTimeout == MAXDWORD && t.ReadTotalTimeoutMultiplier == 0 && t.ReadTotalTimeoutConstant == 0) {
		r->immediate = true;
	} else if (t.ReadIntervalTimeout == MAXDWORD && t.ReadTotalTimeoutMultiplier == MAXDWORD &&
			t.ReadTotalTimeoutConstant > 0 && t.ReadTotalTimeoutConstant < MAXDWORD) {
		r->any_byte = true;
		r->deadline = now + t.ReadTotalTimeoutConstant;
	} else {
		ULONGLONG total = (ULONGLONG)t.ReadTotalTimeoutMultiplier * n + t.ReadTotalTimeoutConstant;
		if (total && total < 0x10000000000ull) r->deadline = now + total;
		if (t.ReadIntervalTimeout && t.ReadIntervalTimeout != MAXDWORD) r->interval = t.ReadIntervalTimeout;
	}

	if (closing_) {
		if (async) delete r;
		SetLastError(ERROR_INVALID_HANDLE);
		return FALSE;
	}
	if (async) {
		ov->Internal = kStatusPending;
		ov->InternalHigh = 0;
		if (!routine) {
			HANDLE ev = event_of(ov);
			ResetEvent(ev ? ev : handle_);
		}
	} else if (ov) {
		// Synchronous handle with an OVERLAPPED: Windows still fills it in and signals the event.
		ResetEvent(event_of(ov) ? event_of(ov) : handle_);
	}

	if (n == 0 || (reads_.empty() && service_read(r, now))) {
		DWORD got = r->got;
		if (async) {
			delete r;
			complete_overlapped_now(ov, got, routine);
		} else if (ov) {
			ov->InternalHigh = got;
			ov->Internal = kStatusSuccess;
			SetEvent(event_of(ov) ? event_of(ov) : handle_);
		}
		if (done) *done = got;
		SetLastError(ERROR_SUCCESS);
		return TRUE;
	}

	if (!async) {
		r->done = CreateEventW(nullptr, TRUE, FALSE, nullptr);
	} else if (routine) {
		r->routine = routine;
		g_orig.DuplicateHandle(GetCurrentProcess(), GetCurrentThread(), GetCurrentProcess(), &r->thread, 0, FALSE, DUPLICATE_SAME_ACCESS);
	}
	reads_.push_back(r);
	BOOL ok = finish_sync_or_pending(r, lock, done);
	if (!async && ov && ok) {
		ov->InternalHigh = local.got;
		ov->Internal = kStatusSuccess;
		SetEvent(event_of(ov) ? event_of(ov) : handle_);
	}
	return ok;
}

BOOL VirtualPort::write(const void *buf, DWORD n, DWORD *done, OVERLAPPED *ov, LPOVERLAPPED_COMPLETION_ROUTINE routine) {
	sync_pause();
	if (done) *done = 0;
	double ticks;
	{
		std::lock_guard<std::mutex> lock(mutex_);
		if (closing_) {
			SetLastError(ERROR_INVALID_HANDLE);
			return FALSE;
		}
		ticks = byte_ticks();
	}
	bool paced = false;
	{
		std::unique_lock<std::mutex> lock(tx_mutex_);
		if (ticks <= 0 && tx_wire_.empty()) {
			send_to_pipe(buf, n);
		} else {
			// The write succeeds at once like on an unpaced port; only a full line makes it wait.
			paced = true;
			tx_moved_.wait(lock, [&] { return tx_closed_ || tx_wire_.empty() || tx_wire_.size() + n <= kMaxWireBytes; });
			if (tx_closed_) {
				SetLastError(ERROR_OPERATION_ABORTED);
				return FALSE;
			}
			LONGLONG now = now_ticks();
			tx_wire_.set_byte_ticks(ticks, now);
			tx_wire_.push(buf, n, now);
			tx_queued_ = tx_wire_.size();
		}
	}
	if (paced) SetEvent(wake_);
	std::lock_guard<std::mutex> lock(mutex_);
	if (ov) {
		if (overlapped_) {
			complete_overlapped_now(ov, n, routine);
		} else {
			ov->InternalHigh = n;
			ov->Internal = kStatusSuccess;
			SetEvent(event_of(ov) ? event_of(ov) : handle_);
		}
	}
	if (done) *done = n;
	tx_total_ += n;
	if (!paced) raise_events(EV_TXEMPTY, now_ms()); // paced: once the line is empty
	SetLastError(ERROR_SUCCESS);
	return TRUE;
}

BOOL VirtualPort::flush() {
	sync_pause();
	if (tx_queued_ != 0) {
		std::unique_lock<std::mutex> lock(tx_mutex_);
		tx_moved_.wait(lock, [&] { return tx_closed_ || tx_wire_.empty(); });
	}
	return TRUE;
}

BOOL VirtualPort::wait_comm_event(DWORD *mask_out, OVERLAPPED *ov) {
	sync_pause();
	bool async = overlapped_ && ov;
	std::unique_lock<std::mutex> lock(mutex_);
	if (closing_) {
		SetLastError(ERROR_INVALID_HANDLE);
		return FALSE;
	}
	if (mask_ == 0 || !mask_out || !waits_.empty()) {
		// Same as the serial driver: no mask set, or a wait is already pending.
		SetLastError(ERROR_INVALID_PARAMETER);
		return FALSE;
	}
	if (history_) {
		*mask_out = history_;
		history_ = 0;
		if (async) {
			ov->Internal = kStatusPending;
			complete_overlapped_now(ov, sizeof(DWORD));
		}
		SetLastError(ERROR_SUCCESS);
		return TRUE;
	}
	Request local;
	Request *r = async ? new Request() : &local;
	r->kind = Request::Wait;
	r->mask_out = mask_out;
	r->thread_id = GetCurrentThreadId();
	if (async) {
		r->ov = ov;
		ov->Internal = kStatusPending;
		ov->InternalHigh = 0;
		HANDLE ev = event_of(ov);
		ResetEvent(ev ? ev : handle_);
	} else {
		r->done = CreateEventW(nullptr, TRUE, FALSE, nullptr);
	}
	waits_.push_back(r);
	return finish_sync_or_pending(r, lock, nullptr);
}

BOOL VirtualPort::set_comm_mask(DWORD mask) {
	sync_pause();
	std::lock_guard<std::mutex> lock(mutex_);
	mask_ = mask;
	history_ = 0;
	// Changing the mask completes a pending WaitCommEvent with an empty event mask.
	while (!waits_.empty()) {
		Request *w = waits_.front();
		waits_.pop_front();
		w->mask_result = 0;
		complete(w, kStatusSuccess, false);
	}
	return TRUE;
}

BOOL VirtualPort::get_comm_mask(DWORD *mask) {
	sync_pause();
	if (!mask) {
		SetLastError(ERROR_INVALID_PARAMETER);
		return FALSE;
	}
	std::lock_guard<std::mutex> lock(mutex_);
	*mask = mask_;
	return TRUE;
}

BOOL VirtualPort::purge(DWORD flags) {
	sync_pause();
	if ((flags & PURGE_TXCLEAR) && tx_queued_ != 0) {
		std::lock_guard<std::mutex> lock(tx_mutex_);
		tx_wire_.clear();
		tx_queued_ = 0;
		tx_moved_.notify_all();
	}
	std::lock_guard<std::mutex> lock(mutex_);
	if (flags & PURGE_RXABORT) {
		while (!reads_.empty()) {
			Request *r = reads_.front();
			reads_.pop_front();
			complete(r, kStatusCancelled, false);
		}
	}
	if (flags & PURGE_RXCLEAR) rx_head_ = rx_count_ = 0;
	return TRUE;
}

BOOL VirtualPort::clear_comm_error(DWORD *errors, COMSTAT *stat) {
	sync_pause();
	std::lock_guard<std::mutex> lock(mutex_);
	if (errors) *errors = errors_;
	errors_ = 0;
	if (stat) {
		memset(stat, 0, sizeof(*stat));
		stat->cbInQue = (DWORD)rx_count_;
		stat->cbOutQue = (DWORD)tx_queued_;
	}
	return TRUE;
}

BOOL VirtualPort::get_comm_state(DCB *dcb) {
	sync_pause();
	if (!dcb) {
		SetLastError(ERROR_INVALID_PARAMETER);
		return FALSE;
	}
	std::lock_guard<std::mutex> lock(mutex_);
	*dcb = dcb_;
	return TRUE;
}

BOOL VirtualPort::set_comm_state(const DCB *dcb) {
	sync_pause();
	if (!dcb) {
		SetLastError(ERROR_INVALID_PARAMETER);
		return FALSE;
	}
	std::lock_guard<std::mutex> lock(mutex_);
	if (dcb->BaudRate != dcb_.BaudRate || dcb->ByteSize != dcb_.ByteSize || dcb->Parity != dcb_.Parity ||
			dcb->StopBits != dcb_.StopBits)
		logf("COM%d: game set %lu baud, %u data bits, parity %u, stop bits %u", number_, dcb->BaudRate,
				dcb->ByteSize, dcb->Parity, dcb->StopBits);
	dcb_ = *dcb;
	dcb_.DCBlength = sizeof(DCB);
	return TRUE;
}

BOOL VirtualPort::get_comm_timeouts(COMMTIMEOUTS *t) {
	sync_pause();
	if (!t) {
		SetLastError(ERROR_INVALID_PARAMETER);
		return FALSE;
	}
	std::lock_guard<std::mutex> lock(mutex_);
	*t = timeouts_;
	return TRUE;
}

BOOL VirtualPort::set_comm_timeouts(const COMMTIMEOUTS *t) {
	sync_pause();
	if (!t) {
		SetLastError(ERROR_INVALID_PARAMETER);
		return FALSE;
	}
	std::lock_guard<std::mutex> lock(mutex_);
	timeouts_ = *t;
	return TRUE;
}

BOOL VirtualPort::setup_comm(DWORD in_queue, DWORD out_queue) {
	sync_pause();
	std::lock_guard<std::mutex> lock(mutex_);
	in_queue_ = in_queue;
	out_queue_ = out_queue;
	size_t want = std::max<size_t>(kMinRxBuffer, std::min<DWORD>(in_queue, 16u * 1024 * 1024));
	if (want > rx_.size()) {
		// Grow and unwrap the ring.
		std::vector<uint8_t> grown(want);
		for (size_t i = 0; i < rx_count_; ++i) grown[i] = rx_[(rx_head_ + i) % rx_.size()];
		rx_.swap(grown);
		rx_head_ = 0;
	}
	return TRUE;
}

BOOL VirtualPort::escape(DWORD func) {
	sync_pause();
	std::lock_guard<std::mutex> lock(mutex_);
	switch (func) {
		case SETDTR: modem_lines_ |= 1; break;
		case CLRDTR: modem_lines_ &= ~1u; break;
		case SETRTS: modem_lines_ |= 2; break;
		case CLRRTS: modem_lines_ &= ~2u; break;
		default: break; // SETXON/SETXOFF/SETBREAK/CLRBREAK: nothing to emulate
	}
	return TRUE;
}

BOOL VirtualPort::get_modem_status(DWORD *status) {
	sync_pause();
	if (!status) {
		SetLastError(ERROR_INVALID_PARAMETER);
		return FALSE;
	}
	std::lock_guard<std::mutex> lock(mutex_);
	*status = connected_ ? kModemLinesConnected : 0;
	return TRUE;
}

BOOL VirtualPort::get_properties(COMMPROP *p) {
	sync_pause();
	if (!p) {
		SetLastError(ERROR_INVALID_PARAMETER);
		return FALSE;
	}
	std::lock_guard<std::mutex> lock(mutex_);
	memset(p, 0, sizeof(*p));
	p->wPacketLength = sizeof(COMMPROP);
	p->wPacketVersion = 2;
	p->dwServiceMask = SP_SERIALCOMM;
	p->dwMaxBaud = BAUD_USER;
	p->dwProvSubType = PST_RS232;
	p->dwProvCapabilities = PCF_DTRDSR | PCF_RTSCTS | PCF_RLSD | PCF_PARITY_CHECK | PCF_XONXOFF | PCF_SETXCHAR |
			PCF_TOTALTIMEOUTS | PCF_INTTIMEOUTS | PCF_SPECIALCHARS;
	p->dwSettableParams = SP_PARITY | SP_BAUD | SP_DATABITS | SP_STOPBITS | SP_HANDSHAKING | SP_PARITY_CHECK | SP_RLSD;
	p->dwSettableBaud = BAUD_075 | BAUD_110 | BAUD_150 | BAUD_300 | BAUD_600 | BAUD_1200 | BAUD_1800 | BAUD_2400 |
			BAUD_4800 | BAUD_7200 | BAUD_9600 | BAUD_14400 | BAUD_19200 | BAUD_38400 | BAUD_56K | BAUD_57600 |
			BAUD_115200 | BAUD_128K | BAUD_USER;
	p->wSettableData = DATABITS_5 | DATABITS_6 | DATABITS_7 | DATABITS_8;
	p->wSettableStopParity = STOPBITS_10 | STOPBITS_15 | STOPBITS_20 | PARITY_NONE | PARITY_ODD | PARITY_EVEN |
			PARITY_MARK | PARITY_SPACE;
	p->dwCurrentTxQueue = out_queue_;
	p->dwCurrentRxQueue = (DWORD)rx_.size();
	return TRUE;
}

namespace {

// Serial IOCTLs (ntddser.h): CTL_CODE(FILE_DEVICE_SERIAL_PORT, function, METHOD_BUFFERED, FILE_ANY_ACCESS).
constexpr DWORD serial_ioctl(DWORD function) { return (kFileDeviceSerialPort << 16) | (function << 2); }
enum : DWORD {
	IOCTL_SET_BAUD_RATE = serial_ioctl(1), IOCTL_SET_QUEUE_SIZE = serial_ioctl(2), IOCTL_SET_LINE_CONTROL = serial_ioctl(3),
	IOCTL_SET_BREAK_ON = serial_ioctl(4), IOCTL_SET_BREAK_OFF = serial_ioctl(5), IOCTL_IMMEDIATE_CHAR = serial_ioctl(6),
	IOCTL_SET_TIMEOUTS = serial_ioctl(7), IOCTL_GET_TIMEOUTS = serial_ioctl(8), IOCTL_SET_DTR = serial_ioctl(9),
	IOCTL_CLR_DTR = serial_ioctl(10), IOCTL_RESET_DEVICE = serial_ioctl(11), IOCTL_SET_RTS = serial_ioctl(12),
	IOCTL_CLR_RTS = serial_ioctl(13), IOCTL_SET_XOFF = serial_ioctl(14), IOCTL_SET_XON = serial_ioctl(15),
	IOCTL_GET_WAIT_MASK = serial_ioctl(16), IOCTL_SET_WAIT_MASK = serial_ioctl(17), IOCTL_WAIT_ON_MASK = serial_ioctl(18),
	IOCTL_PURGE = serial_ioctl(19), IOCTL_GET_BAUD_RATE = serial_ioctl(20), IOCTL_GET_LINE_CONTROL = serial_ioctl(21),
	IOCTL_GET_CHARS = serial_ioctl(22), IOCTL_SET_CHARS = serial_ioctl(23), IOCTL_GET_HANDFLOW = serial_ioctl(24),
	IOCTL_SET_HANDFLOW = serial_ioctl(25), IOCTL_GET_MODEMSTATUS = serial_ioctl(26), IOCTL_GET_COMMSTATUS = serial_ioctl(27),
	IOCTL_XOFF_COUNTER = serial_ioctl(28), IOCTL_GET_PROPERTIES = serial_ioctl(29), IOCTL_GET_DTRRTS = serial_ioctl(30),
	IOCTL_LSRMST_INSERT = serial_ioctl(31), IOCTL_CONFIG_SIZE = serial_ioctl(32), IOCTL_GET_COMMCONFIG = serial_ioctl(33),
	IOCTL_SET_COMMCONFIG = serial_ioctl(34), IOCTL_GET_STATS = serial_ioctl(35), IOCTL_CLEAR_STATS = serial_ioctl(36),
	IOCTL_GET_MODEM_CONTROL = serial_ioctl(37), IOCTL_SET_MODEM_CONTROL = serial_ioctl(38), IOCTL_SET_FIFO_CONTROL = serial_ioctl(39),
};

const char *ioctl_name(DWORD code) {
	switch (code) {
		case IOCTL_SET_BAUD_RATE: return "SET_BAUD_RATE";
		case IOCTL_SET_QUEUE_SIZE: return "SET_QUEUE_SIZE";
		case IOCTL_SET_LINE_CONTROL: return "SET_LINE_CONTROL";
		case IOCTL_SET_BREAK_ON: return "SET_BREAK_ON";
		case IOCTL_SET_BREAK_OFF: return "SET_BREAK_OFF";
		case IOCTL_IMMEDIATE_CHAR: return "IMMEDIATE_CHAR";
		case IOCTL_SET_TIMEOUTS: return "SET_TIMEOUTS";
		case IOCTL_GET_TIMEOUTS: return "GET_TIMEOUTS";
		case IOCTL_SET_DTR: return "SET_DTR";
		case IOCTL_CLR_DTR: return "CLR_DTR";
		case IOCTL_RESET_DEVICE: return "RESET_DEVICE";
		case IOCTL_SET_RTS: return "SET_RTS";
		case IOCTL_CLR_RTS: return "CLR_RTS";
		case IOCTL_SET_XOFF: return "SET_XOFF";
		case IOCTL_SET_XON: return "SET_XON";
		case IOCTL_GET_WAIT_MASK: return "GET_WAIT_MASK";
		case IOCTL_SET_WAIT_MASK: return "SET_WAIT_MASK";
		case IOCTL_WAIT_ON_MASK: return "WAIT_ON_MASK";
		case IOCTL_PURGE: return "PURGE";
		case IOCTL_GET_BAUD_RATE: return "GET_BAUD_RATE";
		case IOCTL_GET_LINE_CONTROL: return "GET_LINE_CONTROL";
		case IOCTL_GET_CHARS: return "GET_CHARS";
		case IOCTL_SET_CHARS: return "SET_CHARS";
		case IOCTL_GET_HANDFLOW: return "GET_HANDFLOW";
		case IOCTL_SET_HANDFLOW: return "SET_HANDFLOW";
		case IOCTL_GET_MODEMSTATUS: return "GET_MODEMSTATUS";
		case IOCTL_GET_COMMSTATUS: return "GET_COMMSTATUS";
		case IOCTL_XOFF_COUNTER: return "XOFF_COUNTER";
		case IOCTL_GET_PROPERTIES: return "GET_PROPERTIES";
		case IOCTL_GET_DTRRTS: return "GET_DTRRTS";
		case IOCTL_LSRMST_INSERT: return "LSRMST_INSERT";
		case IOCTL_CONFIG_SIZE: return "CONFIG_SIZE";
		case IOCTL_GET_COMMCONFIG: return "GET_COMMCONFIG";
		case IOCTL_SET_COMMCONFIG: return "SET_COMMCONFIG";
		case IOCTL_GET_STATS: return "GET_STATS";
		case IOCTL_CLEAR_STATS: return "CLEAR_STATS";
		case IOCTL_GET_MODEM_CONTROL: return "GET_MODEM_CONTROL";
		case IOCTL_SET_MODEM_CONTROL: return "SET_MODEM_CONTROL";
		case IOCTL_SET_FIFO_CONTROL: return "SET_FIFO_CONTROL";
		default: return "unknown";
	}
}

// ntddser.h structures (layouts as in the DDK).
struct SerialLineControl { UCHAR StopBits, Parity, WordLength; };
struct SerialQueueSize { ULONG InSize, OutSize; };
struct SerialChars { UCHAR EofChar, ErrorChar, BreakChar, EventChar, XonChar, XoffChar; };
struct SerialStatus {
	ULONG Errors, HoldReasons, AmountInInQueue, AmountInOutQueue;
	BOOLEAN EofReceived, WaitForImmediate;
};
struct SerialPerfStats {
	ULONG ReceivedCount, TransmittedCount, FrameErrorCount, SerialOverrunErrorCount, BufferOverrunErrorCount, ParityErrorCount;
};
constexpr ULONG kSerialDtrState = 1, kSerialRtsState = 2;

} // namespace

// Serial IOCTLs sent directly with DeviceIoControl. kernelbase's comm APIs are hooked above, but
// some games reach us only through these IOCTLs (a loader may translate their comm calls). Each
// one maps to the same port state as the comm API.
BOOL VirtualPort::device_io_control(DWORD code, void *in, DWORD in_size, void *out, DWORD out_size, DWORD *returned, OVERLAPPED *ov) {
	sync_pause();
	if ((code >> 16) != kFileDeviceSerialPort) {
		SetLastError(ERROR_INVALID_FUNCTION);
		return FALSE;
	}
	{
		std::lock_guard<std::mutex> lock(mutex_);
		if (logged_ioctls_.insert(code).second)
			logf("COM%d: game sends IOCTL_SERIAL_%s (0x%08lX)", number_, ioctl_name(code), code);
	}
	if (returned) *returned = 0;

	auto need_in = [&](DWORD size) { return in && in_size >= size; };
	auto need_out = [&](DWORD size) { return out && out_size >= size; };
	auto fail = [](DWORD error) {
		SetLastError(error);
		return FALSE;
	};
	DWORD bytes = 0; // output size of a successful request

	switch (code) {
		case IOCTL_WAIT_ON_MASK: {
			if (!need_out(sizeof(DWORD))) return fail(ERROR_INSUFFICIENT_BUFFER);
			BOOL ok = wait_comm_event((DWORD *)out, ov);
			if (ok && returned) *returned = sizeof(DWORD);
			return ok; // completes (or pends) exactly like WaitCommEvent
		}
		case IOCTL_SET_TIMEOUTS:
			if (!need_in(sizeof(COMMTIMEOUTS))) return fail(ERROR_INVALID_PARAMETER);
			set_comm_timeouts((const COMMTIMEOUTS *)in);
			break;
		case IOCTL_GET_TIMEOUTS:
			if (!need_out(sizeof(COMMTIMEOUTS))) return fail(ERROR_INSUFFICIENT_BUFFER);
			get_comm_timeouts((COMMTIMEOUTS *)out);
			bytes = sizeof(COMMTIMEOUTS);
			break;
		case IOCTL_SET_BAUD_RATE: {
			if (!need_in(sizeof(ULONG))) return fail(ERROR_INVALID_PARAMETER);
			DCB dcb;
			get_comm_state(&dcb);
			dcb.BaudRate = *(const ULONG *)in;
			set_comm_state(&dcb);
			break;
		}
		case IOCTL_GET_BAUD_RATE: {
			if (!need_out(sizeof(ULONG))) return fail(ERROR_INSUFFICIENT_BUFFER);
			DCB dcb;
			get_comm_state(&dcb);
			*(ULONG *)out = dcb.BaudRate;
			bytes = sizeof(ULONG);
			break;
		}
		case IOCTL_SET_LINE_CONTROL: {
			if (!need_in(sizeof(SerialLineControl))) return fail(ERROR_INVALID_PARAMETER);
			auto *lc = (const SerialLineControl *)in;
			DCB dcb;
			get_comm_state(&dcb);
			dcb.StopBits = lc->StopBits; // STOP_BIT_1/STOP_BITS_1_5/STOP_BITS_2 = ONESTOPBIT/ONE5STOPBITS/TWOSTOPBITS
			dcb.Parity = lc->Parity; // NO/ODD/EVEN/MARK/SPACE_PARITY have the DCB values
			dcb.ByteSize = lc->WordLength;
			set_comm_state(&dcb);
			break;
		}
		case IOCTL_GET_LINE_CONTROL: {
			if (!need_out(sizeof(SerialLineControl))) return fail(ERROR_INSUFFICIENT_BUFFER);
			DCB dcb;
			get_comm_state(&dcb);
			*(SerialLineControl *)out = { dcb.StopBits, dcb.Parity, dcb.ByteSize };
			bytes = sizeof(SerialLineControl);
			break;
		}
		case IOCTL_SET_CHARS: {
			if (!need_in(sizeof(SerialChars))) return fail(ERROR_INVALID_PARAMETER);
			auto *c = (const SerialChars *)in;
			DCB dcb;
			get_comm_state(&dcb);
			dcb.EofChar = (char)c->EofChar;
			dcb.ErrorChar = (char)c->ErrorChar;
			dcb.EvtChar = (char)c->EventChar;
			dcb.XonChar = (char)c->XonChar;
			dcb.XoffChar = (char)c->XoffChar;
			set_comm_state(&dcb);
			std::lock_guard<std::mutex> lock(mutex_);
			break_char_ = c->BreakChar;
			break;
		}
		case IOCTL_GET_CHARS: {
			if (!need_out(sizeof(SerialChars))) return fail(ERROR_INSUFFICIENT_BUFFER);
			DCB dcb;
			get_comm_state(&dcb);
			std::lock_guard<std::mutex> lock(mutex_);
			*(SerialChars *)out = { (UCHAR)dcb.EofChar, (UCHAR)dcb.ErrorChar, break_char_, (UCHAR)dcb.EvtChar,
				(UCHAR)dcb.XonChar, (UCHAR)dcb.XoffChar };
			bytes = sizeof(SerialChars);
			break;
		}
		case IOCTL_SET_HANDFLOW: {
			if (!need_in(sizeof(SerialHandflow))) return fail(ERROR_INVALID_PARAMETER);
			std::lock_guard<std::mutex> lock(mutex_);
			handflow_ = *(const SerialHandflow *)in;
			break;
		}
		case IOCTL_GET_HANDFLOW: {
			if (!need_out(sizeof(SerialHandflow))) return fail(ERROR_INSUFFICIENT_BUFFER);
			std::lock_guard<std::mutex> lock(mutex_);
			*(SerialHandflow *)out = handflow_;
			bytes = sizeof(SerialHandflow);
			break;
		}
		case IOCTL_SET_QUEUE_SIZE: {
			if (!need_in(sizeof(SerialQueueSize))) return fail(ERROR_INVALID_PARAMETER);
			auto *q = (const SerialQueueSize *)in;
			setup_comm(q->InSize, q->OutSize);
			break;
		}
		case IOCTL_PURGE:
			if (!need_in(sizeof(ULONG))) return fail(ERROR_INVALID_PARAMETER);
			purge(*(const ULONG *)in); // SERIAL_PURGE_* = PURGE_*
			break;
		case IOCTL_SET_WAIT_MASK:
			if (!need_in(sizeof(ULONG))) return fail(ERROR_INVALID_PARAMETER);
			set_comm_mask(*(const ULONG *)in);
			break;
		case IOCTL_GET_WAIT_MASK:
			if (!need_out(sizeof(ULONG))) return fail(ERROR_INSUFFICIENT_BUFFER);
			get_comm_mask((DWORD *)out);
			bytes = sizeof(ULONG);
			break;
		case IOCTL_GET_COMMSTATUS: {
			if (!need_out(sizeof(SerialStatus))) return fail(ERROR_INSUFFICIENT_BUFFER);
			DWORD errors = 0;
			COMSTAT st;
			clear_comm_error(&errors, &st);
			auto *s = (SerialStatus *)out;
			memset(s, 0, sizeof(*s));
			s->Errors = errors; // SERIAL_ERROR_QUEUEOVERRUN etc. share the CE_* bit values
			s->AmountInInQueue = st.cbInQue;
			s->AmountInOutQueue = st.cbOutQue;
			bytes = sizeof(SerialStatus);
			break;
		}
		case IOCTL_GET_MODEMSTATUS:
			if (!need_out(sizeof(ULONG))) return fail(ERROR_INSUFFICIENT_BUFFER);
			get_modem_status((DWORD *)out);
			bytes = sizeof(ULONG);
			break;
		case IOCTL_GET_DTRRTS: {
			if (!need_out(sizeof(ULONG))) return fail(ERROR_INSUFFICIENT_BUFFER);
			std::lock_guard<std::mutex> lock(mutex_);
			*(ULONG *)out = ((modem_lines_ & 1) ? kSerialDtrState : 0) | ((modem_lines_ & 2) ? kSerialRtsState : 0);
			bytes = sizeof(ULONG);
			break;
		}
		case IOCTL_SET_DTR: escape(SETDTR); break;
		case IOCTL_CLR_DTR: escape(CLRDTR); break;
		case IOCTL_SET_RTS: escape(SETRTS); break;
		case IOCTL_CLR_RTS: escape(CLRRTS); break;
		case IOCTL_SET_XON: escape(SETXON); break;
		case IOCTL_SET_XOFF: escape(SETXOFF); break;
		case IOCTL_SET_BREAK_ON: escape(SETBREAK); break;
		case IOCTL_SET_BREAK_OFF: escape(CLRBREAK); break;
		case IOCTL_IMMEDIATE_CHAR: {
			if (!need_in(1)) return fail(ERROR_INVALID_PARAMETER);
			DWORD n;
			write(in, 1, &n, nullptr);
			break;
		}
		case IOCTL_GET_PROPERTIES:
			if (!need_out(sizeof(COMMPROP))) return fail(ERROR_INSUFFICIENT_BUFFER);
			get_properties((COMMPROP *)out);
			bytes = sizeof(COMMPROP);
			break;
		case IOCTL_GET_STATS: {
			if (!need_out(sizeof(SerialPerfStats))) return fail(ERROR_INSUFFICIENT_BUFFER);
			std::lock_guard<std::mutex> lock(mutex_);
			auto *s = (SerialPerfStats *)out;
			memset(s, 0, sizeof(*s));
			s->ReceivedCount = (ULONG)rx_total_;
			s->TransmittedCount = (ULONG)tx_total_;
			s->BufferOverrunErrorCount = overruns_;
			bytes = sizeof(SerialPerfStats);
			break;
		}
		case IOCTL_CLEAR_STATS: {
			std::lock_guard<std::mutex> lock(mutex_);
			rx_total_ = tx_total_ = 0;
			overruns_ = 0;
			break;
		}
		case IOCTL_CONFIG_SIZE:
			if (!need_out(sizeof(ULONG))) return fail(ERROR_INSUFFICIENT_BUFFER);
			*(ULONG *)out = 0; // no provider-specific configuration
			bytes = sizeof(ULONG);
			break;
		case IOCTL_GET_MODEM_CONTROL:
			if (!need_out(sizeof(ULONG))) return fail(ERROR_INSUFFICIENT_BUFFER);
			{
				std::lock_guard<std::mutex> lock(mutex_);
				*(ULONG *)out = modem_lines_ & 3; // MCR bits: DTR = 1, RTS = 2
			}
			bytes = sizeof(ULONG);
			break;
		case IOCTL_SET_MODEM_CONTROL:
			if (!need_in(sizeof(ULONG))) return fail(ERROR_INVALID_PARAMETER);
			{
				std::lock_guard<std::mutex> lock(mutex_);
				modem_lines_ = *(const ULONG *)in & 3;
			}
			break;
		case IOCTL_RESET_DEVICE:
		case IOCTL_SET_FIFO_CONTROL:
		case IOCTL_LSRMST_INSERT:
		case IOCTL_XOFF_COUNTER:
		case IOCTL_SET_COMMCONFIG:
			break; // nothing to emulate
		case IOCTL_GET_COMMCONFIG:
		default:
			// Unknown to this emulation: answer like a driver that does not support it.
			return fail(ERROR_INVALID_FUNCTION);
	}

	if (returned) *returned = bytes;
	if (ov) {
		std::lock_guard<std::mutex> lock(mutex_);
		if (overlapped_) {
			ov->Internal = kStatusPending;
			complete_overlapped_now(ov, bytes);
		} else {
			ov->InternalHigh = bytes;
			ov->Internal = kStatusSuccess;
		}
	}
	SetLastError(ERROR_SUCCESS);
	return TRUE;
}

BOOL VirtualPort::cancel(bool calling_thread_only, OVERLAPPED *ov) {
	sync_pause();
	std::lock_guard<std::mutex> lock(mutex_);
	DWORD tid = GetCurrentThreadId();
	int cancelled = 0;
	for (auto *list : { &reads_, &waits_ }) {
		for (auto it = list->begin(); it != list->end();) {
			Request *r = *it;
			bool match = ov ? r->ov == ov : (!calling_thread_only || r->thread_id == tid);
			if (!match) {
				++it;
				continue;
			}
			it = list->erase(it);
			complete(r, kStatusCancelled, false);
			++cancelled;
		}
	}
	if (!calling_thread_only && cancelled == 0) {
		SetLastError(ERROR_NOT_FOUND);
		return FALSE;
	}
	return TRUE;
}

bool VirtualPort::cancel_synchronous(DWORD thread_id) {
	std::lock_guard<std::mutex> lock(mutex_);
	for (auto *list : { &reads_, &waits_ }) {
		for (auto it = list->begin(); it != list->end(); ++it) {
			Request *r = *it;
			if (r->ov || r->thread_id != thread_id) continue;
			list->erase(it);
			complete(r, kStatusCancelled, false);
			return true; // a thread blocks in one call at a time
		}
	}
	return false;
}

void VirtualPort::bind_completion_sink(CompletionSink sink) {
	std::lock_guard<std::mutex> lock(mutex_);
	sink_ = std::move(sink);
}

void VirtualPort::bind_completion_port(HANDLE port, ULONG_PTR key) {
	std::lock_guard<std::mutex> lock(mutex_);
	iocp_ = port;
	iocp_key_ = key;
}

void VirtualPort::set_notification_modes(UCHAR flags) {
	std::lock_guard<std::mutex> lock(mutex_);
	notification_modes_ = flags;
}

void VirtualPort::close() {
	{
		// What the game wrote before closing still arrives, even if the paced line is behind.
		std::lock_guard<std::mutex> lock(tx_mutex_);
		tx_closed_ = true;
		if (!tx_wire_.empty()) send_to_pipe(tx_wire_.data(), (DWORD)tx_wire_.size());
		tx_wire_.clear();
		tx_queued_ = 0;
		tx_moved_.notify_all();
	}
	{
		std::lock_guard<std::mutex> lock(mutex_);
		if (closing_) return;
		for (auto *list : { &reads_, &waits_ }) {
			while (!list->empty()) {
				Request *r = list->front();
				list->pop_front();
				complete(r, kStatusCancelled, false);
			}
		}
		closing_ = true;
	}
	logf("COM%d: closed by the game", number_);
	// The worker sees closing_, closes the pipe and exits on its own; never wait for it here
	// (CloseHandle may run under the loader lock).
	SetEvent(wake_);
}

} // namespace xsh
