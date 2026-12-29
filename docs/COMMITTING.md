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

The form is [Conventional Commits](https://www.conventionalcommits.org/en/v1.0.0/).

```
<type>(<area>): <imperative, lower case, no trailing period, at most 72 characters>

<Body: why the change was needed and what it does, wrapped at 72
characters. Mention user-visible effects, limits and how it was
tested. Leave it out only for trivial changes.>

<Trailers, e.g. Fixes #12, Co-Authored-By: ...>
```

Types: `feat`, `fix`, `perf`, `refactor`, `docs`, `test`, `build`, `ci`, `chore`. The area is optional: `play`, `packages`, `cards`, `avatars`, `ui`, `native`, `rooms`. A `!` before the colon marks a change that breaks cabinets, rooms or settings.
The type also decides the next version number, see [VERSIONING.md](VERSIONING.md).

- `feat(packages): install cabinets from a GitHub link`
- `fix(serial): keep running when the LED board port is missing`
- Not: `Update main.tscn`, `fix`, `WIP`, `changes`

No real game, maker, loader or executable names in messages or branch names (see the rules in
[CLAUDE.md](../CLAUDE.md)): write "WACVR", "MaiDXR" or "the game".

## Branches and pull requests

| Branch | What is there | GitHub makes of it |
|---|---|---|
| `feat/<topic>`, `fix/<topic>`, `chore/<topic>`, `docs/<topic>` | One piece of work, from `dev` | Tests in the pull request |
| `dev` | Finished work for the next preview | A preview, after the tests pass |
| `main` | The last approved state | Releases, by hand |

- Finished work goes to `dev`. It has to work: every push there reaches the players on the preview channel.
- When a preview is approved, `dev` is merged into `main` with a merge commit or fast-forward, never squashed. See [releasing.md](releasing.md).
- Changes of `.github/workflows` go to `main` first and from there into `dev`. GitHub starts previews with the files on `main`, and refuses tags on commits whose workflows differ.
- Keep branches short-lived; rebase on `dev` before opening a pull request. Delete a branch and its worktree after the merge.
- The pull request description says what changed, why, how it was tested, and anything left for later.
- The checklist and the form of the description are in [ai-agents.md](ai-agents.md#commit-and-pull-request).
- Push only when the change is ready to share; never force-push `dev` or `main`.

## Changelog and version

- What players or cabinet makers notice gets a line below **Unreleased** in `CHANGELOG.md`, in the same commit. Write what they see, not how it was done.
- Leave the version number alone. The release workflow raises it with a commit `chore: release <version>`.

## Versioned dependencies

- GPU Capture: change the version only with `tools/install-gpu-capture.ps1 -Version <v>` and commit the addon and `tools/gpu-capture.version` together: `build: update GPU Capture to <v>`.
