# XRCade room sound

`xrcade_room_sound.dll` is a plain C DLL that plays the sound of up to four games through
WASAPI shared mode, positioning each cabinet's two speakers in a room and adding early
reflections and late reverb. `Scripts/Sound/RoomSound.cs` wraps the C API for XRCade.
The same engine renders offline for tests and analysis.

## Build

```powershell
./native/room_sound/build.ps1
```

The script finds MSVC (through `vswhere` when `cl.exe` is not on `PATH`) and Ninja, builds
`xrcade_room_sound.dll` and the loopback test helper into `native/room_sound/build/Release/`,
and stages the DLL into `native/room_sound/bin/xrcade_room_sound.dll`. `-Config Debug` builds
without staging.

The test program is standalone:

```powershell
dotnet build tests/RoomSound.Tests/RoomSound.Tests.csproj
dotnet run --project tests/RoomSound.Tests/RoomSound.Tests.csproj
```

## C API

The public interface is `src/room_sound.h`. All functions use UTF-8 for text, return an
`rs_result` code (or a non-negative count/frame count), and take one `rs_handle *` created
with `rs_create()` and released with `rs_destroy()`.

| Function | Purpose |
|---|---|
| `rs_version()`, `rs_result_text(code)` | DLL version and result text |
| `rs_start(handle, device_utf8)` | Start WASAPI output; empty or `NULL` selects the default render device |
| `rs_start_offline(handle, rate, channels, period_frames)` | Start the same engine without a device; `period_frames` 0 picks 10 ms |
| `rs_render_offline(handle, out, frames)` | Render interleaved float frames |
| `rs_stop(handle)` | Stop playback or offline rendering |
| `rs_list_devices(devices, capacity)` | List active render endpoints, their format and smallest period |
| `rs_set_preset(handle, preset)` | Select Off, Small room, Arcade or Large hall |
| `rs_set_room(handle, room)` | Set room size, wall damping, reverb, wet and shelf parameters |
| `rs_set_listener(handle, position, forward, up)` | Set the head position and orientation |
| `rs_set_speakers(handle, game, left, right)` | Set each speaker's position and facing direction |
| `rs_set_cabinet(handle, game, left_pos, right_pos, direction)` | Convenience setter for a cabinet's two speakers |
| `rs_set_game_volume(handle, game, volume)` | Per-game volume, 0 to 1 |
| `rs_set_master_volume(handle, volume)` | Overall volume, 0 to 1 |
| `rs_set_reach(handle, game, reach)` | Distance reach in metres, clamped to 1.5 to 20 |
| `rs_set_distance_delay(handle, enabled)` | Enable propagation delay by distance (off by default) |
| `rs_set_shared_memory(handle, game, pid)` | Attach a game's shared memory block |
| `rs_push_stereo(handle, game, interleaved, frames, rate)` | Push stereo float frames directly |
| `rs_get_status(handle, status)` | Read wait, period, gaps, peak, format and device state |
| `rs_copy_device_name(handle, buffer, bytes)` | Copy the active endpoint's friendly name |
| `rs_copy_problem(handle, buffer, bytes)` | Copy the current problem text |

`rs_status` reports `wait_ms` (largest source backlog in the last block), `target_wait_ms`,
`output_period_ms`, `gaps`, `frames_rendered`, `peak` (session maximum output magnitude),
`sample_rate`, `channels`, `period_frames`, `active_streams`, `running`, `offline`, `reopens`
and `using_client3`.

Coordinates use metres with `y` up. The room spans `x` in `[-size_x/2, size_x/2]`, `y` in
`[0, size_y]` and `z` in `[-size_z/2, size_z/2]`. The default listener is at `(0, 1.6, 0)`
facing `(0, 0, -1)` with up `(0, 1, 0)`. Each game starts with speakers at `(±0.35, 1.2, -2)`
facing `(0, 0, 1)`, reach 20 m, volume 1 and distance delay off.

`RoomSound.cs` exposes the same calls as `RoomSound`, including `Start`, `StartOffline`,
`RenderOffline`, `PushStereo`, the setters, `Status`, `DeviceName`, `Problem` and `ListDevices`.
It searches for the DLL beside the assembly, through `XRCADE_ROOM_SOUND_DLL` and in
`native/room_sound/bin/`.

## Inputs

### Shared memory

A game's sound hook writes `Local\xrcade-sound-<pid>`. The block is 1,048,760 bytes: a 24-byte
header followed by four 262,184-byte stream records. The player opens it read-only and reads
the ring directly on the audio thread.

Header:

| Offset | Field | Meaning |
|---:|---|---|
| 0 | `magic` u32 | `0x444E5358`, bytes `XSND` |
| 4 | `version` u32 | 1 |
| 8 | `size` u32 | block size in bytes, at least 1,048,760 |
| 12 | `command` u32 | writer field, not changed by the player |
| 16 | `heartbeat_ms` u64 | writer field, not changed by the player |
| 24 | `streams[4]` | stream records |

Each stream record has a 40-byte header and a `float[32768 * 2]` ring:

| Offset | Field | Meaning |
|---:|---|---|
| 0 | `serial` u32 | increases for each new stream in the slot; 0 means free |
| 4 | `state` u32 | 0 closed, 1 stopped, 2 running |
| 8 | `rate` u32 | stream sample rate, 8,000 to 384,000 Hz |
| 12 | `channels` u32 | source channel count, 1 to 8 |
| 16 | `flags` u32 | read as part of the layout, ignored |
| 20 | `padding_frames` u32 | read as part of the layout, ignored |
| 24 | `written` u64 | frames ever written, published after the samples |
| 32 | `last_write_qpc` u64 | QPC timestamp of the last write |
| 40 | `ring` | 32,768 stereo interleaved float frames at the stream rate |

The player checks `magic`, `version` and `size`, and plays every stream with `serial != 0`,
`state == 2`, a valid rate and 1 to 8 channels. All running streams of a game are mixed.
When a slot's `serial` changes, playback ramps from the old output into the new stream over
5 ms. Invalid or missing blocks and invalid headers fade out and play silence.

### Push

`rs_push_stereo` queues stereo float frames for one game at a chosen rate. Each game has a
1,048,576-frame ring protected by a mutex for callers. The audio thread consumes it without
blocking and publishes its read position. Push is used by tests and is available for network
sound later.

## Output

`rs_start` opens the selected render endpoint in WASAPI shared mode with event-driven
buffering. When `IAudioClient3` is available, it asks `GetSharedModeEnginePeriod` for the
smallest period and opens with `InitializeSharedAudioStream` at that period. If that is not
available or is rejected, it re-activates a clean client and uses `IAudioClient::Initialize`
with the normal engine period. The audio thread joins MMCSS with the task name `Pro Audio`
and critical priority.

An empty device selector uses the default console render endpoint, falling back to the
multimedia role. A selector matches an exact endpoint ID, an exact friendly name, or a
case-insensitive substring of either. `rs_list_devices` reports active endpoints and their
smallest offered period.

The endpoint mix format may be IEEE float 32-bit or PCM 16, 24 or 32-bit (including 24 valid
bits in a 32-bit container), at 8,000 to 384,000 Hz and 1 to 64 channels. Stereo is written
to the first two channels and extra channels are zeroed; mono output is averaged. The DSP
runs at the endpoint rate.

A monitor thread probes the selector and the endpoint format signature (ID plus mix format)
every 150 ms. If the device disappears, the default changes or the mix format changes, it
asks the render loop to reopen. WASAPI errors also close and reopen the stream. The loop
waits 60 ms before reopening after a loss or change, retries a failed open every 100 ms, and
resets the DSP to the new endpoint format.

## Signal path

### Sources and clock drift

Each shared stream and push stream has its own cursor and resampling ratio. Fractional
positions use Catmull-Rom cubic interpolation once three frames of history exist and linear
interpolation before that. A shared stream starts at a wait of two output periods. The wait
target rises by one output period after a gap (up to eight periods) and decays back with a
5 s time constant. Backlog error steers the resampling ratio within ±0.5 % of the
source/output rate ratio, smoothed over 30 ms.

When no frames are written for 100 ms and the backlog is below 100 ms, the stream is treated
as paused and fades to silence if its buffer drains. On resume, or when the backlog exceeds
100 ms, playback jumps to the newest segment once two output periods plus a small
interpolation margin of fresh data exist, with a 5 ms linear ramp. A change of stream serial
or rate keeps the last output sample as the ramp start and ramps into the new segment.

### Spatialisation

Each game's left channel feeds its left speaker and its right channel feeds its right speaker.
For every speaker and ear the engine computes:

- distance level from `SoundReach.Level(distance, reach)` and speaker directivity
  `0.65 + 0.35 * facing`;
- optional propagation delay `distance / 343` m/s, off unless requested;
- interaural time difference up to 0.65 ms from the lateral component of the speaker
  direction relative to the listener;
- interaural level difference up to 2.85 dB and a one-pole head-shadow low-pass filter on the
  far ear, down to about 5 kHz at full lateral;
- a rear treble factor of `1 - 0.55 * rear` and an air-absorption cutoff of
  `18000 / (1 + 0.12 * distance)` Hz.

The dry signal for each ear is the sum of both speakers after these level, delay and
low-pass filters. Head rotation changes the lateral, front/back and ear-shadow targets.

### Room

The wet path of each speaker uses `sqrt(level) * directivity` as its distance falloff, so it
decays more slowly than the dry path while still reaching exact silence at `reach`.

Early reflections use the image-source method in the rectangular room. Six first-order
images and up to six of the fifteen second-order images, sorted by path length, feed 12
taps. Each tap has the reflection coefficient product `(1 - damping_x/y/z)` of its walls, a
`1 / (1 + 0.05 * path)` loss, the extra path delay relative to the direct sound divided by
343 m/s, stereo panning and slight rear attenuation. Early reflections pass through a
low-pass whose cutoff is `18000 * exp(-3 * average_wall_damping)` Hz.

Late reverb is an 8-line feedback delay network with line delays of 23.3, 29.7, 37.1, 41.1,
43.7, 47.9, 53.3 and 59.9 ms, a predelay line and an 8x8 Hadamard mixing matrix normalised by
`1/sqrt(8)`. A one-pole split at 700 Hz separates bass and treble; every line uses separate
feedback gains `10^(-3 * line_delay / T60_bass)` and `10^(-3 * line_delay / T60_treble)`.
The mono late output is added to both ears with `late_gain`.

The wet mix passes through a bass shelf: a one-pole low-pass at `bass_shelf_hz`, with
`bass_shelf_gain - 1` added to the wet low band.

### Mix, smoothing and limiter

Game volume (one per game) and master volume (overall) are 0 to 1 and smoothed over 30 ms.
All continuous room, spatial, shelf, filter and gain targets use 30 ms smoothing. Speaker
moves and preset changes update targets per block and interpolate early-tap gains, tap
delays and filter cutoffs sample by sample; ear gains and delays are smoothed per sample.

The final stereo mix passes through a limiter with a ceiling of `0.891250938` (-1 dBFS).
Below the ceiling the limiter is bypassed exactly; above it both channels are scaled so the
peak equals the ceiling. The engine clamps non-finite and extreme input samples throughout.

## Distance curve

`SoundReach.Level(distance, reach)` in `Scripts/Sound/RoomSound.cs` and `ReachLevel` in
`src/dsp.cpp` implement the same function:

```text
distance <= 1:              1
1 < distance < reach:       clamp((1/distance - 1/reach) / (1 - 1/reach), 0, 1)
distance >= reach:          0
```

`reach` is clamped to 1.5 to 20 m. The function is continuous, monotonic, full level within
1 m, and exactly zero at and beyond `reach`. Wet reflections use `sqrt(Level)`, which is also
zero at `reach`.

## Presets

Presets are data in `PresetRoom` (`src/dsp.cpp`). Room size is width (x), height (y), depth
(z) in metres. Wall damping is 0 (hard) to 0.98 (absorbing); reflection coefficient is
`1 - damping`.

| Preset | Size x/y/z m | Wall damping x/y/z | Reverb bass/treble s | Early/late/wet | Bass shelf | Predelay ms |
|---|---|---|---|---|---|---|
| Off | 14 / 3.2 / 10 | 0.60 / 0.70 / 0.90 | 0.20 / 0.20 | 0 / 0 / 0 | 1.00 @ 160 Hz | 0 |
| Small room | 5.5 / 2.5 / 4.0 | 0.42 / 0.55 / 0.74 | 0.32 / 0.25 | 0.45 / 0.65 / 0.22 | 1.12 @ 180 Hz | 4 |
| Arcade (default) | 14 / 3.2 / 10 | 0.48 / 0.62 / 0.86 | 0.55 / 0.45 | 0.72 / 0.85 / 0.105 | 1.40 @ 160 Hz | 6 |
| Large hall | 30 / 8 / 20 | 0.22 / 0.28 / 0.52 | 1.50 / 1.30 | 0.55 / 0.95 / 0.30 | 1.15 @ 150 Hz | 18 |

Arcade is 14 m wide, 10 m deep and 3.2 m high, with carpeted damping, a measured T60 near
0.47 s, dense early reflections and a warm wet low end. At 0.8 m its wet level is about 21 dB
below the dry level, keeping close cabinets clear and rhythm sharp.

## Threading and snapshots

One `rs_handle` may be used from any thread. Configuration setters write into one of eight
snapshot slots under a writer mutex and publish the slot index atomically; the audio thread
reads the snapshot without locks. Status values are atomics. Start, stop and offline render
are serialised by control and render mutexes. The shared memory block is opened read-only.

## Tests

`tests/RoomSound.Tests` runs independent groups in parallel and finishes in about six
seconds:

- C# and native distance formulas, monotonicity, silence at reach and `sqrt(level)` wet falloff;
- stereo mirror symmetry, ITD, head shadow, behind-versus-front treble, optional distance
  delay, air damping and per-block speaker movement without zipper noise;
- room box size, wall damping, bass/treble decay, bass shelf, preset order and 10 % T60
  targets, dry Off preset and Arcade as default;
- limiter ceiling and bypass below -1 dB, extreme and non-finite input, per-game and master
  volume, smoothing time constants;
- shared memory validation, read-only access, serial resets, multi-stream mixing and push
  parity;
- 30 minutes of 200 ppm drift without a gap, ±0.5 % speed cap and stable level, pause fades,
  resume ramps and backlog jumps;
- CPU cost per game under 2 % of one core;
- one real-device run on a virtual render endpoint when one is present, measuring the delay
  from a shared-memory write to the detected loopback click at peak 0.02 or less, without
  loading ASIO or changing any device or volume.

The WAV test renders 10 s of a built-in beat at 48 kHz stereo and writes four 1,920,044-byte
16-bit PCM files to `build/room-sound/`:

- `beat-dry.wav` (Off preset, 1 m);
- `beat-arcade-0.8m.wav` (Arcade, 0.8 m);
- `beat-arcade-3m.wav` (Arcade, 3 m);
- `beat-arcade-6m.wav` (Arcade, 6 m).

## Methods followed

The implementation follows published descriptions and does not vendor third-party DSP code:

- Windows Core Audio documentation for WASAPI shared-mode event-driven streaming and
  `IAudioClient3` low-latency shared streams.
- Allen and Berkley (1979), "Image method for efficiently simulating small-room acoustics",
  JASA 65(4), for the rectangular-box image-source early reflections.
- Schroeder (1962), "Natural sounding artificial reverberation", and Jot and Chaigne (1991),
  "Digital delay networks for designing artificial reverberators", for the feedback delay
  network and T60 feedback gain.
- Brown and Duda (1998), "A structural model for binaural sound synthesis", IEEE Transactions
  on Speech and Audio Processing 6(5), for the interaural time/level and head-shadow model.
- Keys (1981), "Cubic convolution interpolation for digital image processing", for
  Catmull-Rom fractional resampling.
- Giannoulis, Massberg and Reiss (2012), "Digital dynamic range compressor design: a tutorial
  and analysis", J. Audio Eng. Soc. 60(6), for the limiter behaviour.
