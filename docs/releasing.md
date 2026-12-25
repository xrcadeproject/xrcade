# Releasing

There are two channels. Players choose one under **Update channel** on the **Cabinets** page.

| Channel | Version | Made by |
|---|---|---|
| Release | `0.2.0` | You, with **Run workflow** or a tag |
| Preview | `0.2.0-preview.3` | Every push to `main`, or **Run workflow** |

A preview counts towards the next version: the one in the project, or the last release plus one when that one is out already. The 10 newest previews stay, older ones are deleted. The pre-release with the tag `preview` tells XRCade which one is the newest. Do not delete it, and leave immutable releases off in the settings of the repository, because this one changes.

## XRCade

`main` becomes a preview after it passes [CI](https://github.com/xrcadeproject/xrcade/actions/workflows/ci.yml). For a release:

1. Put the versions of the cabinets that go along into `tools/cabinets.json`.
2. Write what is new below **Unreleased** in `CHANGELOG.md`.
3. Try the newest preview in a headset.
4. Open [Release](https://github.com/xrcadeproject/xrcade/actions/workflows/release.yml), press **Run workflow**, choose **release** and type the version, for example `0.2.0`. **Keep a release as a draft** makes it public only when you press **Publish release**.

The workflow builds XRCade, sets `config/version` in `project.godot`, moves **Unreleased** in the changelog to the version, commits both to `main` and tags the commit. The release has the zip, `SHA256SUMS.txt`, `xrcade-app.json` for the check for updates, and the changelog's part. It also signs where the zip was built: `gh attestation verify <zip> --repo xrcadeproject/xrcade`.

When `main` is protected, the workflow cannot commit to it. Then set the version and the changelog in a pull request `chore: release 0.2.0`, and push a tag after the merge. This makes a draft:

```powershell
git switch main
git pull
git tag v0.2.0
git push origin v0.2.0
```

When only the last step failed, use **Re-run failed jobs**. The version is not raised again.

## A cabinet

The same in its repository: a push to `main` makes a preview, and **Actions**, **Release**, **Run workflow** makes a release. Without a version it takes the one in `manifest.json`. The workflow commits the version to the manifest, and to `CHANGELOG.md` when that has a heading **Unreleased**. A tag `v<version>` that matches the manifest works too. XRCade offers the update to players of the channel. This works the same for cabinets made by others, see [package-sources.md](package-sources.md).

A cabinet that needs a new `XRCade.ApiVersion` comes after the XRCade version that has it.

## Numbers

[Semantic Versioning](https://semver.org): the last number for fixes, the middle one for new things, the first one when something players or cabinet makers rely on stops working. Before 1.0.0 the middle number may do that too. `XRCade.ApiVersion` counts on its own, by one, whenever the API gets something new.
