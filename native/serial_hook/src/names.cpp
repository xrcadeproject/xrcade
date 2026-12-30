#include "baud_config.h"
#include "pause_config.h"

#include <cwctype>

namespace xsh {

const std::wstring &exe_name() {
	static const std::wstring name = [] {
		wchar_t path[MAX_PATH * 2];
		DWORD n = GetModuleFileNameW(nullptr, path, (DWORD)std::size(path));
		std::wstring p(path, n < std::size(path) ? n : 0);
		size_t slash = p.find_last_of(L"\\/");
		std::wstring file = slash == std::wstring::npos ? p : p.substr(slash + 1);
		for (auto &c : file) c = (wchar_t)towlower(c);
		return file;
	}();
	return name;
}

int parse_com_path(const wchar_t *path) {
	if (!path) return 0;
	const wchar_t *p = path;
	auto skip = [&p](const wchar_t *prefix) {
		size_t n = wcslen(prefix);
		if (_wcsnicmp(p, prefix, n) != 0) return false;
		p += n;
		return true;
	};
	// Device namespace prefixes: \\.\COM3, \\?\COM3 (also with forward slashes) and \??\COM3.
	if ((p[0] == L'\\' || p[0] == L'/') && (p[1] == L'\\' || p[1] == L'/') && (p[2] == L'.' || p[2] == L'?') &&
			(p[3] == L'\\' || p[3] == L'/')) {
		p += 4;
		// The object manager's own names, and the device name our port lists report.
		if (skip(L"GLOBALROOT\\") && !skip(L"??\\") && !skip(L"GLOBAL??\\") && !skip(L"DosDevices\\")) {
			if (!skip(kVirtualDevice)) return 0;
			int n = _wtoi(p);
			return n >= 1 && n <= 255 && std::to_wstring(n) == p ? n : 0;
		}
		skip(L"Global\\");
	} else {
		skip(L"\\??\\");
	}
	if (towupper(p[0]) != L'C' || towupper(p[1]) != L'O' || towupper(p[2]) != L'M') return 0;
	p += 3;
	int n = 0, digits = 0;
	while (*p >= L'0' && *p <= L'9') {
		n = n * 10 + (*p - L'0');
		++p;
		if (++digits > 3) return 0;
	}
	if (*p == L':') ++p; // "COM3:" is accepted by CreateFile as well
	if (*p != 0 || digits == 0 || n < 1 || n > 255) return 0;
	return n;
}

std::wstring pipe_name(int port) {
	return L"\\\\.\\pipe\\xrcade-serial-" + exe_name() + L"-COM" + std::to_wstring(port);
}

std::wstring claim_name(int port) {
	return L"Local\\xrcade-serial-" + exe_name() + L"-COM" + std::to_wstring(port);
}

std::wstring number_format_name() { return L"Local\\xrcade-number-format-" + exe_name(); }
std::wstring baud_name(int port) { return claim_name(port) + L"-baud"; }
std::wstring real_baud_name(int port) { return claim_name(port) + L"-realbaud"; }
std::wstring pause_name() { return L"Local\\xrcade-game-paused-" + std::to_wstring(GetCurrentProcessId()); }
std::wstring settings_name(int port) { return claim_name(port) + L"-settings"; }

bool BaudConfig::open(const std::wstring &name) {
	close();
	HANDLE m = OpenFileMappingW(FILE_MAP_READ, FALSE, name.c_str());
	if (!m) return false;
	auto *v = (const Shared *)MapViewOfFile(m, FILE_MAP_READ, 0, 0, sizeof(Shared));
	g_orig.CloseHandle(m);
	if (v && v->magic == kMagic) view_ = v;
	else if (v) UnmapViewOfFile(v);
	return view_ != nullptr;
}

void BaudConfig::close() {
	if (view_) UnmapViewOfFile(view_);
	view_ = nullptr;
}

bool PauseClock::open_if_due() {
	if (view_.load(std::memory_order_acquire)) return true;
	std::lock_guard<std::mutex> lock(open_mutex_);
	if (view_.load(std::memory_order_acquire)) return true;
	ULONGLONG now = GetTickCount64();
	if (now < retry_at_) return false;
	retry_at_ = now + 100;
	HANDLE m = OpenFileMappingW(FILE_MAP_READ | FILE_MAP_WRITE, FALSE, pause_name().c_str());
	if (!m) return false;
	auto *v = (Shared *)MapViewOfFile(m, FILE_MAP_READ | FILE_MAP_WRITE, 0, 0, sizeof(Shared));
	g_orig.CloseHandle(m);
	if (!v || v->magic != kMagic) {
		if (v) UnmapViewOfFile(v);
		return false;
	}
	view_.store(v, std::memory_order_release);
	return true;
}

void PauseClock::close() {
	Shared *view = view_.exchange(nullptr, std::memory_order_acq_rel);
	if (view) UnmapViewOfFile((LPCVOID)view);
}

PauseClock::Snapshot PauseClock::snapshot() const {
	Snapshot result;
	Shared *view = view_.load(std::memory_order_acquire);
	if (!view) return result;
	for (int attempt = 0; attempt < 1000; ++attempt) {
		if (view->updates) {
			YieldProcessor();
			continue;
		}
		MemoryBarrier();
		result.paused = view->paused != 0;
		result.total = view->paused_total_ms;
		result.since = view->paused_since_ms;
		MemoryBarrier();
		if (!view->updates) return result;
		YieldProcessor();
	}
	result.paused = view->paused != 0;
	result.total = view->paused_total_ms;
	result.since = view->paused_since_ms;
	return result;
}

ULONGLONG PauseClock::active_ms() {
	open_if_due();
	ULONGLONG raw = GetTickCount64();
	if (!view_.load(std::memory_order_acquire)) return raw;
	Snapshot state = snapshot();
	LONGLONG total = state.total;
	if (state.paused && state.since > 0 && (LONGLONG)raw > state.since)
		total += (LONGLONG)raw - state.since;
	if (total < 0) total = 0;
	return raw - (ULONGLONG)total;
}

LONGLONG PauseClock::active_ticks() {
	LARGE_INTEGER t, f;
	QueryPerformanceCounter(&t);
	QueryPerformanceFrequency(&f);
	open_if_due();
	if (!view_.load(std::memory_order_acquire)) return t.QuadPart;
	Snapshot state = snapshot();
	LONGLONG total = state.total;
	if (state.paused) {
		ULONGLONG raw = GetTickCount64();
		if (state.since > 0 && (LONGLONG)raw > state.since) total += (LONGLONG)raw - state.since;
	}
	if (total < 0) total = 0;
	LONGLONG shift = total * f.QuadPart / 1000;
	return t.QuadPart - shift;
}

int PauseClock::resume_seq() {
	open_if_due();
	Shared *view = view_.load(std::memory_order_acquire);
	return view ? view->resume_seq : 0;
}

void PauseClock::acknowledge(int port) {
	if (port < 1 || port > 255 || !open_if_due()) return;
	Shared *view = view_.load(std::memory_order_acquire);
	if (view) InterlockedExchange(&view->ack_seq[port], view->resume_seq);
}

// XRCade ended while the game was paused (for example the guard resumed it after XRCade was killed):
// stop counting paused time so the hook's timeouts resume.
void PauseClock::clear_if_paused() {
	if (!open_if_due()) return;
	Shared *view = view_.load(std::memory_order_acquire);
	if (!view) return;
	if (InterlockedCompareExchange(&view->updates, 1, 0) != 0) return;
	if (view->paused) {
		ULONGLONG now = GetTickCount64();
		LONGLONG total = view->paused_total_ms;
		LONGLONG since = view->paused_since_ms;
		if (since > 0 && (LONGLONG)now > since) total += (LONGLONG)now - since;
		view->paused_total_ms = total;
		view->paused_since_ms = 0;
		view->paused = 0;
		InterlockedIncrement(&view->resume_seq);
	}
	MemoryBarrier();
	InterlockedExchange(&view->updates, 0);
}

bool is_port_claimed(int port) {
	HANDLE h = OpenEventW(SYNCHRONIZE, FALSE, claim_name(port).c_str());
	if (!h) return false;
	g_orig.CloseHandle(h);
	return true;
}

std::vector<int> claimed_ports() {
	std::vector<int> ports;
	for (int n = 1; n <= 255; ++n)
		if (is_port_claimed(n)) ports.push_back(n);
	return ports;
}

std::string narrow(const std::wstring &w) {
	if (w.empty()) return {};
	int n = WideCharToMultiByte(CP_UTF8, 0, w.c_str(), (int)w.size(), nullptr, 0, nullptr, nullptr);
	std::string s(n, '\0');
	WideCharToMultiByte(CP_UTF8, 0, w.c_str(), (int)w.size(), s.data(), n, nullptr, nullptr);
	return s;
}

} // namespace xsh
