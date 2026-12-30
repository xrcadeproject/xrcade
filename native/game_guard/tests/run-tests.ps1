<#
.SYNOPSIS
  Builds the game guard and runs its contract tests.
.DESCRIPTION
  Starts only small test processes. Exit code 0 means all checks passed.
#>
param([switch]$NoBuild)
$ErrorActionPreference = "Stop"
$root = Split-Path $PSScriptRoot -Parent
if (-not $NoBuild) { & "$root/build.ps1" }
$guard = "$root/bin/xrcade_game_guard.exe"
$test = "$root/build/Release/guard_contract_test.exe"
if (-not (Test-Path $guard)) { throw "missing $guard" }
if (-not (Test-Path $test)) { throw "missing $test" }

$work = Join-Path $env:TEMP ("xrcade-guard-test-" + [guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Force $work | Out-Null
$failed = 0
function Check([bool]$ok, [string]$what) {
    Write-Host "$(if ($ok) { 'ok  ' } else { 'FAIL' })  $what"
    if (-not $ok) { $script:failed++ }
}
function Read-Counter([string]$path) {
    if (-not (Test-Path -LiteralPath $path)) { return -1 }
    try {
        $stream = [IO.File]::Open($path, 'Open', 'Read', 'ReadWrite')
        try {
            $buffer = New-Object byte[] 8
            if ($stream.Read($buffer, 0, 8) -ne 8) { return -1 }
            return [BitConverter]::ToInt64($buffer, 0)
        } finally { $stream.Dispose() }
    } catch { return -1 }
}

try {
    & $guard *> $null
    Check ($LASTEXITCODE -ne 0) "guard rejects missing arguments"
    & $test game-end $guard "$work\end.bin"
    Check ($LASTEXITCODE -eq 0) "game end exits the guard"
    & $test exit-event $guard "$work\exit.bin"
    Check ($LASTEXITCODE -eq 0) "exit event exits the guard without ending the game"
    & $test wrong-creation $guard "$work\wrong.bin"
    Check ($LASTEXITCODE -eq 0) "wrong creation time is refused"
    & $test wrong-parent $guard "$work\wrongparent.bin"
    Check ($LASTEXITCODE -eq 0) "wrong parent process id is refused"
    & $test resume-running "$work\running.bin"
    Check ($LASTEXITCODE -eq 0) "resume on a running game is harmless"

    $out = "$work\host.txt"
    $hostArgs = "parent-kill-host `"$guard`" `"$work\parent.bin`""
    $hostProcess = Start-Process -FilePath $test -ArgumentList $hostArgs -NoNewWindow -PassThru -RedirectStandardOutput $out
    $deadline = (Get-Date).AddSeconds(10)
    $gamePid = 0
    while ((Get-Date) -lt $deadline -and -not $gamePid) {
        if ($hostProcess.HasExited) { break }
        if (Test-Path $out) {
            $line = Get-Content $out -Raw -ErrorAction SilentlyContinue
            if ($line -match 'READY\s+(\d+)') { $gamePid = [int]$Matches[1] }
        }
        Start-Sleep -Milliseconds 20
    }
    Check ($gamePid -gt 0) "parent-kill host starts a suspended game"
    if ($gamePid -gt 0) {
        Start-Sleep -Milliseconds 100
        $frozen = Read-Counter "$work\parent.bin"
        Start-Sleep -Milliseconds 150
        Check ($frozen -ge 0) "game shared counter is readable"
        Check ((Read-Counter "$work\parent.bin") -eq $frozen) "game stands still while the host runs"
        $sw = [Diagnostics.Stopwatch]::StartNew()
        Stop-Process -Id $hostProcess.Id -Force -ErrorAction SilentlyContinue
        $moved = $false
        while ($sw.ElapsedMilliseconds -lt 1000) {
            if ((Read-Counter "$work\parent.bin") -ne $frozen) { $moved = $true; break }
            Start-Sleep -Milliseconds 5
        }
        Check $moved "guard continues the game within 1 s after parent death ($($sw.ElapsedMilliseconds) ms)"
        Stop-Process -Id $gamePid -Force -ErrorAction SilentlyContinue
    }
    if (-not $hostProcess.HasExited) { Stop-Process -Id $hostProcess.Id -Force -ErrorAction SilentlyContinue }
} finally {
    Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue
}

Write-Host $(if ($failed -eq 0) { "PASS  all guard checks" } else { "FAIL  $failed" })
exit $(if ($failed -eq 0) { 0 } else { 1 })
