# Working on XRCade: guide for AI agents

How to change XRCade without breaking it. It is written for AI coding agents and is just as valid for people. The rules themselves are in [CLAUDE.md](../CLAUDE.md), the background is in [memory-bank.md](memory-bank.md).

## Before you change anything

1. Read [CLAUDE.md](../CLAUDE.md) and the entry for your topic in [memory-bank.md](memory-bank.md).
2. Run `git status` and `git log --oneline -10`. Changes you did not make belong to someone else: leave them alone.
3. Work on your own branch, best in your own worktree: `git worktree add -b fix/<topic> ../xrcade-<topic> <base branch>`.
4. In a new worktree, import once: `godot --headless --path . --import`. Then run `dotnet build`.
5. Read the code you want to change. Do not trust a document over the code. If they differ, fix the document in the same pull request.

`godot` in this guide stands for the Godot 4.8 .NET console program. Its path on the main PC is in [CLAUDE.md](../CLAUDE.md#stack).

## Rules that are broken most easily

| Rule | Why |
|---|---|
| No names of real games, makers, loaders or their programs. Not in code, logs, tests, commit messages or branch names either | The project becomes open source |
| Never write into a game's folder | XRCade hooks the running program. The player's game stays as it is. Only exception: `Scripts/Cards/CardFile.cs` writes the card number when the player holds a card to the reader |
| Never copy code from a game | Describe a protocol in your own words and write your own code |
| Never change the WACVR model: `Models/`, `Source/` and `tools/generate-ring-cabinet.py` in `mods/ring/`, also not through new parts, materials or shaders | Its creator does not want it modified with generative AI of any kind. Only the creator can lift this. In full: `mods/ring/AGENTS.md` |
| Never paint over the cabinets' original textures | They are the owner's work. Add new parts or layers, but not to WACVR |
| Run tests with their own `APPDATA` | With the real settings, XRCade hooks a game that happens to run, and changes the player's settings |
| A missing game, port or DLL is normal | Write one warning and go on |
| Keep names in the public API | Cabinets and rooms of other people depend on them |
| Do not switch off or go around security software | If it blocks something, stop and say so |
| Push, publish or merge only when asked | |

## Add a feature

1. **Find the right place.** The table below shows it.
2. **Look for something similar** and follow its form: names, settings, logging, tests.
3. **Keep logic without Godot types** in a class of its own when you can (`SpotPlan`, `CircleDetector`, `PhaseTracker`). It can be tested in a second.
4. **Add a setting** only when players want different things. Choose a good default first.
5. **Test it**, see [Tests](#tests). Add a test that fails without your change.
6. **Look at it.** Render a picture of everything visible and look at the picture. For VR, check reach and size too: a target on the panel has at least 60 px.
7. **Document it** in the same pull request, see [Documents](#documents).

| Task | Where | Also needed |
|---|---|---|
| New built-in cabinet | `Scenes/<Name>/`, `CabinetRegistry.BuiltIn` | `GameStateSource` below the root, settings page, `Solid` body, thumbnail with `tools/render-thumbnails.gd` |
| New built-in room | `Scenes/Worlds/`, `WorldRegistry.BuiltIn` | `CabinetSpot` nodes, floor collision, thumbnail |
| Change where cabinets stand | `SpotPlan` (which), `CabinetLoader` (moving, menu), `CabinetSpot` (API) | `tests/SpotPlan.Tests`, `tests/Spots.Api` |
| New node for creators | `Scripts/Api/` or its own folder, `[GlobalClass]` | See [Change the public API](#change-the-public-api) |
| New setting | A page that implements `ISettingsPage`. Look at `GraphicsSettings` | README, section Settings |
| New effect for game phases | `PhaseEffects`, `PhaseLook` | `tests/GameState.Api/effects_test.gd` |
| New kind of game input or output | A hook in `native/<name>_hook/` and a node in `Scripts/` | See [Change a hook DLL](#change-a-hook-dll) |
| New class or method in `Scripts/Api` | Every package can use it. Read [For developers](package-sources.md#for-developers), and `GuardPolicy` | `tests/Packages.Tests` |
| New field in a package | `PackageManifest`, `docs/package-manifest.schema.json` | `tests/Packages.Tests`, both guides |
| Capture of the game's picture | Another repository: GPU Capture | Release it there, then `tools/install-gpu-capture.ps1 -Version <v>` |

### Change the public API

Everything in [api.md](api.md) and the GDScript parts of [game-state.md](game-state.md) is public.

- Add, never rename or remove. A new parameter has to be a new method or a new property with a default.
- Raise `CurrentVersion` in `Scripts/Api/XRCadeApi.cs` once per release that adds something, and add a feature name to its list.
- Signals are written `like_this`, methods and properties `LikeThis`.
- Everything has to work from GDScript and, when it makes sense, from the inspector alone. Test it from GDScript.
- Update the version table in [api.md](api.md) and the checks of `ApiVersion` in `tests/`.
- Enum values are saved as numbers in scenes. Add new ones at the end.

### Change a hook DLL

A hook runs inside someone else's program. A mistake there crashes the game, not XRCade.

- Never wait in a hooked function. Never throw through it.
- Do not unload the DLL while the game runs: another DLL may still call into it. Let it sleep.
- XRCade may be closed, crash or restart at any time. The game has to go on, and everything held down has to be released.
- Work next to other hooks. Do not take a function away from them.
- Build with `native/<name>_hook/tests/run-tests.ps1`. It builds the release DLL into `bin/` and tests it with a small program of its own. The DLL is committed with a line in the commit body that says how it was built.
- The version of shared memory or pipe messages goes up when their layout changes. A game may still run with the old DLL.

## Fix a bug

1. **Make it happen.** Write down the steps, or a test that fails. Without that, say that you could not reproduce it.
2. **Find the cause**, not the first place where a change makes it go away. Look at the log first: `%APPDATA%\Godot\app_userdata\xrcade\logs\` and, for the hooks, their logs in `%TEMP%`.
3. **Check the list of traps** in [memory-bank.md](memory-bank.md#traps). It may be there.
4. **Fix it in one place.** Search for the same mistake elsewhere.
5. **Run the test again**, and the tests around it.
6. **Say what you could not test**, for example "not tried in a headset".

Useful for finding bugs:

| Command line, after `--` | Does |
|---|---|
| `--cabinets=ring@left,washer` | Cabinets and spots for this run |
| `--world=<id>` | Room for this run |
| `--game-phase=ring:Playing` | Acts as if the game were in this phase |
| `--record-game-signals` | Writes the files a game opens, to make a profile |

Before `--`, `--xr-mode off` starts without a headset, and `--headless` without a window. Pictures need a window.

## Tests

Run what your change touches, and all of it before a pull request. `./tools/test.ps1 -Godot <godot>` runs everything below that needs no window, no second player and no hook. The [CI workflow](../.github/workflows/ci.yml) does the same for each pull request, and the tests of the hooks.

```powershell
dotnet build                                          # no errors, no new warnings
dotnet run --project tests/SpotPlan.Tests             # which cabinet stands where
dotnet run --project tests/Packages.Tests             # manifest, checks of package files
dotnet run --project tests/GameState.Tests            # profiles and phases
dotnet run --project tests/Cards.Tests                # card numbers, the loader's card file
dotnet run --project tests/GameStart.Tests            # which file starts a game
dotnet run --project tests/GameWindow.Tests           # the game's main window and its size
dotnet run --project tests/CircleDetector.Tests       # play field in the picture
dotnet run --project tests/Spectator.Tests            # list of the spectator cameras and its saved text
dotnet run --project tests/Depth.Tests                # depth block layout and layer rules
dotnet run --project tests/InStore.Tests              # three machines linked, after native/relay_hook/build.ps1
dotnet run --project tests/Play.Tests                 # plan of the pictures, flow over the internet
dotnet run --project tests/Avatars.Tests              # avatar files, broken ones too; add paths of .vrm files to check them
dotnet run --project tests/PausePlan.Tests            # automatic pause decisions
dotnet run --project tests/GamePause.Tests            # stop and continue a process, guard, and exit paths
./native/room_sound/tests/run-tests.ps1               # builds both sound DLLs, then RoomSound.Tests and RoomMode.Tests
dotnet run --project tests/RoomMode.Tests             # room sound chain; needs native/sound_hook and native/room_sound builds
dotnet run --project tests/SoundHook.Tests            # sound hook cases; needs native/sound_hook build
```

In Godot, with an empty folder as settings. The cabinets are repositories of their own in `mods/`: `./tools/get-cabinets.ps1 -Source` gets them. Lines with `ring` or `washer` need them:

```powershell
$env:APPDATA = "<empty folder>"
godot --headless --xr-mode off --path . --import      # script and scene errors
godot --headless --xr-mode off --path . --script res://tests/Start.Api/start_screen_test.gd -- --world=arcade --cabinets=washer,ring
godot --headless --xr-mode off --path . --script res://tests/Loading.Api/loading_test.gd -- --world=arcade --cabinets=washer,ring
godot --headless --xr-mode off --path . --script res://tests/Spots.Api/spots_test.gd -- --world=arcade --cabinets=washer,ring@left
godot --headless --xr-mode off --path . --script res://tests/Spots.Api/anchors_test.gd -- --world=arcade --cabinets=washer,ring@left
godot --headless --xr-mode off --path . --script res://tests/Sound.Api/sound_test.gd -- --world=arcade --cabinets=washer,ring
godot --headless --xr-mode off --path . --script res://tests/Pause.Api/pause_test.gd -- --world=arcade --cabinets=washer,ring   # about 80 s
godot --headless --xr-mode off --path . --script res://tests/GameState.Api/api_test.gd -- --game-phase=washer:Result
godot --headless --xr-mode off --path . --script res://mods/washer/tests/serial_test.gd      # touch and light protocols of MaiDXR
godot --headless --xr-mode off --path . --script res://tests/GameState.Api/effects_test.gd
godot --headless --xr-mode off --path . --script res://tests/GameState.Api/watch_test.gd
godot --headless --xr-mode off --path . --script res://tests/Docs.Api/docs_test.gd      # links and GDScript examples in docs/
godot --headless --xr-mode off --path . --script res://tests/CircleFit.Api/fit_test.gd      # play field in a cabinet's picture
godot --headless --xr-mode off --path . --script res://mods/ring/tests/touch_test.gd      # touch protocol of WACVR
godot --xr-mode off --path . --script res://tests/Depth.Api/depth_test.gd      # depth overlay, needs a window
godot --xr-mode off --path . --script res://tests/Depth.Api/layers_test.gd     # layer screen, needs a window
godot --xr-mode off --path . --script res://tests/Depth.Api/switch_test.gd     # depth and layer switch, needs a window
godot --xr-mode off --path . --script res://tests/Menu.Api/menu_test.gd -- --world=arcade --cabinets=washer,ring   # needs a window
godot --xr-mode off --path . --script res://tests/Xr.Api/resolution_test.gd -- --world=arcade --cabinets=ring      # needs a window
godot --xr-mode off --path . --script res://tests/Xr.Api/spectator_test.gd -- --world=arcade --cabinets=ring      # needs a window
godot --xr-mode off --path . --script res://tests/Xr.Api/cameras_test.gd -- --world=arcade --cabinets=ring        # cameras in the room, needs a window
godot --headless --xr-mode off --path . --script res://tests/Xr.Api/hands_test.gd -- --world=plain --cabinets=washer,ring   # hands stop at each cabinet
```

`GODOT=<godot> sh tests/Packages.Api/run.sh <empty folder>` creates, exports, imports, updates and removes a sample cabinet and room, then installs and updates them from a stand-in for GitHub (it needs Node.js). With `SHOT_OUT=<folder>` and without `--headless` in `run.sh` it writes pictures of the menus. `GODOT=<godot> sh tests/InStore.Api/run.sh <empty folder>` links two XRCades with a test game each. `GODOT=<godot> sh tests/Avatars.Api/run.sh <empty folder>` loads and changes avatars, then lets two XRCades see each other, in the local network and through a local room service; no other XRCade may run meanwhile. `GODOT=<godot> sh tests/Cards.Api/run.sh <empty folder>` types on the on-screen keyboard and holds cards to both cabinets, with a test game that reads them. `GODOT=<godot> sh tests/GameStart.Api/run.sh <empty folder>` starts a test game from the menu. `GODOT=<godot> sh tests/Resolution.Api/run.sh <empty folder>` opens a test window for the custom resolution. `tests/Play.Api/places_test.gd` checks shared places with two XRCades and a local room service; its header has the command lines. The hooks have `native/<name>_hook/tests/run-tests.ps1`, and `tests/IoBoard.Api/api_test.gd` needs the I/O board one first. `native/sound_hook/tests/run-tests.ps1` builds and tests the sound hook, and `native/game_guard/tests/run-tests.ps1` builds and tests the pause guard. `native/depth_hook/tests/run-tests.ps1` also runs `layer_plan_test`, the rule plan and the stable plan without Direct3D, and an end-to-end layer, overlap and rules scene.

- The program ends with 0 when all checks passed. Read the output as well: a script error does not always change the exit code.
- No test starts a real game. For a test with one, ask the owner, use a copy of its folder and mute the PC.
- To judge speed, compare against a run directly before it. See [performance.md](performance.md#checking-it-again).

What no test covers: comfort and reach in a headset, real games, how something looks. Look, or say that nobody did.

## Documents

| You changed | Update |
|---|---|
| Something players see | [using-xrcade.md](using-xrcade.md), **Unreleased** in [CHANGELOG.md](../CHANGELOG.md) |
| Something creators use | [api.md](api.md), [creating-cabinets.md](creating-cabinets.md) or [creating-rooms.md](creating-rooms.md), the templates in `addons/xrcade_kit/templates/` |
| A folder, a build or test command, a rule | [CLAUDE.md](../CLAUDE.md), `tools/test.ps1`, the workflows in `.github/` |
| A release is out | The website, see step 6 in [releasing.md](releasing.md#xrcade) |
| A decision, a limit, something open, or you lost an hour to a trap | [memory-bank.md](memory-bank.md) |

Write short, plain sentences. Describe how it is, not how it came to be; that belongs into the commit and the memory bank. Run `tests/Docs.Api/docs_test.gd` afterwards.

## Commit and pull request

[COMMITTING.md](COMMITTING.md) has the format. In short: one change per commit, subject in the imperative with at most 72 characters, the body says why.

Before a pull request:

- [ ] `git status` is clean. No logs, pictures, test scenes or build output in the commits.
- [ ] Rebased on the target branch, builds, all tests pass.
- [ ] No real names: search the diff and the commit messages.
- [ ] Documents and memory bank are up to date.
- [ ] You read your own diff once from top to bottom.

Description of the pull request:

```markdown
## What
What is different for the player or the creator.

## Why
The problem, or a link to the issue.

## How it was tested
Commands with their results, and what you looked at. What was not tested.

## Left for later
Known gaps, or "nothing".
```

Someone else reviews and merges. Answer a review comment with a change or with a reason. Do not mark a comment as done that is not.

## When you report

- Say what works, what does not, and what you did not test.
- Give numbers from a run, not estimates.
- A failed test is part of the report.
