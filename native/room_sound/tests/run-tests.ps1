<#
.SYNOPSIS
  Builds the room sound DLL and the sound hook (unless -NoBuild) and runs the tests that need both.
  Uses virtual render devices only, never the default device, and skips what needs one when there is none.
  Exit code 0 = all checks passed.
#>
param([switch]$NoBuild)
$ErrorActionPreference = "Stop"
$root = Split-Path $PSScriptRoot -Parent
$repo = Split-Path (Split-Path $root -Parent) -Parent
if (-not $NoBuild) {
    & "$root/build.ps1"
    & "$repo/native/sound_hook/build.ps1"
}
$failed = 0
foreach ($project in "RoomSound.Tests", "RoomMode.Tests") {
    dotnet run -c Release --project "$repo/tests/$project"
    if ($LASTEXITCODE) { $failed++ }
}
exit [int]($failed -gt 0)
