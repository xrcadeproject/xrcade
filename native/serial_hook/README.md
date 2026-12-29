# Serial hook

`xrcade_serial_hook.dll` gives a running game COM ports that XRCade serves itself, without virtual serial port software. It works with any 64-bit Windows game that talks to its I/O boards over COM ports. Nothing in the game's folder changes.

XRCade (`Scripts/Serial/`) looks for the game's executable every 50 ms and loads the DLL as soon as the process exists. When the game opens `COM<n>`:

- **XRCade claims the port:** the game gets a handle that is connected to XRCade through a named pipe. Any port from COM1 to COM255 and any number of ports work.
- **Nobody claims it:** the original Windows function runs, so real hardware keeps working.
- **A loader emulates the port:** it put its own function in place of the program's `CreateFile` imports. The DLL finds such functions and hooks them too, up to eight for each of `CreateFileA`, `CreateFileW` and `CreateFile2`. A claimed port goes to XRCade, any other still to the loader.

Ports belong to one executable name. Several games can run at the same time and use the same port numbers.

| Object | Name | Exists while |
|---|---|---|
| Claim (event) | `Local\xrcade-serial-<exe>-COM<n>` | XRCade serves the port |
| Pipe | `\\.\pipe\xrcade-serial-<exe>-COM<n>` | XRCade serves the port |
| Baud override (shared memory) | `Local\xrcade-serial-<exe>-COM<n>-baud` | XRCade serves the port (value 0 = off) |
| Settings the game has to see (shared memory) | `Local\xrcade-serial-<exe>-COM<n>-settings` | XRCade serves the port |
| English number format (event) | `Local\xrcade-number-format-<exe>` | XRCade wants the game to see English numbers |
| Baud override of a real port | `Local\xrcade-serial-<exe>-COM<n>-realbaud` | a `SerialPassthroughOverride` exists |

`<exe>` is the lower-case file name, for example `game.exe`.

## What games can use

- **Opening:** `CreateFile` (A, W, 2), `OpenCommPort` and C runtime streams, with `COM3`, `COM3:`, `\\.\COM3`, `\\?\COM3`, `\??\COM3` or `\\.\GLOBALROOT\??\COM3`. Duplicated handles work.
- **Reading and writing:** synchronous, overlapped, completion ports, `ReadFileEx`/`WriteFileEx`, `BindIoCompletionCallback`, thread pool I/O, and all `COMMTIMEOUTS` combinations for reads.
- **Settings and status:** the comm API and the matching `IOCTL_SERIAL_*` requests.
- **Port lists:** claimed ports appear in the registry list (`SERIALCOMM`, used by .NET), `QueryDosDevice` and `GetCommPorts`. For the registry list the DLL keeps a memory-only copy under `HKCU\Software\XRCadeSerialPorts`.

## Limits

- **32-bit games** are not supported; XRCade logs a warning. Use the ComPort transport with a virtual port pair.
- **Late loading:** ports the game opened before the DLL arrived stay real. Start XRCade first, or restart the game.
- **Native API:** a program that opens the port with `NtCreateFile` itself reaches the real driver.
- **Device lists:** SetupAPI, Configuration Manager and WMI do not show claimed ports. Opening a real port through its device interface path (`\\?\ACPI#...`) is not redirected.
- **`GetDefaultCommConfig`** and the port settings dialog know real ports only.
- **Lines:** DTR, RTS and break from the game are accepted but not passed to XRCade. CTS, DSR and DCD are on while XRCade is connected.
- **Write timeouts** are stored but not applied; writes complete at once.
- **Two copies of the same executable** share their ports; the newest connection wins.
- **Anti-cheat software** may block the DLL. That is not worked around.

## Settings of the game

Some games have a switch for a stand-in device in an `.ini` file and then never open the port. A served port can name values the game has to see (`RequiredGameSettings`, `"Section/Key=Value"`). When the game opens an `.ini` file in its folder or the current one for reading, and a named key has another value there, it gets a temporary copy with that value. The copy goes away when the game closes it, and the file is never changed. Files over 1 MB, UTF-16 files, missing keys and `GetPrivateProfileString` are left alone.

## Number format

Some games read their own data files with the user's number format. Where Windows writes a decimal comma, such a game reads `120.000` as 120000 and can hang while it loads. While a `GameNumberFormat` object exists for the game, the DLL shows US English as the user's region to that process: `GetUserDefaultLCID`, `GetThreadLocale`, `GetUserDefaultLocaleName` and `GetLocaleInfo` (A, W, Ex). Windows itself and other programs keep their region. It is decided once, when the DLL is loaded, so a change needs a restart of the game.

## Experimental baud rate override

Off by default (0). The game always reads back the rate it set itself, and calls return what they would without an override.

**Without an override a hooked port is already unthrottled.** Bytes pass as fast as both sides move them, whatever rate the game sets, so an override cannot make a hooked port faster. It can only slow it down.

| Port | What the override does | A change applies |
|---|---|---|
| Served by XRCade (`SerialEndpoint.ExperimentalBaudOverride`, Hook) | Paces both directions like a real line at that rate, using the data, parity and stop bits the game set. 50 to 20,000,000 baud; other values are ignored with a warning. | At once. Bytes still queued continue at the new rate, or arrive immediately when it is switched off. |
| ComPort transport (same property) | Opens `LegacyPort` at that rate, or at `BaudRate` if the driver refuses. | At once; bytes in transit may be garbled. |
| Real port of the game (`SerialPassthroughOverride`) | The driver runs at the override while the game sees its own rate. If the driver refuses, it stays at the game's rate and the hook's log says so. Other ports are never touched. | When the game next sets its line settings. Create the object before the game opens the port. |

Pacing never loses, reorders or duplicates bytes. They are never early; they may be about a millisecond late, but the average rate is exact. A paced `WriteFile` still returns at once until 64 KB are waiting, then it waits for the line. `FlushFileBuffers` waits until the line is empty, and `ClearCommError` reports the waiting bytes. When the game closes the port, whatever is left is sent at once.

A real driver keeps its rate after the port is closed, so a port that ran with an override may still be at that rate for the next program that opens it without setting one.

## Build and test

```powershell
./build.ps1               # release build, staged into bin/ (needs the Visual Studio C++ tools)
./tests/run-tests.ps1     # build + end-to-end test, starts no game
./tests/run-tests.ps1 -NoBuild -Only pace   # groups whose name starts with "pace"
```

The test app opens ports the way games do, in 22 groups that run at the same time. Overrides on real ports are tested with a fake serial driver that the test app installs beneath the unmodified DLL, because a test PC may have no COM port. No physical port was used.

The DLL logs to `%TEMP%\xrcade_serial_hook.log`. Set `XRCADE_SERIAL_HOOK_VERBOSE=1` in the game's environment for a line per transfer. Exported builds need the DLL next to the XRCade executable.
