<#
.SYNOPSIS
  Installs XRCade add-ons: every folder in <From>/addons is copied into addons/.
.EXAMPLE
  ./tools/install-addon.ps1 -From ..\mai-cross-connect\dist
#>
param([Parameter(Mandatory)][string]$From)
$ErrorActionPreference = 'Stop'
$sources = Get-ChildItem -LiteralPath (Join-Path (Resolve-Path -LiteralPath $From) 'addons') -Directory |
    Where-Object { Test-Path -LiteralPath (Join-Path $_.FullName 'xrcade_addon.tscn') }
if (-not $sources) { throw "$From holds no add-on" }
$root = Split-Path $PSScriptRoot -Parent
# Nothing is changed before every file is known to be free: half an add-on does not compile.
foreach ($source in $sources) {
    $target = Join-Path $root "addons\$($source.Name)"
    if (-not (Test-Path -LiteralPath $target)) { continue }
    foreach ($file in Get-ChildItem -LiteralPath $target -Recurse -File) {
        try { [IO.File]::Open($file.FullName, 'Open', 'ReadWrite', 'None').Dispose() }
        catch {
            $users = Get-Process | Where-Object { $_.Modules.FileName -contains $file.FullName } | ForEach-Object { "$($_.ProcessName) ($($_.Id))" }
            $by = if ($users) { $users -join ', ' } else { 'another program' }
            throw "Nothing was installed. $($file.FullName) is in use by $by. Close it and try again."
        }
    }
}
foreach ($source in $sources) {
    $target = Join-Path $root "addons\$($source.Name)"
    # The .uid files that Godot made stay.
    if (Test-Path -LiteralPath $target) { Get-ChildItem -LiteralPath $target -Recurse -File | Where-Object Extension -ne '.uid' | Remove-Item }
    New-Item -ItemType Directory -Force -Path $target | Out-Null
    Copy-Item -Path (Join-Path $source.FullName '*') -Destination $target -Recurse -Force
    "$($source.Name) $((Get-Content -LiteralPath (Join-Path $target 'VERSION') -Raw).Trim()) installed"
}
