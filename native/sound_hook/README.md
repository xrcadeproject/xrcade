# Sound hook

`xrcade_sound_hook.dll` copies what a running game plays into shared memory before Windows
receives it, and replaces the game's buffers with silence while XRCade asks for it. The game's
own audio calls still reach Windows with the same sizes, flags and timing. It works in any
64-bit Windows game that plays through WASAPI, DirectSound or `waveOut`.

`Scripts/Sound/SoundHookService.cs` loads the DLL into the game process through the same
injector as the other hooks and keeps the shared memory alive with a heartbeat every 100 ms.
`Scripts/Sound/SoundBlock.cs` reads the block without Godot.

| Object | Name | Exists while |
|---|---|---|
| Shared memory | `Local\xrcade-sound-<pid>` | the sound hook is loaded in that process |

## Shared memory

The layout is in `src/sound_block.h`, little endian with natural alignment. `SoundBlock.cs` and
the C# tests have the same layout. The block is 1,048,760 bytes: a 24-byte header followed by
four stream records of 262,184 bytes.

Header:

| Offset | Field | Meaning |
|---:|---|---|
| 0 | `magic` u32 | `XSND` (`0x444E5358`), written last when the hooks are ready |
| 4 | `version` u32 | 1 |
| 8 | `size` u32 | size of the block in bytes |
| 12 | `command` u32 | 0 play as usual, 1 silent, written by XRCade |
| 16 | `heartbeat_ms` u64 | `GetTickCount64` written by XRCade every 100 ms |
| 24 | `streams[4]` | stream records |

Each stream record starts with a 40-byte header and ends with `ring` (`float[32768 * 2]`):

| Offset | Field | Meaning |
|---:|---|---|
| 0 | `serial` u32 | goes up with each new stream in this slot; 0 means free |
| 4 | `state` u32 | 0 closed, 1 stopped, 2 running |
| 8 | `rate` u32 | stream sample rate in Hz |
| 12 | `channels` u32 | channel count of the game's stream |
| 16 | `flags` u32 | 1 exclusive, 2 guessed, 4 silenced now |
| 20 | `padding_frames` u32 | frames of the game still waiting in Windows at the last write |
| 24 | `written` u64 | frames ever written to this stream |
| 32 | `last_write_qpc` u64 | `QueryPerformanceCounter` at the last write |
| 40 | `ring` | 32,768 stereo frames, interleaved float |

The ring holds stereo interleaved float at the stream's rate. Front left and front right pass
through at 1.0. Centre and LFE go to both sides at 0.7071. Back, side and front-of-centre
channels go to their own side at 0.7071; a back centre goes to both at 0.7071. When a channel
mask does not match the channel count, the default layout for that channel count is used.

One writer writes the ring; any number of readers copy from it without blocking the game. Frames
are written into the ring first, then `written` is published with release ordering. A reader
skips frames that the ring has already overwritten. `SoundBlock.ReadFrames` and
`SoundBlock.ReadLatest` implement that.

## What it hooks

At load the DLL activates an `IAudioClient` on the default render endpoint (or the first active
endpoint that accepts it) and hooks the function addresses taken from its COM vtables, plus the
`IAudioRenderClient` and `IAudioClient3` vtables. That catches streams opened before the DLL
was loaded as well as streams created later.

- `IAudioClient`: `Initialize`, `Start`, `Stop`, `Reset`, `Release`, `GetService`
- `IAudioClient3`: `InitializeSharedAudioStream`
- `IAudioRenderClient`: `GetBuffer`, `ReleaseBuffer`, `Release`
- `IUnknown::Release`, so a released client or render object clears its stream slot

Shared, exclusive and `IAudioClient3` streams are tracked for the same client object. Each new
stream takes the next serial number and a free stream slot. Formats are read from the
`WAVEFORMATEX` passed to `Initialize` or `InitializeSharedAudioStream`:

- PCM 16-bit
- PCM 24-bit in a 24-bit container
- 24 valid bits in a 32-bit container
- PCM 32-bit
- IEEE float 32-bit
- 1 to 8 channels, 1 kHz to 768 kHz

Older Windows sound APIs end in the same calls: `waveOut` and DirectSound buffers are mixed by
Windows into an `IAudioClient` stream, so the hook sees and can silence them. The test app plays
one stream through each of both APIs and checks the ring, silence and restore.

## Silence

The DLL silences a stream only while `command` is 1 and `heartbeat_ms` is younger than 500 ms.
The change uses a 5 ms linear ramp down to silence and back up, so the first and last samples
do not click. While fully silent the buffer is filled with zeros. The game's calls still reach
Windows with the same frame counts, flags, period and buffer sizes.

If the game itself sets `AUDCLNT_BUFFERFLAGS_SILENT`, the ring receives zeros for those frames and
the ramp still moves without touching the buffer. `flags` bit 4 (`SilencedNow`) is set while the
silence gain is above zero. A guessed stream is never silenced.

If XRCade closes, crashes or freezes, the heartbeat stops. Within 500 ms the DLL treats the
command as gone, ramps back to the game's own sound and keeps playing.

## Streams opened before the hook

A stream that was already running before the DLL loaded cannot be observed at `Initialize`.
It is found at its first `GetBuffer` call. The real format is then unknown; the DLL uses the
endpoint mix format that `GetMixFormat` returns for the endpoint the process plays on (found at
load by matching audio session process ids) if that endpoint can be identified, otherwise the
probe endpoint's mix format. The stream is marked `guessed` (flag 2), its ring is decoded with
that format, and it is never silenced. Its ring only matches the game when the game's real
stream format matches the guessed format.

## Limits

- **64-bit only.** 32-bit processes are refused; `SoundHookService.Problem` says so.
- **ASIO is out of reach.** ASIO talks to the audio driver directly and never reaches the WASAPI
  client, so no stream appears in shared memory after 3 s. The hook never loads an ASIO driver.
- **Four stream slots.** The DLL keeps up to 64 streams internally, but only the first four have
  a record and ring in the shared block.
- **Already-open streams** use the guessed format described above and are never silenced.
- **Unsupported formats and rates** outside 1 kHz to 768 kHz are treated like an unknown format:
  the stream is marked guessed and uses the endpoint mix format.
- **Already-open streams** found only at `GetBuffer` have no known `IAudioClient` pointer, so
  `padding_frames` stays 0 for them.
- **Exclusive formats** depend on the endpoint. The virtual endpoint used by the tests refused
  exclusive 24-in-32, PCM 32 and float 32 with `AUDCLNT_E_UNSUPPORTED_FORMAT` (`0x88890008`), so
  those three exclusive cases are skipped there.
- **A fault in the hook** is caught and does not reach the game; the original function still
  runs. The DLL pins itself in the process and is not unloaded while the game runs.
- **No locking, allocation or logging after a stream is known.** The sound-path `GetBuffer` and
  `ReleaseBuffer` hooks use atomics only; the table lock and record allocation happen only when
  a new stream is first learned. Logging and endpoint discovery happen once during load.

## Build and test

```powershell
./build.ps1               # Release build, staged into bin/ (needs the Visual Studio C++ tools)
./tests/run-tests.ps1     # build + end-to-end test, starts no game
./tests/run-tests.ps1 -NoBuild
```

The test program `sound_test_app.exe` plays a known 1 kHz signal (peak 0.02) in each format and
checks the ring sample by sample, silence through process loopback, the ramp, heartbeat expiry,
a hard-killed XRCade helper, a stream opened before the hook, two streams, format changes,
1000 stream opens and release-to-reader delay. Every case picks a virtual, non-default render
device and never changes the default device, its format or volume. Independent cases run at the
same time; the suite takes under 60 s. To run the harness directly after a build:

```powershell
dotnet run -c Release --project tests/SoundHook.Tests -- `
  native/sound_hook/build/Release/sound_test_app.exe native/sound_hook/bin/xrcade_sound_hook.dll
```

The DLL logs load results to `%TEMP%\xrcade_sound_hook.log`. It does not log in the sound path.
