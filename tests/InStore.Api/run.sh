#!/bin/sh
# Runs two XRCades, each with its own test game, and links the games:
#   GODOT=<Godot console executable> sh tests/InStore.Api/run.sh <empty work folder>
set -e
[ -n "$GODOT" ] && [ -n "$1" ] || { echo "GODOT and a work folder are needed"; exit 2; }
project=$(cd "$(dirname "$0")/../.." && pwd)
for one in a b; do
	home="$1/$one/Godot/app_userdata/xrcade"
	mkdir -p "$home"
	cp "$project/native/relay_hook/build/Release/relay_test_app.exe" "$1/relay_test_$one.exe"
	printf '{ "ring": { "game_program": "relay_test_%s.exe" }, "play": { "name": "%s" } }' $one $one > "$home/settings.json"
	(
		APPDATA=$(cygpath -w "$1/$one") RELAY_TEST_APP=$(cygpath -m "$1/relay_test_$one.exe") RELAY_TEST_NAME=$one XRCADE_RELAY_ALONE=1 \
			timeout 100 "$GODOT" --headless --path "$project" --xr-mode off res://tests/InStore.Api/store_test.tscn > "$1/$one.log" 2>&1
	) &
done
wait
grep -hE "^(ok|FAIL|PASS|     )|\[InStore\]" "$1/a.log" "$1/b.log"
[ "$(cat "$1/a.log" "$1/b.log" | grep -c '^PASS')" = 2 ]
