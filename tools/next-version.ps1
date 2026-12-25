<#
.SYNOPSIS
  Prints the next version number for a preview or a release.
.DESCRIPTION
  Reads the tags of the current folder unless -Tags is given. Only v<n>.<n>.<n> tags count as stable.
.EXAMPLE
  ./tools/next-version.ps1 -Current 1.0.0 -Channel preview
  ./tools/next-version.ps1 -Current 1.0.0 -Channel release -Wanted 1.0.1
#>
param(
    [Parameter(Mandatory)][string]$Current,
    [Parameter(Mandatory)][ValidateSet('preview', 'release')][string]$Channel,
    [string]$Wanted = '',
    [string[]]$Tags = @()
)
$ErrorActionPreference = 'Stop'

function ConvertTo-Version([string]$text) {
    $match = [regex]::Match($text, '^(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)$')
    if (-not $match.Success) { return $null }
    @([int]$match.Groups[1].Value, [int]$match.Groups[2].Value, [int]$match.Groups[3].Value)
}

function Compare-Version($left, $right) {
    for ($i = 0; $i -lt 3; $i++) {
        if ($left[$i] -ne $right[$i]) { return [Math]::Sign($left[$i] - $right[$i]) }
    }
    0
}

if (-not $PSBoundParameters.ContainsKey('Tags')) { $Tags = @(git tag --list) }

$currentVersion = ConvertTo-Version $Current
if (-not $currentVersion) { throw "$Current is not x.y.z" }

$highest = $null
foreach ($tag in $Tags) {
    $match = [regex]::Match($tag, '^v(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)$')
    if (-not $match.Success) { continue }
    $version = @([int]$match.Groups[1].Value, [int]$match.Groups[2].Value, [int]$match.Groups[3].Value)
    if (-not $highest -or (Compare-Version $version $highest) -gt 0) { $highest = $version }
}

if ($Channel -eq 'preview') {
    if ($Wanted) { throw '-Wanted cannot be used with -Channel preview' }
    $base = $currentVersion
    if ($highest -and (Compare-Version $highest $currentVersion) -ge 0) {
        $base = @($highest[0], $highest[1], ($highest[2] + 1))
    }
    $baseText = '{0}.{1}.{2}' -f $base[0], $base[1], $base[2]
    $next = 0
    foreach ($tag in $Tags) {
        $match = [regex]::Match($tag, '^v' + [regex]::Escape($baseText) + '-preview\.(\d+)$')
        if ($match.Success -and [int]$match.Groups[1].Value -gt $next) { $next = [int]$match.Groups[1].Value }
    }
    "$baseText-preview.$($next + 1)"
    return
}

if ($Wanted) {
    $text = $Wanted.Trim()
    if ($text -match '^[vV]') { $text = $text.Substring(1).Trim() }
} else {
    $text = $Current
}
$version = ConvertTo-Version $text
if (-not $version) { throw "$text is not x.y.z. Give a version such as 1.0.1" }
if ($Tags -contains "v$text") { throw "$text is released already. Give a version higher than $text" }
if ($highest -and (Compare-Version $version $highest) -le 0) {
    $highestText = '{0}.{1}.{2}' -f $highest[0], $highest[1], $highest[2]
    throw "$highestText is released already. Give a version higher than $highestText"
}
$text
