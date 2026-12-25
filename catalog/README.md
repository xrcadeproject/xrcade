# The list of cabinets, rooms and avatars

"Browse…" in XRCade shows what is in [list.json](list.json) on the main branch of this repository. The files themselves
stay with their makers, for example as a release on GitHub.

To add yours, open a pull request with one entry:

```json
{
  "type": "cabinet",
  "id": "neon",
  "name": "Neon",
  "author": "Your name",
  "version": "1.0.0",
  "min_api": 3,
  "description": "One short sentence.",
  "url": "https://github.com/you/neon/releases/download/v1.0.0/neon.xrcade",
  "sha256": "the SHA-256 of the file, 64 characters",
  "size": 12345678
}
```

- `type` is `cabinet`, `room` or `avatar`. `id`, `name`, `author`, `version` and `min_api` are the same as in the
  package's manifest. An avatar is a VRM file and needs no `min_api`.
- `url` starts with `https://`. `size` is in bytes.
- PowerShell shows the SHA-256 with `Get-FileHash neon.xrcade`. XRCade refuses a file that does not match.
- A new version is a new file with a new address, `version`, `sha256` and `size`.
- Only things you may share: no game files, logos or artwork of others.

XRCade checks every file again before the import and asks the player when it contains scripts. An entry in this list does
not mean that somebody has read those scripts.
