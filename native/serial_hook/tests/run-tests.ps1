<#
.SYNOPSIS
  Builds the serial hook (unless -NoBuild) and runs the end-to-end harness against serial_test_app.exe.
  Does not touch real games. Exit code 0 = all checks passed.
#>
param([switch]$NoBuild, [string]$Only = "")
$ErrorActionPreference = "Stop"
$root = Split-Path $PSScriptRoot -Parent
if (-not $NoBuild) { & "$root/build.ps1" }
$app = "$root/build/Release/serial_test_app.exe"
$dll = "$root/bin/xrcade_serial_hook.dll"
dotnet run -c Release --project "$PSScriptRoot/harness" -- --app $app --dll $dll @(if ($Only) { "--only", $Only })
exit $LASTEXITCODE
