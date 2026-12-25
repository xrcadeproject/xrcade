<#
.SYNOPSIS
  Builds the camera hook (unless -NoBuild) and runs the end-to-end harness against camera_test_app.exe.
  Does not touch real games. Exit code 0 = all checks passed.
#>
param([switch]$NoBuild)
$ErrorActionPreference = "Stop"
$root = Split-Path $PSScriptRoot -Parent
if (-not $NoBuild) { & "$root/build.ps1" }
dotnet run -c Release --project "$PSScriptRoot/harness" -- "$root/build/Release/camera_test_app.exe" `
    "$root/bin/xrcade_camera_hook.dll" "$root/../serial_hook/bin/xrcade_serial_hook.dll"
exit $LASTEXITCODE
