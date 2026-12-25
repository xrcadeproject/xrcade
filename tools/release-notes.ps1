<#
.SYNOPSIS
  Checks that a tag, the version in project.godot and CHANGELOG.md agree, and prints the changelog's part of it.
.EXAMPLE
  ./tools/release-notes.ps1 -Tag v0.2.0
  ./tools/release-notes.ps1 -Unreleased
#>
param([string]$Tag = '', [switch]$Unreleased)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
if ($Unreleased) {
    $changelog = Get-Content (Join-Path $root 'CHANGELOG.md') -Raw
    ([regex]::Match($changelog, '(?ms)^## \[Unreleased\][^\n]*\n(.*?)(?=^## |^\[|\z)').Groups[1].Value).Trim()
    return
}
if (-not $Tag) { throw 'Give -Tag or -Unreleased' }
$version = [regex]::Match((Get-Content (Join-Path $root 'project.godot') -Raw), '(?m)^config/version="([^"]+)"').Groups[1].Value
if ($Tag -cne "v$version") { throw "The tag is $Tag, but project.godot says version $version" }
$notes = [regex]::Match((Get-Content (Join-Path $root 'CHANGELOG.md') -Raw), "(?ms)^## \[$([regex]::Escape($version))\][^\n]*\n(.*?)(?=^## |^\[|\z)").Groups[1].Value.Trim()
if (-not $notes) { throw "CHANGELOG.md has no part for $version" }
$notes
