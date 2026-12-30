#include <windows.h>
#include <tlhelp32.h>

#include <cstdint>
#include <cstdio>
#include <cwchar>
#include <string>

namespace {

using NtResumeProcessFn = LONG(NTAPI*)(HANDLE);

constexpr DWORD kExitOk = 0;
constexpr DWORD kExitUsage = 2;
constexpr DWORD kExitParent = 3;
constexpr DWORD kExitGame = 4;
constexpr DWORD kExitEvents = 5;
constexpr DWORD kExitResume = 6;

bool ParsePid(const wchar_t* text, DWORD& value)
{
    if (!text || !*text || *text == L'-' || *text == L'+')
        return false;
    wchar_t* end = nullptr;
    unsigned long parsed = wcstoul(text, &end, 10);
    if (*end != L'\0' || parsed == 0 || parsed > 0xFFFFFFFFul)
        return false;
    value = static_cast<DWORD>(parsed);
    return true;
}

bool ParseCreationTime(const wchar_t* text, std::uint64_t& value)
{
    if (!text || !*text || *text == L'-' || *text == L'+')
        return false;
    wchar_t* end = nullptr;
    unsigned long long parsed = wcstoull(text, &end, 10);
    if (*end != L'\0')
        return false;
    value = static_cast<std::uint64_t>(parsed);
    return true;
}

std::uint64_t FileTimeValue(const FILETIME& time)
{
    return (static_cast<std::uint64_t>(time.dwHighDateTime) << 32) | time.dwLowDateTime;
}

bool CreationTimeOf(HANDLE process, std::uint64_t& creation)
{
    FILETIME created{}, exited{}, kernel{}, user{};
    if (!GetProcessTimes(process, &created, &exited, &kernel, &user))
        return false;
    creation = FileTimeValue(created);
    return true;
}

bool HasExpectedCreator(DWORD parentPid)
{
    HANDLE snapshot = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
    if (snapshot == INVALID_HANDLE_VALUE)
        return false;
    PROCESSENTRY32W entry{};
    entry.dwSize = sizeof(entry);
    DWORD self = GetCurrentProcessId();
    bool found = false;
    DWORD creator = 0;
    if (Process32FirstW(snapshot, &entry)) {
        do {
            if (entry.th32ProcessID == self) {
                creator = entry.th32ParentProcessID;
                found = true;
                break;
            }
        } while (Process32NextW(snapshot, &entry));
    }
    CloseHandle(snapshot);
    return found && creator == parentPid;
}

void EventNames(DWORD parentPid, DWORD gamePid, std::wstring& ready, std::wstring& exit)
{
    wchar_t buffer[128];
    swprintf_s(buffer, L"Local\\xrcade-game-guard-%lu-%lu-ready", parentPid, gamePid);
    ready = buffer;
    swprintf_s(buffer, L"Local\\xrcade-game-guard-%lu-%lu-exit", parentPid, gamePid);
    exit = buffer;
}

} // namespace

int wmain(int argc, wchar_t** argv)
{
    if (argc != 4)
        return kExitUsage;

    DWORD parentPid = 0;
    DWORD gamePid = 0;
    std::uint64_t expectedGameCreation = 0;
    if (!ParsePid(argv[1], parentPid) || !ParsePid(argv[2], gamePid)
        || !ParseCreationTime(argv[3], expectedGameCreation))
        return kExitUsage;
    if (parentPid == gamePid)
        return kExitUsage;
    if (!HasExpectedCreator(parentPid))
        return kExitParent;

    HANDLE parent = OpenProcess(SYNCHRONIZE | PROCESS_QUERY_LIMITED_INFORMATION, FALSE, parentPid);
    if (!parent)
        return kExitParent;

    std::uint64_t parentCreation = 0;
    FILETIME selfCreated{}, selfExited{}, selfKernel{}, selfUser{};
    if (!GetProcessTimes(GetCurrentProcess(), &selfCreated, &selfExited, &selfKernel, &selfUser)
        || !CreationTimeOf(parent, parentCreation)
        || parentCreation > FileTimeValue(selfCreated)) {
        CloseHandle(parent);
        return kExitParent;
    }

    HANDLE game = OpenProcess(PROCESS_SUSPEND_RESUME | PROCESS_QUERY_LIMITED_INFORMATION | SYNCHRONIZE,
                              FALSE, gamePid);
    if (!game) {
        CloseHandle(parent);
        return kExitGame;
    }

    std::uint64_t gameCreation = 0;
    if (!CreationTimeOf(game, gameCreation) || gameCreation != expectedGameCreation) {
        CloseHandle(game);
        CloseHandle(parent);
        return kExitGame;
    }

    std::wstring readyName, exitName;
    EventNames(parentPid, gamePid, readyName, exitName);
    HANDLE readyEvent = OpenEventW(EVENT_MODIFY_STATE | SYNCHRONIZE, FALSE, readyName.c_str());
    HANDLE exitEvent = OpenEventW(SYNCHRONIZE, FALSE, exitName.c_str());
    if (!readyEvent || !exitEvent) {
        if (readyEvent)
            CloseHandle(readyEvent);
        if (exitEvent)
            CloseHandle(exitEvent);
        CloseHandle(game);
        CloseHandle(parent);
        return kExitEvents;
    }

    HMODULE ntdll = GetModuleHandleW(L"ntdll.dll");
    auto resumeProcess = ntdll
        ? reinterpret_cast<NtResumeProcessFn>(GetProcAddress(ntdll, "NtResumeProcess"))
        : nullptr;
    if (!resumeProcess) {
        CloseHandle(readyEvent);
        CloseHandle(exitEvent);
        CloseHandle(game);
        CloseHandle(parent);
        return kExitResume;
    }

    if (!SetEvent(readyEvent)) {
        CloseHandle(readyEvent);
        CloseHandle(exitEvent);
        CloseHandle(game);
        CloseHandle(parent);
        return kExitEvents;
    }

    HANDLE waits[3] = { game, exitEvent, parent };
    DWORD waited = WaitForMultipleObjects(3, waits, FALSE, INFINITE);
    DWORD result = kExitOk;
    if (waited == WAIT_OBJECT_0) {
        result = kExitOk;
    } else if (waited == WAIT_OBJECT_0 + 1) {
        result = kExitOk;
    } else if (waited == WAIT_OBJECT_0 + 2) {
        if (WaitForSingleObject(game, 0) == WAIT_TIMEOUT)
            result = resumeProcess(game) >= 0 ? kExitOk : kExitResume;
    } else {
        result = kExitResume;
    }

    CloseHandle(readyEvent);
    CloseHandle(exitEvent);
    CloseHandle(game);
    CloseHandle(parent);
    return static_cast<int>(result);
}
