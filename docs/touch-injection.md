# Touch monitor games: send touches to the game

For games that are played on a touch monitor. A hand on the cabinet's screen becomes a finger in the game, up to 40 at once. It works while the game's window is in the background, covered by other windows or on another monitor. The mouse pointer and the focus of the desktop stay where they are.

## Without a script

1. Add a **GameTouch** node to the cabinet. It follows the program chosen for the cabinet.
2. Add a **TouchScreenArea** below or next to it and put it on the glass: the blue axis (+Z) points at the player, the green one (+Y) up.
3. Set its `Size` to the size of the picture in metres. `Round` for a round screen.

| TouchScreenArea | |
|---|---|
| `Touch` | The GameTouch to use. Empty: the nearest one |
| `Press Distance`, `Release Distance` | How close a hand must be to touch, and how far to let go. The gap stops a resting hand from flickering |
| `Haptics` | Vibrate the controller on touch |

Hands touch by themselves. Any other `Area3D` with a sphere shape can too: put it in the group `touch_finger`.

## GameTouch

| Property | |
|---|---|
| `Mode` | See below. Leave it on `Automatic` unless the game does not react |
| `Region` | The part of the window that belongs to this screen, in shares of its size. For two screens in one window, use two GameTouch nodes: `(0, 0, 0.5, 1)` and `(0.5, 0, 0.5, 1)` |
| `Contact Size` | Width of a finger, as a share of the shorter side of the window |
| `Report Touch Screen` | Tells the game that the PC has a touch screen. For games that look for one when they start; start XRCade before the game |
| `Game Program Override` | Program name, for test scenes outside of a cabinet |

| `Mode` | In GDScript | What the game gets |
|---|---|---|
| `Automatic` | 0 | `WM_TOUCH` when the game registered its window for touch, else `WM_POINTER` |
| `TouchMessages` | 1 | `WM_TOUCH` |
| `PointerMessages` | 2 | `WM_POINTER` |
| `Mouse` | 3 | One finger as the left mouse button, for games without touch |
| `System` | 4 | Real Windows touches, without loading anything into the game. Only where the game's window is on top. **Moves the mouse pointer and can change the focus** |

## Own scripts

```gdscript
extends Node3D

@onready var touch: GameTouch = $GameTouch

func _ready() -> void:
	touch.connected_changed.connect(func(connected): print("game takes touches: ", connected))

func tap(position: Vector2) -> void:  # (0, 0) is the top left corner, (1, 1) the bottom right one
	touch.Down(1, position)
	await get_tree().create_timer(0.05).timeout
	touch.Up(1)
```

| Member | |
|---|---|
| `Down(id, position)`, `Move(id, position)`, `Up(id)` | One finger. Choose any `id` and use it until the finger lifts |
| `ReleaseAll()` | Lifts every finger of this node. Happens by itself when the node leaves the tree |
| `ActiveCount` | Fingers that are down |
| `IsConnected`, `connected_changed(connected)` | The game runs and has a window that takes touches |

Everything sent in one frame reaches the game together. If the game is slow, waiting moves are replaced by the newest one; presses and lifts are kept.

## Limits

- 64-bit games only. A game that runs as administrator needs XRCade as administrator. The log says so.
- The game's window must not be minimised. Covered is fine. The largest window of the program is used.
- Games that read the touch panel as a raw HID device, over a serial port or with DirectInput are not supported here.
- Windows also makes mouse messages from real touches. The hook does not: a game that reads touch in one place and the mouse in another needs `Mode` = `Mouse` there. In `Mouse` mode, a game that asks Windows for the mouse position (`GetCursorPos`) sees the real pointer.
- A game that fetches only touch messages by number (`PeekMessage` with a filter) does not see them.
- No history: `GetPointerInfoHistory` and the like return the newest position only.
- If XRCade is closed or crashes, every finger lifts within about a second.

## How it works

`native/touch_hook/` is a DLL that XRCade loads into the game, like the serial hook. XRCade writes the fingers into shared memory. The DLL posts a private message to the game's window, because Windows lets nobody post `WM_TOUCH` or `WM_POINTER`, and changes it into the touch message when the game fetches it. `GetTouchInputInfo`, `GetPointerInfo` and the related functions answer for these fingers (ids from 57344) and pass all other calls on, so a real touch monitor keeps working.

Test: `./native/touch_hook/tests/run-tests.ps1` (own small windows, no game). With `-System` it also tests real Windows touches and the real mouse; keep your hands off the mouse for that.
