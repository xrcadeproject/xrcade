<#
.SYNOPSIS
  Installs the GPU Capture addon (github.com/xiaopeng12138/godot-gpu-capture) into
  addons/gpu_capture at the version pinned in tools/gpu-capture.version.
.EXAMPLE
  ./tools/install-gpu-capture.ps1                  # the pinned version
  ./tools/install-gpu-capture.ps1 -Version 1.2.0   # another release (updates the pin)
  ./tools/install-gpu-capture.ps1 -Zip C:\path\godot-gpu-capture-1.1.0.zip   # a local build
.NOTES
  While the repository is private, downloads need a GitHub token: $env:GITHUB_TOKEN, or the
  github.com login stored for git (Git Credential Manager / GitHub Desktop).
#>
param(
    [string]$Version = "",
    [string]$Zip = "",
    [string]$Repo = "xiaopeng12138/godot-gpu-capture"
)
$ErrorActionPreference = "Stop"
$root = Split-Path $PSScriptRoot -Parent
$pinFile = Join-Path $PSScriptRoot "gpu-capture.version"
$addon = Join-Path $root "addons/gpu_capture"

if (-not $Zip) {
    if (-not $Version) { $Version = (Get-Content $pinFile -Raw).Trim() }
    $token = $env:GITHUB_TOKEN
    if (-not $token) {
        $cred = "protocol=https`nhost=github.com`n`n" | git credential fill 2>$null
        $token = ($cred | Where-Object { $_ -like "password=*" }) -replace '^password=', ''
    }
    $headers = @{ "Accept" = "application/vnd.github+json"; "User-Agent" = "xrcade-install-gpu-capture" }
    if ($token) { $headers["Authorization"] = "Bearer $token" }
    $release = Invoke-RestMethod -Headers $headers "https://api.github.com/repos/$Repo/releases/tags/v$Version"
    $asset = $release.assets | Where-Object { $_.name -eq "godot-gpu-capture-$Version.zip" } | Select-Object -First 1
    if (-not $asset) { throw "Release v$Version has no godot-gpu-capture-$Version.zip" }
    $Zip = Join-Path ([IO.Path]::GetTempPath()) $asset.name
    $headers["Accept"] = "application/octet-stream"
    Invoke-WebRequest -Headers $headers $asset.url -OutFile $Zip
    Write-Host "Downloaded $($asset.name)"
}

$stage = Join-Path ([IO.Path]::GetTempPath()) "gpu_capture_install_$PID"
Expand-Archive -Path $Zip -DestinationPath $stage -Force
$src = Join-Path $stage "addons/gpu_capture"
if (-not (Test-Path (Join-Path $src "gpu_capture.gdextension"))) { throw "$Zip does not contain addons/gpu_capture" }

# Keep the import metadata Godot generated; replace everything else.
if (Test-Path $addon) {
    Get-ChildItem $addon -Recurse -File | Where-Object { $_.Extension -ne ".import" } | Remove-Item -Force
}
New-Item -ItemType Directory -Force $addon | Out-Null
Copy-Item "$src/*" $addon -Recurse -Force
Remove-Item $stage -Recurse -Force

$installed = (Get-Content (Join-Path $addon "VERSION") -Raw).Trim()
Set-Content -Path $pinFile -Value $installed -NoNewline
Write-Host "GPU Capture $installed installed in addons/gpu_capture (restart the Godot editor if it is open)"
