// Shared declarations of the XRCade serial hook DLL.
#pragma once

#include <windows.h>

#include <string>
#include <vector>

namespace xsh {

// ---- original (unhooked) Win32 functions, filled in by install_hooks() -----------------------
// Internal code always calls these so it never re-enters its own hooks.
struct Originals {
	decltype(&::CreateFileW) CreateFileW = ::CreateFileW;
	decltype(&::CreateFileA) CreateFileA = ::CreateFileA;
	decltype(&::CreateFile2) CreateFile2 = nullptr;
	decltype(&::ReadFile) ReadFile = ::ReadFile;
	decltype(&::WriteFile) WriteFile = ::WriteFile;
	decltype(&::CloseHandle) CloseHandle = ::CloseHandle;
	decltype(&::CancelIo) CancelIo = ::CancelIo;
	decltype(&::CancelIoEx) CancelIoEx = ::CancelIoEx;
	decltype(&::GetFileType) GetFileType = ::GetFileType;
	decltype(&::FlushFileBuffers) FlushFileBuffers = ::FlushFileBuffers;
	decltype(&::DeviceIoControl) DeviceIoControl = ::DeviceIoControl;
	decltype(&::CreateIoCompletionPort) CreateIoCompletionPort = ::CreateIoCompletionPort;
	decltype(&::SetFileCompletionNotificationModes) SetFileCompletionNotificationModes = ::SetFileCompletionNotificationModes;
	decltype(&::ReadFileEx) ReadFileEx = ::ReadFileEx;
	decltype(&::WriteFileEx) WriteFileEx = ::WriteFileEx;
	decltype(&::DuplicateHandle) DuplicateHandle = ::DuplicateHandle;
	decltype(&::CancelSynchronousIo) CancelSynchronousIo = ::CancelSynchronousIo;
	decltype(&::BindIoCompletionCallback) BindIoCompletionCallback = ::BindIoCompletionCallback;
	decltype(&::CreateThreadpoolIo) CreateThreadpoolIo = ::CreateThreadpoolIo;
	decltype(&::StartThreadpoolIo) StartThreadpoolIo = ::StartThreadpoolIo;
	decltype(&::CancelThreadpoolIo) CancelThreadpoolIo = ::CancelThreadpoolIo;
	decltype(&::CloseThreadpoolIo) CloseThreadpoolIo = ::CloseThreadpoolIo;
	decltype(&::WaitForThreadpoolIoCallbacks) WaitForThreadpoolIoCallbacks = ::WaitForThreadpoolIoCallbacks;
	decltype(&::GetOverlappedResult) GetOverlappedResult = ::GetOverlappedResult;
	decltype(&::GetCommState) GetCommState = ::GetCommState;
	decltype(&::SetCommState) SetCommState = ::SetCommState;
	decltype(&::GetCommTimeouts) GetCommTimeouts = ::GetCommTimeouts;
	decltype(&::SetCommTimeouts) SetCommTimeouts = ::SetCommTimeouts;
	decltype(&::SetupComm) SetupComm = ::SetupComm;
	decltype(&::PurgeComm) PurgeComm = ::PurgeComm;
	decltype(&::ClearCommError) ClearCommError = ::ClearCommError;
	decltype(&::EscapeCommFunction) EscapeCommFunction = ::EscapeCommFunction;
	decltype(&::GetCommModemStatus) GetCommModemStatus = ::GetCommModemStatus;
	decltype(&::SetCommMask) SetCommMask = ::SetCommMask;
	decltype(&::GetCommMask) GetCommMask = ::GetCommMask;
	decltype(&::WaitCommEvent) WaitCommEvent = ::WaitCommEvent;
	decltype(&::GetCommProperties) GetCommProperties = ::GetCommProperties;
	decltype(&::SetCommBreak) SetCommBreak = ::SetCommBreak;
	decltype(&::ClearCommBreak) ClearCommBreak = ::ClearCommBreak;
	decltype(&::TransmitCommChar) TransmitCommChar = ::TransmitCommChar;
	decltype(&::GetCommConfig) GetCommConfig = ::GetCommConfig;
	decltype(&::SetCommConfig) SetCommConfig = ::SetCommConfig;
};
extern Originals g_orig;

bool install_hooks();

// ---- logging -----------------------------------------------------------------------------------
// Low-volume log (opens, connects, errors) in %TEMP%\xrcade_serial_hook.log, local timestamps.
void log_init();
void logf(const char *fmt, ...);

// ---- names shared with XRCade (Scripts/Serial/SerialHookNames.cs) ------------------------------
// Lower-case file name of this process' executable, e.g. "game.exe".
const std::wstring &exe_name();
// Parses a path that names a COM port: "COM3", "COM3:", \\.\COM3, \\?\COM3, \??\COM3,
// \\.\GLOBALROOT\??\COM3 (any case). Returns the port number or 0.
int parse_com_path(const wchar_t *path);
// Device a claimed port reports in port lists: \Device\XRCadeSerial<n>.
constexpr wchar_t kVirtualDevice[] = L"Device\\XRCadeSerial";
// \\.\pipe\xrcade-serial-<exe>-COM<n>: XRCade's pipe server for that port.
std::wstring pipe_name(int port);
// Local\xrcade-serial-<exe>-COM<n>: event that exists while XRCade claims the port.
std::wstring claim_name(int port);
// Shared memory with the experimental baud override (baud_config.h) of a port XRCade serves / of a
// real port. Exists while XRCade serves the port / while an override is configured.
std::wstring baud_name(int port);
std::wstring real_baud_name(int port);
// Local\xrcade-game-paused-<pid>: pause clock and resume handshake of this process.
std::wstring pause_name();
// Local\xrcade-serial-<exe>-COM<n>-settings: UTF-8 "Section/Key=Value\n" lines while XRCade serves the port.
std::wstring settings_name(int port);
// Local\xrcade-number-format-<exe>: event that exists while the game should see English numbers.
std::wstring number_format_name();
bool is_port_claimed(int port);
// Every port XRCade claims for this executable, ascending.
std::vector<int> claimed_ports();

std::string narrow(const std::wstring &w);

} // namespace xsh

namespace xsh {
// Extra per-connection detail when the game runs with XRCADE_SERIAL_HOOK_VERBOSE=1 in its environment.
extern bool g_verbose;
} // namespace xsh
#define XSH_VLOG(...) do { if (::xsh::g_verbose) ::xsh::logf(__VA_ARGS__); } while (0)
