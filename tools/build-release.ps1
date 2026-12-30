<#
.SYNOPSIS
  Builds the folder that players copy to their PC: build/XRCade.
.DESCRIPTION
  Exports the project and puts the hook DLLs next to XRCade.exe, where an exported build looks for them.
  Needs Godot 4.8 .NET and its export templates. Without installed templates, name the folder that
  holds windows_release_x86_64.exe from the official template package with -Templates.
.EXAMPLE
  ./tools/build-release.ps1 -Godot C:\Godot\Godot_v4.8-stable_mono_win64_console.exe -Templates C:\templates -Cabinets C:\packages
#>
param(
    [Parameter(Mandatory)][string]$Godot,
    [string]$Templates = '',
    # Another folder than build/XRCade, for example while that one is in use.
    [string]$Output = '',
    # A folder with *.xrcade files. Players find these cabinets installed, also without the internet.
    [string]$Cabinets = ''
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$out = if ($Output) { $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Output) } else { Join-Path $root 'build\XRCade' }
$presets = Join-Path $root 'export_presets.cfg'

$packages = @()
if ($Cabinets) {
    $packages = @(Get-ChildItem -LiteralPath $Cabinets -Filter *.xrcade -File)
    if (-not $packages) { throw "There is no .xrcade file in $Cabinets" }
}

if (-not (Test-Path -LiteralPath $presets)) {
    $template = if ($Templates) { (Join-Path (Resolve-Path -LiteralPath $Templates) 'windows_release_x86_64.exe') -replace '\\', '/' } else { '' }
    # Windows only takes numbers. Godot would write 1.0.0.0 into the .exe of a preview.
    $number = [regex]::Match((Get-Content -LiteralPath (Join-Path $root 'project.godot') -Raw), '(?m)^config/version="(\d+\.\d+\.\d+)').Groups[1].Value
    $number = if ($number) { "$number.0" } else { '' }
    Set-Content -LiteralPath $presets -Value @"
[preset.0]

name="Windows Desktop"
platform="Windows Desktop"
runnable=true
export_filter="all_resources"
include_filter="*.json"
exclude_filter="tests/*, docs/*, native/*, tools/*, build/*, server/*, catalog/*, mods/*"
export_path="build/XRCade/XRCade.exe"
script_export_mode=2

[preset.0.options]

custom_template/release="$template"
application/file_version="$number"
application/product_version="$number"
debug/export_console_wrapper=0
binary_format/embed_pck=false
texture_format/s3tc_bptc=true
binary_format/architecture="x86_64"
"@
}

# Cabinets that are worked on in mods/ must not end up in the program.
if (-not (Select-String -LiteralPath $presets -Pattern '^exclude_filter=.*mods/\*' -Quiet)) {
    throw 'export_presets.cfg does not leave out mods/*. Add it to exclude_filter, or delete the file'
}

New-Item -ItemType Directory -Force -Path $out | Out-Null
# Build helpers that stay in the background would keep this script's output open.
$env:MSBUILDDISABLENODEREUSE = '1'
$env:UseSharedCompilation = 'false'
& $Godot --headless --path $root --export-release 'Windows Desktop' (Join-Path $out 'XRCade.exe')
if ($LASTEXITCODE -ne 0) { throw "The export failed ($LASTEXITCODE)" }

Get-ChildItem -Path (Join-Path $root 'native\*\bin\xrcade_*_hook.dll') | Copy-Item -Destination $out
Copy-Item -LiteralPath (Join-Path $root 'native\room_sound\bin\xrcade_room_sound.dll') -Destination (Join-Path $out 'xrcade_room_sound.dll') -Force
Copy-Item -LiteralPath (Join-Path $root 'native\game_guard\bin\xrcade_game_guard.exe') -Destination $out
# The mod that mai cross connect loads into the game.
$cross = Join-Path $root 'addons\xrcade_cross_connect\game'
if (Test-Path -LiteralPath $cross) {
    New-Item -ItemType Directory -Force -Path (Join-Path $out 'xrcade_cross_connect') | Out-Null
    Copy-Item -Path (Join-Path $cross '*.dll') -Destination (Join-Path $out 'xrcade_cross_connect') -Force
}
# Always the ones of this build, also when the folder was used before.
$bundled = Join-Path $out 'cabinets'
if (Test-Path -LiteralPath $bundled) { Get-ChildItem -LiteralPath $bundled -Filter *.xrcade -File | Remove-Item }
if ($packages) {
    New-Item -ItemType Directory -Force -Path $bundled | Out-Null
    $packages | Copy-Item -Destination $bundled -Force
}
$notices = Join-Path $out 'licenses'
New-Item -ItemType Directory -Force -Path $notices | Out-Null
Copy-Item -LiteralPath (Join-Path $root 'LICENSE') -Destination (Join-Path $notices 'XRCade.txt')
Copy-Item -LiteralPath (Join-Path $root 'THIRD_PARTY_NOTICES.md') -Destination (Join-Path $notices 'libraries.md')
foreach ($addon in 'gpu_capture', 'xrcade_stream', 'xrcade_cross_connect') {
    Copy-Item -LiteralPath (Join-Path $root "addons\$addon\THIRD_PARTY_NOTICES.md") -Destination (Join-Path $notices "$addon.md")
}

foreach ($addon in 'vrm', 'Godot-MToon-Shader') {
    Copy-Item -LiteralPath (Join-Path $root "addons\$addon\LICENSE") -Destination (Join-Path $notices "$addon.txt")
}

foreach ($file in 'XRCade.exe', 'XRCade.pck', 'xrcade_game_guard.exe', 'gpu_capture_hook.windows.x86_64.dll', 'gpu_capture_hook.windows.x86_32.dll', 'xrcade_stream.windows.x86_64.dll', 'xrcade_serial_hook.dll', 'xrcade_relay_hook.dll', 'xrcade_sound_hook.dll', 'xrcade_room_sound.dll', 'data_xrcade_windows_x86_64\datachannel.dll', 'data_xrcade_windows_x86_64\libcrypto-3-x64.dll', 'data_xrcade_windows_x86_64\libssl-3-x64.dll') {
    if (-not (Test-Path -LiteralPath (Join-Path $out $file))) { throw "$file is missing in $out" }
}
$size = (Get-ChildItem -LiteralPath $out -Recurse -File | Measure-Object -Property Length -Sum).Sum / 1MB
"Built $out ({0:N0} MB)" -f $size
