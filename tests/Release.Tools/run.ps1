<#
.SYNOPSIS
  Checks the release tool scripts without network access and without changing the repository.
.EXAMPLE
  pwsh -NoProfile -File tests/Release.Tools/run.ps1
#>
$ErrorActionPreference = 'Stop'

$here = Split-Path -Parent $PSCommandPath
$root = Split-Path -Parent (Split-Path -Parent $here)
$tools = Join-Path $root 'tools'
$next = Join-Path $tools 'next-version.ps1'
$set = Join-Path $tools 'set-version.ps1'
$notes = Join-Path $tools 'release-notes.ps1'
$utf8 = [System.Text.UTF8Encoding]::new($false)

$temp = Join-Path ([IO.Path]::GetTempPath()) ('xrcade-release-tools-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $temp | Out-Null

$script:passed = 0
$script:failed = 0

function Check([string]$name, [scriptblock]$body) {
    try {
        & $body
        $script:passed++
        Write-Host "PASS $name"
    } catch {
        $script:failed++
        Write-Host "FAIL $name`: $($_.Exception.Message)"
    }
}

function Assert-Equal($expected, $actual, [string]$what = 'value') {
    if ("$expected" -cne "$actual") { throw "$what should be '$expected', was '$actual'" }
}

function Assert-Contains([string]$text, [string]$part, [string]$what = 'text') {
    if (-not $text.Contains($part)) { throw "$what should contain '$part', was '$text'" }
}

function Assert-Throws([scriptblock]$body, [string]$part = '') {
    try { & $body } catch {
        if ($part -and -not $_.Exception.Message.Contains($part)) {
            throw "error should contain '$part', was '$($_.Exception.Message)'"
        }
        return
    }
    throw 'should have thrown'
}

function Get-Next-Preview([string]$current, [string[]]$tags) {
    & $next -Current $current -Channel preview -Tags $tags
}

function Get-Next-Release([string]$current, [string]$wanted, [string[]]$tags) {
    $params = @{ Current = $current; Channel = 'release'; Tags = $tags }
    if ($wanted) { $params.Wanted = $wanted }
    & $next @params
}

function Read-All([string]$path) { [IO.File]::ReadAllText($path) }
function Write-All([string]$path, [string]$text) { [IO.File]::WriteAllText($path, $text, $utf8) }

try {
    Check 'next-version preview starts at 1' {
        Assert-Equal '1.0.0-preview.1' (Get-Next-Preview '1.0.0' @())
    }
    Check 'next-version preview continues after the highest preview tag' {
        Assert-Equal '1.0.1-preview.11' (Get-Next-Preview '1.0.0' @('v1.0.0', 'v1.0.1-preview.9', 'v1.0.1-preview.10'))
    }
    Check 'next-version preview stays on a current above the tags' {
        Assert-Equal '1.1.0-preview.1' (Get-Next-Preview '1.1.0' @('v1.0.0'))
    }
    Check 'next-version preview ignores unstable tags' {
        Assert-Equal '1.0.0-preview.1' (Get-Next-Preview '1.0.0' @('v1.0', 'v1.0.0-beta.1', 'preview'))
    }
    Check 'next-version preview compares numbers, never text' {
        Assert-Equal '1.0.11-preview.1' (Get-Next-Preview '1.0.0' @('v1.0.9', 'v1.0.10'))
    }
    Check 'next-version release uses the current version' {
        Assert-Equal '1.0.0' (Get-Next-Release '1.0.0' $null @())
    }
    Check 'next-version release accepts v and spaces' {
        Assert-Equal '2.0.0' (Get-Next-Release '1.0.0' ' v2.0.0 ' @('v1.0.0'))
    }
    Check 'next-version release refuses a taken tag' {
        Assert-Throws { Get-Next-Release '1.0.0' '1.0.0' @('v1.0.0') } '1.0.0 is released already. Give a version higher than 1.0.0'
    }
    Check 'next-version release refuses one below the highest tag' {
        Assert-Throws { Get-Next-Release '3.0.0' '1.5.0' @('v2.0.0') } '2.0.0 is released already. Give a version higher than 2.0.0'
    }
    Check 'next-version release refuses a version that is not x.y.z' {
        Assert-Throws { Get-Next-Release '1.0.0' '1.0' @() }
    }
    Check 'next-version release refuses leading zeros' {
        Assert-Throws { Get-Next-Release '1.0.0' '01.0.0' @() }
    }
    Check 'next-version refuses -Wanted with preview' {
        Assert-Throws { & $next -Current '1.0.0' -Channel preview -Wanted '1.0.1' -Tags @() } '-Wanted'
    }
    Check 'next-version errors with exit code 1' {
        $pwshName = if ($IsWindows) { 'pwsh.exe' } else { 'pwsh' }
        $pwsh = Join-Path $PSHOME $pwshName
        if (-not (Test-Path -LiteralPath $pwsh)) { $pwsh = 'pwsh' }
        $output = & $pwsh -NoProfile -File $next -Current 1.0.0 -Channel release -Wanted 1.0.0 -Tags v1.0.0 2>&1
        $code = $LASTEXITCODE
        if ($code -ne 1) { throw "exit code should be 1, was $code" }
        Assert-Contains ($output -join "`n") '1.0.0 is released already. Give a version higher than 1.0.0' 'error output'
    }
    Check 'next-version reads the tags of the current folder' {
        $repo = Join-Path $temp 'tag-repo'
        New-Item -ItemType Directory -Path $repo | Out-Null
        & git -C $repo init --quiet | Out-Null
        if ($LASTEXITCODE) { throw 'git init failed' }
        & git -C $repo -c user.email=a@b.c -c user.name=a commit --allow-empty --quiet -m x | Out-Null
        if ($LASTEXITCODE) { throw 'git commit failed' }
        & git -C $repo tag v1.0.0
        & git -C $repo tag v1.0.1-preview.9
        Push-Location $repo
        try { $got = & $next -Current 1.0.0 -Channel preview } finally { Pop-Location }
        Assert-Equal '1.0.1-preview.10' $got
    }

    Check 'set-version changes only the top-level manifest version' {
        $file = Join-Path $temp 'manifest.json'
        $original = "{`n  `"settings`": {`n    `"version`": `"9.9.9`"`n  },`n  `"version`": `"0.1.0`",`n  `"id`": `"ring`"`n}`n"
        Write-All $file $original
        & $set -Version '0.2.0' -Manifest $file
        $expected = $original.Replace('"version": "0.1.0"', '"version": "0.2.0"')
        Assert-Equal $expected (Read-All $file) 'manifest'
        Assert-Contains (Read-All $file) '"version": "9.9.9"' 'settings version'
    }
    Check 'set-version keeps CRLF and writes no BOM' {
        $file = Join-Path $temp 'manifest-crlf.json'
        $original = "{`r`n  `"version`": `"1.0.0`"`r`n}`r`n"
        Write-All $file $original
        & $set -Version '1.0.1' -Manifest $file
        $bytes = [IO.File]::ReadAllBytes($file)
        if ($bytes.Length -ge 3 -and $bytes[0] -eq 0xEF -and $bytes[1] -eq 0xBB -and $bytes[2] -eq 0xBF) { throw 'BOM was written' }
        $text = Read-All $file
        Assert-Equal "{`r`n  `"version`": `"1.0.1`"`r`n}`r`n" $text 'manifest'
        if (($text -replace "`r`n", '').Contains("`n")) { throw 'a lone LF appeared in a CRLF file' }
    }
    Check 'set-version changes only the project config/version' {
        $file = Join-Path $temp 'project.godot'
        $original = "; header`nconfig_version=5`n`n[application]`nconfig/name=`"x`"`nconfig/version=`"0.1.0`"`n"
        Write-All $file $original
        & $set -Version '0.2.0' -Project $file
        Assert-Equal $original.Replace('config/version="0.1.0"', 'config/version="0.2.0"') (Read-All $file) 'project'
    }
    Check 'set-version needs config/version in project.godot' {
        $file = Join-Path $temp 'project-empty.godot'
        Write-All $file "config_version=5`n"
        Assert-Throws { & $set -Version '0.2.0' -Project $file } 'config/version'
    }
    Check 'set-version adds a bracketed changelog heading with CRLF' {
        $file = Join-Path $temp 'CHANGELOG-bracket.md'
        $original = "# Changelog`r`n`r`n## [Unreleased]`r`n`r`n### Added`r`n`r`n- a`r`n`r`n## [0.1.0] - 2026-12-25`r`n"
        Write-All $file $original
        & $set -Version '0.2.0' -Date '2026-12-25' -Changelog $file
        $expected = "# Changelog`r`n`r`n## [Unreleased]`r`n`r`n## [0.2.0] - 2026-12-25`r`n`r`n### Added`r`n`r`n- a`r`n`r`n## [0.1.0] - 2026-12-25`r`n"
        Assert-Equal $expected (Read-All $file) 'changelog'
        $before = Read-All $file
        & $set -Version '0.2.0' -Date '2026-12-25' -Changelog $file
        Assert-Equal $before (Read-All $file) 'second run'
    }
    Check 'set-version adds a plain changelog heading with LF' {
        $file = Join-Path $temp 'CHANGELOG-plain.md'
        $original = "# Changelog`n`n## Unreleased`n`n- a`n"
        Write-All $file $original
        & $set -Version '1.1.0' -Changelog $file
        $expected = "# Changelog`n`n## Unreleased`n`n## 1.1.0`n`n- a`n"
        Assert-Equal $expected (Read-All $file) 'changelog'
        if ((Read-All $file).Contains("`r")) { throw 'CRLF appeared in an LF file' }
    }
    Check 'set-version leaves a changelog that has the version' {
        $file = Join-Path $temp 'CHANGELOG-there.md'
        $original = "## [Unreleased]`n`n## [0.2.0] - 2026-12-25`n"
        Write-All $file $original
        & $set -Version '0.2.0' -Changelog $file
        Assert-Equal $original (Read-All $file) 'changelog'
    }
    Check 'set-version leaves a changelog without Unreleased' {
        $file = Join-Path $temp 'CHANGELOG-nounreleased.md'
        $original = "# Changelog`n`n## [0.1.0] - 2026-12-25`n"
        Write-All $file $original
        & $set -Version '0.2.0' -Changelog $file
        Assert-Equal $original (Read-All $file) 'changelog'
    }
    Check 'set-version leaves the changelog alone for a preview' {
        $file = Join-Path $temp 'CHANGELOG-preview.md'
        $original = "## [Unreleased]`n`n- a`n"
        Write-All $file $original
        & $set -Version '0.2.0-preview.1' -Changelog $file
        Assert-Equal $original (Read-All $file) 'changelog'
    }
    Check 'set-version uses today in UTC by default' {
        $file = Join-Path $temp 'CHANGELOG-today.md'
        Write-All $file "## [Unreleased]`n"
        & $set -Version '0.3.0' -Changelog $file
        $today = [DateTime]::UtcNow.ToString('yyyy-MM-dd')
        Assert-Contains (Read-All $file) "## [0.3.0] - $today" 'changelog'
    }
    Check 'set-version gives the same files on a second run' {
        $manifest = Join-Path $temp 'all-manifest.json'
        $project = Join-Path $temp 'all-project.godot'
        $changelog = Join-Path $temp 'all-CHANGELOG.md'
        Write-All $manifest "{`n  `"version`": `"0.1.0`"`n}`n"
        Write-All $project "config/version=`"0.1.0`"`n"
        Write-All $changelog "## [Unreleased]`n"
        $params = @{ Version = '0.2.0'; Date = '2026-12-25'; Manifest = $manifest; Project = $project; Changelog = $changelog }
        & $set @params
        $snapshot = @((Read-All $manifest), (Read-All $project), (Read-All $changelog))
        & $set @params
        Assert-Equal $snapshot[0] (Read-All $manifest) 'manifest'
        Assert-Equal $snapshot[1] (Read-All $project) 'project'
        Assert-Equal $snapshot[2] (Read-All $changelog) 'changelog'
    }
    Check 'set-version refuses a bad version' {
        Assert-Throws { & $set -Version '1.0' }
    }

    Check 'release-notes -Tag still refuses a mismatch' {
        Assert-Throws { & $notes -Tag v9.9.9 } 'project.godot says version'
    }
    $rn = Join-Path $temp 'notes'
    New-Item -ItemType Directory -Force -Path (Join-Path $rn 'tools') | Out-Null
    Copy-Item -LiteralPath $notes -Destination (Join-Path $rn 'tools/release-notes.ps1')
    $noteScript = Join-Path $rn 'tools/release-notes.ps1'
    Check 'release-notes -Tag prints the part of that version' {
        Write-All (Join-Path $rn 'project.godot') "config/version=`"1.2.0`"`n"
        Write-All (Join-Path $rn 'CHANGELOG.md') "# Changelog`n`n## [Unreleased]`n`n- new`n`n## [1.2.0] - 2026-12-25`n`n- this`n`n## [1.1.0] - 2026-12-24`n`n- old`n"
        $out = & $noteScript -Tag v1.2.0
        Assert-Equal '- this' ($out -join "`n") 'notes'
    }
    Check 'release-notes -Unreleased prints the part without the link line' {
        Write-All (Join-Path $rn 'CHANGELOG.md') "# Changelog`n`n## [Unreleased]`n`n- a`n`n[Unreleased]: https://example.invalid/x`n"
        $out = & $noteScript -Unreleased
        Assert-Equal '- a' (($out -join "`n").Trim()) 'notes'
        if (($out -join "`n").Contains('[Unreleased]:')) { throw 'the link line leaked into the notes' }
    }
    Check 'release-notes -Unreleased is empty without content' {
        Write-All (Join-Path $rn 'CHANGELOG.md') "# Changelog`n`n## [Unreleased]`n`n## [0.1.0] - 2026-12-25`n"
        $out = & $noteScript -Unreleased
        Assert-Equal '' (($out -join "`n").Trim()) 'notes'
    }
} finally {
    if (Test-Path -LiteralPath $temp) {
        $resolved = (Resolve-Path -LiteralPath $temp).Path
        if ($resolved.StartsWith([IO.Path]::GetTempPath(), [StringComparison]::OrdinalIgnoreCase)) {
            Remove-Item -LiteralPath $resolved -Recurse -Force
        }
    }
}

$total = $script:passed + $script:failed
Write-Host "$script:passed of $total passed"
if ($script:failed) { exit 1 }
