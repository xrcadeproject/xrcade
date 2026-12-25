# Picture and serial ports of the game

How XRCade gets the picture of a game and serves its COM ports.

## Game capture

Cabinets show the running game through the [GPU Capture](https://github.com/xiaopeng12138/godot-gpu-capture) addon in `addons/gpu_capture`. A `ProcessCapture` node (for example `GameCapture` in `Scenes/WashingMachine/washer_cab.tscn`) waits for the program chosen for the cabinet and hooks it at runtime. The frames go straight into the cabinet's display material through shared GPU textures. Nothing in the game's folder changes; start the game the usual way, before or after XRCade.

The addon is vendored at the version in `tools/gpu-capture.version`. To update it:

```powershell
./tools/install-gpu-capture.ps1 -Version 1.2.0
```

## Serial I/O

Cabinet I/O (touch panels, LED boards, ...) talks to the game over its COM ports. XRCade serves those ports itself; **com0com or other virtual serial port software is no longer needed.**

Each cabinet serial device has a `SerialEndpoint` (inspector: Transport, Game Process, Game Port, Legacy Port, Baud Rate). With the default `Hook` transport, XRCade watches for the game's executable (every 50 ms) and loads `xrcade_serial_hook.dll` into it as soon as it starts. The DLL intercepts the game's COM port calls: a port XRCade claims (for example COM3/COM4 touch, COM21/COM23 LEDs) is connected to XRCade through the named pipe `\\.\pipe\xrcade-serial-<game exe>-COM<n>`; every other port (a real card reader, say) still opens the real hardware. Any COM port number works. Nothing in the game's folder changes; start the game before or after XRCade.

- **MaiDXR:** `DummyTouchPanel` in the game's settings has to be 0. With 1, held touches flicker.
- **Start XRCade before the game, or restart the game after XRCade.** The game usually opens its ports during start-up; ports it opened before the hook was loaded stay unhooked (XRCade logs a warning when it hooks a game that has been running for a while).
- 64-bit games only (the picture of a 32-bit game works, see GPU Capture). For a 32-bit game, or a game whose anti-cheat blocks DLL loading, switch the endpoint to `ComPort` (below).
- If the game runs as administrator, XRCade has to as well.
- The hook writes a short log to `%TEMP%\xrcade_serial_hook.log` (set `XRCADE_SERIAL_HOOK_VERBOSE=1` in the game's environment for per-transfer detail).

To use the old com0com setup for a device, set its endpoint's **Transport** to `ComPort` and **Legacy Port** to the XRCade end of the com0com pair (for example `COM5` for a pair whose game end is `COM3`).

The hook DLL is built from `native/serial_hook` and committed as `native/serial_hook/bin/xrcade_serial_hook.dll`. To rebuild it and run its end-to-end test (needs Visual Studio C++ build tools; does not start any game):

```powershell
./native/serial_hook/tests/run-tests.ps1
```

Exported builds load the DLL from next to the XRCade executable. `tools/build-release.ps1` puts it there.
