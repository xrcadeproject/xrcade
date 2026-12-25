<#
.SYNOPSIS
  Writes a version number into a cabinet manifest, project.godot or CHANGELOG.md.
.DESCRIPTION
  Changes only the version text and leaves every other byte alone. A preview version never changes the changelog.
.EXAMPLE
  ./tools/set-version.ps1 -Version 1.1.0 -Manifest mods/ring/manifest.json -Project project.godot -Changelog CHANGELOG.md
#>
param(
    [Parameter(Mandatory)][string]$Version,
    [string]$Manifest = '',
    [string]$Project = '',
    [string]$Changelog = '',
    [string]$Date = ''
)
$ErrorActionPreference = 'Stop'
$utf8 = [System.Text.UTF8Encoding]::new($false)

$match = [regex]::Match($Version, '^(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)(?:-preview\.(0|[1-9]\d*))?$')
if (-not $match.Success) { throw "$Version is not x.y.z or x.y.z-preview.N" }
$isPreview = $match.Groups[4].Success
if (-not $Date) { $Date = [DateTime]::UtcNow.ToString('yyyy-MM-dd') }

function Read-Text([string]$path) { [IO.File]::ReadAllText($path) }
function Write-Text([string]$path, [string]$text) { [IO.File]::WriteAllText($path, $text, $utf8) }

function Get-TopLevelVersionSpan([string]$text) {
    $depth = 0
    $i = 0
    while ($i -lt $text.Length) {
        $c = $text[$i]
        if ($c -eq '"') {
            $start = $i
            $i++
            while ($i -lt $text.Length) {
                if ($text[$i] -eq '\') { $i += 2; continue }
                if ($text[$i] -eq '"') { break }
                $i++
            }
            $key = $text.Substring($start + 1, $i - $start - 1)
            $i++
            if ($depth -eq 1 -and $key -eq 'version') {
                while ($i -lt $text.Length -and [char]::IsWhiteSpace($text[$i])) { $i++ }
                if ($i -lt $text.Length -and $text[$i] -eq ':') {
                    $i++
                    while ($i -lt $text.Length -and [char]::IsWhiteSpace($text[$i])) { $i++ }
                    if ($i -lt $text.Length -and $text[$i] -eq '"') {
                        $valueStart = $i + 1
                        $i++
                        while ($i -lt $text.Length -and $text[$i] -ne '"') { $i++ }
                        return [pscustomobject]@{ Start = $valueStart; Length = $i - $valueStart }
                    }
                }
            }
            continue
        }
        if ($c -eq '{') { $depth++ }
        elseif ($c -eq '}') { $depth-- }
        $i++
    }
    $null
}

if ($Manifest) {
    $path = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Manifest)
    $text = Read-Text $path
    $span = Get-TopLevelVersionSpan $text
    if (-not $span) { throw "$Manifest has no top-level version" }
    Write-Text $path ($text.Substring(0, $span.Start) + $Version + $text.Substring($span.Start + $span.Length))
}

if ($Project) {
    $path = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Project)
    $text = Read-Text $path
    if (-not [regex]::IsMatch($text, '(?m)^config/version="')) { throw "$Project has no config/version" }
    $replacement = 'config/version="' + $Version + '"'
    Write-Text $path ([regex]'(?m)^config/version="[^"]*"').Replace($text, $replacement, 1)
}

if ($Changelog -and -not $isPreview) {
    $path = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Changelog)
    $text = Read-Text $path
    $hasVersion = [regex]::IsMatch($text, '(?m)^##\s*\[?' + [regex]::Escape($Version) + '\]?(?=\s|$)')
    if (-not $hasVersion) {
        $eol = if ($text.Contains("`r`n")) { "`r`n" } else { "`n" }
        $bracket = [regex]'(?m)^##[ \t]+\[Unreleased\][ \t]*(?=\r?$)'
        $plain = [regex]'(?m)^##[ \t]+Unreleased[ \t]*(?=\r?$)'
        $bracketMatch = $bracket.Match($text)
        $heading = ''
        $unreleased = $null
        if ($bracketMatch.Success) {
            $unreleased = $bracketMatch
            $heading = "## [$Version] - $Date"
        } else {
            $plainMatch = $plain.Match($text)
            if ($plainMatch.Success) {
                $unreleased = $plainMatch
                $heading = "## $Version"
            }
        }
        if ($unreleased) {
            $insert = $eol + $eol + $heading
            Write-Text $path $text.Insert($unreleased.Index + $unreleased.Length, $insert)
        }
    }
}
