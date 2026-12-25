#include "real_port.h"

#include "baud_config.h"

#include <atomic>
#include <map>
#include <mutex>
#include <unordered_map>

namespace xsh {

class RealPort {
public:
	explicit RealPort(int number) : number(number) {}
	const int number;
	BaudConfig config;
	std::mutex mutex; // everything below
	DWORD game_baud = 0; // rate the game set last
	DWORD driver_baud = 0; // override in effect, 0 = the driver runs at the game's rate
	DWORD logged = ~0u;
};

namespace {

constexpr DWORD kIoctlSetBaudRate = 0x1B0004, kIoctlGetBaudRate = 0x1B0050;

SRWLOCK g_lock = SRWLOCK_INIT;
std::unordered_map<HANDLE, std::shared_ptr<RealPort>> g_real;
std::atomic<int> g_count{ 0 };
// A driver keeps its rate after the port is closed. Remember what the game set, so that a reopened
// port does not show it our override.
struct Rates { DWORD game, driver; };
std::map<int, Rates> g_last;

// Set while we call the original functions: they may call each other through the hooks, and those
// inner calls must see the driver as it is.
thread_local int t_in_driver = 0;
struct InDriver {
	InDriver() { ++t_in_driver; }
	~InDriver() { --t_in_driver; }
};

void remember(RealPort &p) {
	AcquireSRWLockExclusive(&g_lock);
	g_last[p.number] = { p.game_baud, p.driver_baud };
	ReleaseSRWLockExclusive(&g_lock);
}

// The driver just accepted the game's own rate; put the override on top. Whatever happens here,
// the game's call has already succeeded.
void apply_override(RealPort &p, HANDLE h, DWORD game_baud) {
	DWORD saved = GetLastError();
	std::lock_guard<std::mutex> lock(p.mutex);
	DWORD want = p.config.value();
	p.game_baud = game_baud;
	p.driver_baud = 0;
	if (want && want != game_baud) {
		DCB game = { sizeof(DCB) };
		if (g_orig.GetCommState(h, &game)) {
			DCB fast = game;
			fast.BaudRate = want;
			if (g_orig.SetCommState(h, &fast)) {
				p.driver_baud = want;
			} else {
				DWORD err = GetLastError();
				game.BaudRate = game_baud;
				g_orig.SetCommState(h, &game); // some drivers leave a half-applied state behind
				if (p.logged != want)
					logf("COM%d: the driver rejected the experimental baud rate %lu (error %lu); staying at the game's %lu",
							p.number, want, err, game_baud);
			}
		}
	}
	if (p.driver_baud && p.logged != want)
		logf("COM%d: experimental baud override: the real port runs at %lu, the game set %lu", p.number, want, game_baud);
	if (!want && p.logged != ~0u && p.logged != 0) logf("COM%d: experimental baud override off", p.number);
	p.logged = want;
	remember(p);
	SetLastError(saved);
}

// Rate to show the game instead of the driver's.
DWORD visible_baud(RealPort &p, DWORD driver) {
	std::lock_guard<std::mutex> lock(p.mutex);
	return p.driver_baud && driver == p.driver_baud ? p.game_baud : driver;
}

// Waits for an overlapped request without consuming its event.
bool wait_done(OVERLAPPED *ov) {
	for (int i = 0; i < 1000; ++i) {
		if (HasOverlappedIoCompleted(ov)) return true;
		Sleep(1);
	}
	return false;
}

} // namespace

void track_real_port(int port, HANDLE h) {
	DWORD saved = GetLastError();
	auto p = std::make_shared<RealPort>(port);
	if (p->config.open(real_baud_name(port))) {
		AcquireSRWLockExclusive(&g_lock);
		auto last = g_last.find(port);
		if (last != g_last.end()) {
			p->game_baud = last->second.game;
			p->driver_baud = last->second.driver;
		}
		g_real[h] = p;
		g_count.store((int)g_real.size(), std::memory_order_release);
		ReleaseSRWLockExclusive(&g_lock);
		logf("COM%d: real port with an experimental baud override configured (%lu)", port, p->config.value());
	}
	SetLastError(saved);
}

std::shared_ptr<RealPort> find_real_port(HANDLE h) {
	if (g_count.load(std::memory_order_acquire) == 0 || t_in_driver) return nullptr;
	AcquireSRWLockShared(&g_lock);
	auto it = g_real.find(h);
	auto p = it == g_real.end() ? nullptr : it->second;
	ReleaseSRWLockShared(&g_lock);
	return p;
}

void forget_real_port(HANDLE h) {
	if (g_count.load(std::memory_order_acquire) == 0) return;
	AcquireSRWLockExclusive(&g_lock);
	g_real.erase(h);
	g_count.store((int)g_real.size(), std::memory_order_release);
	ReleaseSRWLockExclusive(&g_lock);
}

void alias_real_port(HANDLE h, HANDLE duplicate) {
	auto p = find_real_port(h);
	if (!p) return;
	AcquireSRWLockExclusive(&g_lock);
	g_real[duplicate] = p;
	g_count.store((int)g_real.size(), std::memory_order_release);
	ReleaseSRWLockExclusive(&g_lock);
}

BOOL real_set_comm_state(RealPort &p, HANDLE h, DCB *dcb) {
	InDriver guard;
	// The game's own rate goes first: if the driver refuses it, the game sees exactly that.
	if (!g_orig.SetCommState(h, dcb)) return FALSE;
	apply_override(p, h, dcb->BaudRate);
	return TRUE;
}

BOOL real_get_comm_state(RealPort &p, HANDLE h, DCB *dcb) {
	InDriver guard;
	if (!g_orig.GetCommState(h, dcb)) return FALSE;
	dcb->BaudRate = visible_baud(p, dcb->BaudRate);
	return TRUE;
}

BOOL real_set_comm_config(RealPort &p, HANDLE h, COMMCONFIG *cc, DWORD size) {
	InDriver guard;
	if (!g_orig.SetCommConfig(h, cc, size)) return FALSE;
	apply_override(p, h, cc->dcb.BaudRate);
	return TRUE;
}

BOOL real_get_comm_config(RealPort &p, HANDLE h, COMMCONFIG *cc, DWORD *size) {
	InDriver guard;
	if (!g_orig.GetCommConfig(h, cc, size)) return FALSE;
	if (cc) cc->dcb.BaudRate = visible_baud(p, cc->dcb.BaudRate);
	return TRUE;
}

BOOL real_device_io_control(RealPort &p, HANDLE h, DWORD code, void *in, DWORD in_size, void *out, DWORD out_size,
		DWORD *returned, OVERLAPPED *ov) {
	InDriver guard;
	bool set = code == kIoctlSetBaudRate && in && in_size >= sizeof(DWORD);
	bool get = code == kIoctlGetBaudRate && out && out_size >= sizeof(DWORD);
	DWORD game_baud = set ? *(const DWORD *)in : 0;
	BOOL ok = g_orig.DeviceIoControl(h, code, in, in_size, out, out_size, returned, ov);
	if (!set && !get) return ok;
	DWORD err = GetLastError();
	bool done = ok || (err == ERROR_IO_PENDING && ov && wait_done(ov) && ov->Internal == 0);
	if (done) {
		if (set) apply_override(p, h, game_baud);
		else *(DWORD *)out = visible_baud(p, *(DWORD *)out);
	}
	SetLastError(err);
	return ok;
}

} // namespace xsh
