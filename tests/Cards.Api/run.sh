#!/bin/sh
# Cards from the menu to a test game:
#   GODOT=<Godot console executable> sh tests/Cards.Api/run.sh <empty work folder>
set -e
[ -n "$GODOT" ] && [ -n "$1" ] || { echo "GODOT and a work folder are needed"; exit 2; }
project=$(cd "$(dirname "$0")/../.." && pwd)
home="$1/appdata/Godot/app_userdata/xrcade"
mkdir -p "$home" "$1/game/device"
dotnet build "$project/tests/Cards.Api/game" -o "$1/game" -v quiet --nologo
printf '11112222333344445555' > "$1/game/device/card.txt"
printf '{ "ring": { "game_program": "xrcade_card_test_game.exe", "card_key": "F24" }, "washer": { "game_program": "xrcade_no_such_game.exe", "card_key": "F24" } }' > "$home/settings.json"
"$1/game/xrcade_card_test_game.exe" &
game=$!
code=0
APPDATA=$(cygpath -w "$1/appdata") CARD_TEST_GAME=$(cygpath -m "$1/game") \
	timeout 60 "$GODOT" --headless --xr-mode off --path "$project" --script res://tests/Cards.Api/cards_test.gd -- --world=plain --cabinets=washer,ring || code=$?
kill $game 2>/dev/null || true
exit $code
