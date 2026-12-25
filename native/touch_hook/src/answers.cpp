// The functions a game reads touch with. Calls about our contacts are answered here, every other call
// goes on to Windows (or to whoever hooked it before us).
#include "frames.h"

#include <MinHook.h>

#include <algorithm>
#include <cstdio>

namespace xth {

namespace {

// Stands for our touch screen where a game wants a device handle.
const HANDLE kDevice = (HANDLE)(uintptr_t)0x58525443;
constexpr LONG kHimetricPerInch = 2540, kDpi = 96;
constexpr UINT32 kPressure = 512, kOrientation = 90;

#define XTH_FUNCTIONS(X) \
	X(GetTouchInputInfo) X(CloseTouchInputHandle) X(GetPointerType) X(GetPointerInfo) X(GetPointerTouchInfo) \
	X(GetPointerFrameInfo) X(GetPointerFrameTouchInfo) X(GetPointerInfoHistory) X(GetPointerTouchInfoHistory) \
	X(GetPointerFrameInfoHistory) X(GetPointerFrameTouchInfoHistory) X(SkipPointerFrameMessages) X(GetPointerCursorId) \
	X(GetPointerDevice) X(GetPointerDeviceRects) X(GetSystemMetrics) X(GetMessageW) X(GetMessageA) X(PeekMessageW) \
	X(PeekMessageA)

#define XTH_ORIGINAL(name) decltype(&::name) o_##name = nullptr;
XTH_FUNCTIONS(XTH_ORIGINAL)
#undef XTH_ORIGINAL

BOOL fail(DWORD error) {
	SetLastError(error);
	return FALSE;
}

LONG himetric(LONG pixels) { return MulDiv(pixels, kHimetricPerInch, kDpi); }

void fill(const Frame &frame, const Contact &c, POINTER_INFO *out) {
	POINTER_INFO p = {};
	p.pointerType = PT_TOUCH;
	p.pointerId = c.id;
	p.frameId = frame.id;
	p.pointerFlags = POINTER_FLAG_CONFIDENCE | (c.primary ? POINTER_FLAG_PRIMARY : 0);
	if (c.change != Change::Up) p.pointerFlags |= POINTER_FLAG_INRANGE | POINTER_FLAG_INCONTACT | POINTER_FLAG_FIRSTBUTTON;
	switch (c.change) {
		case Change::Down:
			p.pointerFlags |= POINTER_FLAG_NEW | POINTER_FLAG_DOWN;
			p.ButtonChangeType = POINTER_CHANGE_FIRSTBUTTON_DOWN;
			break;
		case Change::Move: p.pointerFlags |= POINTER_FLAG_UPDATE; break;
		case Change::Up:
			p.pointerFlags |= POINTER_FLAG_UP;
			p.ButtonChangeType = POINTER_CHANGE_FIRSTBUTTON_UP;
			break;
	}
	p.sourceDevice = kDevice;
	p.hwndTarget = frame.window;
	p.ptPixelLocation = p.ptPixelLocationRaw = c.screen;
	p.ptHimetricLocation = { himetric(c.screen.x - frame.desktop.x), himetric(c.screen.y - frame.desktop.y) };
	p.ptHimetricLocationRaw = p.ptHimetricLocation;
	p.dwTime = frame.time;
	p.PerformanceCount = frame.counter;
	p.historyCount = 1;
	*out = p;
}

void fill(const Frame &frame, const Contact &c, POINTER_TOUCH_INFO *out) {
	POINTER_TOUCH_INFO t = {};
	fill(frame, c, &t.pointerInfo);
	t.touchMask = TOUCH_MASK_CONTACTAREA | TOUCH_MASK_ORIENTATION | TOUCH_MASK_PRESSURE;
	LONG half = c.size / 2;
	t.rcContact = t.rcContactRaw = { c.screen.x - half, c.screen.y - half, c.screen.x - half + c.size, c.screen.y - half + c.size };
	t.orientation = kOrientation;
	t.pressure = c.change == Change::Up ? 0 : kPressure;
	*out = t;
}

template <typename Info>
BOOL one_pointer(const Seen &seen, Info *out) {
	if (!out) return fail(ERROR_INVALID_PARAMETER);
	fill(*seen.frame, seen.frame->contacts[seen.index], out);
	return TRUE;
}

// No history is kept, so every history has one entry: the newest.
template <typename Info>
BOOL pointer_history(const Seen &seen, UINT32 *entries, Info *out) {
	if (!entries || (*entries && !out)) return fail(ERROR_INVALID_PARAMETER);
	if (*entries) fill(*seen.frame, seen.frame->contacts[seen.index], out);
	*entries = 1;
	return TRUE;
}

template <typename Info>
BOOL whole_frame(const Seen &seen, UINT32 *count, Info *out) {
	if (!count || (*count && !out)) return fail(ERROR_INVALID_PARAMETER);
	const auto &contacts = seen.frame->contacts;
	for (UINT32 i = 0; i < *count && i < contacts.size(); ++i) fill(*seen.frame, contacts[i], &out[i]);
	*count = (UINT32)contacts.size();
	return TRUE;
}

template <typename Info>
BOOL frame_history(const Seen &seen, UINT32 *entries, UINT32 *count, Info *out) {
	if (!entries) return fail(ERROR_INVALID_PARAMETER);
	UINT32 none = 0;
	BOOL ok = whole_frame(seen, count && !*entries ? &none : count, out);
	if (count && !*entries) *count = none;
	*entries = 1;
	return ok;
}

BOOL WINAPI h_GetTouchInputInfo(HTOUCHINPUT handle, UINT capacity, PTOUCHINPUT out, int size) {
	if (!is_touch_handle(handle)) return o_GetTouchInputInfo(handle, capacity, out, size);
	if (size != sizeof(TOUCHINPUT) || !out || !capacity) return fail(ERROR_INVALID_PARAMETER);
	Lock lock;
	FramePtr frame;
	if (!read_touch(handle, capacity, &frame)) return fail(ERROR_INVALID_HANDLE);
	for (size_t i = 0; i < capacity && i < frame->contacts.size(); ++i) {
		const Contact &c = frame->contacts[i];
		TOUCHINPUT t = {};
		t.x = c.screen.x * 100;
		t.y = c.screen.y * 100;
		t.hSource = kDevice;
		t.dwID = c.id;
		t.dwFlags = c.change == Change::Down ? TOUCHEVENTF_DOWN | TOUCHEVENTF_INRANGE
				: c.change == Change::Move	 ? TOUCHEVENTF_MOVE | TOUCHEVENTF_INRANGE
											 : TOUCHEVENTF_UP;
		if (c.primary) t.dwFlags |= TOUCHEVENTF_PRIMARY;
		t.dwMask = TOUCHINPUTMASKF_CONTACTAREA | TOUCHINPUTMASKF_TIMEFROMSYSTEM;
		t.dwTime = frame->time;
		t.cxContact = t.cyContact = c.size * 100;
		out[i] = t;
	}
	return TRUE;
}

BOOL WINAPI h_CloseTouchInputHandle(HTOUCHINPUT handle) {
	if (!is_touch_handle(handle)) return o_CloseTouchInputHandle(handle);
	Lock lock;
	return close_touch(handle) ? TRUE : fail(ERROR_INVALID_HANDLE);
}

// Runs the answer when the pointer is ours, else the original function.
#define XTH_ANSWER(name, id, args, answer) \
	{ \
		{ \
			Lock lock; \
			Seen seen; \
			if (find_pointer(id, &seen)) return answer; \
		} \
		return o_##name args; \
	}

BOOL WINAPI h_GetPointerType(UINT32 id, POINTER_INPUT_TYPE *type)
	XTH_ANSWER(GetPointerType, id, (id, type), type ? (*type = PT_TOUCH, TRUE) : fail(ERROR_INVALID_PARAMETER))
BOOL WINAPI h_GetPointerInfo(UINT32 id, POINTER_INFO *out)
	XTH_ANSWER(GetPointerInfo, id, (id, out), one_pointer(seen, out))
BOOL WINAPI h_GetPointerTouchInfo(UINT32 id, POINTER_TOUCH_INFO *out)
	XTH_ANSWER(GetPointerTouchInfo, id, (id, out), one_pointer(seen, out))
BOOL WINAPI h_GetPointerFrameInfo(UINT32 id, UINT32 *count, POINTER_INFO *out)
	XTH_ANSWER(GetPointerFrameInfo, id, (id, count, out), whole_frame(seen, count, out))
BOOL WINAPI h_GetPointerFrameTouchInfo(UINT32 id, UINT32 *count, POINTER_TOUCH_INFO *out)
	XTH_ANSWER(GetPointerFrameTouchInfo, id, (id, count, out), whole_frame(seen, count, out))
BOOL WINAPI h_GetPointerInfoHistory(UINT32 id, UINT32 *entries, POINTER_INFO *out)
	XTH_ANSWER(GetPointerInfoHistory, id, (id, entries, out), pointer_history(seen, entries, out))
BOOL WINAPI h_GetPointerTouchInfoHistory(UINT32 id, UINT32 *entries, POINTER_TOUCH_INFO *out)
	XTH_ANSWER(GetPointerTouchInfoHistory, id, (id, entries, out), pointer_history(seen, entries, out))
BOOL WINAPI h_GetPointerFrameInfoHistory(UINT32 id, UINT32 *entries, UINT32 *count, POINTER_INFO *out)
	XTH_ANSWER(GetPointerFrameInfoHistory, id, (id, entries, count, out), frame_history(seen, entries, count, out))
BOOL WINAPI h_GetPointerFrameTouchInfoHistory(UINT32 id, UINT32 *entries, UINT32 *count, POINTER_TOUCH_INFO *out)
	XTH_ANSWER(GetPointerFrameTouchInfoHistory, id, (id, entries, count, out), frame_history(seen, entries, count, out))
BOOL WINAPI h_SkipPointerFrameMessages(UINT32 id)
	XTH_ANSWER(SkipPointerFrameMessages, id, (id), (skip_frame(id), TRUE))
BOOL WINAPI h_GetPointerCursorId(UINT32 id, UINT32 *cursor)
	XTH_ANSWER(GetPointerCursorId, id, (id, cursor), cursor ? (*cursor = 0, TRUE) : fail(ERROR_INVALID_PARAMETER))

RECT desktop() {
	int x = o_GetSystemMetrics(SM_XVIRTUALSCREEN), y = o_GetSystemMetrics(SM_YVIRTUALSCREEN);
	return { x, y, x + o_GetSystemMetrics(SM_CXVIRTUALSCREEN), y + o_GetSystemMetrics(SM_CYVIRTUALSCREEN) };
}

BOOL WINAPI h_GetPointerDevice(HANDLE device, POINTER_DEVICE_INFO *out) {
	if (device != kDevice) return o_GetPointerDevice(device, out);
	if (!out) return fail(ERROR_INVALID_PARAMETER);
	*out = {};
	out->displayOrientation = DISPLAYCONFIG_ROTATION_IDENTITY;
	out->device = kDevice;
	out->pointerDeviceType = POINTER_DEVICE_TYPE_TOUCH;
	out->monitor = MonitorFromPoint({ 0, 0 }, MONITOR_DEFAULTTOPRIMARY);
	out->maxActiveContacts = kSlots;
	wcscpy_s(out->productString, L"XRCade touch screen");
	return TRUE;
}

BOOL WINAPI h_GetPointerDeviceRects(HANDLE device, RECT *device_rect, RECT *display_rect) {
	if (device != kDevice) return o_GetPointerDeviceRects(device, device_rect, display_rect);
	if (!device_rect || !display_rect) return fail(ERROR_INVALID_PARAMETER);
	RECT d = desktop();
	*display_rect = d;
	*device_rect = { 0, 0, himetric(d.right - d.left), himetric(d.bottom - d.top) };
	return TRUE;
}

// XRCade holds this event while a cabinet wants its game to see a touch screen. By name of the program
// and not in the shared memory, because games ask once, right after they start.
bool pretends_touch_screen() {
	static volatile LONG pretends = 0;
	if (pretends) return true;
	wchar_t path[MAX_PATH] = {}, name[MAX_PATH + 32];
	GetModuleFileNameW(nullptr, path, MAX_PATH - 1);
	const wchar_t *slash = wcsrchr(path, L'\\');
	wchar_t *exe = slash ? path + (slash - path) + 1 : path;
	CharLowerW(exe);
	swprintf_s(name, L"Local\\xrcade-touch-screen-%s", exe);
	DWORD error = GetLastError();
	HANDLE event = OpenEventW(SYNCHRONIZE, FALSE, name);
	SetLastError(error);
	if (!event) return false;
	CloseHandle(event);
	pretends = 1;
	return true;
}

int WINAPI h_GetSystemMetrics(int index) {
	int value = o_GetSystemMetrics(index);
	if (index == SM_DIGITIZER && pretends_touch_screen())
		return value | NID_INTEGRATED_TOUCH | NID_MULTI_INPUT | NID_READY;
	if (index == SM_MAXIMUMTOUCHES && pretends_touch_screen()) return (std::max)(value, kSlots);
	return value;
}

template <typename Original>
BOOL get(Original original, MSG *message, HWND window, UINT from, UINT to) {
	game_fetches(true);
	BOOL result = original(message, window, from, to);
	game_fetches(false);
	if (result > 0) game_fetched(message, true);
	return result;
}

template <typename Original>
BOOL peek(Original original, MSG *message, HWND window, UINT from, UINT to, UINT how) {
	game_fetches(true);
	BOOL result = original(message, window, from, to, how);
	game_fetches(false);
	if (result) game_fetched(message, (how & PM_REMOVE) != 0);
	return result;
}

BOOL WINAPI h_GetMessageW(MSG *message, HWND window, UINT from, UINT to) { return get(o_GetMessageW, message, window, from, to); }
BOOL WINAPI h_GetMessageA(MSG *message, HWND window, UINT from, UINT to) { return get(o_GetMessageA, message, window, from, to); }
BOOL WINAPI h_PeekMessageW(MSG *message, HWND window, UINT from, UINT to, UINT how) {
	return peek(o_PeekMessageW, message, window, from, to, how);
}
BOOL WINAPI h_PeekMessageA(MSG *message, HWND window, UINT from, UINT to, UINT how) {
	return peek(o_PeekMessageA, message, window, from, to, how);
}

} // namespace

uint32_t install_answers() {
	HMODULE user32 = GetModuleHandleW(L"user32.dll");
	if (!user32 || MH_Initialize() != MH_OK) return 0;
	uint32_t count = 0;
#define XTH_HOOK(name) \
	if (void *target = (void *)GetProcAddress(user32, #name)) \
		count += MH_CreateHook(target, (void *)&h_##name, (void **)&o_##name) == MH_OK && MH_EnableHook(target) == MH_OK;
	XTH_FUNCTIONS(XTH_HOOK)
#undef XTH_HOOK
	return count;
}

} // namespace xth
