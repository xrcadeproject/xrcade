# Using XRCade

## Cabinets

XRCade comes with two cabinets. Each has its own repository with a guide to its settings, touch ports and lights:

| Id | Cabinet | Repository |
|---|---|---|
| `washer` | MaiDXR | [maidxr-cabinet](https://github.com/xrcadeproject/maidxr-cabinet) |
| `ring` | WACVR | [wacvr-cabinet](https://github.com/xrcadeproject/wacvr-cabinet) |

**Choose the game first.** XRCade does not preset any program. Start your game, open the cabinet's page on the settings panel, press **Choose game…** and pick it. **Program** on the tab **Setup** changes it later. The screen and the cabinet's serial ports both use that program. The choice is saved; until there is one the cabinet shows its idle picture.

**Start and stop the game from the headset.** Tab **Play** of the cabinet's page shows whether the game is **Off**, **Starting**, **Running** or **Stopping**, with the buttons for the game. **Start game** opens the file you start the game with, as a double click would. XRCade has to see the game run once: after that it knows the folder and looks there for batch files that start the game. With more than one it asks which, and keeps your choice. When it knows none, it opens your folders.

**Choose the start file yourself** on **Setup**: **Choose…** beside **Start file** lists what XRCade found, and **Browse…** opens the folders of the PC. Press a folder to open it, the arrow to go up, a `.bat`, `.cmd` or `.exe` file to take it. **Paste path** takes the path of a file or folder from the clipboard: in Windows, right-click the file and pick **Copy as path**. **Use automatic** lets XRCade look again. A press on the path itself opens the keyboard, which has **Paste** too.

The **Start game** button is off while the game starts or stops. When the game does not start within a minute, it is ready again.

**Stop game** asks first. It then asks the game's window to close, as the X of the window does, and after four seconds ends the program. The batch file that started the game goes on, so it can close its helpers. A game that runs as administrator cannot be stopped from here. With play lock on, the button is off.

- The window of a batch file goes to the taskbar, so that it is not in front of the game.
- If Windows asks for permission to run the file, that question is only on the PC screen.
- XRCade closes only the game's program, not the batch file that started it.

Choose on the **Cabinets** page of the settings panel, in VR. At the top are the places of the room: pick a place, pick a cabinet and press **Update room**. Put a cabinet into another place and it moves there; if one was there, the two change places. **Empty spot** takes it out. A player's own choice is saved for each room. In a room shared with other players, the player who opened it keeps one layout for everyone: every player's cabinets get a place of their own, moving a place moves it for all players, and you cannot move another player's place. A guest's changes are not saved, and a guest gets their own layout back when the shared room ends. In a room without places, such as **Plain floor**, select the cards of the cabinets you want and they stand in a row. A cabinet that stays keeps its running game connected. The desktop start-up menu (`Scenes/UI/start_up_menu.tscn`) sets the same choice, and the world, before entering the room.

The choice is saved as `cabinets.selected` in the settings file (see [Settings](#settings); a choice saved in the older `user://cabinets.cfg` is taken over once). Without a saved choice only MaiDXR is loaded, or the first cabinet there is. For a single run you can override it on the command line: `-- --cabinets=washer,ring`, or with places `-- --cabinets=washer@middle,ring@left`.

Each cabinet captures and talks to its own game, so both games can run at once. A cabinet whose game is not running stays idle.

### Updates

**Update channel** on the **Cabinets** page decides which versions you are offered. **Release** has the finished ones. **Preview** has every change as soon as it is built, and can have mistakes. It counts for XRCade and for all cabinets and rooms from GitHub. To choose another channel for one of them, open its details there. More in [package-sources.md](package-sources.md#updates).

### Player cards

1. Open the **Cards** page of the settings panel and press **New card**. Give it a name, a number with 20 digits and a colour. **Random** makes up a number.
2. Your cards hang in a rack below the settings panel. Take one: hand and grip, laser and trigger, or drag it with the mouse.
3. Hold it to the card reader printed on the cabinet. The reader lights up white while it reads, then green. Let go there and the card stays lying on the reader, until you take it again. Let go anywhere else and it returns to the rack. One card fits on a reader; a second card let go there goes back to the rack.

XRCade writes the number into the text file the game's loader reads the card from, and holds the loader's card key (Enter) for as long as the card is there, for one to five seconds. It looks for that file beside the running game. If it finds none, or more than one, the reader says so: pick it with **Card file** on the cabinet's page, on **Setup**, group **Card reader**. **Card key** is there too. A card left lying is offered again with a one-second press every three seconds, for up to a minute after it was put down, until it is taken or somebody is logged in. If a command window is in front, the reader asks you to click the game's window first and keeps trying.

- The number that was in the file before is kept as a card of its own, so you do not lose it.
- A card shows only the last four digits. The whole number is on the **Cards** page and, readable, in the settings file.
- The key goes to all of Windows, so a program in front receives it as well. With two games running, both see the key, so the other game reads the card in its own file too.
- If the game runs as administrator, XRCade has to as well.
- Cabinets made by others have no card reader yet.

### Serial ports when two cabinets run

With the default **Hook** transport every serial endpoint belongs to one game process, so both games may use the same port names (for example both `COM3`). With the legacy **ComPort** transport (com0com) every device needs its own com0com pair, and the two games must not open the same port: give each cabinet distinct pairs and set the cabinet's `LegacyPort` to the XRCade end of its pair.

## Worlds

The room around the cabinets is a separate scene. XRCade ships three:

| Id | World | Scene |
|---|---|---|
| `arcade` | Arcade room (default): 8 × 8 m, carpet, neon, posters, other cabinets | `Scenes/Worlds/arcade_room.tscn` |
| `midnight` | Midnight grid: dark, open, a glowing floor grid; the cheapest to render | `Scenes/Worlds/midnight_grid.tscn` |
| `plain` | Plain floor under a sky (the earlier start-up world) | `Scenes/Worlds/plain_floor.tscn` |

Pick one on the **Room** page of the settings panel, where it changes at once, or in the desktop start-up menu. It is saved as `world.selected`. The page also sets the room brightness and the ambient light. For a single run you can override the world on the command line: `-- --world=midnight`. Changing the room loads the new one in the background and fades briefly through the start screen's dark grey before showing it. The current room stays on screen until then, and a turning ring appears if the wait is longer than a quarter second. New worlds are registered in `Scripts/Worlds/WorldRegistry.cs`; a world scene needs a floor with collision at y = 0, a `WorldEnvironment` and a `CabinetSpot` for each place where a cabinet can stand. See [docs/creating-rooms.md](creating-rooms.md).

The arcade room and the midnight grid react to the game: the light goes down and the neon up during a song, with a short warm glow on the result. Turn it off with **Room reacts to the game** on the Room page. It needs a profile for the game on your PC. [docs/game-state.md](game-state.md) explains how to make one, and how rooms and cabinets use the game state for their own light and animation.

The worlds' textures and the decoration cabinet's mesh are original and generated by `tools/generate-room-assets.gd`.

## Avatars

XRCade shows you as a built-in figure, or as a VRM avatar (0.x and 1.0). On the **Player** page of the settings, tab **Avatar**, press **Browse…** for the official list, or **Import…** and pick a `.vrm` file, or drop one on the desktop window. The new avatar is worn when it is ready; the old one stays until then. Change it on the same page whenever you like, also during a game.

- Players in your room see your avatar. XRCade sends them the file, so only use avatars whose terms allow that. Point at an avatar's card to see its author and licence. See [docs/playing-together.md](playing-together.md#avatars).
- **Your height** sets the size, so that the avatar's eyes are where yours are.
- **See your own body** shows it to you without the head. Cameras and other players see all of it.
- A file may have up to 100 MB. Files that are damaged or refer to other files are refused.

Back, arms, legs and steps are worked out from the headset and the controllers. Fingers follow trigger and grip, the mouth follows your voice. An avatar with very short arms cannot reach everything you reach.

**Body trackers** hold hips, chest, feet, knees and elbows. Give them these roles in SteamVR; programs that act like such trackers work as well. Then press **Calibrate** on the **Body** tab, stand upright and look ahead for five seconds. Do it again when a tracker has moved on your body, and after each start. They move VRM avatars, not the built-in figures.

## Settings

There is one settings panel. It stands beside a cabinet, on its left where there is room.

| To | In VR |
|---|---|
| Open or close it | Press the menu button, or hold **B / Y** for a second (for controllers whose menu button belongs to the system). It opens in front of you, or beside you when a cabinet is in the way. When closed, a small **Settings** button stays at its usual place |
| Use it with your hand | Touch it. A ring on the panel shows where you will press |
| Use it from a distance | Point a controller at it and pull the trigger. The laser only shows while you point at a menu |
| Scroll | Drag the page, or push the stick up or down while pointing at it |
| Move it | Hold the bar below it: laser and trigger (stick pushes it away or pulls it closer), or hand and grip |

On the PC screen, click the cog in the corner or press **F8** to open the same settings for the mouse, also while somebody plays in the headset. The × beside the cog hides it, and **F8** brings it back. With a headset they open in the main window together with the spectator, and in a window of its own while the spectator is off.

Without a headset, click it with the mouse and scroll with the wheel. A **?** beside a setting shows help. It opens on the first cabinet's page, and the cabinets come before the other pages:

- **Cabinets:** which cabinet stands in which place of the room, import of new ones, and the update channel and updates (Updates).
- **Room:** the room around the cabinets and import of new ones (Rooms); its brightness, ambient light, and whether it reacts to the game, and the settings of an imported room (Room settings). See [Worlds](#worlds).
- **Sound:** game sound off, simple or room; volume, mute and hearing distance; pausing games you walk away from; and in Room mode sound delay and room effects. See [Sound](#sound).
- **Cards:** your player cards (see [Player cards](#player-cards)).
- **Player:** your name, a built-in figure or VRM avatar, avatars of other players (Avatar); its colours and size (Colours); your height, own body, body trackers, view height (Body), see [Avatars](#avatars); walking speed and stick, stick dead zone, turning (Movement); hand ball size, touch area size, controller vibration and feel of the notes, with the hand position, sticky hands and the touch checks per second in groups (Hands); size and distance of the menu, hold B / Y to open it (Menu).
- **Play together:** open or join a room and the players in it (Friends); room password, local network, in-store connect, room service (Connection); cabinets, sound and pictures of shared games (Shared games), with more rows in the groups **Playing on one cabinet** and **Screens beside each other**. See [docs/playing-together.md](playing-together.md).
- **Voice:** microphone, device, volume, talk always or while held (Microphone), with the activation level, noise suppression and the button in a group **Advanced**; volume and hearing distance of the others (Other players).
- **Graphics:** presets, edge smoothing, resolution, headset refresh rate (Quality), with model detail, foveated rendering and V-Sync in a group **Advanced**; glow and contact shadows (Effects), with their fine tuning in a group **Fine tuning**; look, exposure, brightness, contrast, saturation (Colours); dark corners, film grain and colour fringes for the desktop picture only (Desktop lens). [docs/performance.md](performance.md) lists what each one costs.
- **Spectator:** smoothed first- or third-person desktop camera (shown in the main window while in VR), up to four third-person cameras in the room to grab and move (a short press on one selects it), settings button on the PC screen, field of view, desktop frame limit.
- **MaiDXR** (when loaded): see [its repository](https://github.com/xrcadeproject/maidxr-cabinet).
- **WACVR** (when loaded): see [its repository](https://github.com/xrcadeproject/wacvr-cabinet).

### Sound

The **Sound** page has these rows for every game:

| Row | Default | What it does |
|---|---|---|
| Game sound | Simple | **Off**, **Simple** or **Room** |
| Mute games | Off | Silences game sound in Simple and Room |
| Volume | 100% | Volume of game sound in Simple and Room |
| Hearing distance | 6 m | Distance at which a game can still be heard, 1.5 to 20 m |
| Pause games you walk away from (experimental) | Off | Stops a game after it has been out of hearing |
| Pause after | 20 s | Wait before pausing, 5 to 120 s; shown when pausing is on |

**Simple** changes only the volume of the game's program in Windows as you walk away. Windows and other programs stay as they are, and the game gets its own volume back when XRCade closes or crashes.

**Room** plays the game's sound through XRCade's own engine from the cabinet, with **Sound delay** (0 to 150 ms, 0 at first) and the group **Room effects**: **Room** (**Off**, **Small room**, **Arcade** or **Large hall**; **Arcade** at first), **Reverb** (50% at first), **Bass** (0 dB at first) and **Speaker width** (100% at first). The game stays silent in Windows while XRCade plays it. A game that Room cannot take over keeps **Simple**, with a line on the page, and changes to **Room** by itself when it can. A game that was already playing its sound before XRCade started keeps **Simple** until it is started again.

With pausing on, a game out of hearing for **Pause after** seconds stops with its last picture dimmed and a pause sign on each main screen, and goes on when you come back. It is left alone while another player uses, watches or stands near it, while it is linked or its sound is shared, while the spectator camera shows it, during its first minute, and while the start screen, play lock or the cabinet's **Play** tab is open. XRCade continues a paused game when it closes or crashes, when the setting is turned off, and when the room or cabinet changes. It does not work properly during a song: the song can skip.

### Cabinet page

A cabinet's page leads with **Play**: whether its game is off, starting, running or stopping, the button to start or stop it, and the game's buttons. **Look** sets the picture and the lights, **Touch** the touch cells, hands and vibration. **Setup** holds the program, the start file and the custom resolution, then groups that open when pressed: **Card reader**, **Button keys**, **I/O board** and **Advanced**, with the English number format, the capture frame limit and the serial port speed.

Settings that few players need are in such groups on the Player, Graphics, Voice, Play together and Cabinets pages too. A group opens with a press and stays as you left it while XRCade runs.

### Custom resolution

A cabinet can resize the game's window. The rows are on the cabinet's page, tab **Setup**, directly below **Start file**.

| Cabinet | 50% | 75% | 100% | 200% | 400% |
|---|---|---|---|---|---|
| WACVR | 540 × 960 | 810 × 1440 | 1080 × 1920 | 2160 × 3840 | 4320 × 7680 |
| MaiDXR | 1080 × 960 | 1620 × 1440 | 2160 × 1920 | 4320 × 3840 | 8640 × 7680 |

**Custom resolution** is off at first: the game keeps the size its own files or start file give it. With it on, **Resolution** is a slider up to 400%, from 10% for MaiDXR and from 45% for WACVR, which cuts its picture off when it is smaller, and the row shows the size the game gets. 50% and 75% suit a slow PC. 200% and 400% need a strong graphics card.

XRCade resizes the window of the running game and leaves its files and start file alone. It sets the size about a second after the game's window appears, also when you started the game from Windows. While the game runs, the size changes once the slider has rested for a moment, never while it moves. Switched off, the game gets its own size the next time it starts.

For MaiDXR, use **Screen layout** *Automatic* or *Split*, so each player keeps their own half.

### Touch

These rows are on the **Player** page, tab **Hands**. Whether hands stop at a cabinet is a setting of that cabinet, on its own page.

| Row | Default | What it does |
|---|---|---|
| Touch area size | 4 cm | Width of the spot that touches glass. **Point** (0 cm) touches only where the hand meets the surface |
| Hands stick to notes (experimental) | Off | Keeps a hand on a button or cell while the game has a note there. Pull away to let go. Hands stop at every cabinet while this is on |
| Let go after | 2 cm | How far to pull away from a tap before the hand lets go |
| Let go of holds after | 6 cm | How far to pull away from a hold before the hand lets go |

The last three rows sit in the group **Sticky hands**.

### Vibration

**Controller vibration**, **Vibration strength** and **Feel the notes** are on the **Player** page, tab **Hands**. **Vibration length** sits in the group **Advanced** there.

| Row | Default | What it does |
|---|---|---|
| Controller vibration | On | Turns all controller vibration on or off |
| Vibration strength | 100% | Scales the strength of every vibration |
| Vibration length | 100% | Scales the length of every impact |
| Feel the notes | On | Adds a vibration for a note hit, a hum while a note is held, and a pulse when the hold ends |

Sticky hands also add resistance while you pull and a pulse when the hand comes off. All of these need **Controller vibration** on.

**Fit to the opening** finds the round play field in the captured picture and places it in the cabinet's opening, whatever window size or scaling the game uses. The cabinet knows where the play field sits in a 9:16 picture, so it is in place from the first frame and after each change of the window size; the search only corrects a game that uses another layout. Off, the picture keeps its fixed place. The **statistics banner** above the WACVR cabinet shows what a game draws below its play field while a song plays; it stays closed when the game draws nothing there.

### 3D depth (experimental)

Both cabinets have the same two rows on the **Look** tab, off by default.

**WACVR**

| Row | Default | What it does |
|---|---|---|
| 3D effect (experimental) | Off | During a song the picture goes back behind the glass as a measured tunnel; in every other screen its flat picture is shown as layers |
| Depth | 100% | How far the picture goes back behind the glass. For the layers, 100 % is 30 cm. 20 to 150 %, steps of 10 |

**MaiDXR**

| Row | Default | What it does |
|---|---|---|
| 3D effect (experimental) | Off | The picture is taken apart into at most five fixed layers that go back behind the glass, the background farthest |
| Depth | 30 cm | How far the background goes back behind the glass. 5 to 60 cm, steps of 5 |

When two players use MaiDXR side by side, each half of the picture gets its own layers. **Depth** is greyed out while the effect is off. MaiDXR's layers stay off while another player's game shows on the cabinet. Nothing comes out of the glass. Other players in the room see the flat picture.

To change a button's key, press it on the PC keyboard while the key dialog is open, or pick it there.

Press a text field to open the **on-screen keyboard**; a field for numbers opens a number pad. The PC keyboard works too. The keyboard has Latin letters, digits and signs.

**English number format** (Setup > Advanced of a cabinet) helps games that freeze or misread their songs when Windows writes numbers with a decimal comma. It only changes what the game sees, takes effect the next time the game starts, and is on by default for MaiDXR.

Everything is saved to `%APPDATA%\Godot\app_userdata\xrcade\settings.json` (sections `player`, `sound`, `cards`, `avatar`, `play`, `voice`, `graphics`, `spectator`, `world`, `cabinets`, `washer`, `ring`). Only changed values are written; delete the file, or press **Reset** and confirm, to get the defaults back. Edit it by hand only while XRCade is closed.

The cabinets' test, service, coin and side box buttons are in the menu, on the **Play** tab of the cabinet's page. A key stays down for as long as you hold its button, for service menus that need a long press. Their keys are on **Setup > Button keys**.

**Play lock** closes the menu and stops stick movement, and the buttons on **Play** that hold a key are off, as is **Stop game**. Its button has its own area below the pages of the menu, in reach from every page. When the menu is closed it stands beside the **Settings** button, and stays there while play lock is on: hold it for a moment to unlock. See [docs/cabinet-features.md](cabinet-features.md) for the full feature list.
