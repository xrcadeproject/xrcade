
# Xrcade

**An open-source arcade simulation system for XR devices built with Godot 4.8.**

## What is Xrcade?

Xrcade is a project that simulates arcade cabinets on XR-supported devices. It is similar to VRChat but specifically designed for arcade games. Xrcade provides the fundamental VR interaction environment, and support for different cabinets can be added through an official list in this repository or from a file.

## The plan includes the following features

- Custom cabinet support
- Custom environment support
- Custom avatar support
- Multiplayer support
- Lobby system
- Cross-cabinet functionality (different games in the same room)

## To-do list

- [x] Switch from Unity to Godot
- [x] Basic VR interaction
- [x] MaiDXR cabinet
- [x] WACVR cabinet
- [x] In-VR menu (touch, laser pointer)
- [x] Cabinet selection implementation
  - [x] Cabinet registry and selection (in VR while running, saved in `settings.json`)
  - [x] Several cabinets side by side (MaiDXR + WACVR)
  - [x] Cabinet browser
  - [x] Import cabinets from a file, scripts included
- [x] World selection implementation
  - [x] World registry and selection (settings panel, saved in `settings.json`)
  - [x] Arcade room
  - [x] World browser
  - [x] Import rooms from a file
  - [x] Rooms define where cabinets stand, players choose which
- [x] Player cards: make your own and hold one to the cabinet's card reader
- [x] Avatar implementation
  - [x] Avatar browser
  - [x] Runtime VRM loader, change at any time, other players see it
  - [x] VRM inverse kinematics (IK) from head and hands (not tried in a headset yet)
  - [x] Full-body capture support: body trackers of SteamVR (tried with made-up trackers only)
- [x] Universal settings panel
- [x] Hooks
  - [x] DX11 hook for game capture (GPU Capture addon)
  - [x] DX11 hook DLL
  - [x] DX9 hook for game capture (tried with test programs only)
  - [x] DX9 hook DLL, for 64-bit and 32-bit games
  - [x] Generic serial hook for I/O
- [x] Playing together, see [playing-together.md](docs/playing-together.md)
  - [x] Rooms in the local network, rooms over the internet with a code or an invitation (not tried between two PCs yet)
  - [x] Avatars and voice
  - [x] One PC shares MaiDXR: picture, sound, lamps, touches
  - [x] Add-ons: mai cross connect (one MaiDXR cabinet, two PCs)
  - [x] In-store connect: different cabinets play with each other like in one store
  - [x] Lobby browser for rooms of strangers
  - [x] Everybody plays their own game and sees the cabinets and screens of the others

## Documentation

Make your own [cabinet](docs/creating-cabinets.md) or [room](docs/creating-rooms.md), or work on XRCade itself ([guide](docs/ai-agents.md), [memory bank](docs/memory-bank.md)). Everything else is in [docs/README.md](docs/README.md).

## Game capture

Cabinets show the running game through the [GPU Capture](https://github.com/xiaopeng12138/godot-gpu-capture) addon in `addons/gpu_capture`. A `ProcessCapture` node (for example `GameCapture` in `Scenes/Ring/ring_cab.tscn`) waits for the program chosen for the cabinet and hooks it at runtime. The frames go straight into the cabinet's display material through shared GPU textures. Nothing in the game's folder changes; start the game the usual way, before or after XRCade.

The addon is vendored at the version in `tools/gpu-capture.version`. To update it:

```powershell
./tools/install-gpu-capture.ps1 -Version 1.2.0
```

## Cabinets

XRCade ships two cabinets:

| Id | Cabinet | Scene |
|---|---|---|
| `washer` | MaiDXR | [maidxr-cabinet](https://github.com/xrcadeproject/maidxr-cabinet), a package of its own |
| `ring` | WACVR | `Scenes/Ring/ring_cab.tscn` |

**Choose the game first.** XRCade does not preset any program. Start your game, open the cabinet's page on the settings panel, press **Choose…** next to **Program** and pick it. The screen and the cabinet's serial ports both use that program. The choice is saved; until there is one the cabinet shows its idle picture.

Choose on the **Cabinets** page of the settings panel, in VR. At the top are the places of the room: pick a place, pick a cabinet and press **Update room**. Put a cabinet into another place and it moves there; if one was there, the two change places. **Empty spot** takes it out. The choice is saved for each room. In a room without places, such as **Plain floor**, select the cards of the cabinets you want and they stand in a row. A cabinet that stays keeps its running game connected. The desktop start-up menu (`Scenes/UI/start_up_menu.tscn`) sets the same choice, and the world, before entering the room.

The choice is saved as `cabinets.selected` in the settings file (see [Settings](#settings); a choice saved in the older `user://cabinets.cfg` is taken over once). Without a saved choice only MaiDXR is loaded, or the first cabinet there is. For a single run you can override it on the command line: `-- --cabinets=washer,ring`, or with places `-- --cabinets=washer@middle,ring@left`. New cabinets are packages, see [creating-cabinets.md](docs/creating-cabinets.md). To work on MaiDXR, clone its repository to `mods/washer`.

Each cabinet captures and talks to its own game, so both games can run at once. A cabinet whose game is not running stays idle.

### Player cards

1. Open the **Cards** page of the settings panel and press **New card**. Give it a name, a number with 20 digits and a colour. **Random** makes up a number.
2. Your cards hang in a rack below the settings panel. Take one: hand and grip, laser and trigger, or drag it with the mouse.
3. Hold it to the card reader printed on the cabinet, while the game waits for a card. The reader lights up white while it reads, then green. Let go and the card returns to the rack.

XRCade writes the number into the text file the game's loader reads the card from, and holds the loader's card key (Enter) for as long as the card is there, for one to five seconds. It looks for that file beside the running game. If it finds none, or more than one, the reader says so: pick it with **Card file** on the cabinet's page, under **Game**. **Card key** is there too.

- The number that was in the file before is kept as a card of its own, so you do not lose it.
- A card shows only the last four digits. The whole number is on the **Cards** page and, readable, in the settings file.
- The key goes to all of Windows, so a program in front receives it as well. With two games running, both see the key, so the other game reads the card in its own file too.
- If the game runs as administrator, XRCade has to as well.
- Cabinets made by others have no card reader yet.

### Serial ports when two cabinets run

With the default **Hook** transport every serial endpoint belongs to one game process, so both games may use the same port names (for example both `COM3`). With the legacy **ComPort** transport (com0com) every device needs its own com0com pair, and the two games must not open the same port: give each cabinet distinct pairs and set the cabinet's `LegacyPort` to the XRCade end of its pair.

### WACVR cabinet

- **Touch:** 240 cells (2 halves × 30 columns × 4 rings): cells 1-120 are the left half, 121-240 the right half, 1-30 / 121-150 the ring nearest the screen. Right half on game port `COM3`, left half on `COM4`, 115200 baud. The game must open the touch ports itself: if a loader or IO DLL emulates the touch panel, turn that emulation off.
- **Buttons:** Test, Service and Coin press F1, F2 and F3; remap them on the **WACVR** settings page, under **Touch and buttons**.
- **LEDs:** the ring shows the colors the game sends to its LED board. XRCade reads them itself, inside the game, when the game's profile names the LED function ([docs/game-state.md](docs/game-state.md#led-colours)). Without them, or with **LED colours from the game** off (**WACVR > Visuals**), touched cells light up white and fade out.

## Worlds

The room around the cabinets is a separate scene. XRCade ships three:

| Id | World | Scene |
|---|---|---|
| `arcade` | Arcade room (default): 8 × 8 m, carpet, neon, posters, other cabinets | `Scenes/Worlds/arcade_room.tscn` |
| `midnight` | Midnight grid: dark, open, a glowing floor grid; the cheapest to render | `Scenes/Worlds/midnight_grid.tscn` |
| `plain` | Plain floor under a sky (the earlier start-up world) | `Scenes/Worlds/plain_floor.tscn` |

Pick one on the **Room** page of the settings panel, where it changes at once, or in the desktop start-up menu. It is saved as `world.selected`. The page also sets the room brightness and the ambient light. For a single run you can override the world on the command line: `-- --world=midnight`. New worlds are registered in `Scripts/Worlds/WorldRegistry.cs`; a world scene needs a floor with collision at y = 0, a `WorldEnvironment` and a `CabinetSpot` for each place where a cabinet can stand. See [docs/creating-rooms.md](docs/creating-rooms.md).

The arcade room and the midnight grid react to the game: the light goes down and the neon up during a song, with a short warm glow on the result. Turn it off with **Room reacts to the game** on the Room page. It needs a profile for the game on your PC. [docs/game-state.md](docs/game-state.md) explains how to make one, and how rooms and cabinets use the game state for their own light and animation.

The worlds' textures and the decoration cabinet's mesh are original and generated by `tools/generate-room-assets.gd`.

## Avatars

XRCade shows you as a built-in figure, or as a VRM avatar (0.x and 1.0). On the **Player** page of the settings, tab **Avatar**, press **Browse…** for the official list, or **Import…** and pick a `.vrm` file, or drop one on the desktop window. The avatar is put on at once. Change it on the same page whenever you like, also during a game.

- Players in your room see your avatar. XRCade sends them the file, so only use avatars whose terms allow that. Point at an avatar's card to see its author and licence. See [docs/playing-together.md](docs/playing-together.md#avatars).
- **Your height** sets the size, so that the avatar's eyes are where yours are.
- **See your own body** shows it to you without the head. Cameras and other players see all of it.
- A file may have up to 100 MB. Files that are damaged or refer to other files are refused.

Back, arms, legs and steps are worked out from the headset and the controllers. Fingers follow trigger and grip, the mouth follows your voice. An avatar with very short arms cannot reach everything you reach.

**Body trackers** hold hips, chest, feet, knees and elbows. Give them these roles in SteamVR; programs that act like such trackers work as well. Then press **Calibrate** on the **Body** tab, stand upright and look ahead for five seconds. Do it again when a tracker has moved on your body, and after each start. They move VRM avatars, not the built-in figures.

## Settings

There is one settings panel. It stands beside a cabinet, on its left where there is room.

| To | In VR |
|---|---|
| Open or close it | Press the menu button, or hold **B / Y** for a second (for controllers whose menu button belongs to the system). It opens in front of you, or beside you when a cabinet is in the way. When closed, a small **Settings** button stays at its usual place |
| Use it with your hand | Touch it. A ring on the panel shows where you will press |
| Use it from a distance | Point a controller at it and pull the trigger. The laser only shows while you point at a menu |
| Scroll | Drag the page, or push the stick up or down while pointing at it |
| Move it | Hold the bar below it: laser and trigger (stick pushes it away or pulls it closer), or hand and grip |

On the PC screen, click the cog in the corner or press **F8** to open the same settings for the mouse, also while somebody plays in the headset. The × beside the cog hides it, and **F8** brings it back. With a headset and the spectator off, F8 opens a window of its own.

Without a headset, click it with the mouse and scroll with the wheel. A **?** beside a setting shows help. It has these pages:

- **Cabinets:** which cabinet stands in which place of the room, and import of new ones.
- **Room:** the room around the cabinets and import of new ones (Rooms); its brightness, ambient light, and whether it reacts to the game, and the settings of an imported room (Room settings). See [Worlds](#worlds).
- **Cards:** your player cards (see [Player cards](#player-cards)).
- **Player:** your name, a built-in figure or VRM avatar, avatars of other players (Avatar); its colours and size (Colours); your height, own body, body trackers, view height (Body), see [Avatars](#avatars); walking speed and stick, stick dead zone, turning (Movement); hand ball size and offset, hands stop at cabinets, touch checks per second, controller vibration (Hands); size and distance of the menu, hold B / Y to open it (Menu).
- **Together:** open or join a room and the players in it (Friends); room password, local network, in-store connect, room service (Connection); cabinets, sound and pictures of shared games (Shared games). See [docs/playing-together.md](docs/playing-together.md).
- **Voice:** microphone, device, volume, noise suppression, activation level, talk always or while held (Microphone); volume and hearing distance of the others (Other players).
- **Graphics:** presets, edge smoothing, resolution, headset refresh rate, detail of distant models, foveated rendering, V-Sync (Quality); glow, contact shadows (Effects); look, exposure, brightness, contrast, saturation (Colours); dark corners, film grain and colour fringes for the desktop picture only (Desktop lens). [docs/performance.md](docs/performance.md) lists what each one costs.
- **Spectator:** smoothed first- or third-person desktop camera (its own window while in VR), settings button on the PC screen, field of view, desktop frame limit.
- **MaiDXR** (when loaded): Button 1 to 4, Enter, player 1 and player 2 select (Controls); game program, capture frame limit, camera, card file and key, experimental baud rate override (Game); touch height, side button keys (Touch and buttons); brightness and warmth of the picture, one or two player picture, fit to the opening, idle screen, lights, reflections (Visuals).
- **WACVR** (when loaded): Test, Service, Coin (Controls); game program, capture frame limit, card file and key, experimental baud rate override (Game); touch cell size and height, show touch cells, Test/Service/Coin keys (Touch and buttons); brightness and warmth of the picture, fit to the opening, idle screen, statistics banner, ring LEDs on/off and brightness, LED colours from the game, cabinet light, headphone panel light, reflections (Visuals).

**Fit to the opening** finds the round play field in the captured picture and places it in the cabinet's opening, whatever window size or scaling the game uses. The **statistics banner** above the WACVR cabinet shows what a game draws below its play field while a song plays; it stays closed when the game draws nothing there.

To change a button's key, press it on the PC keyboard while the key dialog is open, or pick it there.

Press a text field to open the **on-screen keyboard**; a field for numbers opens a number pad. The PC keyboard works too. The keyboard has Latin letters, digits and signs.

**English number format** (Game tab of a cabinet) helps games that freeze or misread their songs when Windows writes numbers with a decimal comma. It only changes what the game sees, takes effect the next time the game starts, and is on by default for MaiDXR.

**Two players on MaiDXR:** set up the game itself for two players and open its window twice as wide as for one player (for example 1080 x 960 instead of 540 x 960). XRCade splits a wide picture between both sides by itself; in a tall window the two pictures are cut off.

Everything is saved to `%APPDATA%\Godot\app_userdata\xrcade\settings.json` (sections `player`, `cards`, `avatar`, `play`, `voice`, `graphics`, `spectator`, `world`, `cabinets`, `washer`, `ring`). Only changed values are written; delete the file, or press **Reset** and confirm, to get the defaults back. Edit it by hand only while XRCade is closed.

The cabinets' test, service, coin and side box buttons are in the menu, on the **Controls** tab of the cabinet's page. A key stays down for as long as you hold its button, for service menus that need a long press.

**Play lock** closes the menu and stops stick movement, and the Controls buttons are off. Its button has its own area below the pages of the menu, in reach from every page. When the menu is closed it stands beside the **Settings** button, and stays there while play lock is on: hold it for a moment to unlock. See [docs/cabinet-features.md](docs/cabinet-features.md) for the full feature list.

## Serial I/O

Cabinet I/O (touch panels, LED boards, ...) talks to the game over its COM ports. XRCade serves those ports itself; **com0com or other virtual serial port software is no longer needed.**

Each cabinet serial device has a `SerialEndpoint` (inspector: Transport, Game Process, Game Port, Legacy Port, Baud Rate). With the default `Hook` transport, XRCade watches for the game's executable (every 50 ms) and loads `xrcade_serial_hook.dll` into it as soon as it starts. The DLL intercepts the game's COM port calls: a port XRCade claims (for example COM3/COM4 touch, COM21/COM23 LEDs) is connected to XRCade through the named pipe `\\.\pipe\xrcade-serial-<game exe>-COM<n>`; every other port (a real card reader, say) still opens the real hardware. Any COM port number works. Nothing in the game's folder changes; start the game before or after XRCade.

- **MaiDXR:** `DummyTouchPanel` in the game's settings has to be 0. With 1, held touches flicker.
- **Start XRCade before the game, or restart the game after XRCade.** The game usually opens its ports during start-up; ports it opened before the hook was loaded stay unhooked (XRCade logs a warning when it hooks a game that has been running for a while).
- 64-bit games only (the picture of a 32-bit game works, see GPU Capture). For a 32-bit game, or a game whose anti-cheat blocks DLL loading, switch the endpoint to `ComPort` (below).
- If the game runs as administrator, XRCade has to as well.
- The hook writes a short log to `%TEMP%\xrcade_serial_hook.log` (set `XRCADE_SERIAL_HOOK_VERBOSE=1` in the game's environment for per-transfer detail).

To use the old com0com setup for a device, set its endpoint's **Transport** to `ComPort` and **Legacy Port** to the XRCade end of the com0com pair (for example `COM5` for a pair whose game end is `COM3`).

The hook DLL is built from `native/serial_hook` and committed as `native/serial_hook/bin/xrcade_serial_hook.dll`. To rebuild it and run its end-to-end test (needs Visual Studio C++ build tools; does not start any game):

```powershell
./native/serial_hook/tests/run-tests.ps1
```

Exported builds load the DLL from next to the XRCade executable: copy `xrcade_serial_hook.dll` there.

## Licence

XRCade is free software under the [GNU General Public License 3.0](LICENSE). Libraries and add-ons keep their own licences, see [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md) and the folders in `addons/`. XRCade is a fan project. It contains no games and is not connected with the makers of any.
