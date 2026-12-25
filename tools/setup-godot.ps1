<#
.SYNOPSIS
  Downloads the Godot version XRCade is built with, and on request the export template, into one folder.
.DESCRIPTION
  The files come from Godot's releases on GitHub and are checked against the SHA-256 below. What is there already
  stays. Prints the path of the Godot console executable; the template is windows_release_x86_64.exe in the same folder.
.EXAMPLE
  $godot = ./tools/setup-godot.ps1 -Folder C:\Godot
  ./tools/setup-godot.ps1 -Folder C:\Godot -Template    # 1.2 GB download, 100 MB stay
#>
param(
    [Parameter(Mandatory)][string]$Folder,
    [switch]$Template
)
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$version = '4.8-stable'
$source = "https://github.com/godotengine/godot-builds/releases/download/$version"
$editorHash = 'b541d52f0da14d4e568d1bea2a60f3d3d35fd3598d9ccf18c831ba5b276dadf6'
$templatesHash = 'f2c760514f465d963bd50a213e3f13c8eac1dd225cd2ed1985f854e80ff79cfd'

New-Item -ItemType Directory -Force -Path $Folder | Out-Null
$Folder = (Resolve-Path -LiteralPath $Folder).Path

function Get-Checked([string]$Name, [string]$Hash) {
    $file = Join-Path $Folder $Name
    Invoke-WebRequest -Uri "$source/$Name" -OutFile $file
    $is = (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash
    if ($is -ne $Hash) {
        Remove-Item -LiteralPath $file
        throw "$Name has the wrong SHA-256: $is"
    }
    $file
}

$godot = Join-Path $Folder "Godot_v${version}_mono_win64\Godot_v${version}_mono_win64_console.exe"
if (-not (Test-Path -LiteralPath $godot)) {
    $zip = Get-Checked "Godot_v${version}_mono_win64.zip" $editorHash
    Expand-Archive -LiteralPath $zip -DestinationPath $Folder -Force
    Remove-Item -LiteralPath $zip
}

$name = 'windows_release_x86_64.exe'
$target = Join-Path $Folder $name
if ($Template -and -not (Test-Path -LiteralPath $target)) {
    $archive = Get-Checked "Godot_v${version}_mono_export_templates.tpz" $templatesHash
    # Only one file of the package is needed.
    $zip = [IO.Compression.ZipFile]::OpenRead($archive)
    try {
        $entry = $zip.Entries | Where-Object Name -EQ $name
        if (-not $entry) { throw "$name is not in the template package" }
        [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, $target)
    }
    finally { $zip.Dispose() }
    Remove-Item -LiteralPath $archive
}
$godot
