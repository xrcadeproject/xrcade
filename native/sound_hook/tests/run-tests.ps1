<#
.SYNOPSIS
  Builds the sound hook (unless -NoBuild) and runs the end-to-end harness against sound_test_app.exe.
  Uses virtual render devices only, never the default device, and loads no ASIO driver.
  Exit code 0 = all checks passed.
#>
param([switch]$NoBuild)
$ErrorActionPreference = "Stop"
$root = Split-Path $PSScriptRoot -Parent
$repo = Split-Path (Split-Path $root -Parent) -Parent
if (-not $NoBuild) { & "$root/build.ps1" }
dotnet run -c Release --project "$repo/tests/SoundHook.Tests" -- `
    "$root/build/Release/sound_test_app.exe" "$root/bin/xrcade_sound_hook.dll"
exit $LASTEXITCODE
