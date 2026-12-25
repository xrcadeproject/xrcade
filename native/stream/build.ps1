<#
.SYNOPSIS
  Builds the picture stream (PyroWave) and puts the DLL into addons/xrcade_stream/bin.
.EXAMPLE
  ./build.ps1
  ./build.ps1 -CMakeArgs:"-DGODOT_CPP_DIR=C:/src/godot-cpp"
#>
param([string]$CMakeArgs = "")
$ErrorActionPreference = "Stop"
$root = $PSScriptRoot
if (-not (Get-Command cl.exe -ErrorAction SilentlyContinue)) {
    $vswhere = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe"
    $vs = & $vswhere -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
    if (-not $vs) { throw "Visual Studio C++ build tools not found" }
    $envDump = cmd /c "`"$vs\VC\Auxiliary\Build\vcvars64.bat`" >nul && set"
    foreach ($line in $envDump) { if ($line -match '^([^=]+)=(.*)$') { Set-Item "env:$($Matches[1])" $Matches[2] } }
}
$extra = if ($CMakeArgs) { $CMakeArgs -split ' ' } else { @() }
cmake -S $root -B "$root/build" -G Ninja "-DCMAKE_BUILD_TYPE=Release" @extra
if ($LASTEXITCODE) { throw "cmake configure failed" }
cmake --build "$root/build" --target xrcade_stream
if ($LASTEXITCODE) { throw "build failed" }
