// Inline hooks (MinHook) on the Win32 file and comm APIs in kernelbase.dll / kernel32.dll.
//
// CreateFile* on "COMn" (also \\.\COMn, \\?\COMn) checks whether XRCade claims that port for this
// executable (named event Local\xrcade-serial-<exe>-COMn). If it does, the game gets a
// VirtualPort handle connected to XRCade's pipe \\.\pipe\xrcade-serial-<exe>-COMn; if not, the
// original CreateFile runs, so real hardware (card readers etc.) keeps working. Every other hooked
// API looks the handle up and only acts on VirtualPort handles; anything else goes straight to the
// original function. The one exception are real ports with an experimental baud override
// configured (real_port.h).
#include "hooked.h"
#include "real_port.h"
#include "settings.h"
#include "virtual_port.h"

#include <MinHook.h>

#include <atomic>
#include <bitset>
#include <condition_variable>
#include <unordered_map>

namespace xsh {

Originals g_orig;
__declspec(thread) int t_create_depth = 0;

namespace {

SRWLOCK g_ports_lock = SRWLOCK_INIT;
std::unordered_map<HANDLE, std::shared_ptr<VirtualPort>> g_ports;
std::atomic<int> g_port_count{ 0 };
std::mutex g_open_mutex; // serialises opens so a port is never handed out twice
std::bitset<256> g_logged_passthrough;

std::shared_ptr<VirtualPort> find_port(HANDLE h) {
	if (g_port_count.load(std::memory_order_acquire) == 0 || h == nullptr || h == INVALID_HANDLE_VALUE) return nullptr;
	AcquireSRWLockShared(&g_ports_lock);
	auto it = g_ports.find(h);
	std::shared_ptr<VirtualPort> p = it == g_ports.end() ? nullptr : it->second;
	ReleaseSRWLockShared(&g_ports_lock);
	return p;
}

} // namespace

// True when the open was handled here (out is the virtual handle, or INVALID_HANDLE_VALUE with
// the last error set); false means "not ours, call the original CreateFile".
bool open_virtual(int port, bool overlapped, HANDLE *out) {
	std::lock_guard<std::mutex> open_lock(g_open_mutex);
	if (!is_port_claimed(port)) {
		if (!g_logged_passthrough[port]) {
			g_logged_passthrough[port] = true;
			logf("COM%d: not claimed by XRCade, opening the real port", port);
		}
		return false;
	}
	AcquireSRWLockShared(&g_ports_lock);
	bool busy = false;
	for (auto &kv : g_ports) busy |= kv.second->number() == port;
	ReleaseSRWLockShared(&g_ports_lock);
	if (busy) {
		// A COM port can only be open once, like the real driver.
		logf("COM%d: opened again while already open; access denied", port);
		*out = INVALID_HANDLE_VALUE;
		SetLastError(ERROR_ACCESS_DENIED);
		return true;
	}
	auto vp = VirtualPort::create(port, overlapped);
	HANDLE h = vp ? vp->new_handle() : nullptr;
	if (!h) return false;
	AcquireSRWLockExclusive(&g_ports_lock);
	g_ports[h] = vp;
	g_port_count.store((int)g_ports.size(), std::memory_order_release);
	ReleaseSRWLockExclusive(&g_ports_lock);
	g_logged_passthrough[port] = false;
	logf("COM%d: opened by the game (%s), served by XRCade", port, overlapped ? "overlapped" : "synchronous");
	*out = h;
	SetLastError(ERROR_SUCCESS);
	return true;
}

namespace {

// Real port opened (or not): only ports with a configured baud override are looked at further.
HANDLE opened_real(int port, HANDLE h) {
	if (port && h != INVALID_HANDLE_VALUE) track_real_port(port, h);
	return h;
}

HANDLE WINAPI hook_CreateFileW(LPCWSTR name, DWORD access, DWORD share, LPSECURITY_ATTRIBUTES sa, DWORD disposition,
		DWORD flags, HANDLE templ) {
	const CreateScope scope;
	HANDLE h;
	int port = parse_com_path(name);
	if (!scope.outermost)
		return opened_real(port, g_orig.CreateFileW(name, access, share, sa, disposition, flags, templ));
	if (port && open_virtual(port, (flags & FILE_FLAG_OVERLAPPED) != 0, &h)) return h;
	if (HANDLE copy = try_settings_override_w(name, access, share, sa, disposition, flags, templ);
			copy != INVALID_HANDLE_VALUE)
		return copy;
	return opened_real(port, g_orig.CreateFileW(name, access, share, sa, disposition, flags, templ));
}

HANDLE WINAPI hook_CreateFileA(LPCSTR name, DWORD access, DWORD share, LPSECURITY_ATTRIBUTES sa, DWORD disposition,
		DWORD flags, HANDLE templ) {
	const CreateScope scope;
	HANDLE h;
	int port = 0;
	wchar_t wide[64];
	if (name && strlen(name) < 64 && MultiByteToWideChar(CP_ACP, 0, name, -1, wide, 64) > 0) port = parse_com_path(wide);
	if (!scope.outermost)
		return opened_real(port, g_orig.CreateFileA(name, access, share, sa, disposition, flags, templ));
	if (port && open_virtual(port, (flags & FILE_FLAG_OVERLAPPED) != 0, &h)) return h;
	if (HANDLE copy = try_settings_override_a(name, access, share, sa, disposition, flags, templ);
			copy != INVALID_HANDLE_VALUE)
		return copy;
	return opened_real(port, g_orig.CreateFileA(name, access, share, sa, disposition, flags, templ));
}

HANDLE WINAPI hook_CreateFile2(LPCWSTR name, DWORD access, DWORD share, DWORD disposition,
		LPCREATEFILE2_EXTENDED_PARAMETERS params) {
	const CreateScope scope;
	HANDLE h;
	int port = parse_com_path(name);
	bool overlapped = params && (params->dwFileFlags & FILE_FLAG_OVERLAPPED);
	if (!scope.outermost)
		return opened_real(port, g_orig.CreateFile2(name, access, share, disposition, params));
	if (port && open_virtual(port, overlapped, &h)) return h;
	if (HANDLE copy = try_settings_override_2(name, access, share, disposition, params); copy != INVALID_HANDLE_VALUE)
		return copy;
	return opened_real(port, g_orig.CreateFile2(name, access, share, disposition, params));
}

BOOL WINAPI hook_CloseHandle(HANDLE h) {
	if (g_port_count.load(std::memory_order_acquire) && h && h != INVALID_HANDLE_VALUE) {
		std::shared_ptr<VirtualPort> p;
		bool last = true; // a duplicated handle keeps the port open
		AcquireSRWLockExclusive(&g_ports_lock);
		auto it = g_ports.find(h);
		if (it != g_ports.end()) {
			p = it->second;
			g_ports.erase(it);
			for (auto &kv : g_ports) last &= kv.second != p;
			g_port_count.store((int)g_ports.size(), std::memory_order_release);
		}
		ReleaseSRWLockExclusive(&g_ports_lock);
		if (p) {
			if (last) p->close();
			return g_orig.CloseHandle(h);
		}
	}
	forget_real_port(h);
	return g_orig.CloseHandle(h);
}

BOOL WINAPI hook_DuplicateHandle(HANDLE source_process, HANDLE h, HANDLE target_process, LPHANDLE out, DWORD access,
		BOOL inherit, DWORD options) {
	auto is_me = [](HANDLE p) { return p == GetCurrentProcess() || GetProcessId(p) == GetCurrentProcessId(); };
	auto p = find_port(h);
	bool real = !p && find_real_port(h);
	if ((!p && !real) || !is_me(source_process)) return g_orig.DuplicateHandle(source_process, h, target_process, out, access, inherit, options);
	HANDLE copy = nullptr;
	if (!g_orig.DuplicateHandle(source_process, h, target_process, &copy, access, inherit, options & ~DUPLICATE_CLOSE_SOURCE)) return FALSE;
	if (is_me(target_process)) {
		if (real) {
			alias_real_port(h, copy);
		} else {
			AcquireSRWLockExclusive(&g_ports_lock);
			g_ports[copy] = p;
			g_port_count.store((int)g_ports.size(), std::memory_order_release);
			ReleaseSRWLockExclusive(&g_ports_lock);
		}
	}
	if (out) *out = copy;
	if (options & DUPLICATE_CLOSE_SOURCE) CloseHandle(h); // through our hook
	return TRUE;
}

BOOL WINAPI hook_ReadFile(HANDLE h, LPVOID buf, DWORD n, LPDWORD done, LPOVERLAPPED ov) {
	if (auto p = find_port(h)) return p->read(buf, n, done, ov);
	return g_orig.ReadFile(h, buf, n, done, ov);
}

BOOL WINAPI hook_WriteFile(HANDLE h, LPCVOID buf, DWORD n, LPDWORD done, LPOVERLAPPED ov) {
	if (auto p = find_port(h)) return p->write(buf, n, done, ov);
	return g_orig.WriteFile(h, buf, n, done, ov);
}

// ReadFileEx/WriteFileEx: overlapped handles only, completion through an APC.
bool extended_io_ok(VirtualPort &p, LPOVERLAPPED ov) {
	SetLastError(p.overlapped() && ov ? ERROR_SUCCESS : ERROR_INVALID_PARAMETER);
	return p.overlapped() && ov;
}

BOOL WINAPI hook_ReadFileEx(HANDLE h, LPVOID buf, DWORD n, LPOVERLAPPED ov, LPOVERLAPPED_COMPLETION_ROUTINE routine) {
	auto p = find_port(h);
	if (!p) return g_orig.ReadFileEx(h, buf, n, ov, routine);
	if (!extended_io_ok(*p, ov)) return FALSE;
	if (!p->read(buf, n, nullptr, ov, routine) && GetLastError() != ERROR_IO_PENDING) return FALSE;
	SetLastError(ERROR_SUCCESS);
	return TRUE;
}

BOOL WINAPI hook_WriteFileEx(HANDLE h, LPCVOID buf, DWORD n, LPOVERLAPPED ov, LPOVERLAPPED_COMPLETION_ROUTINE routine) {
	auto p = find_port(h);
	if (!p) return g_orig.WriteFileEx(h, buf, n, ov, routine);
	return extended_io_ok(*p, ov) && p->write(buf, n, nullptr, ov, routine);
}

BOOL WINAPI hook_CancelSynchronousIo(HANDLE thread) {
	if (g_port_count.load(std::memory_order_acquire)) {
		DWORD id = GetThreadId(thread);
		std::vector<std::shared_ptr<VirtualPort>> ports;
		AcquireSRWLockShared(&g_ports_lock);
		for (auto &kv : g_ports) ports.push_back(kv.second);
		ReleaseSRWLockShared(&g_ports_lock);
		for (auto &p : ports)
			if (id && p->cancel_synchronous(id)) return TRUE;
	}
	return g_orig.CancelSynchronousIo(thread);
}

BOOL WINAPI hook_CancelIo(HANDLE h) {
	if (auto p = find_port(h)) return p->cancel(true, nullptr);
	return g_orig.CancelIo(h);
}

BOOL WINAPI hook_CancelIoEx(HANDLE h, LPOVERLAPPED ov) {
	if (auto p = find_port(h)) return p->cancel(false, ov);
	return g_orig.CancelIoEx(h, ov);
}

DWORD WINAPI hook_GetFileType(HANDLE h) {
	if (find_port(h)) {
		SetLastError(NO_ERROR);
		return FILE_TYPE_CHAR;
	}
	return g_orig.GetFileType(h);
}

BOOL WINAPI hook_FlushFileBuffers(HANDLE h) {
	if (auto p = find_port(h)) return p->flush();
	return g_orig.FlushFileBuffers(h);
}

BOOL WINAPI hook_DeviceIoControl(HANDLE h, DWORD code, LPVOID in, DWORD in_size, LPVOID out, DWORD out_size,
		LPDWORD returned, LPOVERLAPPED ov) {
	if (auto p = find_port(h)) return p->device_io_control(code, in, in_size, out, out_size, returned, ov);
	if (auto r = find_real_port(h)) return real_device_io_control(*r, h, code, in, in_size, out, out_size, returned, ov);
	return g_orig.DeviceIoControl(h, code, in, in_size, out, out_size, returned, ov);
}

HANDLE WINAPI hook_CreateIoCompletionPort(HANDLE file, HANDLE existing, ULONG_PTR key, DWORD threads) {
	if (auto p = find_port(file)) {
		// The virtual handle cannot be associated with a real completion port: remember the port and
		// post the completion packets ourselves.
		HANDLE port = existing ? existing : g_orig.CreateIoCompletionPort(INVALID_HANDLE_VALUE, nullptr, 0, threads);
		if (port) p->bind_completion_port(port, key);
		return port;
	}
	return g_orig.CreateIoCompletionPort(file, existing, key, threads);
}

BOOL WINAPI hook_SetFileCompletionNotificationModes(HANDLE h, UCHAR flags) {
	if (auto p = find_port(h)) {
		p->set_notification_modes(flags);
		return TRUE;
	}
	return g_orig.SetFileCompletionNotificationModes(h, flags);
}

// ---- thread pool I/O -----------------------------------------------------------------------------
// The thread pool cannot watch a virtual handle, so completions are handed to it as work items.

BOOL WINAPI hook_BindIoCompletionCallback(HANDLE h, LPOVERLAPPED_COMPLETION_ROUTINE routine, ULONG flags) {
	auto p = find_port(h);
	if (!p) return g_orig.BindIoCompletionCallback(h, routine, flags);
	p->bind_completion_sink([routine](LONG status, DWORD bytes, OVERLAPPED *ov) {
		struct Call {
			LPOVERLAPPED_COMPLETION_ROUTINE routine;
			LONG status;
			DWORD bytes;
			OVERLAPPED *ov;
		};
		auto *call = new Call{ routine, status, bytes, ov };
		QueueUserWorkItem([](void *arg) -> DWORD {
			Call c = *(Call *)arg;
			delete (Call *)arg;
			c.routine((DWORD)c.status, c.bytes, c.ov); // Windows passes the NTSTATUS here as well
			return 0;
		}, call, WT_EXECUTEDEFAULT);
	});
	return TRUE;
}

// What CreateThreadpoolIo returns for a virtual port.
struct VirtualPoolIo {
	PTP_WIN32_IO_CALLBACK callback;
	void *context;
	bool has_env;
	TP_CALLBACK_ENVIRON env;
	std::mutex mutex;
	std::condition_variable idle;
	int running = 0; // completions queued or being delivered
};
std::mutex g_pool_ios_mutex;
std::unordered_map<PTP_IO, std::shared_ptr<VirtualPoolIo>> g_pool_ios;
std::atomic<int> g_pool_io_count{ 0 };

std::shared_ptr<VirtualPoolIo> find_pool_io(PTP_IO io) {
	if (g_pool_io_count.load(std::memory_order_acquire) == 0) return nullptr;
	std::lock_guard<std::mutex> lock(g_pool_ios_mutex);
	auto it = g_pool_ios.find(io);
	return it == g_pool_ios.end() ? nullptr : it->second;
}

PTP_IO WINAPI hook_CreateThreadpoolIo(HANDLE h, PTP_WIN32_IO_CALLBACK callback, PVOID context, PTP_CALLBACK_ENVIRON env) {
	auto p = find_port(h);
	if (!p) return g_orig.CreateThreadpoolIo(h, callback, context, env);
	auto io = std::make_shared<VirtualPoolIo>();
	io->callback = callback;
	io->context = context;
	io->has_env = env != nullptr;
	if (env) {
		io->env = *env;
		io->env.CleanupGroup = nullptr; // the work items are ours, not members of the caller's group
		io->env.CleanupGroupCancelCallback = nullptr;
	}
	auto id = (PTP_IO)io.get();
	{
		std::lock_guard<std::mutex> lock(g_pool_ios_mutex);
		g_pool_ios[id] = io;
		g_pool_io_count = (int)g_pool_ios.size();
	}
	p->bind_completion_sink([io](LONG status, DWORD bytes, OVERLAPPED *ov) {
		struct Call {
			std::shared_ptr<VirtualPoolIo> io;
			LONG status;
			DWORD bytes;
			OVERLAPPED *ov;
		};
		auto *call = new Call{ io, status, bytes, ov };
		{
			std::lock_guard<std::mutex> lock(io->mutex);
			++io->running;
		}
		auto deliver = [](PTP_CALLBACK_INSTANCE instance, void *arg) {
			std::unique_ptr<Call> c((Call *)arg);
			ULONG error = c->status == 0 ? NO_ERROR : c->status == (LONG)0xC0000120 ? ERROR_OPERATION_ABORTED : ERROR_GEN_FAILURE;
			c->io->callback(instance, c->io->context, c->ov, error, c->bytes, (PTP_IO)c->io.get());
			std::lock_guard<std::mutex> lock(c->io->mutex);
			--c->io->running;
			c->io->idle.notify_all();
		};
		if (!TrySubmitThreadpoolCallback(deliver, call, io->has_env ? &io->env : nullptr)) {
			delete call;
			std::lock_guard<std::mutex> lock(io->mutex);
			--io->running;
		}
	});
	return id;
}

VOID WINAPI hook_StartThreadpoolIo(PTP_IO io) {
	if (!find_pool_io(io)) g_orig.StartThreadpoolIo(io);
}

VOID WINAPI hook_CancelThreadpoolIo(PTP_IO io) {
	if (!find_pool_io(io)) g_orig.CancelThreadpoolIo(io);
}

VOID WINAPI hook_CloseThreadpoolIo(PTP_IO io) {
	if (!find_pool_io(io)) return g_orig.CloseThreadpoolIo(io);
	std::lock_guard<std::mutex> lock(g_pool_ios_mutex);
	g_pool_ios.erase(io); // the port keeps the object alive while completions may still come
	g_pool_io_count = (int)g_pool_ios.size();
}

VOID WINAPI hook_WaitForThreadpoolIoCallbacks(PTP_IO io, BOOL cancel_pending) {
	auto v = find_pool_io(io);
	if (!v) return g_orig.WaitForThreadpoolIoCallbacks(io, cancel_pending);
	std::unique_lock<std::mutex> lock(v->mutex);
	v->idle.wait(lock, [&] { return v->running == 0; });
}

#define XSH_FORWARD(ret, name, params, args, call)                \
	ret WINAPI hook_##name params {                               \
		if (auto p = find_port(h)) return p->call;                \
		return g_orig.name args;                                  \
	}

BOOL WINAPI hook_GetCommState(HANDLE h, LPDCB dcb) {
	if (auto p = find_port(h)) return p->get_comm_state(dcb);
	if (auto r = find_real_port(h)) return real_get_comm_state(*r, h, dcb);
	return g_orig.GetCommState(h, dcb);
}

BOOL WINAPI hook_SetCommState(HANDLE h, LPDCB dcb) {
	if (auto p = find_port(h)) return p->set_comm_state(dcb);
	if (auto r = find_real_port(h)) return real_set_comm_state(*r, h, dcb);
	return g_orig.SetCommState(h, dcb);
}

XSH_FORWARD(BOOL, GetCommTimeouts, (HANDLE h, LPCOMMTIMEOUTS t), (h, t), get_comm_timeouts(t))
XSH_FORWARD(BOOL, SetCommTimeouts, (HANDLE h, LPCOMMTIMEOUTS t), (h, t), set_comm_timeouts(t))
XSH_FORWARD(BOOL, SetupComm, (HANDLE h, DWORD in_q, DWORD out_q), (h, in_q, out_q), setup_comm(in_q, out_q))
XSH_FORWARD(BOOL, PurgeComm, (HANDLE h, DWORD flags), (h, flags), purge(flags))
XSH_FORWARD(BOOL, ClearCommError, (HANDLE h, LPDWORD errors, LPCOMSTAT stat), (h, errors, stat), clear_comm_error(errors, stat))
XSH_FORWARD(BOOL, EscapeCommFunction, (HANDLE h, DWORD func), (h, func), escape(func))
XSH_FORWARD(BOOL, GetCommModemStatus, (HANDLE h, LPDWORD status), (h, status), get_modem_status(status))
XSH_FORWARD(BOOL, SetCommMask, (HANDLE h, DWORD mask), (h, mask), set_comm_mask(mask))
XSH_FORWARD(BOOL, GetCommMask, (HANDLE h, LPDWORD mask), (h, mask), get_comm_mask(mask))
XSH_FORWARD(BOOL, WaitCommEvent, (HANDLE h, LPDWORD mask, LPOVERLAPPED ov), (h, mask, ov), wait_comm_event(mask, ov))
XSH_FORWARD(BOOL, GetCommProperties, (HANDLE h, LPCOMMPROP prop), (h, prop), get_properties(prop))
XSH_FORWARD(BOOL, SetCommBreak, (HANDLE h), (h), escape(SETBREAK))
XSH_FORWARD(BOOL, ClearCommBreak, (HANDLE h), (h), escape(CLRBREAK))

BOOL WINAPI hook_TransmitCommChar(HANDLE h, char c) {
	if (auto p = find_port(h)) {
		DWORD n;
		return p->write(&c, 1, &n, nullptr);
	}
	return g_orig.TransmitCommChar(h, c);
}

BOOL WINAPI hook_GetCommConfig(HANDLE h, LPCOMMCONFIG cc, LPDWORD size) {
	if (auto p = find_port(h)) {
		if (!size) {
			SetLastError(ERROR_INVALID_PARAMETER);
			return FALSE;
		}
		if (!cc || *size < sizeof(COMMCONFIG)) {
			*size = sizeof(COMMCONFIG);
			SetLastError(ERROR_INSUFFICIENT_BUFFER);
			return FALSE;
		}
		memset(cc, 0, sizeof(COMMCONFIG));
		cc->dwSize = sizeof(COMMCONFIG);
		cc->wVersion = 1;
		cc->dwProviderSubType = PST_RS232;
		*size = sizeof(COMMCONFIG);
		return p->get_comm_state(&cc->dcb);
	}
	if (auto r = find_real_port(h)) return real_get_comm_config(*r, h, cc, size);
	return g_orig.GetCommConfig(h, cc, size);
}

BOOL WINAPI hook_SetCommConfig(HANDLE h, LPCOMMCONFIG cc, DWORD size) {
	if (auto p = find_port(h)) {
		if (!cc || size < offsetof(COMMCONFIG, dcb) + sizeof(DCB)) {
			SetLastError(ERROR_INVALID_PARAMETER);
			return FALSE;
		}
		return p->set_comm_state(&cc->dcb);
	}
	if (auto r = find_real_port(h)) return real_set_comm_config(*r, h, cc, size);
	return g_orig.SetCommConfig(h, cc, size);
}

// kernel32 exports of these functions are mostly a single "jmp [rip+x]" into kernelbase; hooking
// kernelbase then covers both. If a kernel32 export has its own code, it is hooked as well.
bool is_jump_stub(const void *fn) {
	auto *b = (const uint8_t *)fn;
	if ((b[0] == 0xFF && b[1] == 0x25) || (b[0] == 0x48 && b[1] == 0xFF && b[2] == 0x25)) return true;
	if (b[0] != 0xE9) return false;
	// A relative jump may also lead to kernel32's own implementation.
	const uint8_t *target = b + 5 + *(const int32_t *)(b + 1);
	HMODULE from = nullptr, to = nullptr;
	constexpr DWORD flags = GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT;
	GetModuleHandleExW(flags, (LPCWSTR)fn, &from);
	GetModuleHandleExW(flags, (LPCWSTR)target, &to);
	return from != to;
}

} // namespace

int hook_export(const char *name, void *detour, void **original) {
	HMODULE kernelbase = GetModuleHandleW(L"kernelbase.dll");
	HMODULE kernel32 = GetModuleHandleW(L"kernel32.dll");
	void *in_base = kernelbase ? (void *)GetProcAddress(kernelbase, name) : nullptr;
	void *in_k32 = kernel32 ? (void *)GetProcAddress(kernel32, name) : nullptr;
	int hooked = 0;
	void *trampoline = nullptr;
	if (in_base) {
		MH_STATUS st = MH_CreateHook(in_base, detour, &trampoline);
		if (st == MH_OK) {
			*original = trampoline;
			++hooked;
		} else {
			logf("could not hook kernelbase!%s: %s", name, MH_StatusToString(st));
		}
	}
	if (in_k32 && in_k32 != in_base && (!in_base || !is_jump_stub(in_k32))) {
		void *tramp_k32 = nullptr;
		MH_STATUS st = MH_CreateHook(in_k32, detour, &tramp_k32);
		if (st == MH_OK) {
			// Only becomes "the original" if kernelbase had no export of its own.
			if (!hooked) *original = tramp_k32;
			++hooked;
		} else {
			logf("could not hook kernel32!%s: %s", name, MH_StatusToString(st));
		}
	}
	return hooked;
}

bool install_hooks() {
	MH_STATUS st = MH_Initialize();
	if (st != MH_OK && st != MH_ERROR_ALREADY_INITIALIZED) {
		logf("MinHook init failed: %s", MH_StatusToString(st));
		return false;
	}
	if (HMODULE kernelbase = GetModuleHandleW(L"kernelbase.dll"))
		g_orig.CreateFile2 = (decltype(g_orig.CreateFile2))GetProcAddress(kernelbase, "CreateFile2");

	int n = 0;
#define XSH_HOOK(name) n += hook_export(#name, (void *)&hook_##name, (void **)&g_orig.name)
	XSH_HOOK(CreateFileW);
	XSH_HOOK(CreateFileA);
	if (g_orig.CreateFile2) XSH_HOOK(CreateFile2);
	XSH_HOOK(CloseHandle);
	XSH_HOOK(ReadFile);
	XSH_HOOK(WriteFile);
	XSH_HOOK(ReadFileEx);
	XSH_HOOK(WriteFileEx);
	XSH_HOOK(DuplicateHandle);
	XSH_HOOK(CancelSynchronousIo);
	XSH_HOOK(BindIoCompletionCallback);
	XSH_HOOK(CreateThreadpoolIo);
	XSH_HOOK(StartThreadpoolIo);
	XSH_HOOK(CancelThreadpoolIo);
	XSH_HOOK(CloseThreadpoolIo);
	XSH_HOOK(WaitForThreadpoolIoCallbacks);
	XSH_HOOK(CancelIo);
	XSH_HOOK(CancelIoEx);
	XSH_HOOK(GetFileType);
	XSH_HOOK(FlushFileBuffers);
	XSH_HOOK(DeviceIoControl);
	XSH_HOOK(CreateIoCompletionPort);
	XSH_HOOK(SetFileCompletionNotificationModes);
	XSH_HOOK(GetCommState);
	XSH_HOOK(SetCommState);
	XSH_HOOK(GetCommTimeouts);
	XSH_HOOK(SetCommTimeouts);
	XSH_HOOK(SetupComm);
	XSH_HOOK(PurgeComm);
	XSH_HOOK(ClearCommError);
	XSH_HOOK(EscapeCommFunction);
	XSH_HOOK(GetCommModemStatus);
	XSH_HOOK(SetCommMask);
	XSH_HOOK(GetCommMask);
	XSH_HOOK(WaitCommEvent);
	XSH_HOOK(GetCommProperties);
	XSH_HOOK(SetCommBreak);
	XSH_HOOK(ClearCommBreak);
	XSH_HOOK(TransmitCommChar);
	XSH_HOOK(GetCommConfig);
	XSH_HOOK(SetCommConfig);
#undef XSH_HOOK
	n += install_enumeration_hooks();
	n += install_number_format_hooks();

	st = MH_EnableHook(MH_ALL_HOOKS);
	if (st != MH_OK) {
		logf("enabling hooks failed: %s", MH_StatusToString(st));
		return false;
	}
	logf("serial hook %s loaded: %d functions hooked", XRCADE_SERIAL_HOOK_VERSION, n);
	return true;
}

} // namespace xsh
