#!/bin/sh
# Starts a test game from the menu:
#   GODOT=<Godot console executable> sh tests/GameStart.Api/run.sh <empty work folder>
# With SHOT_OUT set to a folder it opens a window and writes pictures of the page there.
set -e
[ -n "$GODOT" ] && [ -n "$1" ] || { echo "GODOT and a work folder are needed"; exit 2; }
project=$(cd "$(dirname "$0")/../.." && pwd)
home="$1/appdata/Godot/app_userdata/xrcade"
mkdir -p "$home" "$1/game/bin"
dotnet build "$project/tests/GameStart.Api/game" -o "$1/game/bin" -v quiet --nologo
printf '@echo off\r\npushd %%~dp0\r\nxrcade_start_test_game -from one\r\n' > "$1/game/bin/one.bat"
printf '{ "washer": { "game_program": "xrcade_start_test_game.exe" }, "ring": { "game_program": "xrcade_no_such_game.exe" }, "play": { "local": false } }' > "$home/settings.json"
"$1/game/bin/xrcade_start_test_game.exe" -from windows &
# Set by some tools, for example AI agents: batch files then do not find programs beside them.
unset NoDefaultCurrentDirectoryInExePath
view=--headless
[ -z "$SHOT_OUT" ] || view="--position 20000,20000"
code=0
APPDATA=$(cygpath -w "$1/appdata") START_TEST_GAME=$(cygpath -m "$1/game/bin") \
	timeout 90 "$GODOT" $view --xr-mode off --audio-driver Dummy --path "$project" --script res://tests/GameStart.Api/start_test.gd -- --world=plain --cabinets=washer,ring || code=$?
touch "$1/game/bin/stop"
wait
exit $code
