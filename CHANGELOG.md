# Changelog

What players and makers of cabinets notice. The form is [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), the numbers are [Semantic Versioning](https://semver.org).

## [Unreleased]

### Changed

- **Hands stop at the cabinet** is a setting of each cabinet, no longer one for all (Player > Hands). Your choice is kept.
- The play field fits the cabinet's opening from the first frame and after each change of the game's window size. The search only corrects a game that uses another layout.

### Added

- Put a player card down on a cabinet's card reader: it stays there and logs you in, also when the game asks for a card a little later.
- Read notes from a separate `.notes.json` file and pass them to cabinets.
- Sticky hands, a configurable touch area and haptics for notes.
- A vibration strength for each type of note, on the page of each cabinet. The strength under **Player > Hands** is the default for all of them.
- API 5 with `GameNotes` and the new hand methods.
- **Start game** on the page of a cabinet starts its game, so you can keep the headset on. XRCade finds the start file after it has seen the game run once.

### Fixed

- Hands no longer get into a cabinet when they move fast or reach far, and a button or touch stays held when they push too deep.
- The spectator camera shows in the main window while a headset is on, without a second window.
- The checksum file of a release works with `sha256sum -c`.
- XRCade could crash while it closed after it was in a room over the internet.

## [0.2.0] - 2026-12-25

### Added

- Cabinets and rooms can be installed from a GitHub link and update themselves.
- **Update channel**: get releases, or previews of every change, for XRCade and for each cabinet.
- XRCade says when a newer version of itself is out.
- Scripts of cabinets and rooms are checked before they are loaded.
- Room passwords, a page for microphone and voice, settings on the PC screen (**F8**).
- A room service everyone can run on their own, with limits against misuse.

### Changed

- WACVR and MaiDXR are packages in repositories of their own.

## [0.1.0] - 2026-12-25

First version on Godot 4.8 and OpenXR. It was not offered as a download.

[Unreleased]: https://github.com/xrcadeproject/xrcade/commits/main
