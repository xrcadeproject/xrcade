# Contributing

Bug reports, ideas, code, documentation, cabinets and rooms are welcome.

| I want to | Go to |
|---|---|
| Report a bug or suggest something | [New issue](https://github.com/xrcadeproject/xrcade/issues/new/choose) |
| Make a cabinet or a room | [creating-cabinets.md](docs/creating-cabinets.md), [creating-rooms.md](docs/creating-rooms.md). They live in your own repository, no pull request needed |
| Improve WACVR or MaiDXR | [wacvr-cabinet](https://github.com/xrcadeproject/wacvr-cabinet), [maidxr-cabinet](https://github.com/xrcadeproject/maidxr-cabinet) |
| Report a security problem | [SECURITY.md](SECURITY.md) |

## Set up

You need Windows, Git, the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) and Node.js 22.13 or newer for the tests of the room service.

```powershell
git clone https://github.com/xrcadeproject/xrcade.git
cd xrcade
$godot = ./tools/setup-godot.ps1 -Folder ../godot   # or use your own Godot 4.8 .NET
./tools/get-cabinets.ps1 -Source -Branch dev        # WACVR and MaiDXR into mods/
dotnet build
& $godot --path . --editor
```

The native libraries are in the repository as finished files. To change one you need Visual Studio with C++ and CMake; each has a `build.ps1` in `native/`.

## Change something

1. For larger changes, open an issue first, so that nobody does work twice.
2. Branch from `dev`: `feat/...`, `fix/...`, `docs/...`. The pull request goes to `dev` too, `main` is the last approved state.
3. Read [docs/ai-agents.md](docs/ai-agents.md): where things are, rules, tests. It is for people as well.
4. Run `./tools/test.ps1 -Godot $godot`. The same tests run for your pull request.
5. Commit as [docs/COMMITTING.md](docs/COMMITTING.md) says, for example `fix(cards): keep the card when the game restarts`.
6. Add a line to `CHANGELOG.md` under **Unreleased** if players or cabinet makers notice the change. Leave the version number alone, [docs/VERSIONING.md](docs/VERSIONING.md) says when it goes up.

Two rules that surprise people: no names of games, makers or loaders anywhere in the repository, and no game files.

## Licence

XRCade is [GPL-3.0](LICENSE). What you contribute is under the same licence. Name the source and licence of anything you did not make yourself in [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).
