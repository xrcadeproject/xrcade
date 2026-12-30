# Depth for a cabinet screen

Experimental and off by default. The picture stays flat until the player turns depth on the cabinet's **Look** tab. Nothing comes out of the glass: the picture only recedes behind it. WACVR gets a measured tunnel during a song and the flat picture's layers in every other screen. MaiDXR gets its flat picture taken apart into layers.

## How a depth share works

The shader starts a ray at the glass point of a pixel and walks it away from the eye. `w` is the share of that walk: 0 at the glass, 1 at infinity. In the estimated mode the tunnel ends at 0.82 because that is where the walls of the game meet, measured.

In the depth mode, WACVR turns the game's nearness at a step into a height and compares it with `w`. The first step where `w` reaches the height is a hit; five bisection steps refine it. A note is thin, so a ray that comes out far behind one goes on. Where a note hid what is behind, the ray keeps the last place it could see, because the game did not draw the hidden part.

MaiDXR does not search. Layer k lies `t = TotalDepth * depth[k]` behind the glass and is drawn at `w = t / (t + 0.55 m)`. With rules, `depth[k]` is one of five fixed values, 1 for layer 0 and 0 for layer 4. Without rules it is 1 for the background and the other layers share the front 40 %, down to 0 on the glass, so notes and hits stay close to their targets on the ring when seen from the side.

## WACVR: the estimated tunnel during a song

Notes, slides and holds lie on the wall of a round cone whose walls meet 82 % of the way to infinity, so their place is `w = 0.82 * (1 - radius)`. Measured in the game at radius 0.25, 0.55 and 0.85, the depth buffer gives 0.61, 0.39 and 0.12, the cone 0.62, 0.37 and 0.12. The cone matches the wall.

The depth buffer does not draw the see-through hold bodies, the ring or the lanes. A ray into it stops at the background where they should be, so they tore off and left holes when seen from the side. The cone has none of that.

WACVR therefore asks for mode 1 while a song plays and mode 3 in every other screen. During a song the depth hook is not loaded and no depth picture is read, so the game runs untouched. Mode 2 stays in `GameDepth` for cabinet makers.

## WACVR: the game's depth

`GameDepth.Mode` is 0 off, 1 estimated, 2 the game's depth, 3 the game's layers. `DepthScreen` draws an overlay over the ordinary screen material, so the capture and the material stay untouched. Each eye gets its own ray through `EYE_OFFSET`, so both eyes and a moving head see their own view.

| Mode | Needs | What it does |
|---|---|---|
| 0 off | nothing | Flat picture |
| 1 estimated | nothing from the game | A round tunnel whose walls meet at 82 % of the way to infinity |
| 2 the game's depth | `xrcade_depth_hook.dll` and a Direct3D 11 game | A 24-bit nearness picture of the depth buffer, reduced by a whole number to at most 1024 px on the long side. Each pixel takes the nearest of itself and its neighbours, so the soft edge of a note moves with the note |

The depth buffer starts at the window's top left corner and can be shorter than the window, so `GameDepth` maps the window into it. The game's backdrop covers the rim, so `RimFit` fits a straight line through the notes and reads it at the rim. Between songs the last value stays.

The switch follows the cabinet's game phase. **Playing** and **Unknown** (a game without a profile) ask for mode 1, the estimated tunnel; every other phase asks for mode 3, so the menus show the layers. `settings.gd` changes the mode as soon as `GameStates.phase_changed` arrives. A new mode drops what the other one showed. `DepthTexture` is null in mode 1 and mode 3; the atlas is null in mode 1 and mode 2.

## MaiDXR: layers of a flat picture

The game draws into one colour target. With `DepthRequest.Layers` the hook gives every draw a layer and copies the target before and after each run of the same layer; one compute pass composites the difference over that layer's tile. With `DepthRequest.LayersTwoHalves` the same is done for each half of the area as its own stack. The atlas holds up to 16 see-through tiles, layer 0 opaque. Columns are `ceil(sqrt(layers * tile_height / tile_width))`, and tiles are halved until both atlas sides fit 8192 px.

### Fixed layers by rules

MaiDXR's cabinet supplies `LayerRule` resources on `GameDepth.LayerRules`. The first matching rule decides the layer of a draw from its own facts: blend class, texture width and height, vertex or index count, and the width/height ratio. `when` says whether the rule applies always, before the start draw or after it. `layer = -1` keeps the layer of the draw before it, and `starts` marks the draw that starts the frame's rule plan.

With rules the hook always sends five layers, at depths 1, 0.15, 0.10, 0.05 and 0. A matching rule gives its layer. No match gives layer 0 before the start and layer 3 after it. The start is per frame. A layer may go back to a lower number within a frame; the later difference is composited over that lower tile, so the picture stays complete.

Rules count as active while a start was seen in the last 500 ms. Without such a start the hook uses the plan without rules. While the rules are active, `plan_id` goes up only when the rules themselves change, because each layer is a pure function of the draw's facts.

The cabinet's rules, in the order they are tried:

| # | When | Match | Layer | Starts |
|---:|---|---|---:|---|
| 1 | before the start | premultiplied, width and height 900..1200, count >= 100 | 1 | yes |
| 2 | after the start | opaque | stay | no |
| 3 | after the start | source alpha | 1 | no |
| 4 | after the start | premultiplied, width >= 2048 | 1 | no |
| 5 | after the start | premultiplied, height >= 1500 | 1 | no |
| 6 | after the start | premultiplied, width and height 900..1200, count >= 100 | 1 | no |
| 7 | after the start | premultiplied, width and height >= 900 | 2 | no |
| 8 | after the start | premultiplied, width and height <= 110 | 2 | no |
| 9 | after the start | premultiplied, width/height >= 1.5 | 4 | no |

Rule 6 is the second ring of a two-player frame. It comes before rule 7 because it also has a width and height of at least 900.

### The plan without rules

When no rules are active, the hook learns one split. It is made once the first visible draw (the background) has stayed the same for 0.5 s and is then kept. A known signature never changes its layer. A new signature takes the layer of the nearest earlier draw. A visible draw whose signature is shared by several parts is raised to the highest layer used so far in the frame, so a later part is never hidden behind an earlier one; the signature's own layer stays. A new split is made only when the background signature is gone for 0.5 s or fewer than half of the split's signatures were used in the last 2 s. Signatures unused for 60 s are forgotten.

### Two players side by side

When two players share the window, the cabinet sets `GameDepth.TwoPlayers`, and `GameDepth` asks for `DepthRequest.LayersTwoHalves` (2) in mode 3. `screens.gd` sets it from `shows_two_players()` when it places the layers, and `settings.gd` when it applies the depth settings. A hook or block that never sends 2 behaves exactly as before: request 1 keeps one stack and request 0 stays the depth picture.

Viewport, scissor and render target do not tell the halves apart: in real two-player frames every draw that was logged had the full-window viewport, scissor disabled and the same render target. Only changed pixels do. The coverage probe counts changed pixels per half, and per occurrence of the probed signature in the frame, in `cs_count`. A draw with changed pixels in one half counts only for that half; a draw over both halves counts for both.

Each half keeps its own current layer, highest layer so far, first-use order and visible coverage. A draw that touches only one half is raised only by earlier draws of that half. Each signature also counts occurrences within a frame: the same signature drawn once for player 1 and once for player 2 has one coverage mask per occurrence, so the two draws can take different layers, and repeated cards of one half each count for that half alone. The split spreads each half's own order over the same number of layers, the larger of both halves' visible draw counts capped by `layer_limit`; both halves share the layer depth table, so the same parts get the same depth on both sides.

A split is built once every draw of the frame was measured per half, at the latest after 1.5 s. Until then, and from 100 ms after the background of either half was last drawn (another screen), no atlas is sent and the cabinet shows the flat picture instead of a full-depth layer 0 with black crescents. When a signature is drawn a different number of times, the effect stays: the old halves are used until the new ones are measured, so a part can sit on a neighbouring layer for a few frames. Going flat each time made a busy screen flicker.

### Runs and the screens

A change of layer starts a new run, at most 24 per frame. A draw whose viewport or enabled scissor lies outside `LayerArea` starts no run, and runs that differ only by "stay" merge. In the two-half request each half has its own run: the before and after copies cover only that half's width, one compute pass composites the run into that half's part of the layer's tile, and the background fill also fills one half at a time. A draw over both halves can end a run in one half and continue a run in the other, and a run that goes to a lower layer in one half never hides or overwrites the other half.

`LayerScreen` draws the tiles back to front along the eye ray, each at its own `w`. Every layer is its own picture, so what a note hides is still real in the layer below. When `plan_id` or `rules_active` changes, or an atlas appears after none, the layers rise from 0 to their depth in 0.4 s instead of jumping. `GameDepth` shows a depth picture only when `sent_kind` is 0, and an atlas only when it is 1; either way the texture must have the block's `width` and `height`, so one kind never shows as the other.

For a cabinet with a `Fit` that has found its circle, `GameDepth` takes `LayerArea` from the play field, `cx - r` to `cx + r` of `Fit.Region`'s width, the same in heights divided by `Fit.RegionAspect`, moved into the region and clamped to 0..1. It writes the area only when a side moved by more than 1 %, because a new area makes the hook new textures. Without a found circle, or without a `Fit` (MaiDXR), the area stays what the cabinet's screens script set.

## The shared block

`native/depth_hook/src/depth_block.h` and `Scripts/Depth/DepthBlock.cs` hold the same layout, version 3. The hook makes `Local\xrcade-depth-<pid>` when it loads and keeps it until the game ends. The whole block is 1392 bytes.

| Offset | Field | Meaning |
|---|---|---|
| 0 | `magic` | `0x50454458` ("XDEP") |
| 4 | `version` | 3 |
| 8 | `heartbeat_ms` | `GetTickCount64` of XRCade, 0 lets the DLL sleep |
| 16 | `request` | 0 depth buffer, 1 layers, 2 layers with two halves |
| 20 | `area_x`, `area_y`, `area_width`, `area_height` | Part of the window to take apart, 0..1, written by XRCade |
| 36 | `layer_limit` | Most layers wanted, 2..16 |
| 40 | `status` | 0 sleeping, 1 looking, 2 sending, 3 not found, 4 unsupported, 5 failed |
| 44 | `hook_ready` | 1 when the functions are hooked |
| 48 | `width`, `height` | Of the pictures sent |
| 56 | `source_format` | DXGI format of the chosen depth buffer |
| 60 | `reversed` | 1 when the game's depth is 1 at the near plane |
| 64 | `frames` | Pictures sent |
| 72 | `candidate_count` | Depth buffers reported, at most 16 |
| 76 | `cost_ns` | Time the copy takes from the render thread, average |
| 80 | `layer_count` | Tiles in the picture, layer 0 is the background |
| 84 | `layer_columns` | Tiles per row |
| 88 | `tile_width`, `tile_height` | Of one tile in pixels |
| 96 | `layer_depth[16]` | 1 is the back, 0 the glass |
| 160 | `candidates[16]` | 32 bytes each: width 0, height 4, format 8, samples 12, draws per frame 16, clear depth 20 (-1 when never cleared), chosen 24 |
| 672 | `rule_count` | Rules written by XRCade, at most 16 |
| 676 | `sent_kind` | 0 depth, 1 layers, written by the DLL |
| 680 | `plan_id` | Goes up when draws get other layers than before, written by the DLL |
| 684 | `rules_active` | 1 while a start was seen in the last 500 ms, written by the DLL |
| 688 | `rules[16]` | 44 bytes each, written by XRCade |

One `DepthRule` is 44 bytes: blend 0, min width 4, max width 8, min height 12, max height 16, min count 20, max count 24, min ratio 28, when 32, layer 36, starts 40. Blend is 0 any, 1 opaque, 2 source alpha, 3 premultiplied. A limit of 0 means none. `when` is 0 always, 1 before the start, 2 after the start. `layer` is -1 for stay, and `starts` is 1 for the draw that starts the frame.

Pictures arrive through GPU Capture's shared textures under `XrcadeDepth_<pid>`. For depth, R is the high, G the middle and B the low byte of a 24-bit nearness, A is 255. Layers are RGBA8 as the game stores them, premultiplied; tile k is at column `k % layer_columns` and row `k / layer_columns`.

Request 2 uses the same block layout, version 3 and size. Its fields keep their meaning, so XRCade and a hook that predate request 2 still meet safely on request 0 or 1.

## Choosing the depth buffer

The hook groups depth buffers by description (size, format, samples, mips, array size), so a texture the game creates again joins the same group. Draws per frame are averaged over 30 frames. A group takes part when it was drawn within the last three frames and is at least half the window in both directions.

A buffer the game clears beats one it never clears, whatever the draw count: a 3D view is cleared each frame, the buffer of a flat HUD may never be. Otherwise the group with more draws wins, and the current choice stays until another is 1.5 times better. The chosen buffer is copied when the game clears it and otherwise at Present.

For layers the target is a colour render target of the window's size, one sample, RGBA8 or BGRA8, with the most draws in the last frame. The current target stays until another has more than twice its draws.

## When it fails

`NotFound` means two seconds of drawing without a usable buffer. `Unsupported` means a multisampled or unknown format, or a feature level below 11.0. `Failed` means a Direct3D call failed; the hook's log is `%TEMP%\xrcade_depth_hook.log`, and a missing DLL is reported in XRCade's log. XRCade keeps the flat picture and the game goes on, because the hook only reads and puts back what it touched.

`DepthLink` waits until the game has run for 5 s, loads the hook, and tries again every 5 s if it cannot. The first answer gets 5 s. The hook sleeps once XRCade's heartbeat is older than 2 s and then frees its textures.

## Cost

Measured in WACVR on the owner's PC, one game, 8 s slices, average / 5 % low / 1 % low frames per second: depth off 165.0/117.9/111.3, depth on 165.0/114.0/106.8. A second run with the final hook: off 165.0/108.5/102.3, on 165.0/101.7/95.2. With **Capture frame limit** at 120: 120.0/103.7/100.1, at 90: 90.0/80.3/77.3. The hook costs 31 to 40 microseconds per frame. MaiDXR with up to 16 layers in the same way, without a frame limit: off 263.8/141.8/106.9, on 255.6/140.6/107.1. The hook costs 65 to 230 microseconds per frame there, depending on the number of layers and the load of the PC. Request 2 copies, fills and composites one half at a time, so the total pixels copied and shaded per frame stay about the same as request 1; only the extra dispatches and half textures are added, and probes stay capped at two per frame.

## Tests

- `dotnet run --project tests/Depth.Tests` checks `RimFit` and writes the shared block at the offsets of `depth_block.h`, version 3, 1392 bytes, with the rules and the kind fields.
- `tests/Depth.Api/depth_test.gd` renders the depth overlay with a synthetic picture, in a window.
- `tests/Depth.Api/layers_test.gd` renders `LayerScreen` from a made-up four-tile atlas: each layer moves as far as the formula says, tiles do not bleed, the 0.4 s rise settles, a half screen and an idle picture behave, and `GameDepth` clears the layers. In a window.
- `tests/Depth.Api/switch_test.gd` puts `DepthScreen` and `LayerScreen` on one mesh: each mode shows only its own overlay, a hidden one leaves the other alone, and the ring cabinet's forced phases ask for modes 1, 3, 1 and 0. 20 switches leave no overlay, depth picture or atlas behind. In a window.
- `native/depth_hook/tests/run-tests.ps1` builds the DLL, runs `layer_plan_test` without Direct3D (the 40 measured frames of draw facts, the cabinet rules, the first match, the start window, the stable plan, the 300-frame steady `plan_id`, a signature shared by several parts, coverage, forgetting, and the two-half cases: the same signature drawn once per half, repeated occurrences within one half, a changed draw count and a busy screen keeping the effect, a draw over both halves, and a screen without a usable split staying flat) and an end-to-end test whose flat scene has layers, an overlap scene with one signature before and after a panel, a rules scene, and a two-player scene whose two halves draw the same parts one after the other.

## Limits

- 64-bit Direct3D 11 games only. A 32-bit game, or one without a usable depth buffer, stays flat.
- WACVR's depth mode needs a depth buffer at least half the window's size.
- Layers need a colour target of exactly the window's size, at most 24 runs per frame and 16 layers. Rules are active only while a start was seen in the last 500 ms.
- With rules, a wrong rule puts a draw on a fixed layer; the layer does not adjust itself. Without rules, a few new effects join their neighbour's layer. A new split is made only when the background is gone for 0.5 s or fewer than half of its signatures were used in 2 s.
- Right after the switch the hook may still sleep: for about a second the picture stays flat until the first atlas arrives.
- Layer depth comes from the learned split's order without rules, so a wrong split shows as wrong depth. `LayerArea` keeps the upper screen's draws out.
- Request 2 needs a background and at least one more part in each half, otherwise it stays flat. A signature drawn more than 32 times in one frame has its first 32 draws measured, the rest count like the last of them.
- Other players in the room see the flat picture.
- Not tried in a headset. In the real game the layers were checked in recorded frames of a song and on the cabinet in the desktop window, with one player and a 1080 x 960 window.

Both cabinets have **3D effect (experimental)** (off by default) and **Depth** on their **Look** tab, see [using-xrcade.md](using-xrcade.md). WACVR's switch asks for mode 1 while a song plays and mode 3 in every other screen, MaiDXR's for mode 3 with at most five layers. Mode 2 (**the game's depth**) stays on `GameDepth` for a cabinet maker, but it is no longer a setting.
