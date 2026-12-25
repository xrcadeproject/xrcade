# Security

## Report a problem

Use [private vulnerability reporting](https://github.com/xrcadeproject/xrcade/security/advisories/new), not a public issue. Say what an attacker can do, how, and which version you tried. You get an answer as soon as a maintainer has read it. Please give us time to publish a fix before you write about it.

Fixes go into the newest version. Older ones are not maintained.

## What counts

- A package (cabinet or room) that gets past the check of its scripts, or replaces another one.
- An update that XRCade takes from the wrong place.
- Anything another player can do to your PC or see of it, in the local network or over the internet.
- The room service in `server/rooms`.
- The libraries that XRCade loads into a game.

## Cabinets and rooms from others

They contain scripts. XRCade checks these before it loads them and refuses what reaches files, programs or the network, but Godot has no sandbox and a check cannot find everything. Install only from people you trust. [docs/package-sources.md](docs/package-sources.md) says what is checked.

If you find a harmful package, report it here and to GitHub.
