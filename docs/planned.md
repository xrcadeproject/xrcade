# Planned

Ideas that are wanted and not started, or only partly there. What is open in finished parts is in the [memory bank](memory-bank.md).

## Depth support for WACVR

- [x] Investigate how WACVR exposes depth information and whether the capture pipeline can provide a depth buffer alongside the color image.
- [x] Determine whether WACVR exposes depth through a capture buffer, separate layers, or the game renderer, and document the source and format for the tunnel effect.
- [x] Define a shared capture interface for color, depth, and optional layer data so the VR renderer does not depend on one game's capture method. (Depth and layers use GPU Capture's shared textures.)
- [x] Render the WACVR tunnel with cinema-style stereoscopic depth that recedes into the screen instead of popping out toward the viewer.
- [x] Add a switch and one depth slider, with a default that keeps the tunnel behind the screen plane.
- [x] Add a 2D fallback for missing or invalid depth data.
- [x] Use the estimated tunnel while a song plays: its wall matches the notes, slides and holds, and the game's depth lacks their see-through bodies, the ring and the lanes.
- [x] Make the layers hold in WACVR's menus. Title, song select and result look like the flat picture in the real game.
- [ ] Test the effect in VR on the supported headsets.

## Depth layers for MaiDXR (experimental)

Off by default. The picture is taken apart and its layers go back behind the glass.

- [x] Take a flat game's picture apart by runs of draws and send an atlas of see-through tiles through GPU Capture's shared textures.
- [x] Draw every tile at its own depth behind the glass, so what a note hides stays real.
- [x] Rows on the cabinet's Look tab: the 3D effect switch and the depth slider.
- [x] Tests: a made-up atlas in `tests/Depth.Api/layers_test.gd` and the hook's flat scene.
- [ ] Try the layers in a headset.
- [x] Check the layers in the real game (one player, in a song).
- [x] Check them in the menus.
- [ ] Check them with two players.

## Spectator cameras

- [ ] Add spectator cameras that can be positioned and rotated in 3D using an XR controller.
- [ ] Show each spectator camera as a visible camera model that can be grabbed and dragged around the room.
- [ ] Display a live camera-image preview next to the camera model so the operator can see what that camera sees.
- [ ] Define camera selection, preview placement, and whether camera transforms persist between sessions.

## Movable anchors and multiple machines

- [ ] Replace cabinet placement based on a slot in the settings panel with movable world-space anchors.
- [ ] When a player walks up to an anchor, open a prompt for choosing which machine to place on that anchor.
- [ ] Support multiple machines in the same room, including two, three, and four simultaneous machines.
- [ ] Let each player choose which machine to connect to first.
- [ ] Make the connected machine owned by that player and route its monitor/video output and touch input through that player's session.
- [ ] Handle occupied anchors, ownership changes, disconnects, and multiple players without mixing monitor or touch streams.

## Decisions to settle before implementation

- [ ] Confirm whether the spectator preview belongs beside the camera model, in a separate UI panel, or both.
- [ ] Confirm whether cabinets may also be placed freely without an anchor, in addition to the movable-anchor workflow.
