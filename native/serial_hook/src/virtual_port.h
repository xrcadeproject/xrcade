// A COM port the game opened that XRCade claimed. The game gets a handle to an unnamed event
// object (so it can wait on the handle like on a file handle); every comm API the game calls on
// that handle is served here. The bytes travel through a named pipe client that a worker thread
// keeps connected to XRCade, reconnecting whenever XRCade's pipe server comes back.
#pragma once

#include "baud_config.h"
#include "paced_wire.h"
#include "pause_config.h"

#include <atomic>
#include <condition_variable>
#include <functional>
#include <list>
#include <memory>
#include <mutex>
#include <set>
#include <vector>

namespace xsh {

class VirtualPort {
public:
	// Creates the port and tries to connect to XRCade right away (the game usually writes its first
	// command immediately after opening). Returns nullptr only if no handle could be created.
	static std::shared_ptr<VirtualPort> create(int port, bool overlapped);
	~VirtualPort();

	int number() const { return number_; }
	// Handle for the game, which owns it. Null on failure.
	HANDLE new_handle() const;

	// With a routine (ReadFileEx/WriteFileEx) completion is an APC on the calling thread and the
	// event in ov is left alone.
	BOOL read(void *buf, DWORD n, DWORD *done, OVERLAPPED *ov, LPOVERLAPPED_COMPLETION_ROUTINE routine = nullptr);
	BOOL write(const void *buf, DWORD n, DWORD *done, OVERLAPPED *ov, LPOVERLAPPED_COMPLETION_ROUTINE routine = nullptr);
	bool overlapped() const { return overlapped_; }
	BOOL flush();
	BOOL wait_comm_event(DWORD *mask_out, OVERLAPPED *ov);
	BOOL set_comm_mask(DWORD mask);
	BOOL get_comm_mask(DWORD *mask);
	BOOL purge(DWORD flags);
	BOOL clear_comm_error(DWORD *errors, COMSTAT *stat);
	BOOL get_comm_state(DCB *dcb);
	BOOL set_comm_state(const DCB *dcb);
	BOOL get_comm_timeouts(COMMTIMEOUTS *t);
	BOOL set_comm_timeouts(const COMMTIMEOUTS *t);
	BOOL setup_comm(DWORD in_queue, DWORD out_queue);
	BOOL escape(DWORD func);
	BOOL get_modem_status(DWORD *status);
	BOOL get_properties(COMMPROP *prop);
	BOOL device_io_control(DWORD code, void *in, DWORD in_size, void *out, DWORD out_size, DWORD *returned, OVERLAPPED *ov);
	// CancelIo (calling thread only) / CancelIoEx (ov, or every request when ov is null).
	BOOL cancel(bool calling_thread_only, OVERLAPPED *ov);
	// CancelSynchronousIo: ends the blocking requests of one thread.
	bool cancel_synchronous(DWORD thread_id);
	void bind_completion_port(HANDLE port, ULONG_PTR key);
	// Thread pool I/O: called with every completion (NTSTATUS) while locks are held; must only queue.
	using CompletionSink = std::function<void(LONG status, DWORD bytes, OVERLAPPED *ov)>;
	void bind_completion_sink(CompletionSink sink);
	void set_notification_modes(UCHAR flags);
	// Completes everything pending as cancelled and stops the worker. Call it after the last handle
	// of the game was closed.
	void close();

private:
	struct Request;
	VirtualPort(int port, bool overlapped);

	void worker();
	bool try_connect(bool first);
	void disconnect(const char *why, DWORD err);
	void send_to_pipe(const void *buf, DWORD n);
	void on_data(const uint8_t *data, DWORD n, unsigned drains);
	void receive(const uint8_t *data, DWORD n); // mutex_ held
	ULONGLONG now_ms();
	LONGLONG now_ticks();
	void sync_pause();
	void drain_pipe();
	void cancel_pipe_read(); // pipe_mutex_ held
	double byte_ticks(); // mutex_ held; 0 = no baud override
	void pump_wires(); // worker: moves bytes whose time has come
	bool pacing_timeout(LONGLONG *relative_100ns); // worker: when pump_wires is due next

	// All of the following run with mutex_ held.
	bool service_read(Request *r, ULONGLONG now);
	void pump(ULONGLONG now);
	void raise_events(DWORD events, ULONGLONG now);
	void complete(Request *r, LONG status, bool synchronous);
	DWORD next_timeout(ULONGLONG now) const;
	BOOL finish_sync_or_pending(Request *r, std::unique_lock<std::mutex> &lock, DWORD *done);
	void complete_overlapped_now(OVERLAPPED *ov, DWORD bytes, LPOVERLAPPED_COMPLETION_ROUTINE routine = nullptr);

	const int number_;
	const bool overlapped_;
	HANDLE handle_ = nullptr; // unnamed manual-reset event; the game holds duplicates of it
	HANDLE wake_ = nullptr; // wakes the worker
	HANDLE thread_ = nullptr;

	std::mutex pipe_mutex_; // guards pipe_ against writers while the worker (dis)connects
	HANDLE pipe_ = INVALID_HANDLE_VALUE;
	OVERLAPPED pipe_read_ = {}; // the worker's read of pipe_, guarded by pipe_mutex_ like read_pending_
	bool read_pending_ = false;
	std::mutex resume_mutex_; // serializes resume handshakes, pipe drains and disconnect clearing

	// Bytes from the game, in order. Without a baud override they go straight to the pipe and the
	// wire stays empty; with one, the worker sends them at the chosen rate. Lock order: tx_mutex_,
	// then pipe_mutex_; never take mutex_ while holding tx_mutex_.
	std::mutex tx_mutex_;
	std::condition_variable tx_moved_;
	PacedWire tx_wire_;
	bool tx_closed_ = false;
	std::atomic<size_t> tx_queued_{ 0 }; // tx_wire_.size(), readable without the lock

	mutable std::mutex mutex_; // everything below
	PacedWire rx_wire_; // bytes from XRCade still "on the line" (baud override only)
	BaudConfig baud_config_;
	PauseClock pause_clock_;
	std::atomic<int> seen_resume_{ 0 };
	std::atomic<unsigned> drains_{ 0 }; // raised under mutex_
	DWORD logged_baud_ = 0;
	bool closing_ = false;
	bool connected_ = false;
	std::vector<uint8_t> rx_;
	size_t rx_head_ = 0, rx_count_ = 0;
	DWORD errors_ = 0;
	DWORD mask_ = 0, history_ = 0;
	DCB dcb_ = {};
	COMMTIMEOUTS timeouts_ = {};
	DWORD in_queue_ = 4096, out_queue_ = 4096;
	DWORD modem_lines_ = 0; // DTR/RTS as set by the game
	std::list<Request *> reads_, waits_;
	HANDLE iocp_ = nullptr;
	ULONG_PTR iocp_key_ = 0;
	CompletionSink sink_;
	UCHAR notification_modes_ = 0;
	bool logged_overflow_ = false;
	// State only reachable through serial IOCTLs.
	struct SerialHandflow {
		ULONG ControlHandShake, FlowReplace;
		LONG XonLimit, XoffLimit;
	} handflow_ = { 1 /* SERIAL_DTR_CONTROL */, 0x40 /* SERIAL_RTS_CONTROL */, 0, 0 };
	UCHAR break_char_ = 0;
	ULONGLONG rx_total_ = 0, tx_total_ = 0;
	ULONG overruns_ = 0;
	std::set<DWORD> logged_ioctls_; // each IOCTL code is logged once per port
};

} // namespace xsh
