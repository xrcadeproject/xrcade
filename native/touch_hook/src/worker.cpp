// Turns XRCade's contact table into frames: what went down, moved or went up since the last look.
#include "frames.h"

#include <algorithm>
#include <cmath>
#include <cstdio>

namespace xth {

namespace {

constexpr ULONGLONG kGoneMs = 1000, kFindWindowMs = 250;
constexpr DWORD kTouchingWaitMs = 50, kBehindWaitMs = 8, kIdleWaitMs = 500;
constexpr int kMaxFramesWaiting = 64;
constexpr uint32_t kMaxMissedTaps = 4;
// Pointer ids are 16 bits. Windows counts up from 1, so ours come from the far end.
constexpr uint32_t kFirstId = 0xE000, kIdCount = 0x1000;

struct Wanted {
	uint32_t downs, down;
	float x, y, size;
	Way way;
};

struct Sent {
	bool down = false;
	bool silent = false; // a second finger while the mouse button is held
	uint32_t seen_downs = 0;
	uint32_t id = 0;
	HWND window = nullptr;
	Way way = Way::Pointer;
	Contact contact = {};
	Change change = Change::Move; // in the frame being built
	bool in_frame = false;
};

HANDLE g_changed = nullptr;
Sent g_sent[kSlots];
Wanted g_wanted[kSlots] = {};
uint32_t g_next_id = 0, g_next_frame = 0, g_primary = 0;
HWND g_window = nullptr;
uint32_t g_heartbeat = 0;
ULONGLONG g_heartbeat_time = 0, g_window_time = 0;

// Keeps the old table when XRCade was stopped while writing; its heartbeat then lifts everything.
void read_wanted() {
	for (int attempt = 0; attempt < 1000; ++attempt) {
		uint32_t before = g_block->sequence;
		if (before & 1) {
			YieldProcessor();
			continue;
		}
		MemoryBarrier();
		Wanted copy[kSlots];
		for (int i = 0; i < kSlots; ++i) {
			const Slot &s = g_block->slots[i];
			copy[i] = { s.downs, s.down, s.x, s.y, s.size, s.way };
		}
		MemoryBarrier();
		if (g_block->sequence != before) continue;
		std::copy(copy, copy + kSlots, g_wanted);
		return;
	}
}

bool xrcade_is_there() {
	ULONGLONG now = GetTickCount64();
	uint32_t beat = g_block->heartbeat;
	if (beat != g_heartbeat) {
		g_heartbeat = beat;
		g_heartbeat_time = now;
	}
	return beat != 0 && now - g_heartbeat_time < kGoneMs;
}

struct DpiOf {
	DPI_AWARENESS_CONTEXT old;
	explicit DpiOf(HWND window) : old(SetThreadDpiAwarenessContext(GetWindowDpiAwarenessContext(window))) {}
	~DpiOf() { SetThreadDpiAwarenessContext(old); }
};

bool usable(HWND window) { return window && IsWindowVisible(window) && !IsIconic(window); }

struct Largest {
	HWND window = nullptr;
	LONGLONG area = 0;
};

BOOL CALLBACK consider(HWND window, LPARAM param) {
	DWORD pid = 0;
	GetWindowThreadProcessId(window, &pid);
	if (pid != GetCurrentProcessId() || !usable(window) || GetWindow(window, GW_OWNER)) return TRUE;
	if (GetWindowLongPtrW(window, GWL_EXSTYLE) & WS_EX_TOOLWINDOW) return TRUE;
	RECT r = {};
	GetClientRect(window, &r);
	auto *largest = (Largest *)param;
	LONGLONG area = (LONGLONG)r.right * r.bottom;
	if (area > largest->area) *largest = { window, area };
	return TRUE;
}

void find_window() {
	ULONGLONG now = GetTickCount64();
	if (usable(g_window) && now - g_window_time < kFindWindowMs) return;
	g_window_time = now;
	Largest largest;
	EnumWindows(consider, (LPARAM)&largest);
	g_window = largest.window;
	g_block->window = g_window != nullptr;
}

// The child window at this place, as Windows would choose if nothing covered the game.
HWND child_at(HWND window, float x, float y) {
	RECT r = {};
	GetClientRect(window, &r);
	POINT at = { (LONG)(x * r.right), (LONG)(y * r.bottom) };
	MapWindowPoints(window, nullptr, &at, 1);
	for (int depth = 0; depth < 16; ++depth) {
		POINT client = at;
		ScreenToClient(window, &client);
		HWND child = ChildWindowFromPointEx(window, client, CWP_SKIPINVISIBLE | CWP_SKIPDISABLED | CWP_SKIPTRANSPARENT);
		DWORD pid = 0;
		if (!child || child == window) break;
		GetWindowThreadProcessId(child, &pid);
		if (pid != GetCurrentProcessId()) break;
		window = child;
	}
	return window;
}

void choose_target(Sent &sent, const Wanted &wanted) {
	HWND target = child_at(g_window, wanted.x, wanted.y);
	HWND registered = target;
	while (registered && !IsTouchWindow(registered, nullptr)) registered = registered == g_window ? nullptr : GetParent(registered);
	sent.way = wanted.way;
	if (wanted.way == Way::Automatic) sent.way = registered ? Way::Touch : Way::Pointer;
	sent.window = sent.way == Way::Touch && registered ? registered : target;
}

// Positions are shares of the game's whole client area, also when a child window takes the touch.
void place(Sent &sent, const Wanted &wanted) {
	RECT r = {};
	if (!usable(g_window) || !GetClientRect(g_window, &r) || !r.right || !r.bottom) return; // stays where it was
	Contact &c = sent.contact;
	auto pixel = [](float share, LONG length) {
		return (std::clamp)((LONG)std::floor(share * length), 0L, length - 1);
	};
	c.screen = { pixel(wanted.x, r.right), pixel(wanted.y, r.bottom) };
	ClientToScreen(g_window, &c.screen);
	c.client = c.screen;
	ScreenToClient(sent.window, &c.client);
	c.size = (std::max)(2L, (LONG)(wanted.size * (std::min)(r.right, r.bottom)));
}

bool any_down() {
	return std::any_of(g_sent, g_sent + kSlots, [](const Sent &s) { return s.down; });
}

bool mouse_in_use() {
	return std::any_of(g_sent, g_sent + kSlots, [](const Sent &s) { return s.down && s.way == Way::Mouse && !s.silent; });
}

void press(Sent &sent, const Wanted &wanted) {
	bool first = !any_down();
	if (sent.seen_downs != wanted.downs) ++sent.seen_downs;
	choose_target(sent, wanted);
	sent.silent = sent.way == Way::Mouse && mouse_in_use();
	sent.id = kFirstId + g_next_id++ % kIdCount;
	if (first) g_primary = sent.id;
	sent.contact.id = sent.id;
	sent.contact.primary = sent.id == g_primary;
	sent.down = true;
	sent.change = Change::Down;
}

// One frame per window. A press and its release are always two frames.
bool look(bool there) {
	bool changed = false, moved[kSlots] = {};
	for (int i = 0; i < kSlots; ++i) {
		Sent &sent = g_sent[i];
		const Wanted &wanted = g_wanted[i];
		sent.in_frame = false;
		if (!there) sent.seen_downs = wanted.downs;
		if (wanted.downs - sent.seen_downs > kMaxMissedTaps) sent.seen_downs = wanted.downs - kMaxMissedTaps;
		bool can_touch = there && g_window;
		bool new_press = wanted.downs != sent.seen_downs;
		if (sent.down) {
			sent.in_frame = true;
			bool lift = !can_touch || !wanted.down || new_press;
			sent.change = lift ? Change::Up : Change::Move;
		} else if (can_touch && (wanted.down || new_press)) {
			press(sent, wanted);
			sent.in_frame = true;
		}
		if (!sent.in_frame) continue;
		POINT before = sent.contact.screen;
		if (IsWindow(sent.window)) {
			DpiOf dpi(sent.window);
			place(sent, wanted);
		}
		moved[i] = before.x != sent.contact.screen.x || before.y != sent.contact.screen.y;
		changed |= sent.change != Change::Move;
	}

	LARGE_INTEGER counter;
	QueryPerformanceCounter(&counter);
	DWORD time = GetTickCount();
	bool done[kSlots] = {};
	for (int i = 0; i < kSlots; ++i) {
		if (!g_sent[i].in_frame || done[i]) continue;
		auto frame = std::make_shared<Frame>();
		frame->window = g_sent[i].window;
		frame->way = g_sent[i].way;
		bool news = false;
		for (int j = i; j < kSlots; ++j) {
			Sent &sent = g_sent[j];
			if (!sent.in_frame || done[j] || sent.window != frame->window || sent.way != frame->way) continue;
			done[j] = true;
			if (sent.silent) continue;
			sent.contact.change = sent.change;
			frame->contacts.push_back(sent.contact);
			news |= moved[j] || sent.change != Change::Move;
		}
		if (!news) continue;
		if (!IsWindow(frame->window)) continue;
		frame->time = time;
		frame->counter = (uint64_t)counter.QuadPart;
		{
			DpiOf dpi(frame->window);
			frame->desktop = { GetSystemMetrics(SM_XVIRTUALSCREEN), GetSystemMetrics(SM_YVIRTUALSCREEN) };
		}
		size_t batch = frame->way == Way::Touch ? touch_batch() : kSlots;
		for (size_t from = 0; from < frame->contacts.size(); from += batch) {
			auto part = std::make_shared<Frame>(*frame);
			part->id = ++g_next_frame;
			part->contacts.assign(frame->contacts.begin() + from,
					frame->contacts.begin() + (std::min)(from + batch, frame->contacts.size()));
			send(part);
		}
	}
	for (Sent &sent : g_sent)
		if (sent.in_frame && sent.change == Change::Up) sent.down = false;
	return changed;
}

DWORD WINAPI work(LPVOID) {
	for (;;) {
		bool there = xrcade_is_there();
		read_wanted();
		if (there) find_window();
		else g_block->window = 0;
		if (frames_waiting()) forget_closed_windows();
		bool behind;
		// Until nothing is left to press or lift, or the game has too much to fetch already.
		while (!(behind = frames_waiting() >= kMaxFramesWaiting) && look(there)) {}
		DWORD wait = behind ? kBehindWaitMs : any_down() ? kTouchingWaitMs : there ? kIdleWaitMs : INFINITE;
		WaitForSingleObject(g_changed, wait);
	}
}

} // namespace

void start_worker() {
	wchar_t name[64];
	swprintf_s(name, L"Local\\xrcade-touch-%lu-changed", GetCurrentProcessId());
	g_changed = CreateEventW(nullptr, FALSE, FALSE, name);
	HANDLE thread = CreateThread(nullptr, 0, work, nullptr, 0, nullptr);
	if (thread) CloseHandle(thread);
}

} // namespace xth
