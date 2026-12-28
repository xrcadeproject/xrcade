# Creating a cabinet

You can make a cabinet for XRCade in Godot and give it to other players as one file. They import the file in XRCade. They do not need a new version of XRCade.

This page goes from nothing to an imported cabinet. For rooms, read [creating-rooms.md](creating-rooms.md). All nodes and methods are in [api.md](api.md).

## What you need

- Godot 4.8, the .NET version
- The .NET 10 SDK
- A clone of the XRCade project. Your cabinet uses XRCade's nodes, so you work inside the project.

You write your scripts in GDScript. A package cannot contain C#.

Some cabinets need no script at all: screen, buttons, settings and light are set in the inspector.

## 1. Open the project

1. Clone XRCade and open the folder in Godot.
2. Build the C# project once with **Alt+B**.

## 2. Make a cabinet from the template

1. Choose **Project > Tools > New XRCade cabinet or room...**
2. Set the type to **Cabinet** and fill in name, id and author.
3. Click **Create**.

The folder is also ready to be a repository of its own: it has a readme, git settings and a workflow for releases.

Godot opens `mods/<id>/cabinet.tscn`. It is a small cabinet that already works. It has a body, a screen, two buttons, settings and light that follows the game.

The id is the folder name and the name of the settings. Use a-z, 0-9, - and _. Do not change it later: players would lose their settings.

You can do the same without the editor:

```
godot --headless --xr-mode off --path . --script res://addons/xrcade_kit/new_package.gd -- --type=cabinet --id=my_cabinet --name="My cabinet" --author="Me"
godot --headless --xr-mode off --path . --import
```

## 3. Try it

Start XRCade from the editor. Cabinets below `mods/` are in the list at once, without an export. Choose yours on the **Cabinets** page: pick a spot, pick the cabinet, press **Update room**.

Open the settings panel, go to the page of your cabinet, tab **Setup**, and choose the program of your game. The screen shows the game when it runs.

To test the light without a game, start with a phase. Put this into **Project Settings > Editor > Run > Main Run Args**, or on the command line:

```
godot --xr-mode off --path . -- --cabinets=my_cabinet --game-phase=my_cabinet:Playing
```

`--cabinets=my_cabinet@left` puts it into the spot with the id `left`. `--world=<id>` chooses the room.

## 4. Build your model

Put your files into `mods/<id>/`. Models as `.glb`, pictures as `.png`, sounds as `.wav` or `.ogg`.

- One unit is one metre. The floor is at height 0.
- The player stands on the +Z side, about 1.3 metres from the origin, and looks towards -Z.
- The middle of the cabinet is at X = 0. Stay within 1 metre behind the origin: rooms leave that much space to the wall.
- Set `width` in the manifest to the real width. A room can limit the width of a spot, and a cabinet that is too wide cannot be put there.
- The room decides where the cabinet stands and which way it faces. Never use fixed world positions in a script. Use local ones, or `global_transform`.
- The cabinet can be moved while it runs, when the player changes the room or the spot. It is not loaded again and `_ready` does not run again.
- Keep the `Solid` node: a StaticBody3D on physics layer 22. It stops hands at the body. The player can switch that off for each cabinet. Give it a few simple shapes.
- XRCade runs in a headset. Use few lights and few materials.

## 5. Add abilities

Add these nodes with **Ctrl+A** and set them in the inspector.

| I want | Node | Set |
|---|---|---|
| The game's picture | `GameScreen` | `ScreenSize`. For a part of a model: `Target` and `Surface` |
| Two screens from one game window | two `GameScreen` | `Crop`, for example left half `0, 0, 0.5, 1` |
| A button that presses a key | `PressArea` with a CollisionShape3D | `Key`, or `KeySetting` so the player can change it |
| A button that runs my script | `PressArea` | the signals `pressed` and `released` |
| Keys from a script | `GameKeys` | `Press`, `Release`, `Tap` |
| A serial device: touch panel, light board, card reader | `GameSerialPort` | `PortName`, then the signal `data_received` and `Send`. For a setup with many questions `Responder` |
| Test, Service, Coin and other buttons of the I/O board | `GameIoBoard` | `Press`, `Release`, `InsertCoin` |
| Touch for a game with a touch monitor | `GameTouch` and `TouchScreenArea` | `Size` of the area |
| A camera for the game | `GameCamera` | its place, `Fov` |
| The game's LED colours | `GameLeds` | the signal `frame` |
| To react to a function that the game calls | `FunctionWatch` | `WatchDefinition`, the signal `called` |
| Settings for the player | `CabinetSettings` | `Settings`, or `settings` in the manifest |
| A page with tabs, headers and groups | `CabinetSettings` | `AddTab`, `AddHeader`, `AddFold`, `AddRows` in `_ready` |
| A round play field in a round opening | `GameCircleFit` | `Opening`, `OpeningRadius` |
| Players on several PCs at one cabinet | `SharedGame` | `Capture`, `SetTouches`, `LightsSource` |
| To know what the game is doing | `GameStateSource` | `CabinetId` is your id |
| The notes the game waits for | `GameNotes` | the signal `changed`, then `XRCade.SetTypedNote` on each button or cell |
| Light and animation that follow the game | `PhaseEffects` with `PhaseLook` | `Looks` |
| Vibration, log, is the game running | the autoload `XRCade` | [api.md](api.md) |

A cabinet can find out where it stands: `XRCade.GetSpotOf(XRCade.GetCabinetId(self))` gives the id of the spot, `XRCade.GetSpot(id)` the spot itself. In a room without spots both are empty.

If `CabinetSettings` or `GameStateSource` is missing, XRCade adds one.

`phase_changed` only tells you about changes. Read `$GameState.Phase` in `_ready` too: the game may already run when your cabinet is placed.

A large example is the MaiDXR cabinet, <https://github.com/xrcadeproject/maidxr-cabinet>: serial touch panels and light boards, two screens, a page with tabs, players on several PCs.

What the game is doing comes from a profile on the player's PC. See [game-state.md](game-state.md). Without a profile the phase is `Unknown` while the game runs.

### Notes and hand feel

1. Add a **GameNotes** node and connect its `changed` signal. For each note, find the button or cell for its `player`, `area`, `place` and `width`. Call `XRCade.SetTypedNote(area, note.kind, note.type)`. Clear an area with `""` when it no longer has a note.
2. Add `XRCade.HandSpotMask` to the `collision_mask` of each touch cell. This lets the hand touch with the width chosen under **Touch area size**. Buttons do not need this mask.
3. Call `XRCade.HandTouched(hand, area, surface)` when a hand enters, and `XRCade.HandLeft(hand, area, surface)` when it leaves. Use `"glass"` for touch cells and `"button"` for buttons.
4. Add a strength for each type of note to the page, in `_ready`: `page.AddVibration("tap", "Tap")`. `"glass"` and `"button"` are the touch itself.
5. Put `<program>.notes.json` beside `<program>.json` in `game_profiles`. Notes work without a phase profile. See [game-state.md](game-state.md#notes) for both file formats.

## 6. An example with a script

A cabinet with a light board on the game's COM port and lamps that follow the song. The scene has a `GameSerialPort` named `LightPort` with the port name `COM5`, a `GameStateSource` named `GameState`, a `PressArea` named `Start`, an `OmniLight3D` named `Lamp` and an `AudioStreamPlayer3D` named `Fanfare`.

```gdscript
extends Node3D

# This made-up board gets 4 bytes for each colour: 0xFF, red, green, blue.
const START_BYTE := 0xFF

var _received := PackedByteArray()

func _ready() -> void:
	$LightPort.data_received.connect(_on_data)
	$LightPort.closed.connect(func() -> void: _received.clear())
	$GameState.phase_changed.connect(_on_phase_changed)
	$Start.pressed.connect(func(hand: String) -> void: XRCade.HapticPulse(hand, "medium"))
	# The game may run already.
	_on_phase_changed(GamePhase.Unknown, $GameState.Phase)

func _on_data(data: PackedByteArray) -> void:
	# A message can arrive in several parts, so collect the bytes first.
	_received.append_array(data)
	while _received.size() >= 4:
		if _received[0] != START_BYTE:
			_received = _received.slice(1)
			continue
		$Lamp.light_color = Color8(_received[1], _received[2], _received[3])
		_received = _received.slice(4)

func _on_phase_changed(_old: int, new: int) -> void:
	$Lamp.visible = new != GamePhase.NotRunning
	if new == GamePhase.Result:
		$Fanfare.play()
```

Rules that keep a cabinet working:

- The game can start, stop and restart at any time. A cabinet has to work without it.
- Do not wait or sleep in `_process`. XRCade draws at least 72 frames per second.
- Change light and sound only when something changes, not in every frame.

## 7. Fill in the manifest

`mods/<id>/manifest.json` describes the package. The editor of your choice can check it with [package-manifest.schema.json](package-manifest.schema.json).

| Field | Meaning |
|---|---|
| `format` | Always 1 |
| `type` | `cabinet` |
| `id` | The same as the folder |
| `name`, `author` | Shown to the player, at most 40 characters |
| `version` | Numbers with dots, such as `1.2.0` |
| `min_api` | The oldest `XRCade.ApiVersion` your cabinet works with |
| `scene` | The main scene, such as `cabinet.tscn` |
| `thumbnail` | A picture for the menu. 600 x 424 pixels with a transparent background fits well |
| `width` | Width of the cabinet in metres, 0.2 to 10 |
| `spawn_offset` | Optional. Moves the cabinet from its place: `[x, y, z]` in metres, turned with the spot |
| `settings` | Optional list, see below |

A setting has `name`, `label`, `type` and `default`:

```json
"settings": [
  { "name": "attract", "label": "Attract lights", "type": "bool", "default": true },
  { "name": "light", "label": "Light", "type": "number", "default": 1, "min": 0, "max": 2, "step": 0.1, "unit": "x" },
  { "name": "colour", "label": "Colour", "type": "choice", "options": ["Red", "Green"], "default": "Red" },
  { "name": "start_key", "label": "Start", "type": "key", "default": "Enter" }
]
```

Read them in your script:

```gdscript
@onready var settings: CabinetSettings = $CabinetSettings

func _ready() -> void:
	settings.setting_changed.connect(_on_setting_changed)
	$Lamp.visible = settings.GetValue("attract")

func _on_setting_changed(name: String, value: Variant) -> void:
	if name == "attract":
		$Lamp.visible = value
```

## 8. Export

Choose **Project > Tools > Export XRCade package...**, pick your cabinet and a place for the file. You get `<id>.xrcade`.

Without the editor:

```
godot --headless --xr-mode off --path . --script res://addons/xrcade_kit/export_package.gd -- --id=my_cabinet --out=C:/packages/my_cabinet.xrcade
```

The export uses the same checks as the import. When something is wrong, it says what, and writes no file.

The folders `Source`, `tests` and `tools` in your folder stay out of the package, and so do files whose name starts with a dot. A file `LICENSE` in your folder goes into it.

## 9. Import

On the desktop menu, click **Import...** and pick the file, or drop the file onto the window. In the headset, open **Cabinets** and press **Import...**. The list shows the `.xrcade` files in Downloads, on the desktop and in XRCade's `packages/inbox` folder.

**Browse...** shows the official list. To get your cabinet, room or avatar into it, see [catalog/README.md](../catalog/README.md).

XRCade shows the name, the author and the version, and asks before it loads anything. The cabinet is ready at once. A new version of a cabinet that is already loaded is used after the next start.

To see the version, or to remove a cabinet, press the button in the corner of its card.

## Publish on GitHub

Players can add your cabinet with the address of its repository, and get new versions from there.

1. Make a public repository on GitHub, for example `my-cabinet`. The folder `mods/<id>/` is its content.
2. In that folder:

   ```
   git init -b main
   git add .
   git commit -m "Add my cabinet"
   git remote add origin https://github.com/<you>/my-cabinet.git
   git push -u origin main
   ```
3. Every push to `main` now makes a preview, for players who chose that channel. For a release, open **Actions**, **Release**, **Run workflow** on GitHub, choose **release** and type the version. Or raise `version` in `manifest.json`, commit it, and push a tag with the same number:

   ```
   git tag v1.0.0
   git push origin main v1.0.0
   ```

The workflow in `.github/workflows/release.yml` then exports the package and makes a release with `<id>.xrcade` and `xrcade.json`. XRCade needs both. To make the two files yourself, and add them to a release by hand:

```
godot --headless --xr-mode off --path . --script res://addons/xrcade_kit/export_package.gd -- --id=my_cabinet --release --out=C:/packages
```

In XRCade, choose **Add from GitHub...** and type `<you>/my-cabinet` to try it. How the check for updates works is in [package-sources.md](package-sources.md).

## Rules for packages

- All files are in `mods/<id>/`. You may use XRCade's own files by their `res://` path, but they can change between versions. Copy what you depend on.
- No C#, no DLL, no programs, no GDExtension, no project settings and no autoloads.
- `class_name` does not work, because a finished XRCade does not know new class names. Use `const Lamp = preload("res://mods/<id>/lamp.gd")`.
- At most 5000 files, 512 MB per file and 1 GB in total.

## Scripts and trust

Godot runs a script with the same rights as XRCade itself. So XRCade reads every script, scene and resource of a package before it loads anything, and refuses the package when one of them uses something that is not on its list. The export does the same check and names the file and the line. While you work in `mods/`, nothing is refused.

Your scripts can use:

- Nodes, materials, animation, sound, math, signals and timers of Godot
- The classes and methods in [api.md](api.md)
- Files of your own folder, by their full path: `preload("res://mods/<id>/lamp.gd")`

They cannot use:

- Files outside of the package, programs, the network, threads, the clipboard, or settings of XRCade. Keep values in the [settings of your cabinet](#7-fill-in-the-manifest)
- `OS`, `Engine`, `ClassDB`, `FileAccess`, `DirAccess`, `ResourceLoader` and the like
- Names that are put together while the script runs: `call()`, `get()`, `set()` and `connect()` need a text the check can read
- The node tree above the cabinet, such as `get_tree().root`

The player sees where the package comes from and what it can do, such as "This cabinet can press keys on this PC." With scripts or such abilities they also see that a check cannot find everything. A cabinet without scripts can do a lot: `GameScreen`, `PressArea`, `PhaseEffects` and settings work from the inspector alone.

What the check does not find is in [package-sources.md](package-sources.md#what-is-not-checked).

## Before you share it

- [ ] It works in a spot that is turned. Try the left wall of a room from the template.
- [ ] It works when the game starts before XRCade, after it, and when the game restarts.
- [ ] It does nothing bad without a game: idle picture, no warnings in every frame.
- [ ] Two cabinets stand side by side without touching.
- [ ] A hand cannot go through the body and reaches every button.
- [ ] You tried it in a headset.
- [ ] The export works, and the file loads in an XRCade where `mods/<id>/` does not exist.

## When something is wrong

| What you see | Cause |
|---|---|
| The cabinet is not in the list | Error in `manifest.json`, or `id` is not the folder's name. The log says which |
| The screen stays on the idle picture | No program chosen on the cabinet's page, or the game does not run |
| Picture works, serial port does not | The game opened the port before XRCade was there. Start XRCade first |
| Nothing works with one game | The game runs as administrator. Run XRCade as administrator too, or the game is a 32-bit program: of those XRCade only gets the picture |
| Keys do not arrive | `KeySetting` names a setting that does not exist. Without one, check `Key` |
| The phase is always `Unknown` | The game has no profile. See [game-state.md](game-state.md#profiles) |
| The hand goes through a button | The `PressArea` has no CollisionShape3D, or its layers were changed |
| "C# cannot be part of a package" at the export | Rewrite the script in GDScript |
| "... is unknown" or "... reaches outside of the package" | The script uses something packages may not use, see [Scripts and trust](#scripts-and-trust) |
| "class_name ... is unknown in a finished XRCade" | Use `const Name = preload("res://mods/<id>/name.gd")` |
| "is not part of XRCade. Move it to ..." | The scene uses a file outside of your folder |
| "is not imported yet" | Open the project in Godot once, or run `--import` |

XRCade's log is in `%APPDATA%\Godot\app_userdata\xrcade\logs\`, and in the output panel of the editor.
