# Game state: rooms and cabinets that react to the game

XRCade knows what the game of each cabinet is doing. Rooms and cabinets use that for light and animation.

| Phase | Meaning |
|---|---|
| `NotRunning` | The program is not running, or none is chosen |
| `Starting` | It runs but has not reached its title yet |
| `Attract` | Title, demo, advertisement: nobody plays |
| `Menu` | Login, mode choice, anything between songs that is not the song list |
| `SongSelect` | Song list and its options |
| `Playing` | A song |
| `Result` | Score screen |
| `Unknown` | It runs, but XRCade cannot tell. Treat it like "normal", never like `Playing` |

A game needs a [profile](#profiles) on the PC, otherwise its phase is `Unknown`.

## Light and animation without a script

Add a **PhaseEffects** node to the room or cabinet scene and fill it in in the inspector:

1. **What changes:** `Lights`, `Lamp Materials` (dim with the lights), `Neon Materials` (glow), `Environment` (ambient light), `Animations` (an AnimationPlayer).
2. **Looks:** one **PhaseLook** per phase that should look different. `Light Energy`, `Ambient` and `Neon` are factors, 1 is the scene as built. `Fade Seconds` is the way there; `Hold Seconds` ends a look early, for a short celebration; `Animation` plays once when the phase begins.
3. Phases without a look show the scene as built, `Normal Fade Seconds` after the last look.

| Property | Use |
|---|---|
| `Follow` | `NearestCabinet` (default): the cabinet nearest to the player. `OneCabinet`: always `Cabinet Id`. `OneSpot`: the cabinet that the player puts into `Spot`, a `CabinetSpot` of the room |
| `Obey Room Setting` | On for rooms: the player can turn the effects off with **Room reacts to the game** on the Room page. Off for effects that belong to a cabinet |

- No fade is shorter than 0.3 s, so nothing flashes. Keep it that way in your own animations: people wear this on their head.
- Give the glow around a neon tube to `Neon Materials`, not the tube. A tube is already near white and only loses its colour.
- Materials are changed once for every object that uses them. A material that should stay as it is needs its own copy.
- Room brightness and light settings of a cabinet keep working; the factors apply on top.
- An animation must not move a property that PhaseEffects changes.

Rooms can light each cabinet's place by itself with `OneSpot`: see [creating-rooms.md](creating-rooms.md#5-follow-the-games).

`Scenes/Worlds/arcade_room.tscn` (with an animation) and `Scenes/Worlds/midnight_grid.tscn` are the examples.

## Own scripts

The autoload `GameStates` knows every cabinet by its id (`ring`, `washer`). Method and property names are the same in both languages.

| Member | |
|---|---|
| `phase_changed(cabinet_id, old, new)` | Signal. Phases arrive as numbers in GDScript, compare them with `GamePhase.Playing` |
| `detail_changed(cabinet_id, detail)` | Signal, also without a new phase |
| `source_added(cabinet_id)`, `source_removed(cabinet_id)` | Signals: a cabinet was put into the room or taken out |
| `GetCabinetIds()` | Cabinets in the room |
| `GetPhase(id)`, `GetPhaseSeconds(id)`, `GetDetail(id)`, `GetPhaseName(phase)` | Current state. A cabinet that is not in the room reads `NotRunning` |
| `GetNearestCabinetId(position, current)` | Nearest cabinet, `""` for none. Pass the last answer as `current` to avoid switching back and forth |
| `GetSource(id)` | The cabinet's `GameStateSource` node |

A room in GDScript:

```gdscript
extends Node3D

func _ready() -> void:
	GameStates.phase_changed.connect(_on_phase_changed)

func _on_phase_changed(cabinet_id: String, _old: int, new: int) -> void:
	$Curtain.visible = new != GamePhase.Playing
	if new == GamePhase.Result:
		print(cabinet_id, " finished ", GameStates.GetDetail(cabinet_id).get("song", "a song"))
```

A cabinet in C#. Every cabinet scene has a `GameStateSource` directly below its root, with `CabinetId` set to the id in `CabinetRegistry`:

```csharp
[Export] public GameStateSource GameState;

public override void _Ready() => GameState.phase_changed += OnPhase;
public override void _ExitTree() => GameState.phase_changed -= OnPhase;

private void OnPhase(GamePhase old, GamePhase phase) => _fan.Visible = phase == GamePhase.Playing;
```

`Detail` holds what the profile provides, for example `song`, `difficulty` or `stage`. It differs per game and is often empty: always read it with a fallback.

### Try it without a game

```powershell
godot --xr-mode off --path . -- --cabinets=ring --game-phase=ring:Playing
```

While running: `GameStates.ForcePhase("ring", "Result")`, and `GameStates.ClearForcedPhase("ring")` to go back.

## Notes

Notes are the taps, holds, swipes and traces that the game waits for now. A cabinet can pass them to its buttons and touch cells with `XRCade.SetTypedNote`. Sticky hands and note haptics use the same notes.

The description is a separate file next to the phase profile: `game_profiles/<program>.notes.json` (`game.notes.json` for `game.exe`). It works with or without a profile. An older XRCade rejects a profile with unknown keys. Offsets also change between builds, while phase rules usually do not. Separate files let those changes happen on their own.

XRCade opens the game's memory for reading only. It never writes to the game. Note reading does not need the state hook. [game-notes.schema.json](game-notes.schema.json) describes the file, and [examples/game-notes.example.json](examples/game-notes.example.json) shows a made-up `mono` file. Both runtimes allow the optional keys `$schema` and `description`.

### `mono`

Use `"runtime": "mono"` when the notes are objects of the game's scripts. XRCade finds classes and fields by name. It knows the 64-bit script runtime of Unity 2018.4 (`mono-2.0-bdwgc.dll`). With another layout it finds no class and reads no notes.

| Key | Meaning |
|---|---|
| `runtime` | Always `"mono"` |
| `assembly` | Assembly that contains the class |
| `class` | Full class name, with its namespace |
| `players` | Static field with an array of player objects, one per player |
| `time` | Static field with the current song time in ms |
| `running` | Optional static field. Zero means that no song runs |
| `list` | Path from a player object to its list of notes. Dots separate fields |
| `start` | Field with the start time of a note in ms |
| `end` | Field with the end time of a held note in ms |
| `kind` | Field with the integer kind of a note |
| `place` | Field with the button, cell or lane, from 0 |
| `area` | Optional field with the integer area of a note |
| `done` | Field that is nonzero when the game has judged the note |
| `areas` | Names for the values of `area`, for example `"0": "left"`. Notes with another value are left out |
| `taps`, `holds` | Kind values for notes to hit once and notes to hold. At least one value is needed across both lists, and a value can only be in one list |
| `swipes`, `traces` | Optional kind values for notes that a hand moves over, and for notes it only has to be on. Hands feel them and never stick to them |
| `names` | Optional names of types with their kind values, for example `"star": [2, 10]`. Only a-z, 0-9 and `_`. Cabinets give each name a vibration strength of its own. A kind without a name is called `tap`, `hold`, `swipe` or `trace` |

### `native`

Use `"runtime": "native"` when the notes are objects of a compiled program. XRCade finds them by offsets. A `native` file fits one build of a program. Its offsets can change when the build changes.

| Key | Meaning |
|---|---|
| `runtime` | Always `"native"` |
| `module` | File name of the program or a DLL, without a folder |
| `pointer` | Offset from the module to the first pointer. It must be more than 0 |
| `path` | Optional offsets to follow before each next pointer is read |
| `objects` | Offset of the list of objects from the pointer at the end of `path` |
| `types` | Nonempty list of vtable offsets, from the module, of objects that have notes |
| `list` | Offset of the list of notes in one of those objects. A list is a pointer and a count |
| `step_ms` | Milliseconds in one movement step. It must be more than 0 |
| `position` | Offset of the position. A note reaches the line when its position is 0 |
| `speed` | Offset of the speed. The position changes by this value in every step |
| `state` | Offset of the state of a note |
| `waiting` | Nonempty list of states for notes still to be hit or held. Other states count as done |
| `kind` | Offset of the integer kind of a note |
| `place` | Offset of the place of a note |
| `width` | Offset of the number of places a note covers |
| `next` | Offset of the pointer to the next part of a held note. Null means the end |
| `places` | Number of places in a full circle. It must be at least 1 |
| `taps`, `holds` | Kind values for notes to hit once and notes to hold. At least one value is needed across both lists, and a value can only be in one list |
| `swipes`, `traces` | Optional kind values for notes that a hand moves over, and for notes it only has to be on. Hands feel them and never stick to them |
| `names` | Optional names of types with their kind values, for example `"star": [2, 10]`. Only a-z, 0-9 and `_`. Cabinets give each name a vibration strength of its own. A kind without a name is called `tap`, `hold`, `swipe` or `trace` |

Offsets are integers or strings such as `"0x1f0"`. The fields `objects`, `list`, `position`, `speed`, `state`, `kind`, `place`, `width` and `next` must be from 1 to 4096.

### When a note is due

A tap, swipe or trace is due from 150 ms before its start until 150 ms after it. A hold is due from 150 ms before its start until its end. Notes that the game has judged done are left out, as are kinds that are in none of the lists.

## Watch a function

A profile or a cabinet can name further functions of the game, and a script reacts to their calls. This is only watching: the arguments are copied before the function runs, nothing in the game is changed, and no call is held back.

A made-up game calls `SetLamp(uint8_t id, const uint8_t *colours, const char *mode)` in `lamps.dll`. In the profile:

```json
"watches": [
  {
    "name": "lamp", "module": "lamps.dll", "function": "SetLamp",
    "arguments": [
      { "name": "id", "index": 1, "type": "u8" },
      { "name": "colours", "index": 2, "type": "bytes", "size": 6 },
      { "name": "mode", "index": 3, "type": "text", "size": 32 }
    ]
  }
]
```

Add a **FunctionWatch** node to the cabinet, set `Watch Name` to `lamp` and connect its signal:

```gdscript
extends Node3D

@onready var watch: FunctionWatch = $FunctionWatch
@onready var light: OmniLight3D = $Light

func _ready() -> void:
	watch.called.connect(_on_lamp)

func _on_lamp(arguments: Dictionary) -> void:
	var colours = arguments.colours # null when the game passed no readable buffer
	if arguments.id == 1 and colours != null:
		light.light_color = Color8(colours[0], colours[1], colours[2])
```

| FunctionWatch | |
|---|---|
| `called(arguments)` | Signal on the main thread, one per call. Keys are the argument names |
| `GetLast()` | Arguments of the newest call, empty before the first |
| `IsActive` | The function is hooked in the running game |
| `LostEvents` | Calls that never arrived, with `"keep": "all"` |
| `WatchName` | Which watch to listen to. Several nodes may listen to one |
| `WatchDefinition` | A watch the cabinet brings along, see below |
| `GameProgramOverride` | Program to watch outside a cabinet, e.g. in a test scene |

### Keys of a watch

| Key | Meaning |
|---|---|
| `name` | What nodes listen to. A profile may list 16 watches, each name once |
| `module`, `function` | As in [`leds`](#led-colours) |
| `arguments` | Up to 4 values to copy. Each has a `name`, an `index` (which argument of the function, 1 to 4) and a `type`. Empty: only that the function was called |
| `when` | As in `leds`: only calls with this `value` in an integer argument count |
| `keep` | `all` (default): every call. `latest`: only the newest, for a function that is called far more often than anyone needs |

| `type` | The function's argument | In GDScript |
|---|---|---|
| `u8` `u16` `u32` `u64` `i8` `i16` `i32` `i64` | An integer or a pointer | `int`. A `u64` above the largest `int` turns negative |
| `bytes` | Pointer to a buffer. `size` is required, 1 to 1024 | `PackedByteArray` of that size |
| `text` | Pointer to zero-terminated UTF-8. `size`: most bytes, 1 to 256 (default) | `String` |
| `wtext` | Pointer to zero-terminated UTF-16. `size`: most characters, 1 to 256 (default) | `String` |

A null or unreadable pointer gives `null`.

**Floating point arguments cannot be watched**, and the function itself may not take any: like `leds`, the hook hands on the four integer argument registers only. A function with more than four arguments cannot be watched either, and the game would not work right with it. Functions XRCade itself hooks, those that open files, cannot be watched.

### Timing and limits

- XRCade reads every 30 ms. The game keeps the last 1024 calls of all `all` watches together and never waits for XRCade: what is not read in time is overwritten and counted in `LostEvents`.
- At most 256 calls of one watch are emitted per frame, the rest in the next ones. Calls of one watch arrive in order, calls of different watches not necessarily.
- A restarted XRCade hears new calls only.
- The values are those the game passed in. A buffer the function fills is copied before it is filled.
- A function used by `leds` and watches, or by several watches, is hooked once.
- Watches may be added and changed while the game runs. A hook stays until the game ends, at most 64 functions.

### A cabinet that brings its own watch

A package cannot write the player's profile. It puts one entry, in the same format, into `WatchDefinition`:

```json
{ "name": "lamp", "module": "lamps.dll", "function": "SetLamp", "arguments": [ { "name": "id", "index": 1, "type": "u8" } ] }
```

It is added for this run only and also works for a game without a profile file. `Watch Name` may stay empty. When the player's profile has a watch of the same name, the player's counts.

### LED colours without C#

A **GameLeds** node gives a cabinet the colours of the profile's [`leds`](#led-colours): the signal `frame(colors: PackedColorArray)`, `GetColors()`, `Count` and `IsActive`. `ShowColors(colors)` shows test colours without a game. It also has `GameProgramOverride`.

`LedDefinition` lets a cabinet bring its own LED description, in the format of the profile's `leds` object. It works without a profile file on the PC. When the player's profile has `leds`, the profile's counts. When several `GameLeds` nodes bring a description, the first one counts; a node that leaves the tree removes its description. A description that cannot be parsed gives one warning and is ignored.

### A watch without a game

A cabinet's `GameStateSource` takes made-up calls: `GameStates.GetSource(id).ReportCall("lamp", {"id": 1, "colours": PackedByteArray([255, 0, 0])})`.

## How it works

XRCade loads `xrcade_state_hook.dll` into the running game, with the injector of the serial hook. The DLL watches the Windows functions that open files and notes each path in shared memory; XRCade reads it every 30 ms. Most games keep each screen and song in its own file, so the paths tell which screen is loading. The DLL passes every call through unchanged and, apart from LED colours and the arguments of watched functions, does not read the game's data. It writes none, so scores and behaviour stay as they are.

- The hook is only loaded when the program has a profile, a cabinet brings a watch or an LED description, or a recording was asked for.
- XRCade may start or restart while the game runs: the last 4096 opened files stay readable.
- With an LED function in the profile the DLL also copies the colours the game sends to its LED board, see [LED colours](#led-colours).
- 64-bit games only. A game that keeps everything in one archive, or that loads all screens at start, gives no usable signal and stays `Unknown`.
- A game that runs as administrator needs XRCade to run as administrator too.
- A phase begins when the screen starts to load, usually a moment before it is visible.
- When something fails, the log has one warning, the phase is `Unknown` and the rest keeps working.

Source: `native/state_hook` (DLL), `Scripts/GameState/` (`GameStateWatcher`, `SignalRing`, `GameProfile`, `PhaseTracker`, `LedHook`, `LedLayout`, `WatchSpec`, `WatchHook`). Exported builds need `xrcade_state_hook.dll` next to the XRCade executable.

## Profiles

A profile is a JSON file on the PC, named after the program:

`%APPDATA%\Godot\app_userdata\xrcade\game_profiles\<program>.json` (`game.json` for `game.exe`)

XRCade ships none. Do not commit profiles of real games: their file names are the game's. [examples/game-profile.example.json](examples/game-profile.example.json) shows a made-up game, [game-profile.schema.json](game-profile.schema.json) gives completion in editors.

```json
{
  "version": 1,
  "starting_seconds": 60,
  "rules": [
    { "match": "*/Levels/Title.level", "phase": "Attract", "clear": ["song", "stage"] },
    { "match": "*/Levels/SongList.level", "phase": "SongSelect" },
    { "match": "*/Levels/Stage.level", "when": ["SongSelect"], "phase": "Playing", "count": "stage" },
    { "match": "*/Songs/*/{song}_{difficulty}.chart", "when": ["SongSelect", "Playing"] }
  ]
}
```

| Key | Meaning |
|---|---|
| `starting_seconds` | A game younger than this with no matching rule yet is `Starting`, an older one `Unknown`. Default 60 |
| `match` | The whole path with forward slashes, ignoring case. `*` any text, `?` one character, `{name}` text without a slash that goes into the detail |
| `phase` | The phase that starts. Of the matching rules with a phase only the first counts; rules without one all apply |
| `when` | The rule only counts in these phases |
| `detail` | Fixed texts for the detail |
| `count` | A detail that goes up by one, from 1 |
| `clear` | Details to remove first |

A misspelt key or phase makes the whole profile invalid; the log says which rule.

### LED colours

A profile may name the function the game calls to send colours to its LED board. XRCade then shows them on the cabinet: on the ring of WACVR, on the light box of MaiDXR.

```json
"leds": { "module": "led_driver.dll", "function": "SetLeds", "argument": 2, "offset": 4, "count": 480, "format": "rgbx" }
```

| Key | Meaning |
|---|---|
| `module` | File name of the DLL the game loads for its LED board |
| `function` | Name of the function in it that gets the colours. It may have up to four arguments, all integers or pointers |
| `argument` | Which argument points to the buffer, 1 to 4. Default 1 |
| `offset` | Bytes in front of the first LED, for example 4 for a counter. Default 0 |
| `count` | Number of LEDs. WACVR needs 480, two per touch cell; MaiDXR 2, one per player |
| `format` | Bytes of one LED in order: `r`, `g`, `b`, and `x` for one without a meaning. Default `rgb` |
| `layout` | `interleaved` (default): all bytes of the first LED, then those of the second. `planar`: the first byte of all LEDs, then the second of all, so with `rgb` all reds, all greens, all blues |
| `open` | The function in the same module that opens the LED board, and the `result` (default 1) that means success: `{ "function": "OpenLeds", "result": 1 }`. Only for a game that stops sending without a board. XRCade then answers in place of a missing one |
| `when` | Only calls with this `value` in the integer argument number `argument` count, for a function that also sends other things. `bits` is the size of that argument: 8, 16 or 32 (default) |

One function for many lamps, where command 7 sets two LEDs behind a byte pair without a meaning:

```json
"leds": {
  "module": "lamps.dll", "function": "SetLamps", "argument": 3, "offset": 2, "count": 2, "layout": "planar",
  "when": { "argument": 2, "value": 7, "bits": 8 }
}
```

- The hook sits on the function that the game gets when it asks for this name, so it also works when a loader hands the game a replacement for the driver.
- The game has to send colours at all. A game that finds neither an LED board nor a replacement for one often stops sending. With `open` in the profile it goes on: when the function does not answer with `result`, the game gets `result` from XRCade, and so does each later call that sends colours, without the driver. A board or a replacement that does answer is used as before.
- `open` has to be hooked before the game calls it, so XRCade has to run before the game. An XRCade before this version refuses a profile with `open`.
- The call always goes on to the original function, and its result back to the game.
- The hook stays in the game until the game ends. A changed layout applies at once, another `module` or `function` after the game restarts.
- Give `bits` the size in the function's declaration. The rest of a small argument's register is garbage, so a byte compared with 32 bits never matches.
- When no frame arrives for a second, the ring goes back to lighting touched cells.
- The light box keeps the last colour as long as the game runs, because a game may send one only when it changes. It is still there after a restart of XRCade. Without a colour it is white.

To find the function, look at the DLLs beside the game, list their exports (`dumpbin /exports`) and read how the game calls the one that takes the colours.

### Make a profile

1. Choose the game for the cabinet, then start XRCade with `-- --record-game-signals`.
2. Start the game and go through it once: title, demo, login, song list, a song, result, back to the title. Write down when each screen appeared.
3. Open `<program>.signals.log` in the profile folder. Each line has a time and a path. Look for files that open at the times you wrote down, level or scene files first.
4. Write the rules. XRCade reads the profile again when you save it, and the recording then shows the phase behind every line that matched.
5. Go through the game again and compare the `[GameState]` lines in XRCade's log with the screen.

Things to look for:

- **A file that opens on several screens.** Song lists often load the playing screen for a preview. Limit the rule with `when`.
- **Screens nobody checked.** Give them `"phase": "Unknown"`. Without a rule the last phase simply stays.
- **The demo.** It may load the same files as a song. `when` keeps it from counting as `Playing`.

## Tests

```powershell
dotnet run --project tests/GameState.Tests       # profiles and phases
./native/state_hook/tests/run-tests.ps1          # builds the DLL, end to end with a test program (no game needed)
godot --headless --xr-mode off --path . --script res://tests/GameState.Api/api_test.gd -- --game-phase=washer:Result
godot --headless --xr-mode off --path . --script res://tests/GameState.Api/effects_test.gd
godot --headless --xr-mode off --path . --script res://tests/GameState.Api/watch_test.gd
```
