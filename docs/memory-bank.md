# Memory bank

What someone has to know about XRCade that the code does not say: how it fits together, why it was built this way, what is done, what is open, and which mistakes were already made. Read the part about your topic before you start. Update it when your work changes something here.

Last updated: 2026-12-30.

- [What XRCade is](#what-xrcade-is)
- [How it fits together](#how-it-fits-together)
- [Decisions](#decisions)
- [State of the project](#state-of-the-project)
- [Open](#open)
- [Traps](#traps)
- [History](#history)
- [How to keep this file useful](#how-to-keep-this-file-useful)

## What XRCade is

Arcade cabinets in VR. The real game runs as its own Windows program. XRCade shows its picture on a cabinet and passes on touch, buttons, coins, lamps and camera. There are two official cabinets: **WACVR** (id `ring`, a ring of touch cells around a round screen) and **MaiDXR** (id `washer`, two round screens with eight buttons each). Both are packages in repositories of their own. Other people can make cabinets and rooms and share them as one file.

What the owner wants, in order:

1. Cabinets that look and feel like the real machines, with the owner's own artwork uncovered and unchanged.
2. No extra software and no changes to the game's folder. Everything is hooked in the running game. The only file written there is the loader's card file, when the player holds a card to the reader.
3. A menu that works in VR without explanations.
4. Creators can do everything a built-in cabinet can, without a new version of XRCade.
5. High and even frame rate. No feature may cost performance without need.
6. A private fan project first, open source later. So no names, logos or code of the original games.

## How it fits together

```
Game program (Windows process)                         XRCade (Godot)
  picture  --- shared GPU texture ------------------->  GPU Capture add-on --> screen material
  COM ports <-- serial hook, named pipe ------------->  SerialEndpoint --> touch, LEDs, light boards
  I/O board <-- I/O hook, shared memory --------------  GameIoBoard (Test, Service, Coin, buttons)
  card file <-- number, then the card key -----------  CardReader (card held to the cabinet)
  window   <-- keys, touch hook ----------------------  GameKeys, Area3DToKeyPress, GameTouch
  camera   <-- camera hook ---------------------------  GameCamera (picture of the room)
  depth    <-- depth hook, GPU Capture texture ------>  DepthScreen (each eye its own ray), LayerScreen (layers of a flat game)
  files, LED calls, watched functions -- state hook ->  GameStates (phase), GameLeds, FunctionWatch
```

| Step | What happens |
|---|---|
| Start | `start.tscn` shows the start screen and adds `main.tscn` to the tree as the current scene. OpenXR starts once per process and `XRStartup` nodes of both scenes share it; the headset draws from the *current* `XROrigin3D`, so the room's takes over as soon as it is loaded. `main.tscn` has `WorldRoot` (`WorldLoader`) and `CabinetRoot` (`CabinetLoader`). `PackageStore` adds imported packages and those below `mods/` to `WorldRegistry` and `CabinetRegistry` |
| Room | `WorldLoader` puts the chosen room below `WorldRoot` and says so. `CabinetLoader` collects its `CabinetSpot` nodes |
| Cabinets | `SpotPlan` decides which cabinet stands in which spot. `CabinetLoader` loads what is new, moves what stays, frees the rest |
| Game | The player chooses a program for each cabinet once. `GameProgram` hands it to capture, serial ports and all other links |
| Phase | The state hook reports opened files. `PhaseTracker` turns them into a phase with the profile on this PC. `GameStates` tells rooms and cabinets |
| Effects | `PhaseEffects` fades light and glow. It follows the nearest cabinet, one cabinet or one spot |

Settings are in `user://settings.json`, for example `cabinets.selected` (chosen cabinets), `cabinets.spots.<room>.<spot>` (which cabinet stands there), `world.selected`, `<cabinet>.game_program`.

Repositories: this one, [maidxr-cabinet](https://github.com/xrcadeproject/maidxr-cabinet) (the cabinet `washer` in GDScript, cloned to `mods/washer`), and [GPU Capture](https://github.com/xiaopeng12138/godot-gpu-capture), a general Godot add-on for the picture of another program.

## Decisions

| Decision | Reason | Instead of |
|---|---|---|
| Hook the running game | Nothing in its folder changes, no setup for the player | Files next to the game, virtual COM ports, virtual devices |
| Custom resolution resizes the window of the running game, and not its files or start file | A game that asks for a bigger window than Windows allows gets the shape it asks for, and the game's folder stays as it is | Changing a setting file of the game |
| Picture stays in video memory | No copy through main memory, no delay | Reading back the picture |
| Own serial hook | The PC needs no COM port software. Works for any port number | com0com. Still possible with `ComPort` |
| A game reads a changed copy of its `.ini` file while XRCade serves the port, the file itself stays | Players keep their settings, and without XRCade the game runs as before | Telling the player to change the file, writing it |
| Hooks work next to an existing loader | Many games run with one. A button counts as pressed when either side holds it | Replacing the loader's functions |
| Hooks go to sleep and stay in the game | Taking one out crashed a game while another DLL still called it | Unloading |
| Phase from the files a game opens | Exact and early, works without reading the game's memory. Tested through whole songs | Looking at LEDs or the picture |
| Profiles of games stay on the PC | They contain the game's file names | Shipping them |
| A cabinet may bring the LED part of a profile (`GameLeds.LedDefinition`), a player's profile wins | It names only the LED driver and its function, no file of the game. Without it the ring stayed dark for every player without a profile. Decided by the owner on 2026-12-30 | A profile of each player's own |
| Compatibility renderer | Cheapest for a headset. All shaders are tuned for it | Forward+, Mobile |
| Reflections of WACVR from a picture of the room, taken when the room or place changes | A live reflection costs a second rendering of the room | Screen-space reflections, which this renderer does not have |
| Resolution in the headset through `Scaling3DScale` | The headset's own pictures keep their size while it runs, see [Traps](#traps) | Changing `RenderTargetSizeMultiplier` live |
| What a cabinet looks like is set on its own page | Each cabinet can look different, Graphics holds only what is true for the whole picture | One setting on the Graphics page |
| Packages without C# and DLLs, scripts only in GDScript | A finished XRCade cannot load new C#. DLLs would be worse to check | Full plugins |
| Scripts of packages are checked against a list before anything is loaded, and the player is told what a package can do | Godot has no sandbox for scripts. A list of allowed names fails closed, a list of forbidden ones does not | Only a warning, an "install anyway" |
| A package takes updates only from the repository it was installed from, and goes back when an update does not load | A stranger cannot take over an installed id, and a bad release does not leave the player without a cabinet | Any source, or the catalog as the source of updates |
| Previews are pre-releases, and a fixed pre-release `preview` names the newest one | XRCade finds it without an account and without the GitHub API and its limits. The files of a version never change | The GitHub API, one preview that is overwritten |
| XRCade tells about a new version of itself and opens its page | A program that replaces itself needs a second program, which security software stops | An updater |
| Cabinets come beside the program as packages | They are updated without a new XRCade, and nobody needs the internet for the first start | Loading them at the first start |
| Rooms place spots, players fill them | The creator knows where a cabinet looks good, the player knows what they want to play | Fixed row, or free placing by the player |
| A cabinet stands in the room once | Each has one game, one capture and one set of ports | Copies |
| A room change moves cabinets and does not load them again | Running games keep their connection | Loading everything again |
| Background loading keeps the old room, cabinet and settings page until the new one is ready | The player does not see an empty room or page while a change runs; a newer choice replaces the old job | Loading on the main thread before the swap |
| Loaded rooms and cabinets stay in memory until XRCade closes (`KeptScenes`) | Loading a scene again before .NET garbage collection freed its script resources ended the program (`gchandle.is_released()`), and keeping it avoids breaking a running game | Freeing and reloading the same scene during the session |
| The chosen spot is saved per room | A spot id only means something in its room | One list for all rooms |
| In a shared room the player who opened it keeps one layout for everyone | Each player's cabinets get their own claims; moving a place moves the copies for everyone. Guest changes are not saved, and a guest returns to their own saved layout when the room ends | Each player arranging the same room differently |
| The upper screens of MaiDXR lie on the plane of the round ones, 46 mm behind the front, behind a clear plate | The real cabinet has one monitor for both. The window is the whole printed frame, so an eye at 1.6 m still sees the picture down to its last few lines | A panel right behind the front, which showed everything but looked printed on. A smaller window hid the edges |
| Each cabinet knows where the game's play field sits in a 9:16 picture (`KnownCircle`, `KnownAspect` on `GameCircleFit`), so the picture is in place from the first frame and after each size change | No visible jump, and the detection is only a precaution for a game with another layout | Detecting the play field again after every start and size change |
| The menu starts a game through its batch file, minimized, and stops the game's program; only the player can do it | The batch file has the loader and its options, the game alone would not run. A package that could start programs could do anything, so `start_file` and `game_path` are reserved names and there is no method for it in the API | Starting and ending the game's program, a method in `XRCade` |
| Stopping from the menu ends only the game's program, not the batch file that started it | The batch file can close its helpers once the game's window is gone. Ending the whole tree would not let it | Ending the batch file's process tree |
| Cabinet lights follow the game's phase, not the game's process | They also follow a game on another PC in a shared game, and a phase that a test sets with `--game-phase` | Asking the cabinet whether its game program runs |
| Simple sound changes only the game's Windows volume; Room sound takes the game's sound before Windows adds its delay and plays it through XRCade's own engine | Simple keeps other programs untouched and restores the game's own volume. Room gives the cabinet room effects, speaker width and sound delay; a game that Room cannot take over stays in Simple and changes back when it can | Using one capture path for every mode |
| Automatic pause is off by default and marked experimental | After the player is out of hearing for `Pause after` seconds, the whole game program stops and continues when they return. A guard continues it if XRCade closes or crashes; other players, links, shared sound and the spectator camera keep it running. Songs are not special, so a song can skip | Leaving every game running for the whole session |
| The cabinet page is ordered by use, with folds for the rest | The game's state and its buttons come first, the program and rarely needed rows sit behind groups that open, so Play and Look are near the top | One tab per topic with every row open |
| Operator buttons (Test, Service, Coin) are on the Play tab of a cabinet's page | The real cabinets do not have them on the outside | Buttons on the cabinet |
| The card number is written to the loader's card file, and the card key is held | The loader reads the file again while its key is down, so nothing has to be hooked. The owner asked for this one exception to "nothing in the game's folder changes" | Emulating a card reader |
| A card lying on the reader is shown for one second every three, for a minute, and not once somebody is logged in | No phase says that the game waits for a card. The key goes to all of Windows, so it must not be held or repeated for long | Holding the key while the card lies there |
| A cabinet answers its game's setup through `Responder`, not `data_received` | The signal comes with the next frame. While XRCade loads that is seconds, and the game gives up: WACVR had no touch | Answering in `_process` |
| A hand ball that lags far behind jumps only to where it gets from the player's head without passing a surface, and its centre never crosses one | The shapes are hollow and the casts not exact: a ball that got in stayed in | Jumping to the hand after 20 cm |
| The ball stays where the hand's push meets the surface, and only the hand's own movement turns the push | On a slope the nearest point is beside the button, so holds were lost. Turned by where the ball goes, it carried itself away | Sliding to the point nearest to the hand |
| The card file is only overwritten when it is empty or holds a card number, and the old number becomes a card | A wrong path must not destroy a file, and the player's old card must not get lost | Writing blindly |
| Avatars are VRM, read at runtime by the vendored godot-vrm | Players already have such files, and one file holds body, face and licence. The add-on is unchanged so that it can be updated: `AvatarFile.ForEngine` fills in what it expects | An own format, converting before use |
| XRCade is GPL-3.0 | The WACVR model comes from a GPL-3.0 project of the owner | Apache-2.0 |
| `CREDITS.md` of each cabinet names the original project, its people and the parts used, and goes into the package | The originals have other contributors, and the MIT License of MaiDXR has to come with its files | Only a link in the README |
| AI does not change the WACVR model, its textures, its source or its generator script | The creator of the model does not want it modified any further with generative AI. Only the creator can lift this | Allowing new parts and layers, as for MaiDXR |
| Everybody can run the room service: `server/rooms` stands alone, the core knows neither Cloudflare nor Node.js, and a copied code names the service | Nobody should depend on one person's website, and friends should not have to change a setting | One fixed address |
| On Cloudflare the rooms are in one Durable Object | It is made by the deploy itself and is free. A D1 database would need its id in the settings file | D1, KV |
| Rooms over the internet use WebRTC data channels and an own small service that only introduces | The game cannot be on Steam. No account, no port to open, nothing to pay for traffic | Steam, a relay for everything |
| The official list is a file in this repository | A pull request is the check, and the files stay with their makers | An own server |
| A tracker's place on the body is measured once, against the avatar standing upright | Straps sit differently every time | Fixed offsets |
| Avatars are files named by their SHA-256 | The same avatar is sent and kept once, and a wrong file is noticed | Names or links to a website |
| The body is worked out from head and hands in `AvatarModel` | Godot's IK nodes solve one chain each and know nothing of a player's floor, height or steps | `SkeletonIK3D`, `SkeletonModifier3D` chains |
| MaiDXR and WACVR are packages in GDScript, each in a repository of its own | They are updated without a new XRCade, and show other creators that a package can do everything. What GDScript is too slow for became API 4 | Built in, in C# |
| Ids `ring` and `washer`, names WACVR and MaiDXR | The ids are in saved settings and in packages. Only the names are shown | Renaming the ids |
| Depth is drawn from each eye's ray into the one game picture | Both eyes and a moving head see their own perspective, and the game is not drawn a second time, which would cost it frame rate | Rendering the game once per eye |
| "Estimated" depth needs nothing from the game | A round tunnel whose walls meet at 82 % of the way to infinity already reads as depth, and WACVR uses it while a song plays | A depth buffer for every game |
| WACVR's song uses the estimated tunnel, not the game's depth | Notes, slides and holds lie on the wall of a round cone, `w = 0.82 * (1 - radius)`. Measured at radius 0.25, 0.55 and 0.85: the game's depth 0.61, 0.39, 0.12, the cone 0.62, 0.37, 0.12. The depth buffer lacks see-through hold bodies, the ring and the lanes, so they tore off and left holes; the cone has none of that and needs no hook during a song | One ray into a depth picture with holes |
| The game's depth comes through GPU Capture's shared textures, 24 bits in RGB | The same path as the picture, and the game's own drawing is not changed | Its own capture channel, or changing the game's shaders |
| Without usable depth the screen stays flat | The picture is still right, only flat, and the game keeps running | Hiding the screen or guessing depth |
| MaiDXR is taken apart by runs of draws, not by depth | It is a flat game with no depth buffer. The cabinet's rules give each draw a fixed layer from its own facts; consecutive draws of the same layer are one run, and the difference before and after the run is that layer's picture | Reading depth that does not exist |
| Every layer is a tile of its own picture, at `TotalDepth * depth[k]` behind the glass, with the rule layers at 1, 0.15, 0.10, 0.05 and 0 of `TotalDepth` | What a note hides is still real in the layer below, so nothing has to be guessed and thin notes do not smear when seen from the side. The ring lies 9 cm behind the glass in MaiDXR, so a 30 cm spread hid it behind the cabinet rim from the side | One ray into one picture, which fills hidden parts with the nearest visible place |
| Two players in one MaiDXR window get a layer stack per half | One stack let a part of the right play field take the layer the left one had reached, so it looked enlarged and too close. Each half now has its own order and split, and the picture stays flat until a new split is known | One depth order for the whole window |
| A new split is used only after the background has been stable for 0.5 s, and layers are cleared on sleep or resize | The draw list changes every frame; a split at once would flicker and leave stale tiles | A new atlas every frame |
| Fixed rules decide the layer while a start was seen in the last 500 ms; otherwise the learned split does | MaiDXR's menus and its song need different plans, and a fixed layer must not jump when the draw order changes. Rule layers may go back down within a frame; the later difference is composited over that lower tile | Ranking every draw again on each frame |

## State of the project

"Real game" means tested with the game running, in desktop mode. The owner played in a headset in December 2026 and found few problems. What came after that (avatars, body trackers, rooms over the internet) was not in a headset yet.

| Part | State |
|---|---|
| Capture, touch, LEDs of WACVR | Real game, whole songs |
| Capture, touch, buttons, lamps of MaiDXR, one and two players | Real game, whole songs |
| Game phases, room effects, statistics banner | Real game |
| Depth for a cabinet screen | WACVR: real game, title, song select, result and a song. The song shows the estimated tunnel, the menus the layers. MaiDXR: the layers in a song and on the song list. Not in a headset. Two players: hook test programs only, not in the real game or a headset |
| I/O board next to a loader | Real game. WACVR with free play off: every Coin from the Play tab raised the credit counter by one, Service gave a credit, Test opened the test menu. MaiDXR with free play off: five coins gave one credit, as its settings ask, Service gave a credit, Test opened the test menu and Service moved its cursor |
| Serial port speed (experimental) | WACVR: starts with it on, touch works on both ports, no serial errors. It makes nothing faster. From touch to picture, 60 touches each: off 41 to 42 ms, 921600 41 ms, 115200 45 ms, 9600 81 ms. MaiDXR: the same, median of 60 touches: off 43 to 45 ms, 921600 43 to 47 ms, 9600 69 ms |
| Virtual camera, photo taken and saved | Real game (MaiDXR) |
| Touch for touch monitors, function watch | Test programs only |
| Import, update and removal of packages | Automatic test in the project and in the release build (`EXE=`) |
| Install and update from GitHub, going back, bundled cabinets, start without any cabinet | Automatic test with a program on this PC in place of GitHub, in the project. Not yet with a real release |
| Cabinet spots | Automatic test and pictures. Not with a running game |
| Graphics page, effects | Desktop |
| Frame time | About 355 fps at headset size with both cabinets and glow on an RTX 4070, see [performance.md](performance.md) |
| On-screen keyboard | Automatic test and pictures |
| Background loading | Automatic test (`loading_test`) and stall probe. Longest loading frames 20 to 80 ms, start 221 ms; the 20 ms goal is missed. Not in a headset |
| Game sound Simple and Room | Automatic tests, including the sound hook and room engine against a test sound program. Not tried with a real game |
| Automatic pause | Automatic tests (`PausePlan.Tests`, `GamePause.Tests`, `Pause.Api`). Off by default and experimental; not tried with a real game or in a headset |
| Shared places in a room | Automatic test with two XRCades on one PC and the local room service. Not between two PCs, in a real game or in a headset |
| Player cards, also lying on the reader | Automatic test with a test game that reads the file while the key is down. Not with a real game, not in a headset |
| Playing together | See [below](#playing-together-where-it-stands-2026-12-30) |
| VRM avatars | Loading takes 12 to 200 ms in the background, the longest frame meanwhile was 20 ms. The own avatar costs about 0.25 ms per frame (desktop 1600 x 1200, RTX 4070, a detailed avatar). Automatic test and pictures with seven real VRM 0.x files and generated ones of 0.x and 1.0. Sending between two XRCades on one PC, also through a room service. Not in a headset, not with a real file of VRM 1.0, not between two PCs |
| Exported build | Starts, loads both cabinets, finds a room in the online list and joins it: two copies on one PC |
| Browser for avatars, cabinets and rooms | Automatic test with a list on the PC. The official list is read from the main branch of the repository |

## Open

**Still to test**

- Note reading, sticky hands, touch areas and note haptics: not tried in a headset.
- Depth for a cabinet screen: WACVR's estimated tunnel and layers were seen in the real game, not in a headset.
- MaiDXR's layers: seen in the real game with one player, in a song and on the song list. Two players, harder charts and a headset are open.
- Automatic pause, Room sound and MaiDXR layers with two players: automatic tests only, not tried with a real game or in a headset.
- The new way to change the resolution, in a real headset. `tests/Xr.Api` only uses a stand-in.
- Everything in a headset: reach, sizes, menu, glow, foveated rendering, turned cabinets, comfort when a room change moves the player.

**Known gaps**

- Avatars: body trackers were only tried with made-up ones. Arms get at most 30 % longer to reach a controller, so very short ones do not arrive. An avatar without a picture of its own shows a symbol in the menu.
- Automatic pause is experimental and off by default. It does not work properly during a song: the song can skip.
- Loading rooms, cabinets and avatars runs in the background, but the longest loading frames are 20 to 80 ms and start is 221 ms. The 20 ms goal is missed.
- **Plain floor** has no spots on purpose. It shows the row.
- MaiDXR, 95 % of the model lines against the drawings: back sheets, side lamps, camera, speaker panel and arm in plan within 3 mm; arm ends, casters, foot recess and mains recess within 5 mm; speaker openings 5.5 mm, levelling feet 6.3 mm. The mat outline is within 1 mm. The back is measured on the picture of the rear, not on dimensions. Not copied: the outline of the name plate (it is the MaiDXR logo, as wide as the real one), the type labels on the back. WACVR: wheel holders within 4 mm.
- Of 32-bit games only the picture works. The serial, I/O, touch, camera and state hooks are 64-bit only.
- Direct3D 9 games in exclusive fullscreen are not tried. Plain Direct3D 9 (not 9Ex) goes through main memory: one frame later, and about 57 pictures per second at 1440p without a limit.
- Cabinets from packages have no card reader: there is no node for it in the public API yet.
- The on-screen keyboard has Latin letters only.
- Depth from the game needs a 64-bit Direct3D 11 game; a 32-bit one and a game without a usable depth buffer stay flat.
- The depth buffer has no see-through hold bodies, ring or lanes, so WACVR uses the estimated tunnel while a song plays.
- Other players in the room see the flat picture.

## Traps

Each of these cost time once.

**Games and hooks**

- **A folder beside the game may be another game.** Two games in sibling folders look like one game with its service. The I/O board search takes a program from beside the game only after 10 seconds, and only when no other game runs in its folder or came from its start.
- **Start order.** Many games open ports and look for cameras and boards only at the start. XRCade first, then the game.
- **A loader may emulate the same device.** It answers the game's import of `CreateFile`, so Windows never sees the open. The serial hook therefore also hooks the function the import points to (`redirects.cpp`), and a port that XRCade serves goes to XRCade first.
- **MinHook inside a DLL load notification hangs the game.** It stops all threads while the loader works. The state hook patches after `LoadLibraryExW` has returned.
- **MaiDXR has its own setting for a stand-in touch panel, `DummyTouchPanel`.** With 1 a held touch flickers: the game counted it in 21 to 49 % of its frames. With 0 in all of them, also at the 20 ms pace of XRCade's reports. The port asks for 0 with `RequiredGameSettings`, and so do the light ports with `DummyLED`.
- **Decimal comma.** With German number formats in Windows, one game misread its songs and froze. XRCade shows such a game English formats (`English number format`), Windows stays as it is.
- **Games ignore keys in the background.** Keys go to the game's window, and the game has to believe that it is active.
- **LED boards are asked questions at the start.** A board that only listens fails the game's check, and the lamps stay dark.
- **Shared functions.** A function that sends LED colours may send other commands too. Use `when` in the profile.
- **Restart of the game.** Windows can give the new process the old id. Compare the start time as well.
- **Administrator.** A game that runs as administrator can only be hooked by an XRCade that does too.
- **Delete `native/<hook>/build` before building a DLL to commit.** Run `native/<hook>/tests/run-tests.ps1` again to build the release DLL.
- **The depth buffer is not the window.** It starts at the window's top left corner and is shorter than the window; map the window into it instead of assuming it fills the window.
- **The backdrop covers the rim of the depth picture.** The rim pixel is not the glass: `RimFit` fits a straight line through the notes and reads that line at the rim.
- **The depth shader needs `EYE_OFFSET`.** `INV_VIEW_MATRIX` belongs to the middle between both eyes, so without it both get the same picture.
- **The 3D view and the HUD use different depth buffers.** A game can clear its 3D view every frame and never clear the buffer of its flat HUD. The hook prefers a buffer the game clears, so the HUD's buffer is not taken for the game's depth.
- **MaiDXR's upper screen comes first and shares shaders with the play field.** A draw signature does not say which screen it belongs to; `LayerArea`, the lower square of the window, is what keeps the upper picture out.
- **A layer may go back down within a frame.** With rules the later run is composited over the lower tile, so that tile must keep its earlier picture; clearing a tile per run, or merging runs by layer alone, loses it.
- **One signature can stand for several parts.** Without rules a later draw of a shared signature is raised to the highest layer used so far in the frame, or an earlier panel hides it; the signature keeps its own layer.
- **Rules are only active while a start was seen in the last 500 ms.** A game that hides its start draw, for example in a menu, falls back to the learned split; do not test the rules there.
- **A depth picture and an atlas can have the same size.** `GameDepth` checks `sent_kind` as well as width and height, so mode 2 never shows an atlas and mode 3 never shows a depth picture.
- **Compatibility shades in display colours.** A shader that decodes sRGB itself comes out too dark there; ask `OUTPUT_IS_SRGB`. Pure colours in a test do not show it.
- **A note's soft edge has the depth of what is behind it.** The hook takes the nearest of a pixel and its neighbours; without that a ghost outline of thin notes stays behind when seen from the side.
- **The game's depth lacks the see-through hold bodies, the ring and the lanes.** A ray stops at the background where they should be, so they tore off and left holes from the side. WACVR plays songs in the estimated cone.
- **The depth shader's hit tolerance follows the step size.** `CROSSING_STEPS * max_w / steps` keeps a long step from jumping past a thin note; a fixed tolerance makes notes smear when seen from the side.
- **Windows caps a window with a frame near the desktop size.** WACVR at 2160 × 3840 became 2160 × 1940, so the picture had another shape. `SetWindowPos` with `SWP_NOSENDCHANGING` skips the limit; `GameWindow.Fit` uses it.
- **WACVR does not draw smaller than about 480 pixels wide.** Below that the window only shows the top left part of the picture, at 108 × 192 it is black. Its slider starts at 45% (`MinResolutionScale`).

**Godot**

- **A new `[GlobalClass]` or `class_name` is unknown until `--import` ran.** `dotnet build` first, then the import.
- **Commit the `.uid` and `.import` files** that Godot makes for new files.
- **GDScript tests that hit a script error keep running.** Give every test a time limit.
- **`--headless` renders nothing.** Pictures and frame times need a window.
- **The scene is saved with `uid` and `unique_id`.** Keep them when you edit a `.tscn` by hand.
- **Materials are shared.** Changing one changes every object that uses it. Give each cabinet or spot its own copy.
- **The first run after a shader change stutters.** Measure the second one.
- **An avatar file may leave out what the VRM add-on reads without asking.** Its script then stops half way: no face, wrong materials, but no failed load. Read the log, not only the result.
- **Errors from `material-design-icons`** at every import are old and harmless.
- **`RenderTargetSizeMultiplier` belongs before the start of OpenXR.** `XRStartup` sets it once from the saved resolution. Changed live, the view in the headset was stretched and out of place. `GraphicsSettings` uses `Scaling3DScale` for changes while XRCade runs.
- **`Motion.Smooth` keeps the look a button had at first.** A later change of `ThemeTypeVariation` only changes its text. Use two buttons.

**Tests**

- **`NoDefaultCurrentDirectoryInExePath`**, set in the shell of some AI tools, keeps batch files from finding programs beside them. The game then does not start. Unset it.
- **The real settings hook the running game.** Always set `APPDATA` to an empty folder.
- **The name of a card and of its entry in the navigation are the same.** A test that looks for a button by name finds the navigation first. Filter by size.
- **`taskkill` from Git Bash can fail without a message.** Check that the program is gone.
- **A test program may need its DLL beside it.** `io_test_app.exe` ends at once without it, and the I/O board test then reports that nothing connects.
- **A release build ignores `--script`.** Start a test in it through an `override.cfg` with an autoload beside the `.exe`, and delete that file afterwards.
- **Averages hide stalls.** XRCade ran at high frame rates and still froze twice a second. List the longest frames.
- **Loaded rooms and cabinets stay in memory for the session.** Loading one again before .NET garbage collection ran crashed with `gchandle.is_released()`. `KeptScenes` keeps them until exit, and `tests/Loading.Api/loading_test.gd` guards the loading path. Do not free them early.
- **`sticky_test` can crash at exit after passing under heavy load.** .NET finalizers run during shutdown; not fixed.

- **A second XRCade in the network joins the test.** Two pairs at a time spoil each other's result. Check that UDP port 47630 is free.
- **Two programs that test each other must wait for each other**, not for a time. One that is done leaves the room.

**Looks**

- **Artwork is flipped or cut easily.** Compare every new model side by side with the original.
- **Glow over a whole surface looks cheap.** Real lamps are bright at one edge and fall off.
- **A part hidden in one view of a drawing is not missing.** The clamp of the side lamp covers most of MaiDXR's camera in the side view, so it was built as a thin plate. Check the exploded views of the manual and a photo.
- **A hit area must not hang below the cap it moves.** The cap would take the area away from the hand and flutter. In MaiDXR the areas stand still, `button_motion.gd` moves only the caps. `tools/build-model.py` makes the areas from the shape of the caps, so change both there. A hand has to be able to go deeper (`BUTTON_TRAVEL`) than the depth where the button reacts (`RING_TRIGGER`, `ARROW_TRIGGER`).
- **Parts that do not exist on the real machine were always rejected.** Work from the manual and from photos.
- **White neon only gets grey when it is dimmed.** Dim its glow, not the tube.

## History

| When | What |
|---|---|
| 2026-12-12 | Godot 4.8, native OpenXR in place of XR Tools |
| 2026-12-13 | Game picture through shared textures, moved to its own add-on. Second cabinet. Serial hook. Settings panel |
| 2026-12-23 | Arcade room and more rooms, laser pointer, menu for VR. Neutral names. Game phases, circle fit, statistics banner, solid cabinets |
| 2026-12-24 | Both cabinets rebuilt from drawings, lights from the game. I/O board, touch, camera and function hooks. Packages and creator kit. Graphics page, no more stalls. Cabinet spots, this documentation |
| 2026-12-25 | Player cards with card readers on both cabinets, on-screen keyboard |
| 2026-12-25 | VRM avatars: import, change during a game, sent to other players |
| 2026-12-27 | Settings menu: cabinets first, Play / Look / Touch / Setup, groups that open, Start and Stop game, lights that follow the game |
| 2026-12-30 | Background loading and loading signs; shared places; Sound page Simple and Room; automatic pause; two-player layers for MaiDXR |

`git log` has the details. The commit bodies say why.

## How to keep this file useful

- Change the entry that is no longer true. Do not add a second one below it.
- A decision needs its reason and what it replaced. A trap needs what happens and what to do.
- State facts that were tested, and how. Write "not tested" when nobody did.
- What the code or `git log` shows clearly does not belong here.
- No names of real games, no passwords, no paths of a private PC.
- Change the date at the top.

## Playing together: where it stands (2026-12-30)

| Part | State |
|---|---|
| Room, avatars, voice in the local network | Automatic test, two XRCades on one PC |
| Room password | Automatic test: missing, wrong, right, changed; two XRCades on one PC |
| Microphone: device, noise suppression, button, icon in view | Hiss 18 dB lower in a test. Menu tested. Not with a real microphone or headset |
| Settings on the PC screen (F8) | Automatic test in the main window, the spectator's view and a window of its own. Not with a headset |
| MaiDXR shared by one PC (PyroWave) | Real game on one PC. Not with two PCs |
| Rooms over the internet: code, invitation, list | Automatic test, two XRCades on one PC with the service on the same PC. The list and the code also with the real service. Not between two PCs |
| Cabinets and screens of players with their own game | Automatic test, two XRCades on one PC. Not between two PCs |
| Shared places of cabinets in a room | Automatic test, two XRCades on one PC with the local room service. Guest places are not saved; not between two PCs, in a real game or in a headset |
| H.264 picture and Opus sound for the internet | Same test |
| In-store connect (`Scripts/InStore`) | WACVR: two, three and four copies on one PC, each with its own XRCade, from the matching room through a song to the result. Versus with two and three, co-op with two and four, and three of the machines took a turn as host. Not over the internet, and not with a game that is logged in to a server: the test copies were offline with only the lock on the mode removed. MaiDXR: two copies on one PC, one guest on each, two songs together to the result, each machine recruited once, with mai cross connect off. With two guests on each, four in all, one song to the result, and both machines showed the same four scores. A test driver pressed the buttons and set the machine group and the standard machine. Not with two PCs, or players who are logged in |
| mai cross connect (`mai-cross-connect`) | Common state and transport tested. The mod loads in the game's script runtime. Not played |

**Decisions**

- **The password is proved to the host, not to the room service.** The guest signs its connection offer with a key from password and code. The service needs no change for it and learns nothing. A stolen offer can still be tried against passwords offline, so a six-digit one only protects while the room is open.
- **The room service limits itself.** Whoever runs it must not pay for strangers. It counts in memory, writes groups of 20, and tells hosts how often to ask. Refused requests still count at Cloudflare, only a rule in front of the Worker avoids that.
- **Two ways for MaiDXR.** One shared game is right for a LAN. Over the internet a touch would arrive too late, so both PCs run the game and exchange judgements.
- **Two different things.** In-store connect links different cabinets of any game and is part of XRCade. Mai cross connect splits one MaiDXR cabinet over two PCs and has its own repository.
- **One link per cabinet.** Both would otherwise go into the same MaiDXR game. An add-on claims its cabinet (`InStoreConnect.Claim`), and mai cross connect is off by default. Other cabinets in the room stay linked.
- **What the relay adds.** Measured with a small program between two XRCades on one PC at 100 frames per second: 33 ms there and back on average, 40 ms at most, nothing lost of 1000 messages. A log of the times shows that almost all of it is waiting for the next frame of each XRCade. Other frame rates were not measured. In the WACVR test all 12,920 messages of the host arrived. In the MaiDXR test no UDP message was lost during the songs. Its scores go over TCP.
- **In-store connect knows no game.** It passes on ports it finds open. A list of ports or keys of real games would not belong into an open repository.
- **Loopback addresses for other machines.** Two instances on one PC must be possible for tests, hence `127.<128 + own>.x.y`.
- **Together from the login to the end, or not at all.** The game is not made for a second player who comes or goes within a visit. Card, map, tickets and saving stay with each player's own game; there the other one is a guest.
- **A pilot presses the other half's buttons.** It compares states. Sending button presses would drift apart after one lost message or a different song list.

**Traps**

- **The starter of a game answers for Windows.** It points the game's imports at its own address functions, sometimes after the relay hook came in. The hook therefore looks at these imports again and again, not once per module.
- **A game may have no port open to others and still wait for answers.** WACVR closes its search port when it joins a room and talks from a port that Windows chose. The relay delivers to every port the game has sent from.
- **A host may join its own session at 127.0.0.1.** With two games on one PC the relay moves the ports of each game to an address of its own, so the hook sends that traffic there too. With one game on a PC nothing is moved.
- The capture's texture is a stand-in: send `get_frame_rid()`.
- Without a phase profile the plan for songs never starts.
- Test pictures stall the sound. Do not count gaps while taking them.
- Tests must name a game program that does not exist (`game_program`), or they attach to a game that runs.
- Injecting into a process in its first milliseconds fails with `NotReady`: try again.

**Needed for a release:** two PCs in different networks, a headset with two players.
