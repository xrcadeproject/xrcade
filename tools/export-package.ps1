<#
.SYNOPSIS
  Tests the cabinet or room in mods/<id> and writes the files of its GitHub release: <id>.xrcade and xrcade.json.
.DESCRIPTION
  Every mods/<id>/tests/*_test.gd runs in Godot without a window and has to end with exit code 0.
.EXAMPLE
  ./tools/export-package.ps1 -Godot C:\Godot\Godot_v4.8-stable_mono_win64_console.exe -Id ring
#>
param(
    [Parameter(Mandatory)][string]$Godot,
    [Parameter(Mandatory)][string]$Id,
    [string]$Output = "build/packages"
)
$ErrorActionPreference = 'Stop'
$Output = [IO.Path]::GetFullPath($Output, (Get-Location).Path)
New-Item -ItemType Directory -Force -Path $Output | Out-Null
Push-Location (Split-Path -Parent $PSScriptRoot)
$settings = $env:APPDATA
try {
    dotnet build --nologo
    if ($LASTEXITCODE) { throw 'XRCade does not build' }
    $env:APPDATA = Join-Path ([IO.Path]::GetTempPath()) "xrcade-package-$PID"
    New-Item -ItemType Directory -Force -Path $env:APPDATA | Out-Null
    & $Godot --headless --xr-mode off --path . --import
    foreach ($test in Get-ChildItem "mods/$Id/tests" -Filter *_test.gd -ErrorAction SilentlyContinue) {
        & $Godot --headless --xr-mode off --audio-driver Dummy --path . --script "res://mods/$Id/tests/$($test.Name)"
        if ($LASTEXITCODE) { throw "$($test.Name) failed" }
    }
    & $Godot --headless --xr-mode off --path . --script res://addons/xrcade_kit/export_package.gd -- "--id=$Id" "--out=$($Output -replace '\\', '/')" --release
    if ($LASTEXITCODE) { throw 'The export failed' }
    foreach ($file in "$Id.xrcade", 'xrcade.json') {
        if (-not (Test-Path -LiteralPath (Join-Path $Output $file))) { throw "$file is missing" }
    }
}
finally {
    $env:APPDATA = $settings
    Pop-Location
}
Write-Host "Written to $Output"
