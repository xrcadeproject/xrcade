<#
.SYNOPSIS
  Builds the depth hook (unless -NoBuild) and runs the end-to-end harness against depth_test_app.exe.
  Does not touch real games. Exit code 0 = all checks passed.
#>
param([switch]$NoBuild)
$ErrorActionPreference = "Stop"
$root = Split-Path $PSScriptRoot -Parent
if (-not $NoBuild) { & "$root/build.ps1" }
if (Test-Path "$PSScriptRoot/layer_plan_test.cpp") {
    cmake --build "$root/build/Release" --target layer_plan_test
    if ($LASTEXITCODE) { throw "layer_plan_test build failed" }
    & "$root/build/Release/layer_plan_test.exe"
    if ($LASTEXITCODE) { throw "layer_plan_test failed" }
} else {
    Write-Host "layer_plan_test.cpp is missing, skipped"
}
dotnet run -c Release --project "$PSScriptRoot/harness" -- "$root/build/Release/depth_test_app.exe" `
    "$root/bin/xrcade_depth_hook.dll"
exit $LASTEXITCODE
