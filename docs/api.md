# API for cabinets and rooms

Everything here works from GDScript and from the inspector. It is meant for packages, see [creating-cabinets.md](creating-cabinets.md) and [creating-rooms.md](creating-rooms.md).

Names of methods and properties are written `LikeThis`, because the nodes are written in C#. Signals are written `like_this`. Signals come on the main thread. When something is missing, such as the game or a DLL, a node writes one warning to the log and does nothing.

"The cabinet's game" is the program that the player chose on the cabinet's settings page. Most nodes have `GameProgramOverride`. It names another program and is for test scenes.

## XRCade (autoload)

| Member | What it does |
|---|---|
| `ApiVersion: int` | Version of this API. Now 5 |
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
| `SetNote(area: Area3D, kind: String)` | Marks a button or cell as a note to hit (`"tap"`), hold (`"hold"`), move over (`"swipe"`), be on (`"trace"`) or clear (`""`). Hands feel it, and can stick to the first two |
| `SetTypedNote(area: Area3D, kind: String, type: String)` | The same with the name of the note's type, for the strength of `AddVibration` |
| `HandTouched(hand: Area3D, area: Area3D, surface: String)` | Tells XRCade that a hand area came onto a button or touch cell |
| `HandLeft(hand: Area3D, area: Area3D, surface: String)` | Tells XRCade that the hand left it |
| `HandSpotMask: int` | Physics layer 23 for the round spot of a touching hand. Add it to the `collision_mask` of touch cells. Buttons leave it out |
| `Log(node: Node, message: String)` | Writes a line with the time and your package's id |
| `Warn(node: Node, message: String)` | The same as a warning |
| signal `cabinet_added(cabinet_id: String)` | A cabinet was placed in the room |
| signal `cabinet_removed(cabinet_id: String)` | A cabinet was taken out |
| signal `room_changed(room_id: String)` | Another room was loaded, or the brightness or colours of this one changed. For pictures taken of the room |

Features: `screen`, `keys`, `serial`, `press_area`, `settings`, `phases`, `phase_effects`, `io_board`, `touch`, `camera`, `function_watch`, `spots`, `room_settings`, `led_texture`, `shared_game`, `circle_fit`, `notes`, `hands_row`, `vibration`, `play_page`, `game_resolution`. Ask before you use one that is newer than your `min_api`:

```gdscript
if XRCade.Has("camera"):
	add_child(preload("res://mods/my_cabinet/camera.tscn").instantiate())
```

| API | New |
|---|---|
| 1 | The first version |
| 2 | `CabinetSpot`, `GetSpotIds`, `GetSpot`, `GetSpotOf`, `PhaseEffects.Follow = OneSpot`, feature `spots` |
| 3 | `RoomSettings`, `settings` in the manifest of a room, feature `room_settings` |
| 4 | `LedTexture`, `SharedGame`, `GameCircleFit`, `XRCade.room_changed`, `GameLeds.active_changed`. In `GameSerialPort`: `Responder`, `Post`, `SetRepeated`, `Repeating`, `SessionNote`, `Endpoint`. In `CabinetSettings`: tabs, headers, XRCade's own rows, buttons, numbered choices, hints, `PageIcon`, `PageOrder`, `EnglishNumbers`, picture settings. Features `led_texture`, `shared_game`, `circle_fit` |
| 5 | `GameSerialPort.RequiredGameSettings`, `GameNotes`, `XRCade.SetNote`, `XRCade.SetTypedNote`, `XRCade.HandTouched`, `XRCade.HandLeft`, `XRCade.HandSpotMask`. In `CabinetSettings`: `AddFold`, `AddVibration`, `GameResolution`, `MinResolutionScale`, the row `hands`, the row groups `play` and `advanced`; changed groups `program`, `card_reader`, `serial_ports`, `io_board` and `buttons`. Features `notes`, `hands_row`, `vibration`, `play_page`, `game_resolution` |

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

In a room shared through Play together, the player who opened it keeps one arrangement for everyone. Every player's cabinets get their own places; guest changes are not saved, and a guest's own saved arrangement returns when the shared room ends.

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

While XRCade has paused a live game, `IdleSeconds` does not run: `IsLive` stays true and the last frame stays until the game continues.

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
| `Endpoint: SerialEndpoint` | In place of `PortName`, for a real or virtual COM port of the PC |
| `RequiredGameSettings: PackedStringArray` | Values the game has to find in its `.ini` file so that it opens this port, each as `"Section/Key=Value"`. For games with a switch for a stand-in device. The game reads the value, the file stays as it is. Only keys that are in the file |
| `Responder: Callable` | Answers the game at once, see below |
| `Post(value)`, signal `posted(value)` | Hands a value from the responder to the main thread |
| `SetRepeated(data: PackedByteArray, every_ms: int)` | For devices that report all the time: what to send. Other bytes than before are sent at once |
| `Repeating: bool` | Sends it over and over. Goes off when the game closes the port |
| `SessionNote: String` | A short text that stays with the running game, also when XRCade restarts. For what the game says only once, such as "start sending". `""` for none and while the port is closed. `closed` is the last moment to set it |
| signal `data_received(data: PackedByteArray)` | The game sent bytes. A message can come in several parts. Not sent with a `Responder` |
| signal `opened`, `closed` | The game opened or closed the port |

A signal comes with the next frame. A device whose setup is many questions is faster with a `Responder`: it gets the bytes and returns the answer. It also gets an empty array each time the game opens the port. It runs on another thread. Use only variables that nothing else uses, and of this node `Send`, `Post`, `SetRepeated`, `Repeating` and `SessionNote`.

When XRCade pauses a game, its open serial ports stay open. Bytes left in flight are dropped, and only the latest state written while the port is blocked is sent once the game reads again.

```gdscript
extends Node

var _port: GameSerialPort

func _enter_tree() -> void:
	_port = $Port
	_port.Responder = _answer
	_port.posted.connect(func(level: int) -> void: print("level ", level))

func _answer(data: PackedByteArray) -> PackedByteArray:
	if data.is_empty():
		return data
	_port.Post(data[0])
	return PackedByteArray([0x06])
```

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
| `EnglishNumbers: bool` | Default of **English number format**: on for games that misread their own files where Windows writes a decimal comma. It comes with the groups `program` and `advanced` |
| `GameResolution: Vector2I` | The game's own window size in the pixels the game counts. `(0, 0)`: no resolution rows on the page. WACVR `1080 × 1920`, MaiDXR `2160 × 1920` |
| `MinResolutionScale: float` | Lowest value of the **Resolution** slider, 0.1 to 1. Raise it for a game that cuts its picture off when the window is small. WACVR 0.45 |

The method is `GetValue` and not `Get`, because every Godot object already has a `get`.

### Your own order of the page

Without these methods the page has the tab **Play**, a tab **Options** for rows from the manifest and the inspector and for hands when there are any, and **Setup** with the program and the group **Button keys**. With these methods the page shows what you add, in the order of the calls in `_ready`; settings from the manifest and the inspector come last, on a tab **Options**.

| Member | What it does |
|---|---|
| `AddTab(title)` | Starts a tab. What you add next is on it |
| `AddHeader(title)` | A heading |
| `AddFold(title)` | A heading that opens and closes the rows below it, up to the next heading or tab. Closed at first, for rows that few players need |
| `AddRows(group)` | Rows that XRCade has already, see below |
| `AddButton(name, label, default_key, board_button)` | A button that the player presses in the menu. One for the operator, such as Test, has a [name](io-board.md) on the I/O board and is sent as a key or, if the player chose so, by the board. With `""` it is always the key |
| `AddNumberedChoice(name, label, options, default)` | A list whose value is the number of the option, from 0. You can rename options later |
| `AddVibration(type, label)` | A vibration strength from 0 to 200 % for one type of note, or for the touch itself with `"glass"` and `"button"`. It multiplies the player's strength for all cabinets. Saved as `vibration_<type>`. A note whose type has no row uses the row `tap`, `hold`, `swipe` or `trace`, and 100 % without that |
| `SetHint(name, text)` | Help behind the **?** of a setting |
| `SetMinText(name, text)` | Text in place of the lowest value of a number, such as `"Off"` |
| `SetNeeds(name, switch_name)` | The setting is greyed out while the switch is off |
| `ApplyPicture(material: BaseMaterial3D)` | Gives a material that shows the picture as its emission the chosen brightness and warmth |
| `GetPictureColor() -> Color` | The same look as one colour, for a picture without lighting |

| Group | Rows |
|---|---|
| `play` | The card that shows whether the game runs, with **Start game** and **Stop game** |
| `program` | The program and Start file, and the **Custom resolution** switch with its **Resolution** slider (`MinResolutionScale` to 400%). Also the Play card and English number format, when the page does not place those |
| `advanced` | A group that opens: English number format, capture frame limit and serial port speed, whatever the page does not place elsewhere |
| `frame_limit` | Capture frame limit |
| `card_reader` | A group that opens: card file and card key |
| `serial_ports` | A group that opens: Serial port speed (experimental) |
| `picture` | `picture_brightness`, `picture_warmth`. `GetValue` and `setting_changed` know them |
| `hold_keys` | The buttons of `AddButton` without a name on the I/O board |
| `buttons` | Those with one. The choice how they are sent is here, or in `io_board` when the page places it |
| `button_keys` | The keys of all of them |
| `io_board` | A group that opens: **Send operator buttons by**, **I/O board program**, **Emulate the I/O board** |
| `hands` | Whether hands stop at the cabinet. Nothing without a body on physics layer 22. A page that does not place it gets it on the tab **Options**. Since API 5, feature `hands_row` |

```gdscript
func _ready() -> void:
	var page: CabinetSettings = $CabinetSettings
	page.AddTab("Play")
	page.AddRows("play")
	page.AddButton("key_enter", "Enter", "RETURN", "")
	page.AddButton("key_test", "Test", "F1", "Test")
	page.AddRows("hold_keys")
	page.AddRows("buttons")
	page.AddTab("Look")
	page.AddNumber("glow", "Glow", 1, 0, 2, 0.1, "x")
	page.SetMinText("glow", "Off")
	page.AddTab("Setup")
	page.AddRows("program")
	page.AddFold("Button keys")
	page.AddRows("button_keys")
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

## GameNotes (Node)

Gives a cabinet the notes that its game waits for now. The separate notes file is described in [game-state.md](game-state.md#notes). A cabinet passes the notes to its buttons and cells with `XRCade.SetTypedNote`.

| Member | What it does |
|---|---|
| `GameProgramOverride: String` | Program to read outside a cabinet, for a test scene |
| `IsActive: bool` | The notes of the running game can be read |
| `GetNotes() -> Array[Dictionary]` | The notes of the last `changed` signal |
| `ShowNotes(notes: Array[Dictionary])` | Shows made-up notes for a test. An empty list goes back to the game |
| signal `changed(notes: Array[Dictionary])` | Notes came or went, or a held note moved |

Every note has `id`, `player` (1 or 2), `kind` (`"tap"`, `"hold"`, `"swipe"` or `"trace"`), `type` (such as `"star"`), `area`, `place` and `width`. `place` starts at 0. `width` is how many places the note covers.

For `HandTouched` and `HandLeft`, pass on what `area_entered` and `area_exited` give. `surface` is `"glass"` or `"button"`. Anything that is not a hand is ignored.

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

## GameCircleFit (Node)

Finds a round play field in the game's picture and moves the picture so that it sits in a round opening of the model. A cabinet that knows the game's usual layout places the picture correctly from the first frame, and looks for the circle only as a precaution.

| Member | What it does |
|---|---|
| `Capture`, `Screen`, `Material`, `Opening`, `OpeningRadius` | The ProcessCapture, the screen's mesh, its material, a node in the middle of the opening, its radius in metres |
| `KnownCircle: Vector3`, `KnownAspect: float` | The play field of the usual layout: x and y of the middle, z the radius, in units of the region's width, and the height of the region by its width it belongs to. Zero: not known. It applies while the region has that shape within 1% |
| `Region: Rect2` | Part of the picture to look in, from 0 to 1 |
| `Enabled: bool` | Off: the picture keeps the known place when there is one, else it fills the screen |
| `HasCircle: bool`, `GetCircle() -> Vector3` | The play field: x and y of the middle, z the radius |
| `SetCapture(capture: Node)` | Looks at another picture |
| `PlaceMaterial(material, screen, opening, region)` | Places the picture on another screen. Without an opening the region fills it |
| `PlaceKnownMaterial(material, screen, opening, circle: Vector3, aspect: float)` | The same for a picture whose play field you know. The aspect is height by width |
| signal `placement_changed` | Place the pictures again |

## SharedGame (Node)

Lets players on several PCs play at this cabinet while one PC runs the game, see [playing-together.md](playing-together.md). Picture, sound, phase, card reader and the buttons made with `PressArea` are taken care of. The cabinet's scripts bring touch cells and lights. A cabinet has at most one.

| Member | What it does |
|---|---|
| `Capture: Node`, `CircleFit: GameCircleFit` | The cabinet's ProcessCapture, and its circle fit if it has one |
| `TwoPlayers: bool` | The picture shows two players next to each other |
| `SetTouches(player1: int, player2: int)` | What is touched here, one bit per cell. Call it when it changes |
| signal `touches_received(player1: int, player2: int)` | What the other players touch together |
| `LightsSource: Callable` | Returns the lights of the game as a PackedByteArray in your own format, at most 1024 bytes. Asked every frame while others watch |
| signal `lights_received(lights: PackedByteArray)` | The lights from the PC with the game. Check the size: the other PC may have another version |
| signal `visit_started(picture: Node)` | The game of another PC shows here. The picture has `texture`, `get_frame_size()`, `frame_received` and `frame_size_changed`, like a ProcessCapture |
| signal `visit_ended` | It does no longer |
| `HasGame: bool`, `HostName: String`, `GuestCount: int` | The game runs here; whose game shows here; how many watch the own one |

## In-store connect

Links the games of cabinets on several PCs. It works for any cabinet without code in it, by the program that the player chose. See [playing-together.md](playing-together.md#in-store-connect).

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
| `GameLeds`: `LedDefinition: String` | LED description that the cabinet brings along, as JSON in the format of `leds` in a profile. `leds` in the player's profile wins |
| `GameLeds`: `IsActive`, signal `active_changed(active: bool)` | The LED function is hooked in the running game. Sent again when the game, its profile or its LED description changes |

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
