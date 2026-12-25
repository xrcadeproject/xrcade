// Small window that notes the touch, pointer and mouse input it receives, the way games read it.
// usage: touch_test_app <touch|pointer|skip|mouse> <x> <y> [unaware] [child] [late]
//   touch    RegisterTouchWindow, WM_TOUCH          skip   like pointer, but reads whole frames and
//   pointer  WM_POINTER* and GetPointer*                   skips their other messages
//   child    a child window fills the client area and takes the input
//   late     registers for touch only on the command "register"
// Commands on stdin, one line each, answered with lines on stdout that end with ".":
//   dump  register  limit <n>  busy <ms>  dialog <ms>  move <x> <y>  size <w> <h>  minimize  restore  front  back
//   load <dll>  calls <dll>  metrics  client  quit
// Every noted input is "<kind> <id> <down|move|up|enter|leave> <client x> <client y> <details>".
#ifndef UNICODE
#define UNICODE
#endif
#include <windows.h>
#include <windowsx.h>

#include <cstdarg>
#include <cstdio>
#include <cstring>
#include <mutex>
#include <string>
#include <vector>

namespace {
constexpr UINT kCommand = WM_APP + 1;
constexpr int kWidth = 320, kHeight = 240;

HWND g_main = nullptr, g_input = nullptr;
bool g_touch = false, g_skip = false, g_mouse = false;
UINT g_limit = 256;
std::mutex g_mutex;
std::vector<std::string> g_events;

void note(const char *format, ...) {
	char text[256];
	va_list args;
	va_start(args, format);
	vsnprintf(text, sizeof(text), format, args);
	va_end(args);
	std::lock_guard<std::mutex> lock(g_mutex);
	g_events.push_back(text);
}

void on_touch(HWND window, WPARAM wparam, LPARAM lparam) {
	UINT count = LOWORD(wparam);
	if (count > g_limit) count = g_limit;
	std::vector<TOUCHINPUT> inputs(count);
	if (!GetTouchInputInfo((HTOUCHINPUT)lparam, count, inputs.data(), sizeof(TOUCHINPUT))) {
		note("error GetTouchInputInfo %lu", GetLastError());
		return;
	}
	for (UINT i = 0; i < count; ++i) {
		const TOUCHINPUT &t = inputs[i];
		POINT at = { t.x / 100, t.y / 100 };
		ScreenToClient(window, &at);
		const char *what = t.dwFlags & TOUCHEVENTF_DOWN ? "down" : t.dwFlags & TOUCHEVENTF_UP ? "up" : "move";
		note("touch %lu %s %ld %ld flags=%lx mask=%lx time=%lu area=%lux%lu count=%u rest=%ld,%ld source=%p extra=%llx",
				t.dwID, what, at.x, at.y, t.dwFlags, t.dwMask, t.dwTime, t.cxContact, t.cyContact, LOWORD(wparam),
				t.x % 100, t.y % 100, t.hSource, (unsigned long long)t.dwExtraInfo);
	}
	CloseTouchInputHandle((HTOUCHINPUT)lparam);
}

void note_pointer(HWND window, const char *kind, const POINTER_TOUCH_INFO &t, UINT32 frame_count, UINT32 history,
		WPARAM wparam, LPARAM lparam) {
	const POINTER_INFO &p = t.pointerInfo;
	POINT at = p.ptPixelLocation;
	ScreenToClient(window, &at);
	const char *what = p.pointerFlags & POINTER_FLAG_DOWN ? "down" : p.pointerFlags & POINTER_FLAG_UP ? "up" : "move";
	bool same_place = lparam == 0 || (GET_X_LPARAM(lparam) == p.ptPixelLocation.x && GET_Y_LPARAM(lparam) == p.ptPixelLocation.y);
	note("%s %u %s %ld %ld flags=%x wflags=%x frame=%u count=%u history=%u/%u time=%lu qpc=%llu change=%d "
		 "contact=%ldx%ld mask=%x pressure=%u himetric=%ld,%ld same=%d target=%d source=%p",
			kind, p.pointerId, what, at.x, at.y, p.pointerFlags, HIWORD(wparam), p.frameId, frame_count, history,
			p.historyCount, p.dwTime, p.PerformanceCount, p.ButtonChangeType, t.rcContact.right - t.rcContact.left,
			t.rcContact.bottom - t.rcContact.top, t.touchMask, t.pressure, p.ptHimetricLocation.x,
			p.ptHimetricLocation.y, same_place, p.hwndTarget == window, p.sourceDevice);
}

void on_pointer(HWND window, WPARAM wparam, LPARAM lparam) {
	UINT32 id = GET_POINTERID_WPARAM(wparam);
	POINTER_INPUT_TYPE type = PT_POINTER;
	POINTER_INFO info = {};
	POINTER_TOUCH_INFO touch = {};
	if (!GetPointerType(id, &type)) return note("error GetPointerType %lu", GetLastError());
	if (type != PT_TOUCH) return;
	if (!GetPointerInfo(id, &info)) return note("error GetPointerInfo %lu", GetLastError());
	if (!GetPointerTouchInfo(id, &touch)) return note("error GetPointerTouchInfo %lu", GetLastError());
	if (memcmp(&info, &touch.pointerInfo, sizeof(info)) != 0) return note("error infos differ");
	UINT32 count = 0, history = 0;
	GetPointerFrameTouchInfo(id, &count, nullptr);
	std::vector<POINTER_TOUCH_INFO> frame(count);
	if (!GetPointerFrameTouchInfo(id, &count, frame.data())) return note("error GetPointerFrameTouchInfo %lu", GetLastError());
	GetPointerInfoHistory(id, &history, nullptr);
	if (!g_skip) return note_pointer(window, "pointer", touch, count, history, wparam, lparam);
	for (const auto &t : frame) note_pointer(window, "pointer", t, count, history, wparam, 0);
	if (!SkipPointerFrameMessages(id)) note("error SkipPointerFrameMessages %lu", GetLastError());
}

void on_mouse(const char *what, LPARAM lparam) {
	note("mouse 0 %s %d %d extra=%llx", what, GET_X_LPARAM(lparam), GET_Y_LPARAM(lparam), (unsigned long long)GetMessageExtraInfo());
}

INT_PTR CALLBACK dialog_proc(HWND dialog, UINT message, WPARAM, LPARAM ms) {
	if (message == WM_INITDIALOG) SetTimer(dialog, 1, (UINT)ms, nullptr);
	if (message == WM_TIMER) EndDialog(dialog, 0);
	return FALSE;
}

// Windows' own message loop, as during a menu, in a window without size.
void run_dialog(LPARAM ms) {
	struct {
		DLGTEMPLATE dialog = { WS_POPUP, WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW, 0, 0, 0, 0, 0 };
		WORD menu = 0, type = 0, title = 0;
	} form;
	DialogBoxIndirectParamW(nullptr, &form.dialog, nullptr, dialog_proc, ms);
}

LRESULT CALLBACK window_proc(HWND window, UINT message, WPARAM wparam, LPARAM lparam) {
	switch (message) {
		case WM_TOUCH:
			if (!g_touch) break;
			on_touch(window, wparam, lparam);
			return 0;
		case WM_POINTERENTER:
		case WM_POINTERLEAVE:
			if (g_touch || g_mouse) break;
			note("range %u %s 0 0 wflags=%x", GET_POINTERID_WPARAM(wparam), message == WM_POINTERENTER ? "enter" : "leave", HIWORD(wparam));
			return 0;
		case WM_POINTERDOWN:
		case WM_POINTERUPDATE:
		case WM_POINTERUP:
			if (g_touch || g_mouse) break;
			on_pointer(window, wparam, lparam);
			return 0;
		case WM_POINTERCAPTURECHANGED: note("capture"); break;
		case WM_LBUTTONDOWN: on_mouse("down", lparam); return 0;
		case WM_LBUTTONUP: on_mouse("up", lparam); return 0;
		case WM_MOUSEMOVE: on_mouse("move", lparam); return 0;
		case WM_RBUTTONDOWN: note("rbutton"); return 0;
		case kCommand:
			if (wparam == 0) return RegisterTouchWindow(g_input, 0);
			if (wparam == 2) run_dialog(lparam);
			else Sleep((DWORD)lparam);
			return 0;
		case WM_DESTROY:
			if (window == g_main) PostQuitMessage(0);
			return 0;
	}
	return DefWindowProcW(window, message, wparam, lparam);
}

DWORD WINAPI read_commands(LPVOID) {
	char line[1024];
	while (fgets(line, sizeof(line), stdin)) {
		line[strcspn(line, "\r\n")] = 0;
		int a = 0, b = 0;
		if (!strcmp(line, "dump")) {
			std::lock_guard<std::mutex> lock(g_mutex);
			for (const auto &event : g_events) puts(event.c_str());
			g_events.clear();
		} else if (!strcmp(line, "register")) {
			puts(SendMessageW(g_main, kCommand, 0, 0) ? "ok" : "failed");
		} else if (sscanf_s(line, "limit %d", &a) == 1) {
			g_limit = a;
		} else if (sscanf_s(line, "busy %d", &a) == 1) {
			PostMessageW(g_main, kCommand, 1, a);
		} else if (sscanf_s(line, "dialog %d", &a) == 1) {
			PostMessageW(g_main, kCommand, 2, a);
		} else if (sscanf_s(line, "move %d %d", &a, &b) == 2) {
			SetWindowPos(g_main, nullptr, a, b, 0, 0, SWP_NOSIZE | SWP_NOACTIVATE | SWP_NOZORDER);
		} else if (sscanf_s(line, "size %d %d", &a, &b) == 2) {
			SetWindowPos(g_main, nullptr, 0, 0, a, b, SWP_NOMOVE | SWP_NOACTIVATE | SWP_NOZORDER);
		} else if (!strcmp(line, "minimize")) {
			ShowWindow(g_main, SW_SHOWMINNOACTIVE);
		} else if (!strcmp(line, "restore")) {
			ShowWindow(g_main, SW_SHOWNOACTIVATE);
		} else if (!strcmp(line, "front") || !strcmp(line, "back")) {
			SetWindowPos(g_main, line[0] == 'f' ? HWND_TOPMOST : HWND_BOTTOM, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
		} else if (!strncmp(line, "load ", 5)) {
			puts(LoadLibraryA(line + 5) ? "ok" : "failed");
		} else if (!strncmp(line, "calls ", 6)) {
			HMODULE other = GetModuleHandleA(line + 6);
			auto calls = other ? (long (*)())GetProcAddress(other, "calls") : nullptr;
			printf("%ld\n", calls ? calls() : -1);
		} else if (!strcmp(line, "metrics")) {
			printf("%d %d\n", GetSystemMetrics(SM_DIGITIZER), GetSystemMetrics(SM_MAXIMUMTOUCHES));
		} else if (!strcmp(line, "client")) {
			POINT at = {};
			ClientToScreen(g_input, &at);
			RECT size;
			GetClientRect(g_input, &size);
			printf("%ld %ld %ld %ld\n", at.x, at.y, size.right, size.bottom);
		} else if (!strcmp(line, "quit")) {
			PostMessageW(g_main, WM_CLOSE, 0, 0);
			break;
		}
		puts(".");
		fflush(stdout);
	}
	PostMessageW(g_main, WM_CLOSE, 0, 0);
	return 0;
}
} // namespace

int main(int argc, char **argv) {
	if (argc < 4) return 1;
	bool unaware = false, child = false, late = false;
	for (int i = 4; i < argc; ++i) {
		unaware |= !strcmp(argv[i], "unaware");
		child |= !strcmp(argv[i], "child");
		late |= !strcmp(argv[i], "late");
	}
	g_touch = !strcmp(argv[1], "touch");
	g_skip = !strcmp(argv[1], "skip");
	g_mouse = !strcmp(argv[1], "mouse");
	SetProcessDpiAwarenessContext(unaware ? DPI_AWARENESS_CONTEXT_UNAWARE : DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);

	WNDCLASSW type = {};
	type.lpfnWndProc = window_proc;
	type.hInstance = GetModuleHandleW(nullptr);
	type.hCursor = LoadCursorW(nullptr, IDC_ARROW);
	type.hbrBackground = (HBRUSH)(COLOR_WINDOW + 1);
	type.lpszClassName = L"XrcadeTouchTest";
	RegisterClassW(&type);
	g_main = CreateWindowExW(WS_EX_NOACTIVATE, type.lpszClassName, L"XRCade touch test", WS_OVERLAPPEDWINDOW | WS_CLIPCHILDREN,
			atoi(argv[2]), atoi(argv[3]), kWidth, kHeight, nullptr, nullptr, type.hInstance, nullptr);
	g_input = g_main;
	if (child) {
		RECT size;
		GetClientRect(g_main, &size);
		g_input = CreateWindowExW(0, type.lpszClassName, L"", WS_CHILD | WS_VISIBLE, 0, 0, size.right, size.bottom, g_main, nullptr, type.hInstance, nullptr);
	}
	if (g_touch && !late) RegisterTouchWindow(g_input, 0);
	ShowWindow(g_main, SW_SHOWNOACTIVATE);
	puts("ready");
	fflush(stdout);
	CreateThread(nullptr, 0, read_commands, nullptr, 0, nullptr);
	MSG message;
	while (GetMessageW(&message, nullptr, 0, 0) > 0) {
		TranslateMessage(&message);
		DispatchMessageW(&message);
	}
	return 0;
}
