# Commit guide

## Before committing

1. `dotnet build` passes with no new warnings.
2. Godot opens the project (or `--headless --import`) with no new script or scene errors.
3. You ran the thing you changed (scene, cabinet, tool) at least once.
4. `git status` shows only files that belong to this change. Never commit:
   - `.godot/`, `.mono/`, `bin/`/`obj/` of the C# build, `native/**/build/`
   - Godot's `~*.dll` copies of GDExtension libraries
   - logs, screenshots, local test scenes
   - secrets, tokens, personal paths in config files
5. Binary changes (DLLs, models, textures) are intentional and as small as possible. Prebuilt DLLs are committed only from a release build and say where they came from in the commit body.

## One change per commit

A commit does one thing that can be reviewed and reverted on its own: a feature, a fix, a refactor, a dependency update. Don't mix a refactor with a behaviour change, or reformatting with real edits. Moving/renaming files goes in its own commit so history follows them.

## Message format

```
<Subject: imperative, capitalised, no trailing period, at most 72 characters>

<Body: why the change was needed and what it does, wrapped at 72
characters. Mention user-visible effects, limits and how it was
tested. Leave it out only for trivial changes.>

<Trailers, e.g. Fixes #12, Co-Authored-By: ...>
```

Subject examples:

- `Add WACVR cabinet with touch and LED serial`
- `Fix crash when the LED board port is missing`
- `Hook game serial ports instead of com0com`
- Not: `Update main.tscn`, `fix`, `WIP`, `changes`

Name the area when it helps: `MaiDXR: Map test and service buttons to keys`.

No real game, maker, loader or executable names in messages or branch names (see the rules in
[CLAUDE.md](../CLAUDE.md)): write "WACVR", "MaiDXR" or "the game".

## Branches and pull requests

- Work on a branch: `feat/<topic>`, `fix/<topic>`, `chore/<topic>`, `docs/<topic>`. `main` only receives merged pull requests.
- Keep branches short-lived; rebase on `main` before opening a pull request.
- The pull request description says what changed, why, how it was tested, and anything left for later.
- The checklist and the form of the description are in [ai-agents.md](ai-agents.md#commit-and-pull-request).
- Push only when the change is ready to share; never force-push `main`.

## Versioned dependencies

- GPU Capture: change the version only with `tools/install-gpu-capture.ps1 -Version <v>` and commit the addon and `tools/gpu-capture.version` together: `Update GPU Capture to <v>`.
