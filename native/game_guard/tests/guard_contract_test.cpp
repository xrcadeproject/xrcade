#include <windows.h>

#include <cstdint>
#include <cstdio>
#include <cwchar>
#include <string>

namespace {

using NtSuspendProcessFn = LONG(NTAPI*)(HANDLE);
using NtResumeProcessFn = LONG(NTAPI*)(HANDLE);

struct Child
{
    PROCESS_INFORMATION info{};
    HANDLE game = nullptr;
    std::uint64_t creation = 0;
};

std::wstring Quote(const std::wstring& text)
{
    return L"\"" + text + L"\"";
}

std::uint64_t FileTimeValue(const FILETIME& time)
{
    return (static_cast<std::uint64_t>(time.dwHighDateTime) << 32) | time.dwLowDateTime;
}

bool CreationTime(HANDLE process, std::uint64_t& creation)
{
    FILETIME created{}, exited{}, kernel{}, user{};
    if (!GetProcessTimes(process, &created, &exited, &kernel, &user))
        return false;
    creation = FileTimeValue(created);
    return true;
}

bool StartProcess(const std::wstring& exe, const std::wstring& args, PROCESS_INFORMATION& info)
{
    std::wstring command = Quote(exe) + L" " + args;
    STARTUPINFOW startup{};
    startup.cb = sizeof(startup);
    return CreateProcessW(exe.c_str(), command.data(), nullptr, nullptr, FALSE,
                          CREATE_NO_WINDOW, nullptr, nullptr, &startup, &info) != 0;
}

bool ReadCounter(const std::wstring& file, std::int64_t& value)
{
    HANDLE handle = CreateFileW(file.c_str(), GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE,
                                nullptr, OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL, nullptr);
    if (handle == INVALID_HANDLE_VALUE)
        return false;
    std::int64_t readValue = 0;
    DWORD read = 0;
    bool ok = ReadFile(handle, &readValue, sizeof(readValue), &read, nullptr) != 0
        && read == sizeof(readValue);
    CloseHandle(handle);
    if (ok)
        value = readValue;
    return ok;
}

bool WaitUntilCounterChanges(const std::wstring& file, std::int64_t start, DWORD milliseconds)
{
    ULONGLONG end = GetTickCount64() + milliseconds;
    while (GetTickCount64() < end) {
        std::int64_t value = 0;
        if (ReadCounter(file, value) && value != start)
            return true;
        Sleep(2);
    }
    return false;
}

void EventNames(DWORD parentPid, DWORD childPid, std::wstring& ready, std::wstring& exit)
{
    wchar_t buffer[128];
    swprintf_s(buffer, L"Local\\xrcade-game-guard-%lu-%lu-ready", parentPid, childPid);
    ready = buffer;
    swprintf_s(buffer, L"Local\\xrcade-game-guard-%lu-%lu-exit", parentPid, childPid);
    exit = buffer;
}

bool StartGuard(const std::wstring& guard, DWORD parentPid, DWORD childPid, std::uint64_t creation,
                HANDLE& readyEvent, HANDLE& exitEvent, PROCESS_INFORMATION& guardInfo)
{
    std::wstring readyName, exitName;
    EventNames(parentPid, childPid, readyName, exitName);
    readyEvent = CreateEventW(nullptr, TRUE, FALSE, readyName.c_str());
    exitEvent = CreateEventW(nullptr, TRUE, FALSE, exitName.c_str());
    if (!readyEvent || !exitEvent)
        return false;
    wchar_t args[128];
    swprintf_s(args, L"%lu %lu %llu", parentPid, childPid, static_cast<unsigned long long>(creation));
    return StartProcess(guard, args, guardInfo);
}

bool WaitHandle(HANDLE handle, DWORD milliseconds)
{
    return WaitForSingleObject(handle, milliseconds) == WAIT_OBJECT_0;
}

bool WaitReady(HANDLE readyEvent, HANDLE guardProcess, DWORD milliseconds = 5000)
{
    return WaitForSingleObject(readyEvent, milliseconds) == WAIT_OBJECT_0
        && WaitForSingleObject(guardProcess, 0) == WAIT_TIMEOUT;
}

bool StartChild(const std::wstring& self, const std::wstring& file, Child& child)
{
    std::wstring arguments = L"--child " + Quote(file);
    if (!StartProcess(self, arguments, child.info))
        return false;
    child.game = OpenProcess(PROCESS_SUSPEND_RESUME | PROCESS_QUERY_LIMITED_INFORMATION | SYNCHRONIZE,
                             FALSE, child.info.dwProcessId);
    if (!child.game || !CreationTime(child.game, child.creation))
        return false;
    std::int64_t ignored = 0;
    for (int attempt = 0; attempt < 200 && !ReadCounter(file, ignored); ++attempt)
        Sleep(5);
    return ReadCounter(file, ignored) && WaitForSingleObject(child.info.hProcess, 0) == WAIT_TIMEOUT;
}

void StopChild(Child& child)
{
    if (child.info.hProcess) {
        TerminateProcess(child.info.hProcess, 1);
        WaitForSingleObject(child.info.hProcess, 2000);
        CloseHandle(child.info.hProcess);
    }
    if (child.game)
        CloseHandle(child.game);
    if (child.info.hThread)
        CloseHandle(child.info.hThread);
    child = Child{};
}

void CloseGuard(PROCESS_INFORMATION& guard, HANDLE readyEvent, HANDLE exitEvent)
{
    if (guard.hProcess)
        CloseHandle(guard.hProcess);
    if (guard.hThread)
        CloseHandle(guard.hThread);
    if (readyEvent)
        CloseHandle(readyEvent);
    if (exitEvent)
        CloseHandle(exitEvent);
    guard = PROCESS_INFORMATION{};
}

int GameEnd(const std::wstring& self, const std::wstring& guard, const std::wstring& file)
{
    Child child;
    if (!StartChild(self, file, child)) {
        std::wprintf(L"FAIL start child\n");
        return 1;
    }
    HANDLE ready = nullptr, exit = nullptr;
    PROCESS_INFORMATION guardInfo{};
    if (!StartGuard(guard, GetCurrentProcessId(), child.info.dwProcessId, child.creation,
                    ready, exit, guardInfo) || !WaitReady(ready, guardInfo.hProcess)) {
        std::wprintf(L"FAIL guard not ready\n");
        StopChild(child);
        CloseGuard(guardInfo, ready, exit);
        return 1;
    }
    TerminateProcess(child.info.hProcess, 1);
    bool exited = WaitHandle(guardInfo.hProcess, 1000);
    std::wprintf(exited ? L"PASS game end exits guard\n" : L"FAIL game end did not exit guard\n");
    StopChild(child);
    CloseGuard(guardInfo, ready, exit);
    return exited ? 0 : 1;
}

int ExitEvent(const std::wstring& self, const std::wstring& guard, const std::wstring& file)
{
    Child child;
    if (!StartChild(self, file, child)) {
        std::wprintf(L"FAIL start child\n");
        return 1;
    }
    HANDLE ready = nullptr, exit = nullptr;
    PROCESS_INFORMATION guardInfo{};
    if (!StartGuard(guard, GetCurrentProcessId(), child.info.dwProcessId, child.creation,
                    ready, exit, guardInfo) || !WaitReady(ready, guardInfo.hProcess)) {
        std::wprintf(L"FAIL guard not ready\n");
        StopChild(child);
        CloseGuard(guardInfo, ready, exit);
        return 1;
    }
    SetEvent(exit);
    bool exited = WaitHandle(guardInfo.hProcess, 1000);
    bool alive = WaitForSingleObject(child.info.hProcess, 0) == WAIT_TIMEOUT;
    bool ok = exited && alive;
    std::wprintf(ok ? L"PASS exit event exits guard without ending game\n"
                    : L"FAIL exit event did not leave game alive\n");
    StopChild(child);
    CloseGuard(guardInfo, ready, exit);
    return ok ? 0 : 1;
}

int WrongCreation(const std::wstring& self, const std::wstring& guard, const std::wstring& file)
{
    Child child;
    if (!StartChild(self, file, child)) {
        std::wprintf(L"FAIL start child\n");
        return 1;
    }
    HANDLE ready = nullptr, exit = nullptr;
    PROCESS_INFORMATION guardInfo{};
    if (!StartGuard(guard, GetCurrentProcessId(), child.info.dwProcessId, child.creation + 1,
                    ready, exit, guardInfo)) {
        std::wprintf(L"FAIL start guard\n");
        StopChild(child);
        CloseGuard(guardInfo, ready, exit);
        return 1;
    }
    bool exited = WaitHandle(guardInfo.hProcess, 1000);
    DWORD code = 0;
    GetExitCodeProcess(guardInfo.hProcess, &code);
    bool alive = WaitForSingleObject(child.info.hProcess, 0) == WAIT_TIMEOUT;
    bool ok = exited && code != 0 && alive;
    std::wprintf(ok ? L"PASS wrong creation time exits guard\n"
                    : L"FAIL wrong creation time was accepted\n");
    StopChild(child);
    CloseGuard(guardInfo, ready, exit);
    return ok ? 0 : 1;
}

int WrongParent(const std::wstring& self, const std::wstring& guard, const std::wstring& file)
{
    Child child;
    if (!StartChild(self, file, child)) {
        std::wprintf(L"FAIL start child\n");
        return 1;
    }
    HANDLE ready = nullptr, exit = nullptr;
    PROCESS_INFORMATION guardInfo{};
    DWORD otherParent = GetCurrentProcessId() + 100000;
    if (!StartGuard(guard, otherParent, child.info.dwProcessId, child.creation,
                    ready, exit, guardInfo)) {
        std::wprintf(L"FAIL start guard\n");
        StopChild(child);
        CloseGuard(guardInfo, ready, exit);
        return 1;
    }
    bool exited = WaitHandle(guardInfo.hProcess, 1000);
    DWORD code = 0;
    GetExitCodeProcess(guardInfo.hProcess, &code);
    bool alive = WaitForSingleObject(child.info.hProcess, 0) == WAIT_TIMEOUT;
    bool ok = exited && code != 0 && alive;
    std::wprintf(ok ? L"PASS wrong parent process id exits guard\n"
                    : L"FAIL wrong parent process id was accepted\n");
    StopChild(child);
    CloseGuard(guardInfo, ready, exit);
    return ok ? 0 : 1;
}

int ResumeRunning(const std::wstring& self, const std::wstring& file)
{
    Child child;
    if (!StartChild(self, file, child)) {
        std::wprintf(L"FAIL start child\n");
        return 1;
    }
    HMODULE ntdll = GetModuleHandleW(L"ntdll.dll");
    auto suspendProcess = ntdll
        ? reinterpret_cast<NtSuspendProcessFn>(GetProcAddress(ntdll, "NtSuspendProcess"))
        : nullptr;
    auto resumeProcess = ntdll
        ? reinterpret_cast<NtResumeProcessFn>(GetProcAddress(ntdll, "NtResumeProcess"))
        : nullptr;
    if (!suspendProcess || !resumeProcess) {
        std::wprintf(L"FAIL load process suspend functions\n");
        StopChild(child);
        return 1;
    }
    std::int64_t first = 0, second = 0, third = 0;
    bool running = ReadCounter(file, first)
        && resumeProcess(child.game) >= 0
        && WaitUntilCounterChanges(file, first, 500)
        && ReadCounter(file, second)
        && suspendProcess(child.game) >= 0
        && !WaitUntilCounterChanges(file, second, 100)
        && resumeProcess(child.game) >= 0
        && WaitUntilCounterChanges(file, second, 500)
        && ReadCounter(file, third);
    bool ok = running && third > second;
    std::wprintf(ok ? L"PASS resume on a running game leaves one suspend valid\n"
                    : L"FAIL resume on a running game changed the suspend count\n");
    StopChild(child);
    return ok ? 0 : 1;
}

int ParentKillHost(const std::wstring& self, const std::wstring& guard, const std::wstring& file)
{
    Child child;
    if (!StartChild(self, file, child)) {
        std::wprintf(L"FAIL start child\n");
        return 1;
    }
    HANDLE ready = nullptr, exit = nullptr;
    PROCESS_INFORMATION guardInfo{};
    if (!StartGuard(guard, GetCurrentProcessId(), child.info.dwProcessId, child.creation,
                    ready, exit, guardInfo) || !WaitReady(ready, guardInfo.hProcess)) {
        std::wprintf(L"FAIL guard not ready\n");
        StopChild(child);
        CloseGuard(guardInfo, ready, exit);
        return 1;
    }
    HMODULE ntdll = GetModuleHandleW(L"ntdll.dll");
    auto suspendProcess = ntdll
        ? reinterpret_cast<NtSuspendProcessFn>(GetProcAddress(ntdll, "NtSuspendProcess"))
        : nullptr;
    if (!suspendProcess || suspendProcess(child.game) < 0) {
        std::wprintf(L"FAIL suspend child\n");
        StopChild(child);
        CloseGuard(guardInfo, ready, exit);
        return 1;
    }
    std::wprintf(L"READY %lu\n", child.info.dwProcessId);
    std::fflush(stdout);
    Sleep(INFINITE);
    return 0;
}

int ChildMain(const std::wstring& file)
{
    HANDLE handle = CreateFileW(file.c_str(), GENERIC_READ | GENERIC_WRITE, FILE_SHARE_READ | FILE_SHARE_WRITE,
                                nullptr, CREATE_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr);
    if (handle == INVALID_HANDLE_VALUE)
        return 1;
    std::int64_t counter = 0;
    while (true) {
        counter++;
        LARGE_INTEGER zero{};
        SetFilePointerEx(handle, zero, nullptr, FILE_BEGIN);
        DWORD written = 0;
        WriteFile(handle, &counter, sizeof(counter), &written, nullptr);
        Sleep(5);
    }
}

} // namespace

int wmain(int argc, wchar_t** argv)
{
    if (argc == 3 && std::wcscmp(argv[1], L"--child") == 0)
        return ChildMain(argv[2]);
    if (argc >= 4 && std::wcscmp(argv[1], L"game-end") == 0)
        return GameEnd(argv[0], argv[2], argv[3]);
    if (argc >= 4 && std::wcscmp(argv[1], L"exit-event") == 0)
        return ExitEvent(argv[0], argv[2], argv[3]);
    if (argc >= 4 && std::wcscmp(argv[1], L"wrong-creation") == 0)
        return WrongCreation(argv[0], argv[2], argv[3]);
    if (argc >= 4 && std::wcscmp(argv[1], L"wrong-parent") == 0)
        return WrongParent(argv[0], argv[2], argv[3]);
    if (argc >= 3 && std::wcscmp(argv[1], L"resume-running") == 0)
        return ResumeRunning(argv[0], argv[2]);
    if (argc >= 4 && std::wcscmp(argv[1], L"parent-kill-host") == 0)
        return ParentKillHost(argv[0], argv[2], argv[3]);
    return 2;
}
