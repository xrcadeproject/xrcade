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

- [x] Add spectator cameras that can be positioned and rotated in 3D using an XR controller.
- [x] Show each spectator camera as a visible camera model that can be grabbed and dragged around the room.
- [x] Display a live camera-image preview next to the camera model so the operator can see what that camera sees.
- [x] Define camera selection, preview placement, and whether camera transforms persist between sessions.
- [ ] Try the cameras in a headset.

## Movable anchors and multiple machines

- [x] Replace cabinet placement based on a slot in the settings panel with movable world-space anchors.
- [x] When a player walks up to an anchor, open a prompt for choosing which machine to place on that anchor.
- [x] Support multiple machines in the same room, including two, three, and four simultaneous machines.
- [ ] Let each player choose which machine to connect to first.
- [x] Make the connected machine owned by that player and route its monitor/video output and touch input through that player's session.
- [x] Handle occupied anchors, ownership changes, disconnects, and multiple players without mixing monitor or touch streams.

## Game sound

- [x] A page of its own for sound in the settings, with mute and one slider for the distance at which a game can be heard. Both work in each mode.
- [x] Simple mode: XRCade changes only the volume of the game's program in Windows by the player's distance. The volume of Windows and of other programs stays as it is, and the game gets its own volume back when XRCade closes or crashes.
- [x] Room mode: XRCade captures the game's sound and plays it from the cabinet through its own audio engine, with the lowest delay possible.
- [x] Settings for the room mode: room effects such as reverb, so that it sounds like an arcade.

## Pausing a game that nobody plays

- [x] A setting that pauses a game on this PC once the player is too far away to hear it, and continues it when they come back.
- [x] Never pause a game that other players use, watch or are linked with.
- [x] A paused game must always continue: when XRCade closes, crashes, or the setting changes. Pausing and continuing over and over must not break the game.

## Start and loading

- [x] The start screen of the first XRCade, with a background as vector graphic, once at the start, on the PC and in the headset.
- [x] A loading sign while cabinets, rooms and avatars are loaded or removed.
- [ ] Load and remove them in the background without stalls in the headset.
## Decisions to settle before implementation

- [x] The spectator preview is beside the camera model. The selected camera also fills the main window.
- [ ] Confirm whether cabinets may also be placed freely without an anchor, in addition to the movable-anchor workflow.
