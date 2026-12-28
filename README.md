<div align="center">

# XRCade

**An open-source arcade for VR. Stand at the cabinet, play your own game on it, alone or with friends.**

[![CI](https://github.com/xrcadeproject/xrcade/actions/workflows/ci.yml/badge.svg)](https://github.com/xrcadeproject/xrcade/actions/workflows/ci.yml)
[![Release](https://img.shields.io/github/v/release/xrcadeproject/xrcade?include_prereleases&label=release)](https://github.com/xrcadeproject/xrcade/releases)
[![Licence](https://img.shields.io/badge/licence-GPL--3.0-blue)](LICENSE)

[Download](https://github.com/xrcadeproject/xrcade/releases) · [Guide](docs/using-xrcade.md) · [Make a cabinet](docs/creating-cabinets.md) · [Contribute](CONTRIBUTING.md)

</div>

![Two cabinets in the arcade room](docs/images/arcade.png)

XRCade puts arcade cabinets into a room around you. It shows the picture of a game that runs on your PC on the cabinet's screen, and passes touches, buttons, cards and lights between the two. It contains no games.

## What it can do

- **Cabinets:** [WACVR](https://github.com/xrcadeproject/wacvr-cabinet) and [MaiDXR](https://github.com/xrcadeproject/maidxr-cabinet) come with it. Add others by pasting a GitHub link; they update inside XRCade.
- **No changes to the game:** picture, touch, serial ports, I/O board and camera are connected while it runs. No virtual serial ports to install. The picture comes through [GPU Capture](https://github.com/xiaopeng12138/godot-gpu-capture), an open-source Godot add-on of its own.
- **Rooms** that react to the song, and rooms made by others.
- **Playing together** in the local network or over the internet, with voice and passwords. Everybody plays their own game, or one PC shares its cabinet.
- **Avatars:** built-in figures or your own VRM file, with body trackers.
- **Player cards** that you hold to the card reader.
- **Without a headset** as well, with mouse and keyboard.

Playing together between two PCs, body trackers and VRM bodies have only been tried in tests so far. [Tell us](https://github.com/xrcadeproject/xrcade/issues/new/choose) how they work for you.

## Start

You need Windows 10 or 11 with 64 bit, a graphics card that can run VR, a headset with an OpenXR runtime (SteamVR, Meta or another one), and a game you own.

1. Download the zip from the [releases](https://github.com/xrcadeproject/xrcade/releases) and unpack it. If there is none yet, [build it yourself](#build-it-yourself).
2. Start `XRCade.exe`, choose a room and your cabinets, and enter.
3. The settings panel opens on the first cabinet's page. Press **Choose game…** there and pick your game.
4. Start the game as always, after XRCade. From the next time on, **Start game** on the tab **Play** does it from the headset.

The menu button opens the settings in VR, **F8** on the PC. Everything else is in the [guide](docs/using-xrcade.md).

## Add a cabinet or room

Open **Cabinets** or **Room** in the settings, choose **Add from GitHub** and paste the link of its repository. **Browse…** shows the [official list](catalog/README.md).

> [!WARNING]
> Cabinets and rooms made by others contain scripts that run on your PC. XRCade checks them and refuses what reaches files, programs or the network, but no check finds everything. Install only from people you trust. [What is checked](docs/package-sources.md).

To make your own, you need Godot and GDScript, no change to XRCade. Start with [creating a cabinet](docs/creating-cabinets.md) or [a room](docs/creating-rooms.md).

## Build it yourself

With Git and the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0), in PowerShell:

```powershell
git clone https://github.com/xrcadeproject/xrcade.git
cd xrcade
$godot = ./tools/setup-godot.ps1 -Folder ../godot -Template
./tools/get-cabinets.ps1 -Folder build/cabinets
dotnet build
& $godot --headless --path . --import
./tools/build-release.ps1 -Godot $godot -Templates ../godot -Cabinets build/cabinets
```

XRCade is then in `build/XRCade`. The export template is a download of 1.2 GB. To work on XRCade, read [CONTRIBUTING.md](CONTRIBUTING.md).

## Documentation

| | |
|---|---|
| [Using XRCade](docs/using-xrcade.md) | Cabinets, cards, rooms, avatars, settings |
| [Playing together](docs/playing-together.md) | Friends, voice, sharing a cabinet |
| [Your own room service](server/rooms/README.md) | For rooms over the internet |
| [All documents](docs/README.md) | For makers of cabinets and developers |
| [Changelog](CHANGELOG.md) | What is new |

Questions and problems: [SUPPORT.md](SUPPORT.md). Security: [SECURITY.md](SECURITY.md).

## Credits

The two cabinets are based on earlier open-source VR arcade simulators, both by [xiaopeng12138](https://github.com/xiaopeng12138) and contributors:

- [WACVR](https://github.com/xiaopeng12138/WACVR) (GPL-3.0), [credits](https://github.com/xrcadeproject/wacvr-cabinet/blob/main/CREDITS.md)
- [MaiDXR](https://github.com/xiaopeng12138/MaiDXR) (MIT), [credits](https://github.com/xrcadeproject/maidxr-cabinet/blob/main/CREDITS.md)

## Licence

XRCade is free software under the [GNU General Public License 3.0](LICENSE). Libraries and add-ons keep their own licences, see [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md) and the folders in `addons/`. XRCade is a fan project. It is not connected with the makers of any game.
