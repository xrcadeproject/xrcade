#!/bin/sh
# The custom resolution of a cabinet's game, through the menu:
#   GODOT=<Godot console executable> sh tests/Resolution.Api/run.sh <empty work folder>
# With SHOT_OUT set to a folder it opens a window and writes pictures of both Setup tabs there.
# Build the project first (dotnet build), so that Godot starts with the current C# code.
set -e
[ -n "$GODOT" ] && [ -n "$1" ] || { echo "GODOT and a work folder are needed"; exit 2; }
project=$(cd "$(dirname "$0")/../.." && pwd)
home="$1/appdata/Godot/app_userdata/xrcade"
mkdir -p "$home" "$1/game/bin"
dotnet build "$project/tests/Resolution.Api/game" -o "$1/game/bin" -v quiet --nologo
printf '@echo off\r\npushd %%~dp0\r\nxrcade_resolution_test_game.exe\r\n' > "$1/game/bin/start.bat"
printf '{ "washer": { "game_program": "xrcade_resolution_test_game.exe" }, "ring": { "game_program": "xrcade_no_such_game.exe" }, "play": { "local": false } }' > "$home/settings.json"
rm -f "$1/game/bin/sizes.log" "$1/game/bin/stop"
"$1/game/bin/xrcade_resolution_test_game.exe" &
# Set by some tools, for example AI agents: batch files then do not find programs beside them.
unset NoDefaultCurrentDirectoryInExePath
view=--headless
[ -z "$SHOT_OUT" ] || { view="--position 20000,20000"; mkdir -p "$SHOT_OUT"; }
code=0
APPDATA=$(cygpath -w "$1/appdata") RESOLUTION_GAME=$(cygpath -m "$1/game/bin") \
	timeout 140 "$GODOT" $view --xr-mode off --audio-driver Dummy --path "$project" --script res://tests/Resolution.Api/resolution_test.gd -- --world=plain --cabinets=washer,ring || code=$?
touch "$1/game/bin/stop"
wait
exit $code
