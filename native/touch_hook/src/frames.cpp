// Posts frames to the game's window and turns our messages into touch messages when the game fetches
// them, which also tells how far the game is: GetPointer* must answer for the message the game works on,
// not for the newest position, and a move that still waits can take the newest position instead of a
// second message.
#include "frames.h"

#include <algorithm>
#include <deque>
#include <map>
#include <set>

namespace xth {

namespace {

struct Posted {
	HWND window;
	uint32_t serial;
	UINT message;
	WPARAM wparam;
	LPARAM lparam;
	FramePtr frame;
	size_t index;
};

struct OpenTouch {
	FramePtr frame;
	size_t read = 0;
};

// Real HTOUCHINPUT values are 32-bit user handles.
constexpr uint64_t kTouchHandleTag = 0x5852544F00000000;
constexpr size_t kMaxOpen = 64, kMaxSeen = 256;

SRWLOCK g_lock = SRWLOCK_INIT;
std::deque<Posted> g_posted;
std::map<HWND, std::deque<FramePtr>> g_touch_queue; // a WM_TOUCH gets its frame when it is fetched
std::map<HWND, std::vector<FramePtr>> g_moves; // frames since the last press or release, moves only
std::map<uint64_t, OpenTouch> g_open;
std::map<uint32_t, Seen> g_seen;
std::set<DWORD> g_followed_threads;
uint32_t g_touch_serial = 0;
int g_frames_waiting = 0;
size_t g_touch_batch = kSlots;
uint32_t g_serial = 0;
thread_local bool t_game_is_fetching = false;
// Windows does not let anybody post WM_TOUCH or WM_POINTER*, nor a message hook turn another message
// into one. So this one is posted, and changed after GetMessage or PeekMessage gave it to the game.
const UINT g_token = RegisterWindowMessageW(L"xrcade-touch");

void start(const FramePtr &frame) {
	if (frame->started) return;
	frame->started = true;
	--g_frames_waiting;
}

void open_touch(uint64_t handle, HWND window) {
	auto &queue = g_touch_queue[window];
	if (queue.empty()) return;
	start(queue.front());
	g_open[handle].frame = queue.front();
	queue.pop_front();
	while (g_open.size() > kMaxOpen) g_open.erase(g_open.begin()); // the game never closes its handles
}

// Turns our message into the one the game expects. A look that leaves it in the queue changes nothing.
void fetched(MSG &message, bool removed) {
	bool ours = message.message == g_token;
	bool mouse = message.message == WM_MOUSEMOVE || message.message == WM_LBUTTONDOWN || message.message == WM_LBUTTONUP;
	if (!ours && !mouse) return;
	Lock lock;
	auto found = std::find_if(g_posted.begin(), g_posted.end(), [&](const Posted &p) {
		if (p.window != message.hwnd) return false;
		return ours ? p.serial == message.wParam : p.message == message.message && p.wparam == message.wParam && p.lparam == message.lParam;
	});
	if (found == g_posted.end()) return; // the real mouse
	Posted posted = *found;
	message.message = posted.message;
	message.wParam = posted.wparam;
	message.lParam = posted.lparam;
	if (!removed) return;
	found = g_posted.erase(found);
	// Older ones went to a message loop that threw them away.
	auto lost = [&](const Posted &p) {
		if (!ours || p.window != message.hwnd || p.message < WM_TOUCH) return false;
		start(p.frame);
		return true;
	};
	g_posted.erase(std::remove_if(g_posted.begin(), found, lost), found);
	g_block->waiting = (uint32_t)g_posted.size();

	if (posted.message == WM_TOUCH) {
		open_touch((uint64_t)posted.lparam, message.hwnd);
		auto open = g_open.find((uint64_t)posted.lparam);
		if (open != g_open.end()) message.wParam = open->second.frame->contacts.size();
		return;
	}
	start(posted.frame);
	const Contact &contact = posted.frame->contacts[posted.index];
	if (mouse) {
		message.lParam = MAKELPARAM(contact.client.x, contact.client.y);
		return;
	}
	bool leaves_out = posted.frame->skipped && message.message != WM_POINTERENTER && message.message != WM_POINTERLEAVE;
	if (leaves_out) message.message = WM_NULL;
	message.lParam = MAKELPARAM(contact.screen.x, contact.screen.y);
	g_seen[contact.id] = { posted.frame, posted.index };
	while (g_seen.size() > kMaxSeen) g_seen.erase(g_seen.begin());
}

// Menus and window dragging run a message loop inside Windows, which our GetMessage hook does not see.
void deliver_to_window(MSG message) {
	fetched(message, true);
	if (message.message == g_token || message.message == WM_NULL) return;
	bool unicode = IsWindowUnicode(message.hwnd);
	auto proc = (WNDPROC)(unicode ? GetWindowLongPtrW(message.hwnd, GWLP_WNDPROC) : GetWindowLongPtrA(message.hwnd, GWLP_WNDPROC));
	(unicode ? CallWindowProcW : CallWindowProcA)(proc, message.hwnd, message.message, message.wParam, message.lParam);
}

LRESULT CALLBACK on_message(int code, WPARAM how, LPARAM param) {
	if (code == HC_ACTION) {
		MSG &message = *(MSG *)param;
		bool removed = (how & PM_REMOVE) != 0;
		if (message.message != g_token)
			fetched(message, removed);
		else if (removed && !t_game_is_fetching)
			deliver_to_window(message);
	}
	return CallNextHookEx(nullptr, code, how, param);
}

bool follow_thread_of(HWND window) {
	DWORD thread = GetWindowThreadProcessId(window, nullptr);
	if (!thread) return false;
	if (g_followed_threads.count(thread)) return true;
	if (!SetWindowsHookExW(WH_GETMESSAGE, on_message, nullptr, thread)) return false;
	g_followed_threads.insert(thread);
	return true;
}

bool post(const FramePtr &frame, size_t index, UINT message, WPARAM wparam, LPARAM lparam) {
	uint32_t serial = ++g_serial;
	g_posted.push_back({ frame->window, serial, message, wparam, lparam, frame, index });
	BOOL ok = frame->way == Way::Mouse ? PostMessageW(frame->window, message, wparam, lparam)
									   : PostMessageW(frame->window, g_token, serial, 0);
	if (ok) return true;
	g_posted.pop_back();
	g_block->errors = g_block->errors + 1;
	return false;
}

bool post_touch(const FramePtr &frame) {
	uint64_t handle = kTouchHandleTag | ++g_touch_serial;
	return post(frame, 0, WM_TOUCH, frame->contacts.size(), (LPARAM)handle);
}

void post_pointers(const FramePtr &frame) {
	for (size_t i = 0; i < frame->contacts.size(); ++i) {
		const Contact &c = frame->contacts[i];
		WORD flags = POINTER_MESSAGE_FLAG_CONFIDENCE | (c.primary ? POINTER_MESSAGE_FLAG_PRIMARY : 0);
		if (c.change != Change::Up)
			flags |= POINTER_MESSAGE_FLAG_INRANGE | POINTER_MESSAGE_FLAG_INCONTACT | POINTER_MESSAGE_FLAG_FIRSTBUTTON;
		if (c.change == Change::Down) flags |= POINTER_MESSAGE_FLAG_NEW;
		WPARAM wparam = MAKEWPARAM(c.id, flags);
		LPARAM lparam = MAKELPARAM(c.screen.x, c.screen.y);
		if (c.change == Change::Down) post(frame, i, WM_POINTERENTER, wparam, lparam);
		UINT message = c.change == Change::Down ? WM_POINTERDOWN : c.change == Change::Up ? WM_POINTERUP : WM_POINTERUPDATE;
		post(frame, i, message, wparam, lparam);
		if (c.change == Change::Up) post(frame, i, WM_POINTERLEAVE, wparam, lparam);
	}
}

void post_mouse(const FramePtr &frame) {
	const Contact &c = frame->contacts[0];
	LPARAM at = MAKELPARAM(c.client.x, c.client.y);
	if (c.change != Change::Move) post(frame, 0, WM_MOUSEMOVE, c.change == Change::Up ? MK_LBUTTON : 0, at);
	UINT message = c.change == Change::Down ? WM_LBUTTONDOWN : c.change == Change::Up ? WM_LBUTTONUP : WM_MOUSEMOVE;
	post(frame, 0, message, c.change == Change::Up ? 0 : MK_LBUTTON, at);
}

bool only_moves(const Frame &frame) {
	return std::all_of(frame.contacts.begin(), frame.contacts.end(), [](const Contact &c) { return c.change == Change::Move; });
}

bool same_contacts(const Frame &a, const Frame &b) {
	return a.way == b.way && a.contacts.size() == b.contacts.size()
			&& std::equal(a.contacts.begin(), a.contacts.end(), b.contacts.begin(),
					[](const Contact &x, const Contact &y) { return x.id == y.id; });
}

} // namespace

Lock::Lock() { AcquireSRWLockExclusive(&g_lock); }
Lock::~Lock() { ReleaseSRWLockExclusive(&g_lock); }

void send(const FramePtr &frame) {
	Lock lock;
	if (!follow_thread_of(frame->window)) {
		g_block->errors = g_block->errors + 1;
		return;
	}
	auto &moves = g_moves[frame->window];
	moves.erase(std::remove_if(moves.begin(), moves.end(), [](const FramePtr &f) { return f->started; }), moves.end());
	if (!only_moves(*frame)) {
		moves.clear();
	} else {
		for (const FramePtr &waiting : moves) {
			if (!same_contacts(*waiting, *frame)) continue;
			waiting->contacts = frame->contacts;
			waiting->time = frame->time;
			waiting->counter = frame->counter;
			g_block->coalesced = g_block->coalesced + 1;
			return;
		}
		moves.push_back(frame);
	}
	++g_frames_waiting;
	g_block->frames = g_block->frames + 1;
	g_block->way = frame->way;
	if (frame->way == Way::Touch) {
		g_touch_queue[frame->window].push_back(frame);
		if (!post_touch(frame)) {
			g_touch_queue[frame->window].pop_back();
			start(frame);
		}
	} else {
		if (frame->way == Way::Pointer)
			post_pointers(frame);
		else
			post_mouse(frame);
		if (g_posted.empty() || g_posted.back().frame != frame) start(frame); // nothing could be posted
	}
	g_block->waiting = (uint32_t)g_posted.size();
}

int frames_waiting() {
	Lock lock;
	return g_frames_waiting;
}

void forget_closed_windows() {
	Lock lock;
	auto closed = [](const Posted &p) {
		if (IsWindow(p.window)) return false;
		start(p.frame);
		return true;
	};
	g_posted.erase(std::remove_if(g_posted.begin(), g_posted.end(), closed), g_posted.end());
	for (auto queue = g_touch_queue.begin(); queue != g_touch_queue.end();)
		queue = IsWindow(queue->first) ? std::next(queue) : g_touch_queue.erase(queue);
	for (auto moves = g_moves.begin(); moves != g_moves.end();)
		moves = IsWindow(moves->first) ? std::next(moves) : g_moves.erase(moves);
	g_block->waiting = (uint32_t)g_posted.size();
}

bool find_pointer(uint32_t id, Seen *out) {
	auto seen = g_seen.find(id);
	if (seen == g_seen.end()) return false;
	*out = seen->second;
	return true;
}

void skip_frame(uint32_t pointer_id) {
	Seen seen;
	if (find_pointer(pointer_id, &seen)) seen.frame->skipped = true;
}

void game_fetches(bool fetching) { t_game_is_fetching = fetching; }

void game_fetched(MSG *message, bool removed) {
	if (message->message == g_token) fetched(*message, removed);
}

bool is_touch_handle(HTOUCHINPUT handle) {
	return ((uint64_t)handle & 0xFFFFFFFF00000000) == kTouchHandleTag;
}

bool read_touch(HTOUCHINPUT handle, UINT capacity, FramePtr *frame) {
	auto open = g_open.find((uint64_t)handle);
	if (open == g_open.end()) return false;
	*frame = open->second.frame;
	open->second.read = (std::max)(open->second.read, (std::min)((size_t)capacity, (*frame)->contacts.size()));
	return true;
}

bool close_touch(HTOUCHINPUT handle) {
	auto open = g_open.find((uint64_t)handle);
	if (open == g_open.end()) return false;
	OpenTouch touch = open->second;
	g_open.erase(open);
	size_t read = touch.read, count = touch.frame->contacts.size();
	if (read == 0 || read == count) return true;
	// The game has room for fewer contacts than one message holds: the others follow in their own
	// message, before anything that already waits, and later frames come in parts of that size.
	g_touch_batch = read;
	auto rest = std::make_shared<Frame>(*touch.frame);
	rest->contacts.erase(rest->contacts.begin(), rest->contacts.begin() + read);
	rest->started = false;
	++g_frames_waiting;
	g_touch_queue[rest->window].push_front(rest);
	if (!post_touch(rest)) {
		g_touch_queue[rest->window].pop_front();
		start(rest);
	}
	return true;
}

size_t touch_batch() {
	Lock lock;
	return g_touch_batch;
}

} // namespace xth
