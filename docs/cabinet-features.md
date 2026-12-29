# MaiDXR features

What the MaiDXR cabinet and the shared settings can do, and where the code is. The cabinet is a package with its own repository, [maidxr-cabinet](https://github.com/xrcadeproject/maidxr-cabinet), cloned to `mods/washer`. File names in snake_case are in its `scripts` folder.

Status: **done**, **later** = future work, **skip** = not planned.

## Features

### I/O

| Feature | XRCade | Status |
|---|---|---|
| Touch panel serial (P1/P2) | `touch_panel.gd`, `touch_protocol.gd` over `GameSerialPort` | done |
| Touch sensors (34 areas per player) | `touch_cell.gd` + `Touch Hitbox P1/P2` | done |
| Button LEDs, body / screen / side lights over serial | `light_board.gd` over `GameSerialPort` | done |
| Ring buttons to keyboard keys | `Scripts/Area3DToKeyPress.cs` + `Scripts/EmulateKeyboard.cs` | done. P2 ring buttons: numpad 8 9 6 3 2 1 4 7 |
| Ring and arrow buttons of MaiDXR move when pressed | `button_motion.gd`, Touch > "Buttons move when pressed" | done |
| Test / service / coin / side box buttons with remappable key | Menu: cabinet page > Play (`HoldKeySetting`, `HoldKeyButton`: the key is down while the button is pressed); key chosen under Setup > Button keys. The side box `Enter` and `Select` of the MaiDXR can also be touched on the cabinet (`Area3DToKeyPress`) | done |
| Controller vibration on touch / button | `Scripts/XRHaptic.cs` (light / medium / heavy presets) | done |
| Buttons over the USB I/O board, beside another emulation | `Scripts/IoBoard/`, Setup > I/O board > "Send operator buttons by". See [io-board.md](io-board.md) | done |
| Windows touch for games with a touch monitor | `Scripts/Touch/`. See [touch-injection.md](touch-injection.md) | done |
| Vibration strength and length settings | `XRHaptic.Enabled/AmplitudeScale/DurationScale`, Player > Hands, the length in its group Advanced | done |
| Touch rate (fixed physics step 30-200 Hz) | Player > Hands "Touch checks per second" (`Engine.PhysicsTicksPerSecond`, re-applied after `XRStartup` sets the headset rate) | done |
| Laser pointer that turns off near the cabinet | `Scripts/UI/UiPointer.cs`: shown only while pointing at a menu, off when the hand is close enough to touch it | done |

### Settings and comfort

| Feature | XRCade | Status |
|---|---|---|
| JSON config file (`config.json` next to the exe, sorted keys, delayed save) | `Scripts/Settings/Config.cs`: `user://settings.json`, dotted keys per section, sorted, saved 1 s after the last change and on exit; broken files are kept as `settings.json.broken` | done |
| In-game settings panel with pages and tabs | `Scenes/Settings/settings_panel.tscn` (`SettingsPanel3D` + `SettingsPanel`), one instance in `main.tscn`: SubViewport UI on a quad, touch, laser pointer or mouse, "Reset" with confirmation | done |
| Import cabinets and rooms from one file | `Scripts/Packages/`, Cabinets and Room page, desktop menu. See [creating-cabinets.md](creating-cabinets.md) | done |
| Text input in VR | `Scripts/UI/OnScreenKeyboard.cs`, opened by every `TextSetting`: letters, signs, or a number pad (`DigitsOnly`) | done |
| Choosing the start file of a game | `Scripts/Settings/SettingsPanel.Files.cs` (dialog) and `Scripts/Cabinets/StartFileBrowser.cs` (folders, pasted paths): Setup > Start file > Choose, also from **Start game** when no start file is known | done |
| Player cards | `Scripts/Cards/`, Cards page and Setup > "Card reader". See [Using XRCade](using-xrcade.md#player-cards) | done |
| Hand ball size and position | `PlayerSettings` (Player > Hands) | done |
| Player height | `XRPlayerBody.HeightOffset`, Player > Body "View height" | done |
| Play lock | Own area below the navigation of the menu, and `Scripts/UI/LockButton.cs` beside the closed menu (hold to unlock). State saved as `player.locked`; closes the menu, disables `XRPlayerBody` stick movement/turning, the buttons on Play and **Stop game** | done |
| Avatar | `Scripts/Avatars/`: Player page, saved in section `avatar`. `AvatarBody` shows it to game cameras and other players | done |
| Size and distance of the menu | Player > Menu, applied by `SettingsPanel3D` | done |
| Snap / smooth turn, move speed | `XRPlayerBody` exports, Player tab | done |
| Lights on / off | Cabinet page > Look, "Cabinet lights". On by default at both cabinets; the lights are dark while the game does not run and light up when it runs. The game picture stays on | done |
| Picture brightness and warmth, reflections | Cabinet page > Look, for each cabinet: `PictureLook`, `ring.reflections`, `washer.reflections` | done |
| Light brightness | "Button brightness" (`light_board.gd`) and "Body and screen brightness" | done |
| Touch sensitivity | Cabinet page > Touch, "Touch height" moves the sensor planes along the screen normal; hand size is on Player > Hands | done |

### Screen and camera

| Feature | XRCade | Status |
|---|---|---|
| Window capture | GPU Capture addon, `GameCapture` node | done |
| Capture settings: target, frame rate | Cabinet page > Setup: program (`GameProgram`), and capture frame limit (`target_fps_limit`) in the group Advanced. Capture mode / desktop capture do not apply to GPU Capture | done |
| 1P-only / 2P window split | `screens.gd` "Screen layout": same image on both, or left half P1 / right half P2 | done |
| Idle picture when the game shows nothing | `screens.gd`: idle picture until the first frame and after N s without frames (setting) | done |
| Non-VR window with smoothed camera | `Scripts/Settings/SpectatorCamera.cs` (Spectator tab): first person (smoothed, level horizon) or third person with up to four cameras for each room (`Scripts/Spectator/`: `CameraList` without Godot types, `SpectatorRig` for grabbing and previews, `CameraBody` for the model); shown in the main window while in VR, and without a headset too. `DesktopMenu` shows the settings there for the mouse (F8) | done |
| Non-VR FOV and frame-rate limit | Spectator tab: field of view, desktop frame limit (only without headset, `Engine.MaxFps` would throttle VR) | done |
| Third-person camera placed by grabbing a cube | "Place camera at my head" button stores the head pose | done (different interaction) |
| First/third person culling layers (hide own avatar) | The own body has no head for the player | done |
| LIV mixed-reality capture | Not planned | skip |

### Network / multiplayer

| Feature | XRCade | Status |
|---|---|---|
| Host / client start, 2P seat assignment | Rooms in the network or over the internet, seats by where a player stands, see [playing-together.md](playing-together.md) | done |
| Network player (hands, materials, input ownership) | Avatars and shared touches | done |
| Game screen encoding (NVENC) and sync to the other player | H.264 through Windows, on the graphics card of any maker | done |
| Debug button | | skip |

## How settings are stored

`Xrcade.Settings.Config` keeps one JSON file in Godot's user folder, on Windows
`%APPDATA%\Godot\app_userdata\xrcade\settings.json`. Keys are grouped by section:

```json
{
  "washer": { "key_button_1": "VK_1", "screen_layout": 1, "touch_offset_mm": 5 },
  "player": { "hand_size": 7.5, "locked": false },
  "spectator": { "mode": 2, "cameras": { "arcade": "1.6,1.9,1.4,0,0.33,0,0.94" }, "selected": { "arcade": 0 } }
}
```

Only changed values are written; a missing key uses the default from code. Edit the file only
while XRCade is closed. Delete it (or use "Reset") to go back to the defaults.

A settings page is any node that implements `ISettingsPage` and joins the
`xrcade_settings_pages` group; each `FloatSetting`/`BoolSetting`/`ChoiceSetting`/`KeySetting`/`HoldKeySetting`/
`TextSetting`/`ActionSetting` holds its path, label and default; `CustomSetting` lets a page
build its own control, `TabBreak` starts a new tab inside the page, and `FoldSetting` a group
that opens and closes its rows. `SettingsIcon` and `SettingsShortTitle` set its entry in the
navigation. The node listens to
`Config.Changed` and applies values. A package uses `CabinetSettings` for its page
(`mods/washer/scripts/settings.gd`).

## Scene wiring

Shared pieces live in `Scenes/Main/main.tscn`:

- `XrcadeSettings` (`Scenes/Settings/xrcade_settings.tscn`: `PlayerSettings` + `SpectatorCamera`);
  it finds the `XROrigin3D` / `XRPlayerBody` / `XRCamera3D` of the running scene itself;
- `SceneRoot/SettingsPanel` (`Scenes/Settings/settings_panel.tscn`), the one settings panel.
  `CabinetLoader` (`SceneRoot/CabinetRoot`) moves it next to a cabinet, on the left where there is room (`SidePanel`, `SidePanelOffset`).

Each cabinet scene brings its own pieces:

- MaiDXR and WACVR, packages: `Settings` (`CabinetSettings`), filled by their `scripts/settings.gd`. MaiDXR also has `DisplayManager` (`screens.gd`).

Cabinet pages join the `xrcade_settings_pages` group; the panel rebuilds its navigation whenever such a
node enters or leaves the tree, so cabinets loaded at runtime show up on it. The lock state
(`player.locked`) is shared by all cabinets.

`PlayerSettings` and `SpectatorCamera` are single-instance, so a test scene or cabinet that also
instances `xrcade_settings.tscn` leaves the main scene's copy in charge.

## Known limits

- In VR the spectator draws into a `SubViewport` that takes the main window, while the headset keeps the root viewport.
  The settings on the PC screen draw there too; without the spectator F8 opens a window of its own.
- Capture frame limit applies when the game is hooked next.
