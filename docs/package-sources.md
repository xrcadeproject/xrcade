# Where packages come from

Cabinets and rooms are packages, files that end in `.xrcade`. XRCade gets them from three places:

| Place | How | Updates |
|---|---|---|
| A repository on GitHub | **Add from GitHub...** and its address | From the same repository |
| A file | **Import...**, or drop it onto the start-up menu | Import a newer file |
| The folder `cabinets` beside `XRCade.exe` | Installed at the start | With a newer XRCade, and from the official repository |

How to publish your own is in [creating-cabinets.md](creating-cabinets.md#publish-on-github).

## A release

A release has the tag `v<version>`, for example `v1.2.0`, and two files:

- `<id>.xrcade`, the package
- `xrcade.json`, which says what the package is:

```json
{
  "format": 1,
  "type": "cabinet",
  "id": "neon",
  "name": "Neon",
  "author": "Your name",
  "version": "1.2.0",
  "min_api": 3,
  "description": "One short sentence.",
  "file": "neon.xrcade",
  "sha256": "64 characters",
  "size": 12345678
}
```

The exporter writes both files with `--release`. `type` is `cabinet` or `room`. `file` is always `<id>.xrcade`, `size` is in bytes. `description` can be empty. `type`, `id`, `name`, `author`, `version` and `min_api` are the same as in the manifest of the package, or XRCade refuses it. `xrcade.json` is at most 64 KB.

XRCade reads `https://github.com/<owner>/<repository>/releases/latest/download/xrcade.json` and then `releases/download/v<version>/<file>`. It needs no account and does not use the GitHub API. GitHub does not count a pre-release as the latest release, so only players on the preview channel get those.

### Previews

A preview is a pre-release with a version such as `1.3.0-preview.2` and the same two files. For players on the preview channel XRCade also reads `releases/download/preview/xrcade.json`: a pre-release with the fixed tag `preview` that holds a copy of the `xrcade.json` of the newest preview. XRCade takes the higher version of the two channels. `1.3.0` is newer than all of its previews. The [workflow](releasing.md#a-cabinet) makes all of this.

## Updates

XRCade remembers the repository a package was installed from, and takes updates only from there. To change it, remove the package first. The ids `ring` and `washer` belong to `xrcadeproject/wacvr-cabinet` and `xrcadeproject/maidxr-cabinet`. No other repository and no other file can use them.

- **Update channel** on the **Cabinets** page is **Release** or **Preview**. It counts for XRCade itself and for every package. The details of a package can choose another channel for that package.
- Back on **Release**, an installed preview stays until a newer release is out. To go back at once, remove the package and add it again.
- XRCade asks for new versions at most once a day, a few seconds after the start. When it runs from the project in Godot it does not. **Check for updates** on the **Cabinets** page turns this off for all packages. **Check now** in the details of a package asks at once.
- Only the repositories of XRCade and of the installed packages are asked. With **Check for updates** off nothing is contacted by itself.
- XRCade does not replace itself. When a newer version is out, the start-up menu has a button that opens its page on GitHub.
- GitHub sees the address of your PC, as with every visit.
- **Update automatically** is on for official packages and off for all others. Without it, the card says that there is an update.
- An update that can do more than the installed version always asks, also with **Update automatically**. So does one that adds scripts to a package without any.
- An older version than the installed one is refused.
- A package that is in use is replaced at the next start. The old file stays until the new one was loaded. When the new one does not load, XRCade uses the old one again, says so, and does not install that version by itself again.

Of a package beside `XRCade.exe` the newer version is used, that one or the installed one. An official cabinet you removed does not come back by itself. It is in the list of **Import...**.

## What is checked

Before anything of a package is loaded, at the import and again when the installed file has changed:

- The file comes over HTTPS from `github.com` or `githubusercontent.com`. XRCade looks at every redirect itself. One that leads to another repository or another site is an error, so a repository that was renamed has to be added again.
- Size and SHA-256 are the ones in `xrcade.json`.
- All files are in the folder of the package. There is no C#, no DLL, no program and nothing of XRCade is replaced.
- Every script, scene and resource, in text or binary form, uses only what is on a list: the parts of Godot a cabinet needs, and the [API of XRCade](api.md). Anything the check does not know, or cannot read, is refused. There is no "install anyway".

The question before the installation says who it comes from and what it can do. The names mean:

| Text | Parts of the API |
|---|---|
| press keys on this PC | `GameKeys`, `PressArea`, `Area3DToKeyPress` |
| use the game's serial ports | `GameSerialPort`, `SerialEndpoint` |
| press buttons and insert coins | `GameIoBoard`, `Area3DToKeyPress` |
| touch the game's screen | `GameTouch`, `TouchScreenArea` |
| watch functions inside the game | `FunctionWatch`, `GameLeds` |
| show the room to the game's camera | `GameCamera` |
| write a card number to the game's card file | `CardReader` |
| show the game to players in your room | `SharedGame` |

## What is not checked

The check makes harm much harder. It is not a wall, and nobody has read the package for you.

- A package can use what the question names, also in a way you do not want. Keys are the strongest: once you have chosen a game, the key goes to the window in front, whichever it is. XRCade never presses the Windows keys or the shortcuts that open the Start menu, the task manager or another window, and sends no keys while a console, the Start menu or the **Run** window is in front.
- `SerialEndpoint` can open a real serial port of the PC. Function watches read inside the game you chose.
- `GameSerialPort.Responder` runs on another thread. The check looks at it like at every other function, so it can do no more than those. A mistake in it can make XRCade crash.
- A package can be slow, loud, ugly or make XRCade hang.
- The check itself, or Godot's readers for pictures, sounds and models, can have mistakes.
- The SHA-256 shows that the file is the one of the release. It does not show who made the release. Somebody who gets into the account of a maker can publish an update.
- When a maker renames an account, somebody else can take the old name. XRCade cannot see the difference.
- In the editor, folders below `mods/` are loaded without the check, because they are your own project.

Do not install cabinets of people you do not trust. Leave **Update automatically** off when you want to look at each update first.

## For developers

`Scripts/Packages/ScriptGuard.cs` is the check. The names of Godot it knows are in `GuardNames.cs`, made by `tools/generate-guard-names.mjs`, and the decisions are in `GuardPolicy.cs`. A public method on a node of `Scripts/Api` with `[GlobalClass]` is open to every package at once. Before you add one, ask what a stranger could do with it. If the answer is more than showing something, give the class an ability in `GuardPolicy`. When the check gets stricter, raise `ScriptGuard.Version`, and installed files are read again.

Two settings are for tests. `packages.github` is the address of a stand-in for GitHub and only takes an `http` address of this PC. `packages.bundled` is the folder in place of `cabinets`, only in the editor.
