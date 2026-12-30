# Playing together

Players in one room see each other, talk, and play. The "Together" page of the settings shows who is there.

## Which way for which game

| You want | Who runs the game | How |
|---|---|---|
| MaiDXR, two players, same house | One PC | XRCade alone. The other PC gets the picture, the sound and the lamps, and sends its touches |
| MaiDXR, two players at **one** cabinet, over the internet | Both PCs | [Mai cross connect](#mai-cross-connect). One copy of the game plays 1P, the other one 2P |
| **Several** cabinets of one game, as in one store: WACVR with up to four, MaiDXR with two and up to four players | One PC per cabinet | [In-store connect](#in-store-connect), part of XRCade |

Players who each have their own cabinet and game need nothing of this. See [Screens of the others](#screens-of-the-others).

XRCade also shows a shared MaiDXR over the internet as a compressed picture. It is good for watching. For playing, the way
there and back is too long.

## Rooms

**Local network.** Nothing to set up. XRCade looks for a room at the start and joins it, or opens one. Allow XRCade in the
Windows firewall when it asks (UDP 47630 to 47640, and the port of the picture).

**Over the internet.** Press "Open" at "Room for friends" on the "Together" page. There are three ways in:

- **Room code.** Eight digits, and a password. The others press "Enter code…" at "Join a room" and type them, or copy the text
  you sent and press "Paste". A copied text brings the password with it.
- **Open to all.** The room shows in the list behind "Browse…" at "Open rooms", with your name and the names of your cabinets.
  This takes the password away. Strangers can come in and hear you. You can mute players, and as the host send them out.
- **Invitation.** A text for one friend, who sends a reply back. It works without any server of XRCade, and without a password. "Paste" takes it as well.

**Password.** Every new room gets six random digits. On the "Connection" tab you can choose your own password (4 to 32
characters) or none. "Change…" beside the password changes it for the open room, and players who are in stay in. The password goes neither to the
room service nor over the line: the guest's PC proves that it knows it. Rooms in the local network have none.

The PCs talk to each other directly. For that they learn each other's internet address, so only join people you trust with it.
XRCade's room service introduces them and forgets the room minutes after it closes. Voice, pictures and games never go through it.
You can [run your own](../server/rooms/README.md), free on Cloudflare or on a server of yours, and enter its address at "Room service" on the "Connection" tab.
Public STUN servers tell each PC its address. No port has to be opened. Some routers, mostly in companies and mobile networks,
change the port for every connection. Two players who both sit behind one of those cannot meet, because XRCade has no server that passes everything on.

All PCs need the same version of XRCade.

**Places.** In a shared room, the player who opened it keeps one layout for everyone. Every player's cabinets get a place of their own, and moving a place moves it for all players. You cannot move another player's place. A guest's places are not saved; places a guest adds are removed when the guest leaves, and each guest gets their own layout back when the shared room ends.

**Voice.** The microphone is off until you switch it on: on the "Voice" page, with the microphone beside "Lock" in the menu,
with X on the left controller (A on an Index), or with V on the PC keyboard. The "Voice" page also has the device, volume, noise suppression, talking only while the button is
held, and "Hear yourself". "Activation level" is how loud you have to be: the bar above it has to pass the mark.

A small microphone at the lower left of your view shows whether others can hear you: red when it is off, green while you speak.
The same sign above a player's head says it about them. Voices come from the place where the player stands and end at the
"Hearing distance". The "Friends" tab makes a single player louder, quieter or mute, only for you.

## Avatars

Everybody sees the avatar you wear, also when you change it during a game. Until its file has arrived, the others see the
plain body, or the avatar you wore before.

- A PC asks for a file only when it does not have it. It keeps up to 1 GB of avatars of other players and then deletes the oldest.
- Files take what the game leaves over. In the local network that is up to 8 MB per second, and 1 MB while a song plays.
  Over the internet it is 500 KB, and 60 KB while a song plays. An avatar of 10 MB takes about 20 seconds there between songs.
- XRCade checks a file before it uses it. An avatar that does not pass is not shown, the plain body stays.
- "Avatars of other players" on the "Player" page switches them off. Then nothing is fetched either.
- An older XRCade shows the plain body.

## Screens of the others

Everybody in the room can play their own game on their own PC. XRCade puts the cabinet of the other player into your room:
in its shared place, or in a free spot or beside yours when the room has no shared place. You see the player there and a small picture of their game.

- The "Shared games" tab of the "Together" page sets the size (240 to 1080 lines), the pictures per second (5 to 60) and the quality of the picture
  you send. It starts with 480 lines, 15 pictures and medium quality. The picture goes to every viewer separately, so a high setting needs a lot of upload.
- Pictures are only sent to players who can see the cabinet. "Show my screen to others" switches yours off, "Cabinets of other players" theirs.
- The graphics card compresses them (H.264 through Windows, on cards of NVIDIA, AMD and Intel). Without such a card the processor does it.
- When pieces get lost, XRCade repairs the picture from spare ones or asks again, and sends less when the line is full.

## One PC shares MaiDXR

- Host and guest need a graphics card with Vulkan 1.3, and a cable between them. The picture takes about 200 Mbit/s, which is
  too much for most Wi-Fi.
- The game has to be set up for two players, with both screens in its window.
- While a song plays, the guest's own play field gets most of the line and every picture of the game. The other
  field and the upper screens are smaller and slower. In the menus they are sharp and faster again.
- The guest's PC does not need the game. The host sends pictures only to players who watch this cabinet.

## Mai cross connect

One cabinet, two players in different places. Each runs the game on their own PC and logs in there, both while the login is
open. From there they are together for the whole visit: same mode, same number of songs, same songs. Nobody can join
later, and event mode has to be off on both PCs. Both games start a song at the same moment, and each judgement travels as
a result, not as a touch, so distance costs no score.

It is an add-on for MaiDXR only. The switch is "Mai cross connect", off by default. While it is on, in-store connect
leaves the MaiDXR cabinet alone. The add-on and a program for use without XRCade are in
the repository `mai-cross-connect`, with the details in its README. Leave the machine group in the test menu off, it is
for in-store connect.

A PC that runs its own game shows its own game, also when another player in the room shares theirs.

## In-store connect

Different cabinets, each with its own game and player, that play with each other as if they stood in one store. XRCade
makes the games believe that they share a local network and passes their messages on, in the local network and in a
friends' room. The rest is the game's own way to play with other machines.

1. Start XRCade on every PC and meet in one room, then start the games.
2. Start a match in the game, see below.
3. The "Together" page says "linked with" and the names as soon as a game has opened its network ports. WACVR does that
   only while it makes or looks for a room, so nothing is linked at its title.

**WACVR**, up to four machines with one player each:

1. The game must not be set to offline in its own settings file. When it is, "multi play" is grey in the choice of the mode.
   Guests can play as well.
2. Every player chooses "multi play".
3. One player makes a matching room. The others wait until it is open, then join it. Who looks for a room before there is
   one gets a room of their own: close it and join again.
4. Everybody votes for versus or co-op, then chooses the song.

**MaiDXR**, two machines with up to two players each. Tried with one player on each:

1. In the game settings of the test menu, set the machine group to ON on both machines, and make exactly one of them the
   standard machine. The other one takes its settings from it.
2. Start the game on the standard machine first, then on the other.
3. Log in or enter as a guest on both and go to the choice of the song.
4. One player chooses a song and a difficulty. In the menu that follows, they go to the left end, to the recruitment, and
   confirm it.
5. The other player enters the first category and goes one step to the left from its first song. That leads to the folder with the recruited song. They choose it, and then start.
6. The player who recruited goes back to the start entry and starts when the other one is ready. Starting alone leaves the
   other one behind.

For the next song, either of the two can recruit.

The switch is "In-store connect". It does not link MaiDXR while "Mai cross connect" is on. It knows no game: any cabinet whose game plays with other machines on a local network
(UDP or TCP, IPv4) can use it. A cabinet only needs its game program in the settings.

## Add-ons

An add-on is a folder in `addons/` with a scene `xrcade_addon.tscn`. XRCade starts the scene once, below the `AddOns` autoload.

```powershell
./tools/install-addon.ps1 -From ..\mai-cross-connect\dist
```

An add-on is compiled into XRCade, so it is written in C#. It can use the room:

| Member of `PlayRoom.Instance` | What |
|---|---|
| `SendAddOn(name, player, reliable, write)` | Sends a message to a player, 0 for all. `name` is your channel |
| `AddOnReceived` | Player, channel, reader. Check the channel first |
| `Players`, `PlayerJoined`, `PlayerLeft`, `IsShared` | Who is there |
| `AddSettings(rows)` | Rows on the "Together" page |

An add-on that links the game of a cabinet in its own way calls `InStoreConnect.Instance.Claim(cabinet, this)`. In-store
connect then leaves that game alone until `Release`, or until the add-on is removed from the scene.

Messages come from other PCs. Check every length and number before you use it.
