# XRCade

XRCade puts arcade cabinets in VR. Each cabinet is a Godot scene that shows the real game (running as a separate Windows process) on its screen and feeds the game the cabinet's I/O (touch panels, buttons, LEDs) over serial.

Read [docs/ai-agents.md](docs/ai-agents.md) before you change something, and look up your topic in [docs/memory-bank.md](docs/memory-bank.md) (decisions, open points, traps). Update the memory bank when your work changes one of them. All documents: [docs/README.md](docs/README.md).

## Stack

- Godot **4.8 .NET** (C#, `net10.0`), OpenXR. Editor: `C:\Godot\Godot_v4.8-stable_mono_win64(_console).exe`.
- Renderer: `gl_compatibility` (OpenGL). Keep it unless a change is tested on the others.
- Windows only (game hooking, COM ports).

## Layout

| Path | What |
|---|---|
| `Scenes/Start/start.tscn` | First scene (`Scripts/Start/StartScreen.cs`): title and floor grid in the window and in the headset while `main.tscn` loads behind it. Skipped headless and with `--no-start-screen` |
| `Scenes/Main/main.tscn` | The room: XR origin, player body, world and cabinet roots (`WorldRoot` and `CabinetRoot` instance the chosen world and cabinets at runtime) |
| `Scenes/UI/` | Desktop start-up menu (cabinet and world choice before entering the room) |
| `mods/<id>/` | Cabinets and rooms, each in a repository of its own and ignored by this one. MaiDXR (id `washer`) and WACVR (id `ring`) come with `./tools/get-cabinets.ps1 -Source` |
| `Scenes/Worlds/` | Worlds (rooms) the player can stand in, their textures and models. PNGs and the cabinet mesh come from `tools/generate-room-assets.gd`: change the generator, not the output |
| `Scripts/` | Shared scripts: XR player/startup, haptics, keyboard emulation |
| `Scripts/Loading/` | Background loading (`LoadingQueue`), loading rings and the PC corner (`LoadingSign`, `LoadingOverlay`), several-frame warm-up and frame-budgeted disposal (`NodeWarmup`, `NodeDisposal`), room fade (`RoomFade`), and loaded scenes kept until exit (`KeptScenes`) |
| `Scripts/Worlds/` | World registry (`WorldRegistry`: id, name, scene, walk area), saved selection (`WorldSelection`, `world.selected`, `--world=<id>`) and `WorldLoader` (swaps worlds, "Room" settings page, brightness). Register new worlds here |
| `Scripts/UI/` | VR interaction shared by all menus: `UiPointer` (controller laser), `PokeSensor` (touch without double or accidental presses), `PanelHandle` (move bar), `LockButton` (play lock beside the closed menu), `VrTheme` (colours, sizes, control styles, icon codepoints: take them from here), `OnScreenKeyboard` (text fields of the panel open it), `Segmented`, `ToggleSwitch`, `ChoiceCard`, `Motion` (state transitions) |
| `Scripts/Cards/` | Player cards: `CardStore` (saved cards), `CardPage` (settings page), `CardRack` + `CardBody` (cards in the room), `CardReader` (node on a cabinet's reader field: writes the number, holds the key), `CardReaderSettings` (rows for a cabinet's page). `CardNumber` and `CardFile` are Godot-free |
| `Fonts/Saira/` | UI type face, SIL OFL 1.1, unmodified files (reserved font name) |
| `Images/Thumbnails/` | Cabinet and world pictures for the menus, rendered by `tools/render-thumbnails.gd`. Run it again after a cabinet or world changes its look |
| `Scripts/Settings/` | Settings store (`Config`), the 3D settings panel (`SettingsPanel3D`, `SettingsPanel`) and the shared pages. A page is a node implementing `ISettingsPage`. `GraphicsSettings` owns anti-aliasing, tone mapping, glow and SSAO of the loaded world's Environment; costs are in [docs/performance.md](docs/performance.md) |
| `Scripts/Spectator/` | Third-person cameras in the room: `CameraList` (poses, selection, saved text, Godot-free), `SpectatorRig` (grabbing, one preview per frame), `CameraBody` (model and preview screen). Settings and the view are in `SpectatorCamera` |
| `Scripts/Cabinets/` | Cabinet registry (`CabinetRegistry`: id, name, scene, width, spawn offset), saved selection (`CabinetSelection`, `cabinets.selected` in `user://settings.json`) and `CabinetLoader`, which also changes and moves cabinets at runtime and is the panel's "Cabinets" page. `CabinetLoading` loads and frees cabinets in the background. `SpotPlan` (Godot-free) decides which cabinet stands in which `CabinetSpot` of the room. `AnchorShare` shares movable places between the players of a room. `GameProgram` is the per-cabinet "which program" setting that drives capture and serial. `GameStart` starts it from the menu, `GameStartFile` (Godot-free) finds the batch file. `GamePause`, `PausePlan` and `GamePauses` stop, continue and show a game that is paused. `CabinetSettings.GameResolution` is the cabinet's game window size, and `GameWindow` (Godot-free) sets that size on the running game's window. `GameCircleFit` + `CircleDetector` keep the game's round play field in the cabinet's opening (`Opening` marker and radius in the cabinet scene); `ScoreBanner` shows what the game draws below it. Register new cabinets here |
| `tests/` | Stand-alone .NET test programs (`dotnet run --project tests/<Name>`), excluded from the Godot build |
| `tools/` | Maintenance scripts: GPU Capture and add-on installers, `build-release.ps1` (the folder players get), `generate-room-assets.gd` (world textures and decoration cabinet mesh, Godot headless), `render-thumbnails.gd` (menu pictures, needs a window: `--xr-mode off --script`) |
| `Scripts/Play/` | Players in one room: `PlayRoom` (LAN by broadcast, room over the internet over an `IRoute`: `InternetRooms` with `server/rooms` as the place to meet, which players can run themselves: `ServiceAddress`, `RoomAddress`, `RoomPassword`; settings page "Together"), avatars, voice (`VoiceChat` with the "Voice" page, `NoiseFilter`), game sound, pictures over the internet (`InternetPicture`, `PictureLine`), cabinets and screens of the others (`GameViews`), and shared movable places (`SharedPlaces`). `Scripts/Api/SharedGame.cs` shares a cabinet such as MaiDXR. See [docs/playing-together.md](docs/playing-together.md) |
| `Scripts/Avatars/` | VRM avatars. `AvatarFile` checks a file (Godot-free, files come from other PCs: nothing in them is believed), `AvatarStore` keeps them in `user://avatars`, `AvatarLoader` loads in the background, `AvatarModel` moves the body from head and hands, `AvatarShare` autoload sends files to other players, `AvatarPage` is the settings page |
| `addons/vrm/`, `addons/Godot-MToon-Shader/` | Vendored [godot-vrm](https://github.com/V-Sekai/godot-vrm) at commit `e15199f9`, unchanged. Its editor plugins stay off, `AvatarLoader` registers the formats at runtime |
| `native/stream/`, `addons/xrcade_stream/` | GDExtension for pictures and sound: PyroWave on the graphics card for the LAN, H.264 for the internet, and the sound of the game |
| `Scripts/InStore/` | In-store connect: `InStoreConnect` autoload links the games of all players in a room like machines in one store, `GameRelay` passes their traffic on (Godot-free), `GameFinder` loads the hook. It knows no game |
| `native/relay_hook/` | DLL that shows a game the machines of other players at addresses of their own. Same build layout as `native/serial_hook/`, tests in `tests/InStore.Tests` and `tests/InStore.Api` |
| `addons/xrcade_cross_connect/` | Installed add-on from the repository `mai-cross-connect`. Do not edit by hand: `tools/install-addon.ps1` |
| `Scripts/Serial/` | Serial transport used by every cabinet: `ISerialChannel`, `SerialEndpoint`, `SerialChannels`; `HookedSerialChannel` + `SerialHookService` serve game COM ports through the hook DLL |
| `Scripts/Sound/` | Game sound (`GameSounds`, `SoundPage`, `SoundSettings`): Off, Simple and Room. `GameVolume` changes Windows volumes and restores them; `SimpleGameSoundOutput`, `RoomGameSoundCore`, `RoomGameSoundOutput`, `SoundHookService`, `SoundBlock` and `RoomSound` play Room mode and fall back to Simple |
| `addons/gpu_capture/` | Vendored [GPU Capture](https://github.com/xiaopeng12138/godot-gpu-capture) addon (game screen capture). Do not edit by hand: update with `tools/install-gpu-capture.ps1`, version pinned in `tools/gpu-capture.version` |
| `addons/xr-simulator/`, `addons/material-design-icons/`, `addons/usd/` | Third-party addons |
| `native/` | Native (C/C++) code built into DLLs that ship in the project (`.gdignore`d, not compiled into the C# assembly) |
| `Scripts/GameState/` | What each game is doing: `GameStates` autoload and `GameStateSource` (API, keep the names stable), `GameStateWatcher` + `GameProfile` + `PhaseTracker` (file opens to phases), `LedHook` + `LedLayout` (LED frames of the game), `PhaseEffects` + `PhaseLook` (light and animation per phase), `WatchSpec` + `WatchHook` + `FunctionWatch` (calls of watched game functions, for GDScript), `GameLeds` (LED colours as a node). See [docs/game-state.md](docs/game-state.md). Profiles of real games stay on the PC, never in the repo |
| `native/state_hook/` | DLL that reports which files a game opens, copies the LED colours it sends (`leds`) and the arguments of watched functions (`watches`). It only watches and changes nothing in the game. Same build and test layout as `native/serial_hook/` |
| `native/serial_hook/` | Serial hook DLL injected into games (MinHook). `build.ps1` stages the release DLL into `bin/` (committed); `tests/run-tests.ps1` runs the end-to-end test |
| `native/sound_hook/` | DLL that copies a game's sound before Windows plays it and silences the original while Room mode plays it. `build.ps1` stages the release DLL into `bin/` (committed); `tests/run-tests.ps1` runs the end-to-end test |
| `native/game_guard/` | Guard program that continues a paused game if XRCade ends or crashes. `build.ps1` stages the release program into `bin/` (committed); `tests/run-tests.ps1` tests it |
| `Scripts/IoBoard/` | `GameIoBoard` (node for cabinets and GDScript), `IoBoardInput` (settings rows), `IoBoardLink` (finds the process that reads the board, Godot-free). See [docs/io-board.md](docs/io-board.md) |
| `Scripts/Packages/` | Check, install, update and mount `.xrcade` files (cabinets and rooms made by others), from files, GitHub and beside the program. `ScriptGuard` decides what a package may use, see [docs/package-sources.md](docs/package-sources.md) |
| `Scripts/Api/` | `XRCade` autoload and the nodes creators use (`CabinetSpot`, `GameScreen`, `PressArea`, `GameKeys`, `GameSerialPort`, `CabinetSettings`). Public API: keep names stable, see [docs/api.md](docs/api.md) |
| `addons/xrcade_kit/` | Templates and export of `.xrcade` files for creators, see [docs/creating-cabinets.md](docs/creating-cabinets.md) |
| `native/io_hook/` | DLL that adds buttons, coins and analog values to the reports of the USB I/O board, in the process that reads it, beside any other emulation. Same build and test layout as `native/serial_hook/` |
| `Scripts/GameCamera/` | `GameCamera` (the room as a camera of the game), `PlayerAvatar`, picture readback. Render layer 21 is only for these cameras, keep it out of other cull masks. Layer 22 is the player's own avatar without its head, only for the player's eyes. See [docs/game-camera.md](docs/game-camera.md) |
| `Scripts/Depth/` | Experimental depth for a cabinet screen: `DepthScreen` (overlay shader, one ray per eye), `LayerScreen` (layers of a flat game in an atlas), `GameDepth` (loads the depth hook, finds the glass or hands out the atlas, with a layer stack per half in a two-player picture), `RimFit` (glass from a depth picture), `ScreenMapping` (screen UVs to metres), `DepthLink` + `DepthBlock` (follows the game, shared memory). See [docs/depth.md](docs/depth.md) |
| `Scripts/Avatars/` | What a player looks like. VRM files: `AvatarStore`, `AvatarModel` (body from head, hands and body trackers), `AvatarShare` (sends them to others). Built-in figures: `AvatarStyles` (register new avatars here), `AvatarLook` (settings, and what `PlayRoom` sends with the name), `AvatarPage` (first tabs of the "Player" settings page) with live pictures. `AvatarBody` in `Scripts/GameCamera/` builds the model |
| `native/camera_hook/` | DLL that adds a virtual DirectShow camera inside the game process, nothing is installed. Same build and test layout as `native/serial_hook/` |
| `native/depth_hook/` | DLL that copies the game's Direct3D 11 depth buffer, or takes a flat game's picture apart into an atlas of layers, through GPU Capture's shared textures; the game's drawing is not changed. `layer_plan.h` orders the draws and is tested without Direct3D. Same build and test layout as `native/serial_hook/` |
| `Scripts/Touch/` | Touch for games with a touch monitor: `GameTouch` (fingers in 0..1 on the game window) and `TouchScreenArea` (hands on a cabinet screen). See [docs/touch-injection.md](docs/touch-injection.md) |
| `native/touch_hook/` | DLL that gives a game window touches as WM_TOUCH, WM_POINTER or mouse messages, also while it is covered. Same build and test layout as `native/serial_hook/` |
| `docs/` | Developer docs, including the [commit guide](docs/COMMITTING.md) |

## Rules

- **No real game names, anywhere.** No game, maker, arcade-loader or executable names in code, comments, file names, assets, logs, docs, tests, commit messages or branch names. Say "WACVR", "MaiDXR" or "the game". The owner's original cabinet textures are the exception: never repaint them, only add new layers or parts (not to WACVR, see the next rule). Executable names are user settings (`<cabinet>.game_program`), never defaults.
- **Never change the WACVR model with AI.** Its creator does not want it modified any further with generative AI of any kind. Do not edit, regenerate, replace or retouch `mods/ring/Models/`, `mods/ring/Source/` or `mods/ring/tools/generate-ring-cabinet.py`, do not run that script, do not feed these files to generative AI, and do not add AI-made parts or textures to the cabinet or change its shape or surface through the scene, materials or shaders. Scripts, touch, settings, tests and documents may change. If a task needs the model changed, stop that part and say so. Only the creator can lift this rule. In full: `mods/ring/AGENTS.md`.
- **Cabinet I/O goes through `Xrcade.Serial`.** Never `new SerialPort(...)` in cabinet code: take a `SerialEndpoint` export and call `SerialChannels.Create(endpoint)`. The default transport hooks the game process; `ComPort` is the legacy com0com path.
- **Solid surfaces are on physics layer 22**, as a `StaticBody3D` named `Solid` with `backface_collision` on; `Scripts/XR/SolidHand.cs` stops the hands there. Touch areas stay on their own layers.
- **Test with separate settings.** Set `APPDATA` to a scratch folder for test runs: with the real settings XRCade hooks the game that is running.
- **Never modify the game's folder.** Capture and I/O hook the running process from XRCade. The one exception, asked for by the owner: `CardFile.Write` changes the card number in the loader's card text file when the player holds a card to the reader. It refuses a file that holds anything else.
- **A cabinet must not crash the app** when its game or a port is missing: log a warning and keep running.
- **UI must work in VR**: touch and laser, targets of at least 60 px on the settings panel (4.5 cm). Text is typed on `OnScreenKeyboard`, never only on a PC keyboard; offer a choice or a default where you can. Use `VrTheme`; put laser targets on physics layer 21 (`UiPointer.PointableLayer`) and implement `IPointerTarget`.
- **Cabinet scripts are self-contained in their cabinet folder**, so cabinets can later be loaded at runtime as mods.
- Scenes and resources are Godot text files: prefer editing them in the editor; when editing by hand keep `uid`/`unique_id` values intact and re-open the scene in Godot to check it loads.
- Logs shown to users use human-readable local timestamps, not Unix seconds.

## Build and check

```powershell
./tools/test.ps1 -Godot <godot>                # everything that needs no window and no hook, same as in CI
dotnet build                                   # C# compile check
dotnet run --project tests/SpotPlan.Tests      # which cabinet stands in which spot
dotnet run --project tests/GameState.Tests    # game profiles and phases
dotnet run --project tests/Cards.Tests        # card numbers and the loader's card file
./native/state_hook/tests/run-tests.ps1        # rebuild state hook DLL + end-to-end test (no game needed)
dotnet run --project tests/Avatars.Tests       # checks of avatar files, sending in pieces
godot --headless --xr-mode off --path . --script res://mods/ring/tests/touch_test.gd   # touch protocol of WACVR, when it is in mods/ring
dotnet run --project tests/GameStart.Tests    # which file starts a game
dotnet run --project tests/GameWindow.Tests  # the game's main window and its size
dotnet run --project tests/CircleDetector.Tests   # play field detection
./native/serial_hook/tests/run-tests.ps1       # rebuild serial hook DLL + end-to-end test (no game needed)
./native/io_hook/tests/run-tests.ps1           # rebuild I/O board hook DLL + end-to-end test (no game needed)
./native/camera_hook/tests/run-tests.ps1       # rebuild camera hook DLL + end-to-end test (no game needed)
./native/depth_hook/tests/run-tests.ps1        # rebuild depth hook DLL + end-to-end test (no game needed)
./native/touch_hook/tests/run-tests.ps1        # rebuild touch hook DLL + end-to-end test (opens small windows; -System also moves the mouse)
& "C:\Godot\Godot_v4.8-stable_mono_win64_console.exe" --headless --path . --import   # re-import, prints script errors
```

The tests that run in Godot (`tests/*.Api`) and their command lines are in [docs/ai-agents.md](docs/ai-agents.md#tests).

## Git

Follow [docs/COMMITTING.md](docs/COMMITTING.md). In short: one logical change per commit, Conventional Commits subject (`feat(play): ...`) ≤ 72 chars, body says why, never commit `.godot/`, build output or secrets, and push only when asked. Version numbers: [docs/VERSIONING.md](docs/VERSIONING.md), the release workflow raises them.
