<#
.SYNOPSIS
  Runs the tests that need no headset, no graphics card and no game. The same ones run for every pull request.
.DESCRIPTION
  Groups: "dotnet" (programs in tests/*.Tests), "rooms" (the room service, needs Node.js), "godot" (scenes and scripts
  without a window, needs -Godot and Git's sh). Every Godot test gets an empty settings folder of its own.
  The tests with pictures, two players or hooks are listed in docs/ai-agents.md.
.EXAMPLE
  ./tools/test.ps1 -Godot C:\Godot\Godot_v4.8-stable_mono_win64_console.exe
  ./tools/test.ps1 -Only dotnet, rooms
#>
param(
    [ValidateSet('dotnet', 'rooms', 'godot')][string[]]$Only = @('dotnet', 'rooms', 'godot'),
    [string]$Godot = ''
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$work = Join-Path ([IO.Path]::GetTempPath()) "xrcade-tests-$PID"
New-Item -ItemType Directory -Force -Path $work | Out-Null
$results = [Collections.Generic.List[object]]::new()
$env:MSBUILDDISABLENODEREUSE = '1'
$env:UseSharedCompilation = 'false'

function Test-Step([string]$Name, [scriptblock]$Run) {
    $log = Join-Path $work ("$Name.log" -replace '[^\w.]', '-')
    $clock = [Diagnostics.Stopwatch]::StartNew()
    $global:LASTEXITCODE = 0
    & $Run *> $log
    $code = $LASTEXITCODE
    # A script error ends a part of a Godot test without changing the exit code.
    $wrong = Select-String -LiteralPath $log -Pattern '^(FAIL|SCRIPT ERROR|\s*Parse Error)' -CaseSensitive
    $ok = $code -eq 0 -and -not $wrong
    $results.Add([pscustomobject]@{ Test = $Name; Result = if ($ok) { 'passed' } else { 'FAILED' }; Seconds = [int]$clock.Elapsed.TotalSeconds })
    Write-Host ('{0,-7} {1} ({2:N0} s)' -f $results[-1].Result, $Name, $clock.Elapsed.TotalSeconds)
    if (-not $ok) {
        Write-Host "--- $Name, exit code $code"
        Get-Content -LiteralPath $log -Tail 60 | Write-Host
        Write-Host '---'
        if ($env:GITHUB_ACTIONS) {
            $lines = @($wrong | Select-Object -First 15 -ExpandProperty Line) + @(Get-Content -LiteralPath $log -Tail 15)
            Write-Host "::error title=$Name, exit code $code::$($lines -join '%0A')"
        }
    }
}

Push-Location $root
$settings = $env:APPDATA
try {
    if ($Only -contains 'dotnet') {
        # The tests of in-store connect need a test program built from native/relay_hook and run with the native code.
        # These two need programs of a native build. The run-tests.ps1 of sound_hook and room_sound build and run them.
        $needsBuild = @{
            'SoundHook.Tests' = @('native/sound_hook/build/Release/sound_test_app.exe')
            'RoomMode.Tests' = @('native/sound_hook/build/Release/sound_test_app.exe', 'native/room_sound/build/Release/room_sound_loopback_probe.exe')
        }
        foreach ($project in Get-ChildItem tests -Directory -Filter *.Tests | Where-Object { $_.Name -ne 'InStore.Tests' -and (Test-Path (Join-Path $_.FullName '*.csproj')) }) {
            $missing = @($needsBuild[$project.Name] | Where-Object { $_ -and -not (Test-Path -LiteralPath $_) })
            if ($missing) {
                Write-Host "skipped $($project.Name) (not built: $($missing -join ', '))"
                continue
            }
            Test-Step $project.Name { dotnet run --project $project.FullName }
        }
        Test-Step 'release tools' { pwsh -NoProfile -File tests/Release.Tools/run.ps1 }
    }
    if ($Only -contains 'rooms') {
        Test-Step 'room service' { node --no-warnings --test server/rooms/test/rooms.test.mjs server/rooms/test/limits.test.mjs }
    }
    if ($Only -contains 'godot') {
        if (-not $Godot) { throw 'The group "godot" needs -Godot <Godot console executable>' }
        $Godot = (Resolve-Path -LiteralPath $Godot).Path
        $sh = Join-Path ((git --exec-path)) '../../../bin/sh.exe'
        $env:GODOT = $Godot -replace '\\', '/'

        function Test-Script([string]$Name, [string]$Script, [string[]]$Arguments) {
            $env:APPDATA = Join-Path $work ($Name -replace '\W', '-')
            $folder = Join-Path $env:APPDATA 'Godot\app_userdata\xrcade'
            New-Item -ItemType Directory -Force -Path $folder | Out-Null
            # Programs that do not exist: XRCade must not attach to a game that runs on this PC.
            Set-Content -LiteralPath (Join-Path $folder 'settings.json') -Value '{ "ring": { "game_program": "none_ring.exe" }, "washer": { "game_program": "none_washer.exe" }, "play": { "local": false } }'
            Test-Step $Name { & $Godot --headless --xr-mode off --audio-driver Dummy --path . --script "res://tests/$Script" -- @Arguments }
            $env:APPDATA = $settings
        }
        function Test-Shell([string]$Name, [string]$Script) {
            $folder = (Join-Path $work ($Name -replace '\W', '-')) -replace '\\', '/'
            Test-Step $Name { & $sh "tests/$Script/run.sh" $folder }
        }

        Test-Step 'build' { dotnet build --nologo }
        Test-Step 'import' { & $Godot --headless --xr-mode off --path . --import }
        $both = -not (@('ring', 'washer') | Where-Object { -not (Test-Path -LiteralPath "mods/$_/manifest.json") })
        if ($both) { Test-Script 'start screen' 'Start.Api/start_screen_test.gd' '--world=arcade', '--cabinets=washer,ring' }
        if ($both) { Test-Script 'loading' 'Loading.Api/loading_test.gd' '--world=arcade', '--cabinets=washer,ring' }
        if ($both) { Test-Script 'spots' 'Spots.Api/spots_test.gd' '--world=arcade', '--cabinets=washer,ring@left' }
        if ($both) { Test-Script 'movable places' 'Spots.Api/anchors_test.gd' '--world=arcade', '--cabinets=washer,ring@left' }
        if ($both) { Test-Script 'game sound' 'Sound.Api/sound_test.gd' '--world=arcade', '--cabinets=washer,ring' }
        if ($both) { Test-Script 'pausing' 'Pause.Api/pause_test.gd' '--world=arcade', '--cabinets=washer,ring' }
        Test-Script 'game state' 'GameState.Api/api_test.gd' '--game-phase=washer:Result'
        Test-Script 'phase effects' 'GameState.Api/effects_test.gd'
        Test-Script 'function watch' 'GameState.Api/watch_test.gd'
        Test-Script 'sticky hands' 'Xr.Api/sticky_test.gd'
        Test-Script 'documents' 'Docs.Api/docs_test.gd'
        Test-Shell 'packages' 'Packages.Api'
        if ($both) {
            Test-Script 'hands' 'Xr.Api/hands_test.gd' '--world=plain', '--cabinets=washer,ring'
            Test-Shell 'cards' 'Cards.Api'
            Test-Shell 'game start' 'GameStart.Api'
            Test-Shell 'game resolution' 'Resolution.Api'
            Test-Script 'circle fit' 'CircleFit.Api/fit_test.gd'
            Test-Script 'MaiDXR protocols' '../mods/washer/tests/serial_test.gd'
            Test-Script 'WACVR protocols' '../mods/ring/tests/touch_test.gd'
            Test-Script 'MaiDXR notes' '../mods/washer/tests/notes_test.gd'
            Test-Script 'WACVR notes' '../mods/ring/tests/notes_test.gd'
        }
        else { Write-Host 'skipped spots, hands, cards, cabinet protocols (no cabinets in mods/, see tools/get-cabinets.ps1)' }
    }
}
finally {
    $env:APPDATA = $settings
    Pop-Location
}

if ($env:GITHUB_STEP_SUMMARY) {
    @('| Test | Result | Seconds |', '|---|---|---|') + ($results | ForEach-Object { "| $($_.Test) | $($_.Result) | $($_.Seconds) |" }) | Add-Content $env:GITHUB_STEP_SUMMARY
}
$failed = @($results | Where-Object Result -EQ 'FAILED').Count
Write-Host "$($results.Count - $failed) of $($results.Count) passed. Logs: $work"
exit [int]($failed -gt 0)
