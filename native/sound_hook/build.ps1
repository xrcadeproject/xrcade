<#
.SYNOPSIS
  Builds the XRCade sound hook DLL (and its test app) with MSVC + Ninja.
.DESCRIPTION
  Finds the Visual Studio C++ tools with vswhere when cl.exe is not on PATH, builds into build/
  and copies xrcade_sound_hook.dll to bin/, where XRCade loads it from (commit it from a
  Release build). Close games that have the DLL loaded first: Windows locks the file.
.EXAMPLE
  ./build.ps1                    # Release build, staged into bin/
  ./build.ps1 -Config Debug      # Debug build, not staged
#>
param(
    [string]$Config = "Release",
    [string]$CMakeArgs = ""
)
$ErrorActionPreference = "Stop"
$root = $PSScriptRoot

if (-not (Get-Command cl.exe -ErrorAction SilentlyContinue)) {
    $vswhere = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe"
    $vs = & $vswhere -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
    if (-not $vs) { throw "Visual Studio C++ build tools not found" }
    $env:PATH = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer;$env:PATH" # vcvars calls vswhere
    $envDump = cmd /c "`"$vs\VC\Auxiliary\Build\vcvars64.bat`" >nul && set"
    foreach ($line in $envDump) { if ($line -match '^([^=]+)=(.*)$') { Set-Item "env:$($Matches[1])" $Matches[2] } }
}

$build = "$root/build/$Config"
[string[]]$extra = if ($CMakeArgs) { $CMakeArgs -split ' ' } else { @() }
cmake -S $root -B $build -G Ninja "-DCMAKE_BUILD_TYPE=$Config" @extra
if ($LASTEXITCODE) { throw "cmake configure failed" }
cmake --build $build
if ($LASTEXITCODE) { throw "build failed" }

if ($Config -eq "Release") {
    New-Item -ItemType Directory -Force "$root/bin" | Out-Null
    Copy-Item "$build/xrcade_sound_hook.dll" "$root/bin/xrcade_sound_hook.dll" -Force
    Write-Host "Staged $root/bin/xrcade_sound_hook.dll"
}
