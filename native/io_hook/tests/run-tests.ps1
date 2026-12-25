<#
.SYNOPSIS
  Builds the I/O board hook (unless -NoBuild) and runs the end-to-end harness against io_test_app.exe.
  Does not touch real games or real USB devices. Exit code 0 = all checks passed.
#>
param([switch]$NoBuild, [int]$StressSeconds = 20)
$ErrorActionPreference = "Stop"
$root = Split-Path $PSScriptRoot -Parent
if (-not $NoBuild) { & "$root/build.ps1" }
dotnet run -c Release --project "$PSScriptRoot/harness" -- "$root/build/Release/io_test_app.exe" `
    "$root/bin/xrcade_io_hook.dll" $StressSeconds "$root/../serial_hook/bin/xrcade_serial_hook.dll" "$root/../state_hook/bin/xrcade_state_hook.dll"
exit $LASTEXITCODE
