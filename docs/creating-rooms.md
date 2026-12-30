# Creating a room

A room is the world around the cabinets. You make it in Godot, decide where cabinets can stand, and give it to other players as one file. The player decides which cabinet stands in which place.

Read [What you need](creating-cabinets.md#what-you-need), [Export](creating-cabinets.md#8-export) and [Import](creating-cabinets.md#9-import) in the cabinet guide. They are the same for rooms, and so are the [rules for packages](creating-cabinets.md#rules-for-packages). All nodes and methods are in [api.md](api.md).

## 1. Make a room from the template

1. Choose **Project > Tools > New XRCade cabinet or room...**
2. Set the type to **Room** and fill in name, id and author.
3. Click **Create**.

Godot opens `mods/<id>/room.tscn`: a floor, four walls, two lights, an environment, three places for cabinets, and light that follows the games. It also has one setting for the player, a switch for the light strips.

Without the editor:

```
godot --headless --xr-mode off --path . --script res://addons/xrcade_kit/new_package.gd -- --type=room --id=my_room --name="My room" --author="Me"
godot --headless --xr-mode off --path . --import
```

## 2. Try it

Start XRCade from the editor and choose the room under **World**. To start with it directly:

```
godot --xr-mode off --path . -- --world=my_room --cabinets=washer@middle,ring@left_wall --game-phase=ring:Playing
```

| Argument | Meaning |
|---|---|
| `--world=<id>` | The room |
| `--cabinets=<id>@<spot>,<id>` | The cabinets. `@<spot>` is optional and names the spot |
| `--game-phase=<cabinet>:<phase>` | Acts as if the cabinet's game were in this phase |

They count for this run only.

## 3. Build it

- One unit is one metre. The floor is at height 0.
- The player starts at 0, 0, 0 and looks towards -Z. Keep that place free.
- The floor needs a StaticBody3D with a collision shape on physics layer 1. Without it the player falls. Walls need shapes too.
- Use one WorldEnvironment. XRCade changes its brightness with the player's **Room brightness** setting, and the energy of your lights with it. The **Graphics** page owns its tone mapping, glow, contact shadows and colour adjustment.
- The room is taken out and freed when the player chooses another one. Keep nothing outside of it.

## 4. Place the spots

A **CabinetSpot** is a place where a cabinet can stand. Add one with **Ctrl+A** for each place. In the editor it shows an outline and an arrow.

- The cabinet stands on the spot's origin. The arrow (+Z, blue axis) points to where the player stands.
- Turn the spot around Y to face any direction. Tilt and scale are ignored.
- Leave about 1 metre behind the origin and 1.8 metres in front of it. The player stands 1.3 metres in front.
- Leave at least 2 metres between the middles of neighbouring spots. MaiDXR is 1.95 m wide, WACVR 1.05 m. The settings panel needs about 0.8 metres beside a cabinet.
- The order in the scene tree matters: cabinets without a chosen place go to the first free spot. Put the best place first.

| Property | Meaning |
|---|---|
| `SpotId` | Stable id. Empty: made from the node's name, `LeftWall` becomes `left_wall`. Do not change it later: players would lose their choice |
| `Label` | Name on the **Cabinets** page. Empty: made from the node's name |
| `MaxWidth` | Widest cabinet that fits, in metres. 0: any |
| `ShowWhenEmpty` | Nodes that are visible only while the spot is empty, such as a plant |
| `ShowWhenTaken` | Nodes that are visible only while a cabinet stands there, such as a spotlight |

### What the player sees

The **Cabinets** page has one button per spot, with the cabinet that stands there. The player picks a spot, picks a cabinet and presses **Update room**. **Empty spot** takes the cabinet out.

- Every cabinet can stand in the room once. When the player puts it into another spot, it moves. If a cabinet was there, the two change places.
- A player's own choice is saved for each room.
- In a Play together room, the player who opened it keeps one arrangement for everyone. Every player's cabinets get their own place; if the room has no free place, XRCade adds one when the floor has room. Moving a place moves it for all players; a guest cannot move another player's place. Guest changes and guest-added places are not saved, and each player returns to their own layout when the room ends.
- When the player changes rooms, the cabinets move over and their games stay connected. A player who stands at a cabinet moves with it.
- If a room has fewer fitting spots than chosen cabinets, the rest is left out in this room. The log says so.
- In a room without a CabinetSpot, the cabinets stand in a row around 0, 0, -1.5. Keep about 5 metres along X free then.

## 5. Follow the games

### One cabinet, one spot: light that belongs to a place

Put a `PhaseEffects` node below the spot. Set `Follow` to `OneSpot` and `Spot` to the spot. It follows the game of whichever cabinet the player puts there.

1. Fill `Lights`, `Neon Materials` or `Animations`.
2. Add one `PhaseLook` to `Looks` for each phase that should look different.
3. Give each spot its own copy of a glowing material. Otherwise all spots light up together.

The template does this with the light strip in front of each spot.

### The whole room

A `PhaseEffects` with `Follow` set to `NearestCabinet` changes the room with the cabinet nearest to the player. Set `Lights`, `Neon Materials`, `Environment` and `Looks`.

A light that is in two PhaseEffects nodes gets contradicting values. Give each light to one of them.

### Your own effects

A spot has signals for scripts:

```gdscript
extends Node3D

@onready var stage: CabinetSpot = $Spots/Middle

func _ready() -> void:
	stage.cabinet_arrived.connect(func(id: String) -> void: XRCade.Log(self, id + " is on the stage"))
	stage.cabinet_left.connect(func(_id: String) -> void: $Curtain.visible = true)
	stage.phase_changed.connect(_on_stage_phase)
	stage.detail_changed.connect(_on_stage_detail)
	# The game may run already when the room is loaded.
	_on_stage_phase(GamePhase.Unknown, stage.Phase)

func _on_stage_phase(_old: int, new: int) -> void:
	$Curtain.visible = new == GamePhase.NotRunning
	if new == GamePhase.Result:
		$Confetti.restart()

func _on_stage_detail(detail: Dictionary) -> void:
	$SongTitle.text = str(detail.get("song", ""))
```

For all cabinets at once, use the autoload `GameStates`:

```gdscript
extends Node3D

func _ready() -> void:
	GameStates.phase_changed.connect(_on_phase_changed)

func _on_phase_changed(cabinet_id: String, _old: int, new: int) -> void:
	if new == GamePhase.Playing:
		XRCade.Log(self, "%s plays in %s" % [cabinet_id, XRCade.GetSpotOf(cabinet_id)])
```

| Phase | Use it for |
|---|---|
| `NotRunning` | A cabinet that is off: dark corner, dust cover |
| `Starting` | Lamps that flicker on |
| `Attract` | Advertising light |
| `Menu`, `SongSelect` | Normal light |
| `Playing` | Dim the room, raise the neon |
| `Result` | A short celebration |
| `Unknown` | Normal light. The game runs, but there is no profile for it |

- No fade is shorter than 0.3 seconds in PhaseEffects. Keep to that in your own effects: fast flashing is dangerous for some people, more so in a headset.
- The player can switch the effects off with **Room reacts to the game**. PhaseEffects obeys this by itself. A script does not.
- The phase needs a profile for the game on the player's PC. See [game-state.md](game-state.md).

### Things a room can also use

| I want | Use |
|---|---|
| To show a game's picture on the wall | The texture of the cabinet's `GameScreen`: see [Show a cabinet's picture elsewhere](#show-a-cabinets-picture-elsewhere) |
| To react when the player touches something | `PressArea` with a CollisionShape3D |
| To vibrate a controller | `XRCade.HapticPulse("left", "light")` |
| Sound that comes from a place | `AudioStreamPlayer3D`, start it from `phase_changed` |

`GameKeys`, `GameSerialPort` and the other nodes that talk to a game belong into a cabinet. In a room there is no "cabinet's game" for them.

### Show a cabinet's picture elsewhere

```gdscript
extends MeshInstance3D

@export var spot: CabinetSpot

func _process(_delta: float) -> void:
	var screen: GameScreen = null
	if spot.Cabinet != null:
		for node: Node in spot.Cabinet.find_children("*", "MeshInstance3D", true, false):
			if node is GameScreen:
				screen = node
				break
	var material: StandardMaterial3D = get_surface_override_material(0)
	material.albedo_texture = screen.GetTexture() if screen != null and screen.IsLive else null
```

Put it on a mesh with a StandardMaterial3D as its surface override. This works with cabinets that use a `GameScreen`, as cabinets from the template do. The built-in cabinets have their own screens and are not found.

## 6. Settings for the player

A room can have settings of its own. The player finds them on the **World** page, below the room brightness, under the name of your room. They are there while the player stands in your room.

There are three ways to add one, and they can be mixed:

| Where | How |
|---|---|
| Inspector | Add a `RoomSettings` node and fill its `Settings` list with `CabinetSetting` resources. The template does this |
| Manifest | A `settings` list in `manifest.json` |
| Script | `AddBool`, `AddNumber`, `AddChoice` or `AddKey` of the `RoomSettings` node, in `_ready` |

The manifest list has the same format as [that of a cabinet](creating-cabinets.md#7-fill-in-the-manifest). If you only use the manifest, you can leave the node out: XRCade adds one.

```json
"settings": [
  { "name": "music", "label": "Music", "type": "bool", "default": true },
  { "name": "sign", "label": "Sign glow", "type": "number", "default": 1, "min": 0, "max": 2, "step": 0.1, "unit": "x" }
]
```

The script of the template's root node reads its switch and follows it:

```gdscript
extends Node3D

@onready var settings: RoomSettings = $RoomSettings


func _ready() -> void:
	settings.setting_changed.connect(_on_setting_changed)
	_show_strips(settings.GetValue("strips"))


func _on_setting_changed(setting: String, value: Variant) -> void:
	if setting == "strips":
		_show_strips(value)


func _show_strips(shown: bool) -> void:
	for strip: MeshInstance3D in [$StripBack, $StripLeft, $StripRight]:
		strip.visible = shown
```

- Read the value in `_ready` and listen to `setting_changed`. `GetValue` gives a bool, a float, the chosen option as text, or the name of the key.
- Values are saved for your room. Another room can use the same names.
- They stay when the player changes rooms, restarts XRCade or updates your room. Do not rename a setting after you shared the room: the player's value would be lost.
- **Reset** on the World page brings them back to their defaults too.
- A room with a script shows a warning at the [import](creating-cabinets.md#scripts-and-trust). The settings themselves need no script.

## 7. Keep it fast

- XRCade runs in a headset with Godot's Compatibility renderer, once for each eye. [performance.md](performance.md) shows what costs time.
- Use few lights and give them a short range. Shadows only where they matter.
- `shading_mode` per vertex is enough for walls and floors with a fine mesh. The arcade room does this.
- Bake or paint light into textures where the game does not change it. There is no real-time global illumination.
- One material for many objects is better than many materials.

## 8. Fill in the manifest

| Field | Meaning |
|---|---|
| `format` | Always 1 |
| `type` | `room` |
| `id` | The same as the folder |
| `name`, `author` | Shown to the player, at most 40 characters |
| `version` | Numbers with dots, such as `1.2.0` |
| `min_api` | The oldest `XRCade.ApiVersion` your room works with. Cabinet spots need 2, room settings 3 |
| `scene` | The main scene, such as `room.tscn` |
| `thumbnail` | A picture for the menu. 420 x 270 pixels fits well |
| `walk_area` | The free floor: `[x, z, width, depth]` in metres, seen from above. `[-2.8, -2.8, 5.6, 5.6]` goes from -2.8 to 2.8 both ways |
| `settings` | Optional list, see [Settings for the player](#6-settings-for-the-player) |

When the player changes rooms, does not stand at a cabinet and is outside of `walk_area`, XRCade moves them to 0, 0, 0.

## 9. Before you share it

- [ ] Each spot works with the widest cabinet you allow: walk around it, touch its screen, open the settings panel beside it.
- [ ] The room looks right with all spots empty and with all of them taken.
- [ ] Every phase looks right. Start with `--game-phase=ring:Playing`, then `Result`, `Attract` and `NotRunning`.
- [ ] Two cabinets in different phases light up only their own spots.
- [ ] The player cannot fall or get out.
- [ ] You looked at it in a headset, not only on the desktop.
- [ ] The export works and the imported file loads.

## Publish it on GitHub

The same as for cabinets, see [Publish on GitHub](creating-cabinets.md#publish-on-github). Players add your room under **Room** with **Add from GitHub...**.

## When something is wrong

| What you see | Cause |
|---|---|
| The cabinets stand in a row | The room has no `CabinetSpot`, or the C# project is not built (**Alt+B**) |
| A cabinet is missing | No free spot is wide enough. Look for "has no free spot in this room" in the log |
| "another spot already has the id" in the log | Two spots have the same `SpotId` or name. Only the first is used |
| The cabinet faces the wall | Turn the spot. The arrow must point to the player |
| Every spot lights up at once | The spots share a material. Give each its own copy |
| Nothing reacts to the game | No profile for the game, or **Room reacts to the game** is off. Test with `--game-phase` |
| The player falls | The floor has no collision shape on layer 1 |
| A script error names an unknown class | A package cannot use `class_name`. Use `preload` |
