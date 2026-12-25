# Performance

Where XRCade's frame time goes, what limits it, what was changed and how to check it again.
Measured in December 2026 on an RTX 4070 with a real game running and captured, in desktop mode.
"Headset size" means two views of 2064 x 2208, rendered one after the other. A real headset adds the cost of its
runtime, and nothing here was measured in one.

## What limits it

A headset at 120 Hz leaves 8.3 ms per frame. Three things use it up:

1. **Stalls on the main thread.** Average frame rate hides them, the player does not miss them. Before the change
   below, looking for the captured program froze the frame twice a second.
2. **Pixels.** At headset size the GPU needs about ten times as long as the CPU needs to submit the frame. Time grows
   with resolution and edge smoothing, not with the number of cabinets' polygons.
3. **CPU work per frame** is small: about 0.25 ms for submitting both cabinets and the room.

The game picture is not a limit. It stays in video memory and is shared, never copied through main memory.

### Why the frame rate cannot rise 100 times

One 1920 x 1080 view took 0.37 ms per frame (about 2300 fps). A hundredth of that is less time than the GPU needs to
fill the picture once. At headset size, every pixel has to be lit and smoothed for both eyes. What could be removed
almost completely was the stalls.

## Changes

| Change | Before | After |
|---|---|---|
| Look for the captured program on a worker thread, and only while nothing is captured (GPU Capture 1.1.3) | WACVR: 6.2 to 7.2 ms every 0.5 s. Both cabinets: 11.5 to 14.1 ms every 0.5 s | No stall |
| Convert the picture for the play field search on the worker thread | Up to 3.7 ms every 4 s | Up to 2.7 ms |
| Light the arcade room per vertex, on a finer mesh | 2.33 ms GPU per frame | 1.95 ms |
| Switch off two lights too weak to see | Part of the row above | |

Rows 3 and 4 are for both cabinets at headset size with 4x edge smoothing.

In 8 seconds with both cabinets, frames over 2 ms fell from 16 to 5, and those over 8.3 ms from 16 to none.
One frame of 6 to 7 ms remains about a second after start-up, when the game's ports connect.

## What the graphics settings cost

GPU time per frame at headset size, both cabinets, without a game. The plain picture (4x smoothing, no effects) takes 1.45 ms.

| Setting | Extra time |
|---|---|
| Glow | +0.7 ms |
| Contact shadows | +0.7 ms |
| Brightness, contrast or saturation changed | +0.3 ms |
| Look, exposure | none measured |
| Edge smoothing off / 2x / 8x | -0.7 / -0.3 / +1.3 ms |

| Preset | Total |
|---|---|
| Fast | 1.1 ms |
| Balanced (default) | 2.2 ms |
| High | 2.4 ms |
| Ultra | 5.0 ms |

The default preset spends more on glow than the cheaper room lighting saves. Choose **Fast** for the lowest load.

## Considered and not done

| Option | Why not |
|---|---|
| Another renderer (Forward+ or Mobile) | Adds screen-space reflections and more anti-aliasing modes, but costs more per pixel, and all shaders would have to be tuned again |
| Baked room light | Needs a bake for every room and cabinet arrangement, and the room lights follow the game live |
| Less detailed cabinets | Hiding the menu or single cabinet parts changed the GPU time by less than 0.1 ms |
| Lower resolution by default | It is a setting; text in the game would become harder to read |

## Checking it again

1. Start a game, then XRCade with V-Sync off (**Graphics**, **Desktop V-Sync**).
2. Note the time between `process_frame` signals for 8 s and list every frame over 2 ms. Repeated gaps mean that work
   runs on the main thread.
3. For GPU time, call `RenderingServer.viewport_set_measure_render_time` and read
   `viewport_get_measured_render_time_gpu`. Use two `SubViewport`s of the headset's size.
4. Compare against a plain run taken directly before each measurement: the GPU changes its clock speed with load.
