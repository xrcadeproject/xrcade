# Changelog

What players and makers of cabinets notice. The form is [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), the numbers are [Semantic Versioning](https://semver.org).

## [Unreleased]

### Changed

- **Hands stop at the cabinet** is a setting of each cabinet, no longer one for all (Player > Hands). Your choice is kept.
- The menu opens on the first cabinet's page, and the cabinets stand before the other pages.
- The cabinet page has the tabs **Play**, **Look**, **Touch** and **Setup**. **Play** shows whether the game is off, starting, running or stopping, with **Start game** and **Stop game**, and the game's buttons. Settings that few players need sit in groups that open when pressed.
- **Cabinet lights** is on by default. The lights are dark while the game does not run and light up when it runs.
- **Baud rate override** is now **Serial port speed (experimental)**, on **Setup > Advanced**.
- The operator buttons row is now **Send operator buttons by**, on **Setup > I/O board**.
- **English number format** is now on **Setup > Advanced**.
- The play field fits the cabinet's opening from the first frame and after each change of the game's window size. The search only corrects a game that uses another layout.
- **Loading in the background:** changing a room, a cabinet or an avatar keeps what is on screen until the new one is ready. A turning ring appears after a quarter second: on the chosen card, above the player, at the cabinet's place, or in the corner of the PC window. A room change fades briefly through the start screen's dark grey.

### Added

- **Movable places**: **Move cabinets** on the page **Cabinets** shows a bar at each place. Drag it by hand, laser or mouse, turn it with the stick (or Q and E). Add places, remove them or reset the room; each room remembers its own, except a guest's changes in a shared room. Walk up to an empty place and XRCade asks which cabinet to put there. In a shared room the player who opened it keeps one layout for everyone: every player's cabinets get their own places, moving a place moves it for all, and a guest cannot move another player's place and gets their own layout back when the room ends.
- A **start screen** with the title over a floor grid, in the window and around you in the headset, while the room loads. Any key or trigger ends it early.
- A page **Sound**. **Game sound** is **Off**, **Simple** or **Room**. **Simple** makes a game quieter the further you walk away by changing only the volume of its program in Windows; the volume of Windows and other programs stays as it is, and the game gets its own volume back. **Room** plays the game's sound through XRCade's own engine from the cabinet, with **Sound delay**, room presets, **Reverb**, **Bass** and **Speaker width**; a game that cannot use Room keeps Simple with a line on the page and changes over when it can. **Hearing distance**, **Volume** and **Mute games** work in both modes.
- **Pause games you walk away from (experimental)** on the **Sound** page, off by default. After the game has been out of hearing for the chosen **Pause after** time, it stops with its last picture dimmed and a pause sign on each main screen, and goes on when you come back. XRCade continues a paused game when it closes or crashes. It leaves a game alone while another player uses or watches it, or while it is linked. It does not work properly during a song: the song can skip.
- Touch and lights work without changing the settings of the game or its loader: next to a loader that emulates the touch panel, with the stand-in touch panel and lights of MaiDXR switched on, and for WACVR without an LED board. Start XRCade before the game.
- For makers of cabinets: `GameSerialPort.RequiredGameSettings`, and `open` in the `leds` of a game profile.
- A cabinet can bring the description of its LED board (`GameLeds.LedDefinition`), so its lights show the game's colours without a game profile.
- Put a player card down on a cabinet's card reader: it stays there and logs you in, also when the game asks for a card a little later.
- Read notes from a separate `.notes.json` file and pass them to cabinets.
- Sticky hands, a configurable touch area and haptics for notes.
- A vibration strength for each type of note, on the page of each cabinet. The strength under **Player > Hands** is the default for all of them.
- API 5 with `GameNotes`, the new hand methods, `AddFold`, the rows `play` and `advanced`, and the feature `play_page`.
- **Start game** on the tab **Play** of a cabinet starts its game, so you can keep the headset on. XRCade finds the start file after it has seen the game run once.
- **Stop game** asks first, then closes the game's window and ends its program after four seconds. The batch file that started it goes on, so it can close its helpers.
- Choose the start file of a game yourself: **Setup > Start file > Choose…** opens the folders of the PC, in the headset too. **Paste path** takes a file or folder path you copied in Windows.
- **Custom resolution** on the tab **Setup** of a cabinet sizes the game's window, also when the game was started from Windows. Off keeps the game's own size.
- **3D effect (experimental)** for the WACVR cabinet, off by default: one switch and one **Depth** slider on the tab **Look**. During a song the picture goes back behind the glass as a measured tunnel; in every other screen it is shown as layered 2.5D pictures.
- **3D effect (experimental)** for the MaiDXR cabinet, off by default: one switch and one **Depth** slider on the tab **Look**. The picture is taken apart into at most five fixed layers that go back behind the glass. When two players share the window, each half of the picture gets its own layers.

- Up to four spectator cameras in each room. Grab one with the hand, the laser or the mouse and put it where you like. A small screen beside it shows its picture, a short press makes it the view on the PC, and XRCade remembers all of them for each room. Players in the headset see the cameras, the spectator view does not.

### Fixed

- Hands no longer get into a cabinet when they move fast or reach far, and a button or touch stays held when they push too deep.
- The spectator camera shows in the main window while a headset is on, without a second window.
- The checksum file of a release works with `sha256sum -c`.
- XRCade could crash while it closed after it was in a room over the internet.
- Vibrations have the strength they are meant to have. Some hits came too strong, and a long frame could swallow one.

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
