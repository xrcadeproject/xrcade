# API for cabinets and rooms

Everything here works from GDScript and from the inspector. It is meant for packages, see [creating-cabinets.md](creating-cabinets.md) and [creating-rooms.md](creating-rooms.md).

Names of methods and properties are written `LikeThis`, because the nodes are written in C#. Signals are written `like_this`. Signals come on the main thread. When something is missing, such as the game or a DLL, a node writes one warning to the log and does nothing.

"The cabinet's game" is the program that the player chose on the cabinet's settings page. Most nodes have `GameProgramOverride`. It names another program and is for test scenes.

## XRCade (autoload)

| Member | What it does |
|---|---|
| `ApiVersion: int` | Version of this API. Now 4 |
| `AppVersion: String` | Version of XRCade |
| `Has(feature: String) -> bool` | Whether this XRCade has a feature or a class |
| `GetFeatures() -> PackedStringArray` | Names of all features it has |
| `GetCabinetId(node: Node) -> String` | Id of the cabinet that the node belongs to, `""` outside of one |
| `GetCabinetIds() -> PackedStringArray` | Ids of the cabinets in the room |
| `GetCabinet(cabinet_id: String) -> Node` | Root node of a cabinet in the room, or null |
| `GetSpotIds() -> PackedStringArray` | Ids of the room's cabinet spots in scene order. Empty in a room without spots |
| `GetSpot(spot_id: String) -> CabinetSpot` | A spot of the room, or null |
| `GetSpotOf(cabinet_id: String) -> String` | Id of the spot where the cabinet stands, `""` for none |
| `GetGameProgram(node: Node) -> String` | Program of the cabinet's game, `""` when none is chosen |
| `IsGameRunning(node: Node) -> bool` | Whether the cabinet's game runs. Up to a second old. You may ask every frame |
| `HapticPulse(hand: String, strength: String)` | Vibrates a controller. Hand `"left"` or `"right"`. Strength `"touch"`, `"light"`, `"medium"` or `"heavy"` |
| `Log(node: Node, message: String)` | Writes a line with the time and your package's id |
| `Warn(node: Node, message: String)` | The same as a warning |
| signal `cabinet_added(cabinet_id: String)` | A cabinet was placed in the room |
| signal `cabinet_removed(cabinet_id: String)` | A cabinet was taken out |
| signal `room_changed` | The player chose another room or changed its brightness or colours. For pictures taken of the room |

Features: `screen`, `keys`, `serial`, `press_area`, `settings`, `phases`, `phase_effects`, `io_board`, `touch`, `camera`, `function_watch`, `spots`, `room_settings`, `led_texture`. Ask before you use one that is newer than your `min_api`:

```gdscript
if XRCade.Has("camera"):
	add_child(preload("res://mods/my_cabinet/camera.tscn").instantiate())
```

| API | New |
|---|---|
| 1 | The first version |
| 2 | `CabinetSpot`, `GetSpotIds`, `GetSpot`, `GetSpotOf`, `PhaseEffects.Follow = OneSpot`, feature `spots` |
| 3 | `RoomSettings`, `settings` in the manifest of a room, feature `room_settings` |
| 4 | `LedTexture`, `XRCade.room_changed`, `GameSerialPort.SessionNote`. In `CabinetSettings`: tabs, headers, XRCade's own rows, operator buttons, numbered choices, hints, `PageIcon`, `PageOrder`, picture settings. Feature `led_texture` |

## CabinetSpot (Marker3D)

A place in a room where a cabinet can stand. The player chooses which one. See [creating-rooms.md](creating-rooms.md#4-place-the-spots).

| Member | What it does |
|---|---|
| `SpotId: String` | Stable id. Empty: made from the node's name |
| `Label: String` | Name shown to the player. Empty: made from the node's name |
| `MaxWidth: float` | Widest cabinet that fits, in metres. 0: any |
| `ShowWhenEmpty`, `ShowWhenTaken: Array[Node3D]` | Nodes that are visible only without or only with a cabinet |
| `CabinetId: String` | Id of the cabinet that stands here, `""` for none |
| `Cabinet: Node3D` | Its root node, or null |
| `Phase` | Phase of its game. `NotRunning` without a cabinet |
| `GetId() -> String`, `GetLabel() -> String` | The id and the name in use |
| signal `cabinet_arrived(cabinet_id: String)` | A cabinet was placed here |
| signal `cabinet_left(cabinet_id: String)` | The cabinet was taken away. When two change places, both spots send `cabinet_left` and `cabinet_arrived` |
| signal `phase_changed(old: int, new: int)` | The game of this spot's cabinet changed its phase. Not sent when another cabinet arrives: read `Phase` then |
| signal `detail_changed(detail: Dictionary)` | The detail of that game changed |

## GameScreen (MeshInstance3D)

Shows the cabinet's game. Without a mesh it makes a flat rectangle that faces +Z. All screens of a cabinet share one capture.

| Member | What it does |
|---|---|
| `ScreenSize: Vector2` | Size in metres. Only without a mesh and a target |
| `Crop: Rect2` | Part of the game's window, from 0 to 1. The right half is `Rect2(0.5, 0, 0.5, 1)` |
| `IdlePicture: Texture2D` | Shown while there is no picture from the game. Empty: black |
| `IdleSeconds: float` | Seconds without a new frame until the idle picture shows. 0 keeps the last frame |
| `Brightness: float` | 1 is the game's own brightness |
| `Target: MeshInstance3D`, `Surface: int` | Draws on a surface of another mesh |
| `ScreenMaterial: Material` | Your own material, see below |
| `IsLive: bool` | The game's picture is on the screen |
| `GetTexture() -> Texture2D` | The captured picture |
| `GetFrameSize() -> Vector2i` | Its size in pixels, `(0, 0)` before the first frame |
| signal `live_changed(live: bool)` | The picture came or went |

A `StandardMaterial3D` as `ScreenMaterial` gets the picture as its emission. A `ShaderMaterial` gets `capture_texture` (sampler2D), `crop` (vec4 with x, y, width, height) and `live` (bool).

## PressArea (Area3D)

A place that hands can touch. Give it a CollisionShape3D. Leave the physics layers as they are.

| Member | What it does |
|---|---|
| `Key` | Key held down in the game while a hand is inside |
| `KeySetting: String` | Name of a key setting. It is used in place of `Key` |
| `PressVibration`, `ReleaseVibration` | None, Touch, Light, Medium or Heavy |
| `IsPressed: bool` | A hand is inside |
| signal `pressed(hand: String)` | A hand came in: `"left"` or `"right"` |
| signal `released(hand: String)` | A hand went out |

## GameKeys (Node)

Presses keys in the cabinet's game. A key is a name such as `"A"`, `"1"`, `"F1"`, `"Enter"`, `"Num 5"`, or a Windows virtual key code. The Windows keys, the menu key and the sleep key are refused.

| Member | What it does |
|---|---|
| `Press(key) -> bool` | Holds a key. False when there is no such key or no game is chosen |
| `Release(key)` | Lets it go |
| `Tap(key)` | Presses it for `TapSeconds` |
| `IsPressed(key) -> bool` | Whether this node holds it |
| `ReleaseAll()` | Lets all keys go. Happens by itself when the node leaves the tree |
| `TapSeconds: float` | Length of a tap |

## GameSerialPort (Node)

The other end of a serial port that the game opens. The PC needs no real COM port.

| Member | What it does |
|---|---|
| `PortName: String` | The port's name in the game, such as `"COM3"`. Set it before the node enters the tree |
| `BaudRate: int` | Only for information. The game sets the speed |
| `IsOpen: bool` | The game has the port open |
| `Send(data: PackedByteArray)` | Sends bytes. Never waits. Dropped while the port is closed |
| signal `data_received(data: PackedByteArray)` | The game sent bytes. A message can come in several parts |
| `SessionNote: String` | A short text that stays with the running game, also when XRCade restarts. For what the game says only once, such as "start sending". `""` for none and while the port is closed |
| signal `opened`, `closed` | The game opened or closed the port |

## CabinetSettings (Node)

The cabinet's page on the settings panel. The player's values are saved as `<id>.<name>`.

| Member | What it does |
|---|---|
| `Settings: Array[CabinetSetting]` | Settings from the inspector. The manifest can also have some |
| `AddBool(name, label, default)` | Adds a switch. Call the Add methods in `_ready` |
| `AddNumber(name, label, default, min, max, step, unit)` | Adds a number |
| `AddChoice(name, label, options, default)` | Adds a list. The default is one of the options |
| `AddKey(name, label, default)` | Adds a key. `""` is none |
| `GetValue(name: String) -> Variant` | A bool, a float, the chosen option as text, or the key's name |
| `SetValue(name: String, value) -> bool` | Changes it as if the player did. False when it does not fit |
| signal `setting_changed(name: String, value: Variant)` | The player or `SetValue` changed it |
| `Capture`, `Endpoints` | For your own ProcessCapture and serial nodes that shall follow the chosen game |
| `PageIcon: String`, `PageOrder: int` | Icon in the menu, and the place among the cabinets, low first. At least 100 |

The method is `GetValue` and not `Get`, because every Godot object already has a `get`.

### Your own order of the page

Without these methods the page has the tabs Game, Options, Button keys and Ports. With them it shows what you add, in the order of the calls in `_ready`. Settings from the manifest and the inspector come last, on a tab Options.

| Member | What it does |
|---|---|
| `AddTab(title)` | Starts a tab. What you add next is on it |
| `AddHeader(title)` | A heading |
| `AddRows(group)` | Rows that XRCade has already, see below |
| `AddButton(name, label, default_key, board_button)` | A button for the operator, such as Test. The player presses it in the menu. It is sent as a key or, if the player chose so, as a button of the I/O board. [Names](io-board.md) |
| `AddNumberedChoice(name, label, options, default)` | A list whose value is the number of the option, from 0. You can rename options later |
| `SetHint(name, text)` | Help behind the **?** of a setting |
| `SetMinText(name, text)` | Text in place of the lowest value of a number, such as `"Off"` |
| `SetNeeds(name, switch_name)` | The setting is greyed out while the switch is off |
| `ApplyPicture(material: BaseMaterial3D)` | Gives a material that shows the picture as its emission the chosen brightness and warmth |
| `GetPictureColor() -> Color` | The same look as one colour, for a picture without lighting |

| Group | Rows |
|---|---|
| `program` | The game's program, English number format |
| `frame_limit` | Capture frame limit |
| `card_reader` | Card file and card key |
| `serial_ports` | Baud rate override |
| `picture` | `picture_brightness`, `picture_warmth`. `GetValue` and `setting_changed` know them |
| `buttons` | The buttons of `AddButton`, and how they are sent |
| `button_keys` | Their keys |
| `io_board` | Settings of the I/O board |

```gdscript
func _ready() -> void:
	var page: CabinetSettings = $CabinetSettings
	page.AddTab("Controls")
	page.AddButton("key_test", "Test", "F1", "Test")
	page.AddRows("buttons")
	page.AddTab("Game")
	page.AddRows("program")
	page.AddTab("Visuals")
	page.AddNumber("glow", "Glow", 1, 0, 2, 0.1, "x")
	page.SetMinText("glow", "Off")
```

## RoomSettings (Node)

The settings of a room, listed on the **World** page while the player stands in it. The player's values are saved as `rooms.<id>.<name>`. See [creating-rooms.md](creating-rooms.md#6-settings-for-the-player).

| Member | What it does |
|---|---|
| `Settings: Array[CabinetSetting]` | Settings from the inspector. The manifest can also have some |
| `AddBool`, `AddNumber`, `AddChoice`, `AddKey` | As for [CabinetSettings](#cabinetsettings-node) |
| `GetValue(name: String) -> Variant`, `SetValue(name: String, value) -> bool` | As for CabinetSettings |
| signal `setting_changed(name: String, value: Variant)` | The player or `SetValue` changed it |

## CabinetSetting (Resource)

One entry of the `Settings` list of CabinetSettings and RoomSettings. It has `SettingName`, `Label`, `Kind`, `Default`, `Min`, `Max`, `Step`, `Unit` and `Options`. `Default` is a text: `"true"`, `"0.5"`, one of the options, or a key.

## Game state

`GameStates` (autoload), `GameStateSource`, `PhaseEffects` and `PhaseLook` are described in [game-state.md](game-state.md).

## GameIoBoard

Buttons, coins and analog inputs of the game's USB I/O board. A real board or an emulation keeps working next to it.

| Member | What it does |
|---|---|
| `Press(player, button)`, `Release(player, button)` | Holds a button such as `"Test"`, `"Service"` or `"Start"`. Player 1 or 2 |
| `PressBit(player, bit)`, `ReleaseBit(player, bit)` | The same with the bit number, 0 to 15 |
| `InsertCoin() -> bool` | One coin |
| `SetAnalog(channel, value)`, `SetSpinner(channel, value)` | Lever, wheel, rotary counter |
| `GetOutput(bit) -> bool` | Lamps and coin lock that the game switches |
| signal `connected_changed(connected)`, `output_changed(bits)` | The game reads its board; an output changed |

All members and button names: [io-board.md](io-board.md).

## GameTouch

Fingers on the game's window, for games with a touch monitor. `TouchScreenArea` does it for hands without a script.

| Member | What it does |
|---|---|
| `Down(id, position)`, `Move(id, position)`, `Up(id)` | One finger. Position from `(0, 0)` to `(1, 1)` |
| `ReleaseAll()` | Lifts all fingers of this node |
| `Region: Rect2` | Part of the window that belongs to this screen |
| signal `connected_changed(connected)` | The game has a window that takes touches |

Modes and limits: [touch-injection.md](touch-injection.md).

## GameCamera

Gives the cabinet's game a camera that shows the room, the player included. Put the node at the lens of the model, it looks along -Z.

| Member | What it does |
|---|---|
| `Source` | `Room` or `Texture` with your own `Picture` |
| `Fov: float` | Vertical field of view in degrees |
| `CameraName: String` | The name that the game reads |
| `HideOtherCameras: bool` | The game sees only this camera |
| `IsConnected: bool`, `IsOpen: bool` | The game can find the camera; it takes pictures now |
| signal `opened`, `closed` | The game started or stopped the camera |

All properties and limits: [game-camera.md](game-camera.md).

## FunctionWatch

Tells a script when the game calls a function of one of its DLLs, with the arguments. Watching only. `GameLeds` gives the colours that the game sends to its LED board.

| Member | What it does |
|---|---|
| `WatchName: String` | Watch to listen to, from the player's profile or from `WatchDefinition` |
| `WatchDefinition: String` | A watch that the cabinet brings along, as JSON |
| `IsActive: bool` | The function is hooked in the running game |
| signal `called(arguments: Dictionary)` | The game called it |
| `GameLeds`: signal `frame(colors: PackedColorArray)`, `GetColors()` | LED colours |

Format and an example: [game-state.md](game-state.md#watch-a-function).

## LedTexture (RefCounted)

A small texture whose pixels are LEDs. A shader lights a whole strip, ring or panel with it in one draw call. The texture goes to the graphics card at most once per frame, and only when a colour changed.

| Member | What it does |
|---|---|
| `Setup(width, height, leds: PackedInt32Array) -> Texture2D` | One LED number per pixel, row by row. -1 stays black. All LEDs are off |
| `SetColors(colors: PackedColorArray)` | All LEDs. Those without a colour go off |
| `SetColor(led: int, color: Color)` | One LED |
| `Clear()` | All LEDs off |
| `GetTexture() -> Texture2D` | The texture of `Setup` |

```gdscript
var strip := LedTexture.new()

func _ready() -> void:
	# Four LEDs that the game counts from right to left.
	var material: ShaderMaterial = $Strip.material_override
	material.set_shader_parameter("led_colors", strip.Setup(4, 1, [3, 2, 1, 0]))
	$GameLeds.frame.connect(strip.SetColors)
```
