<#
.SYNOPSIS
  Builds the touch hook (unless -NoBuild) and runs the end-to-end harness against touch_test_app.exe.
  Does not touch real games. Opens small windows for about a minute without taking the focus.
  -System also tests real Windows touches: they move the mouse pointer and the focus for a moment.
  Exit code 0 = all checks passed.
#>
param([switch]$NoBuild, [switch]$System)
$ErrorActionPreference = "Stop"
$root = Split-Path $PSScriptRoot -Parent
if (-not $NoBuild) { & "$root/build.ps1" }
$more = if ($System) { "system" } else { "" }
dotnet run -c Release --project "$PSScriptRoot/harness" -- "$root/build/Release/touch_test_app.exe" `
    "$root/bin/xrcade_touch_hook.dll" "$root/build/Release/other_hook.dll" $more
exit $LASTEXITCODE
