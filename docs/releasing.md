# Releasing

## XRCade

1. Wait until `main` passes [CI](https://github.com/xrcadeproject/xrcade/actions/workflows/ci.yml).
2. Put the versions of the cabinets that go along into `tools/cabinets.json`.
3. In a pull request `chore: release 0.2.0`: set `config/version` in `project.godot`, and rename **Unreleased** in `CHANGELOG.md` to `[0.2.0] - <date>` with an empty **Unreleased** above it.
4. After the merge, tag it:

```powershell
git switch main
git pull
git tag v0.2.0
git push origin v0.2.0
```

The [Release workflow](../.github/workflows/release.yml) checks that tag, version and changelog agree, builds XRCade, and prepares a draft on the [releases page](https://github.com/xrcadeproject/xrcade/releases) with the zip, `SHA256SUMS.txt` and the changelog's part. It also signs where the zip was built: `gh attestation verify <zip> --repo xrcadeproject/xrcade`.

5. Download the zip from the draft, try it in a headset, and press **Publish release**.

A version with a hyphen, such as `0.2.0-beta.1`, becomes a pre-release.

## A cabinet

In its repository: set `version` in `manifest.json`, add a part to `CHANGELOG.md`, commit, then tag `v<version>` and push the tag. The release appears without a draft, and XRCade offers the update to players. This works the same for cabinets made by others, see [package-sources.md](package-sources.md).

A cabinet that needs a new `XRCade.ApiVersion` comes after the XRCade version that has it.

## Numbers

[Semantic Versioning](https://semver.org): the last number for fixes, the middle one for new things, the first one when something players or cabinet makers rely on stops working. Before 1.0.0 the middle number may do that too. `XRCade.ApiVersion` counts on its own, by one, whenever the API gets something new.
