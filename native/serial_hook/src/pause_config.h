// Pause clock and resume handshake published by XRCade for the current game process. The mapping
// exists while XRCade runs; a missing mapping means the game was never paused (or the serial hook
// was loaded after XRCade's last pause).
#pragma once

#include "common.h"

#include <atomic>
#include <mutex>

namespace xsh {

class PauseClock {
public:
	struct Shared {
		DWORD magic; // kMagic
		volatile LONG updates; // nonzero while a writer changes the fields below
		volatile LONG paused;
		LONG padding;
		volatile LONGLONG paused_total_ms;
		volatile LONGLONG paused_since_ms;
		volatile LONG resume_seq;
		volatile LONG ack_seq[256];
	};
	static constexpr DWORD kMagic = 0x32505358; // "XSP2"

	~PauseClock() { close(); }
	bool open_if_due();
	bool is_open() const { return view_.load(std::memory_order_acquire) != nullptr; }
	void close();
	ULONGLONG active_ms();
	LONGLONG active_ticks();
	int resume_seq();
	void acknowledge(int port);
	void clear_if_paused();

private:
	struct Snapshot {
		bool paused = false;
		LONGLONG total = 0;
		LONGLONG since = 0;
	};
	Snapshot snapshot() const;

	std::atomic<Shared *> view_{ nullptr };
	std::mutex open_mutex_;
	ULONGLONG retry_at_ = 0;
};

} // namespace xsh
