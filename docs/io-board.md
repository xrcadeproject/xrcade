# I/O board: press the game's Test, Service, Coin and other buttons

Many arcade games read their buttons from a USB I/O board (HID, VID 0CA3, PID 0021). XRCade adds its own presses to what that board reports. A real board or an emulation keeps working next to it: a button counts as pressed while either side holds it.

## Without a script

- **Buttons in the menu.** Cabinet page, Setup > I/O board, **Send operator buttons by: I/O board**. Works without matching keys and while another window is in front.
- **A part the hand touches.** On `Area3DToKeyPress` set `Board Button` (a name or bit number from the table), `Board Player` and, for buttons that rest at 1, `Board Active Low`. The keys are sent as well; set them to `NULL` for the board alone.

## With a script

Add a **GameIoBoard** node anywhere in the cabinet. It uses the game chosen for the cabinet. For scenes outside of a cabinet fill in `Game Program Override`.

```gdscript
extends Node3D

@onready var board: GameIoBoard = $GameIoBoard

func _ready() -> void:
	board.connected_changed.connect(func(on): $ServiceLamp.visible = on)
	board.output_changed.connect(func(_bits): $CoinLamp.visible = board.GetOutput(0))

func _on_service_area_entered(_hand: Area3D) -> void:
	board.Press(1, "Service")

func _on_service_area_exited(_hand: Area3D) -> void:
	board.Release(1, "Service")

func _on_coin_slot_entered(_coin: Area3D) -> void:
	board.InsertCoin()

func _on_lever_moved(position_0_to_1: float) -> void:
	board.SetAnalog(0, position_0_to_1)
```

| Member | |
|---|---|
| `Press(player, button)`, `Release(player, button)`, `SetButton(player, button, down)` | Player 1 or 2, button from the table below |
| `PressBit(player, bit)`, `ReleaseBit(player, bit)` | The same with the bit number, 0 to 15 |
| `InsertCoin()`, `InsertCoin(slot)` | One coin. `false` when no game reads the board; the coin is not kept |
| `SetAnalog(channel, value)`, `ReleaseAnalog(channel)` | Channel 0 to 7, value 0 to 1. Replaces the board's own value until released |
| `SetSpinner(channel, value)`, `ReleaseSpinner(channel)` | Rotary counter 0 to 3 |
| `ReleaseAll()` | Everything this node holds. Happens by itself when it leaves the tree |
| `IsConnected`, `connected_changed(connected)` | Whether the game reads its board now |
| `GetOutput(bit)`, `OutputBits`, `output_changed(bits)` | General outputs: lamps, coin lock. Which bit is what depends on the game |
| `GetOutputBytes(kind)` | Raw bytes of `"General"`, `"Pwm"` or `"Unique"` outputs |
| `GetOutputColor(kind, first_byte)` | A coloured lamp: three bytes in a row as red, green, blue. For every frame |
| `ActiveLowPlayer1`, `ActiveLowPlayer2` | Bit masks of buttons that count as pressed at 0 |

Several nodes may hold the same button; it is released when the last one lets go. Buttons pressed before the game runs arrive once it reads the board.

## Buttons

| Name | Bit | |
|---|---|---|
| `Test` | 9 | Player 1 |
| `Service` | 6 | Player 1 |
| `Start` | 7 | Most games with a start button |
| `VolumeUp`, `VolumeDown` | 1, 0 | WACVR; other games use these bits for something else |
| `Coin` | | Counter, not a button. Player is the coin slot |

MaiDXR: the eight buttons around the screen are the bits 2, 3, 0, 15, 14, 13, 12, 11 of each player and rest at 1 (mask `0xF80D`); select is bit 1 of player 1 and bit 4 of player 2.

## How it works

XRCade loads `xrcade_io_hook.dll` into the program that reads the board, with the injector of the serial hook. That is often a helper that runs beside the game, so XRCade looks at the game and at programs from its folder, from the same start, or from beside its folder, and only at those that can read USB devices. When it picks none, enter the program under **I/O board program** (Setup > I/O board).

- XRCade may start before or after the game, and either may restart.
- When XRCade closes or crashes, all its buttons are released within a second. Inserted coins stay counted, since the board's counter never goes back.
- **Emulate the I/O board** is for games that find no board at all: XRCade then answers as one. Start XRCade first. It steps back when there is an emulation. Tested with the test program only, not with a game.
- 64-bit programs only. A program that runs as administrator needs XRCade to run as administrator too.
- Programs that wait for the board with `ReadFileEx` or a completion port are not supported.

Source: `native/io_hook` (DLL), `Scripts/IoBoard/`. Exported builds need `xrcade_io_hook.dll` next to the XRCade executable.

```powershell
./native/io_hook/tests/run-tests.ps1    # builds the DLL, end to end with a test program (no game needed)
godot --path . --xr-mode off --headless --script tests/IoBoard.Api/api_test.gd    # the GDScript API, after the above
```

WACVR: the light lines of the control panel are the bytes 4, 5 and 6 (red, green, blue) of the `Unique` outputs.
