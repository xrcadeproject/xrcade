# Version numbers

XRCade, every cabinet and every room has its own version number. They count separately: a cabinet can be at 1.4.0 while XRCade is at 0.3.0.

## The form

Always three numbers, `MAJOR.MINOR.PATCH`, as in [Semantic Versioning](https://semver.org).

| Number | Goes up for | From 1.4.2 to |
|---|---|---|
| MAJOR | Something players or cabinet makers rely on stops working or is gone | 2.0.0 |
| MINOR | Something new, everything old still works | 1.5.0 |
| PATCH | Only fixes | 1.4.3 |

- The numbers after the one that goes up start at 0 again.
- 1.9.0 is followed by 1.10.0.
- A release takes the biggest step any of its changes needs.
- Before 1.0.0, MINOR may break something too. The changelog then says what and how to change over.
- A published version is never changed or used again. A mistake is fixed in the next one.

## Which number for which change

The type of the [commits](COMMITTING.md) since the last release tells it:

| Commits | XRCade before 1.0.0 | From 1.0.0 on, and cabinets |
|---|---|---|
| With `!`, such as `feat(packages)!:` | MINOR | MAJOR |
| `feat` | MINOR | MINOR |
| `fix`, `perf` | PATCH | PATCH |
| Only `docs`, `test`, `ci`, `chore`, `build`, `refactor` | No release needed | No release needed |

For a cabinet or a room, these need MAJOR: a setting that loses its saved value, another `id` of a control or COM port that players have set up, less than before on the same PC. A higher `min_api` needs MINOR at least.

The `id` in `manifest.json` never changes. For XRCade, another id is another package.

## Previews

A preview is called `0.2.0-preview.3`: the third preview on the way to 0.2.0. It is older than 0.2.0. The workflow counts by itself, nobody writes these numbers.

## Where the number is

| What | Place |
|---|---|
| XRCade | `config/version` in `project.godot`, nowhere else |
| A cabinet or a room | `version` in `manifest.json`, nowhere else |
| A release | The tag `v` and the number, such as `v0.2.0` |
| What changed | A part in `CHANGELOG.md` with the same number |

Do not raise the number in a normal change. The release workflow writes it, see [releasing.md](releasing.md). Only set it by hand when the next release takes a bigger step than the previews show, for example from 0.2.1 to 0.3.0:

```powershell
./tools/set-version.ps1 -Version 0.3.0 -Project project.godot
```

## Numbers that count on their own

These are whole numbers and go up by one. They have nothing to do with the version of XRCade.

| Number | Goes up when | Place |
|---|---|---|
| `XRCade.ApiVersion` | A release adds something to the API for cabinets and rooms. Once for each release, not for each change | `Scripts/Api/XRCadeApi.cs`, table in [api.md](api.md) |
| `min_api` | The cabinet uses something of a newer API | `manifest.json` of the cabinet |
| `format` | XRCade of today could not read the file any more | `manifest.json`, `xrcade.json`, `xrcade-app.json`, the catalog |
| Version of a shared memory or pipe | Its layout changes, a game may still run with the old DLL | The hook in `native/` and its counterpart in `Scripts/` |

## Dependencies

GPU Capture and Godot are fixed to one version, in `tools/gpu-capture.version` and `tools/setup-godot.ps1`. The cabinets that go along with XRCade are in `tools/cabinets.json`, always as releases, never as previews.
