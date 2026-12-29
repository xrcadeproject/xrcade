<#
.SYNOPSIS
  Gets the cabinets XRCade ships with, in the versions of tools/cabinets.json.
.EXAMPLE
  ./tools/get-cabinets.ps1 -Source                    # their repositories into mods/, to work on them
  ./tools/get-cabinets.ps1 -Source -Branch dev        # the same, with the work for the next preview
  ./tools/get-cabinets.ps1 -Folder build/cabinets     # the released packages, for a build
#>
param([switch]$Source, [string]$Folder = '', [string]$Branch = 'main')
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
if (-not $Source -and -not $Folder) { throw 'Give -Source or -Folder' }
$root = Split-Path -Parent $PSScriptRoot
foreach ($cabinet in Get-Content (Join-Path $PSScriptRoot 'cabinets.json') -Raw | ConvertFrom-Json) {
    $address = "https://github.com/$($cabinet.repository)"
    if ($Source) {
        $target = Join-Path $root "mods/$($cabinet.id)"
        if (Test-Path -LiteralPath $target) {
            Write-Host "mods/$($cabinet.id) is there already"
            continue
        }
        git clone --quiet --branch $Branch $address $target
        if ($LASTEXITCODE) { throw "$address cannot be cloned" }
    }
    if ($Folder) {
        New-Item -ItemType Directory -Force -Path $Folder | Out-Null
        $release = "$address/releases/download/v$($cabinet.version)"
        $facts = Invoke-RestMethod "$release/xrcade.json"
        if ($facts -is [string]) { $facts = $facts | ConvertFrom-Json }
        $file = Join-Path $Folder "$($cabinet.id).xrcade"
        Invoke-WebRequest "$release/$($cabinet.id).xrcade" -OutFile $file
        if ((Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash -ne $facts.sha256) { throw "$file is damaged" }
    }
}
