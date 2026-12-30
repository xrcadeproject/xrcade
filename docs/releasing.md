# Releasing

There are two channels. Players choose one under **Update channel** on the **Cabinets** page.

| Channel | Version | Made by |
|---|---|---|
| Release | `0.2.0` | You, from `main`, with **Run workflow** or a tag |
| Preview | `0.2.0-preview.3` | Every push to `dev`, or **Run workflow** on `dev` |

A preview counts towards the next version: the one in the project, or the last release plus one when that one is out already. The 10 newest previews stay, older ones are deleted. The pre-release with the tag `preview` tells XRCade which one is the newest. Do not delete it, and leave immutable releases off in the settings of the repository, because this one changes.

## XRCade

`dev` becomes a preview after it passes [CI](https://github.com/xrcadeproject/xrcade/actions/workflows/ci.yml). For a release:

1. Try the newest preview in a headset.
2. On `dev`, put the versions of the cabinets that go along into `tools/cabinets.json` and write what is new below **Unreleased** in `CHANGELOG.md`.
3. Merge `dev` into `main`, without squashing. The cabinets' `dev` into their `main` goes first when XRCade's tests need it.
4. Open [Release](https://github.com/xrcadeproject/xrcade/actions/workflows/release.yml), press **Run workflow**, keep the branch `main`, choose **release** and type the version, for example `0.2.0`. **Keep a release as a draft** makes it public only when you press **Publish release**.
5. Merge `main` back into `dev`, so that `dev` has the commit with the version.
6. Bring the [website](https://github.com/xrcadeproject/xrcadeproject.github.io) up to date. An AI agent does this as part of every release: it goes through what changed since the pictures of the website were made, renders them again when something looks different, and corrects what the page says. The steps are in the `AGENTS.md` of that repository. Not for previews.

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

The same in its repository: a push to `dev` makes a preview, and **Actions**, **Release**, **Run workflow** on `main` makes a release. Cabinets made by others may do without `dev` and make previews from `main`, as the template does. Without a version it takes the one in `manifest.json`. The workflow commits the version to the manifest, and to `CHANGELOG.md` when that has a heading **Unreleased**. A tag `v<version>` that matches the manifest works too. XRCade offers the update to players of the channel. This works the same for cabinets made by others, see [package-sources.md](package-sources.md).

A cabinet that needs a new `XRCade.ApiVersion` comes after the XRCade version that has it.

## Numbers

Which number a release gets is in [VERSIONING.md](VERSIONING.md).
