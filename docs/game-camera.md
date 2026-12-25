# Give a game a camera

A **GameCamera** node is a camera for the cabinet's game. The game finds it in its list of cameras like a real one, and its picture is what a lens at the place of the node sees in the room, the player included.

The camera exists only inside the game's process. Nothing is installed or registered on the PC, and no other program sees it.

## Set it up

1. Add a `GameCamera` to the cabinet scene, at the lens of the model. It looks along its -Z axis (the blue arrow points backwards).
2. Set `Fov` and turn the node until the picture fits. 60 is a normal camera, 80 to 90 shows a player who stands close.
3. Start XRCade first, then the game. Games read their list of cameras once, at the start. If the game was running before, the log says so and the game has to be restarted.

The node finds the game through the program the player chose for the cabinet. No name goes into the scene.

## Properties

| Property | Use |
|---|---|
| `Enabled` | Off: the game does not find the camera |
| `Source` | `Room`: the scene. `Texture`: whatever is in `Picture`, also a `ViewportTexture`. `Webcam` is reserved and shows `Picture` |
| `Fov` | Vertical field of view in degrees |
| `Mirror` | Swaps left and right. Try without it first, many games mirror the preview themselves |
| `CameraName` | The name the game reads. Some games look for a certain one |
| `Resolution` | The only size the game can choose. 0 x 0 offers the usual sizes from 320 x 240 to 1920 x 1080 |
| `FrameRate` | Pictures per second, at most 30. 0 takes what the game wants |
| `ExtraDevices` | Up to 3 more cameras with a dark picture of at most 640 x 480, for games that count their cameras. A game that looks for a certain card or code in the picture still reports them as faulty |
| `HideOtherCameras` | The game does not see the PC's own cameras, for games that refuse to work with more cameras than they know. Headset software and streaming tools often add some |
| `GameProgramOverride` | Executable name, for a test scene without a cabinet |

`IsConnected` is true while the game runs and can find the camera, `IsOpen` while it takes pictures, `PictureSize` is the size it chose. The signals `opened` and `closed` tell when that changes, for example for a recording lamp:

```gdscript
func _ready():
	$GameCamera.opened.connect(func(): $Lamp.show())
	$GameCamera.closed.connect(func(): $Lamp.hide())
```

## What is in the picture

Everything on render layers 1 to 21. Layer 21 is for things that only game cameras see: the player's body is there, so the player and the mirrors do not see it. With a VRM avatar the player sees a second body without a head, on layer 22, which no other camera should show. Put a sign or a light for the photo on that layer too. A camera or mirror of your own must leave layer 21 out of its cull mask, which is Godot's default.

## Cost

The room is drawn a second time, only while the game has the camera open and at most 30 times a second. Some games keep it open after the photo. In the arcade room that makes such a frame about 0.45 ms longer (desktop, RTX 4070, at 640 x 480 and at 1280 x 960). Drawing uses the same lights and objects as the player's view, so a heavy room costs more.

## Which games

- 64-bit games that find cameras through DirectShow. That includes Unity 2018 games on Windows and most older engines.
- Not covered yet: Media Foundation, which newer programs and browsers use. It would be a second list next to `native/camera_hook/src/device_list.cpp`; the pictures in shared memory stay the same.
- A game that opens a camera by a saved device path instead of from the list does not find it.
- Up to 4 GameCamera nodes for one game.

When XRCade closes, the game keeps the last picture for a moment and then gets a plain grey one. The picture returns when XRCade runs again.

`native/camera_hook/tests/run-tests.ps1` builds the hook and tests it with a small program of its own.
