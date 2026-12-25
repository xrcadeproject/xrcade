# Planned

Ideas that are wanted and not started, or only partly there. What is open in finished parts is in the [memory bank](memory-bank.md).

## Depth support for WACVR

- [ ] Investigate how WACVR exposes depth information and whether the capture pipeline can provide a depth buffer alongside the color image.
- [ ] Determine whether WACVR exposes depth through a capture buffer, separate layers, or the game renderer, and document the source and format for the tunnel effect.
- [ ] Define a shared capture interface for color, depth, and optional layer data so the VR renderer does not depend on one game's capture method.
- [ ] Render the WACVR tunnel with cinema-style stereoscopic depth that recedes into the screen instead of popping out toward the viewer.
- [ ] Add controls for depth strength, convergence, and comfort, with a default that keeps the tunnel behind the screen plane.
- [ ] Add a 2D fallback for missing or invalid depth data and test the effect in VR on the supported headsets.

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
