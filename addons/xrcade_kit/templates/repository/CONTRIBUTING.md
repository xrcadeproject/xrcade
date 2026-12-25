# Contributing to __NAME__

## Change something

1. Get the [XRCade project](https://github.com/xrcadeproject/xrcade) and clone this repository into its folder `mods/__ID__`.
2. Work on a branch: `feat/<topic>`, `fix/<topic>` or `docs/<topic>`.
3. Try it in XRCade, then open a pull request that says what changed, why, and how you tested it.

## Commits

One change for each commit. The message is a [Conventional Commit](https://www.conventionalcommits.org/en/v1.0.0/):

```
<type>(<area>): <what it does, lower case, at most 72 characters>

<why, and what players notice>
```

Types: `feat`, `fix`, `perf`, `refactor`, `docs`, `test`, `build`, `ci`, `chore`. The area can be left out. A `!` before the colon marks a change that breaks something players have set up. Example: `fix(touch): keep the cells lit while a finger rests`.

## Version numbers

Three numbers, `MAJOR.MINOR.PATCH`. The biggest change since the last release decides:

| Change | Number |
|---|---|
| Something players rely on is gone or loses its settings (`!`) | MAJOR |
| Something new (`feat`), or a higher `min_api` | MINOR |
| Only fixes (`fix`, `perf`) | PATCH |

Do not raise `version` in `manifest.json` yourself, the release workflow does it. Never use a published number again. Everything on `main` is published as a preview, such as `1.0.1-preview.1`.

What players notice gets a line below `## Unreleased` in `CHANGELOG.md`. The long form of these rules: [commits](https://github.com/xrcadeproject/xrcade/blob/main/docs/COMMITTING.md), [version numbers](https://github.com/xrcadeproject/xrcade/blob/main/docs/VERSIONING.md).
