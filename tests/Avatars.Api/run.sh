#!/bin/sh
# Tests avatars: one XRCade alone, then two that see each other, on the local network and through a room service on this PC (Node).
#   GODOT=<Godot console executable> sh tests/Avatars.Api/run.sh <empty work folder>
# With SHOT_OUT=<folder> it makes pictures, and needs a window. AVATARS=<file>;<file> tests real avatars as well.
# No other XRCade may run at the same time: the two would find it.
[ -n "$GODOT" ] && [ -n "$1" ] || { echo "GODOT and a work folder are needed"; exit 2; }
project=$(cd "$(dirname "$0")/../.." && pwd)
window=--headless
[ -n "$SHOT_OUT" ] && window="--resolution 1000x800"
start() {
	name=$1
	shift
	home="$work/$name/Godot/app_userdata/xrcade"
	mkdir -p "$home"
	printf '{ "ring": { "game_program": "none.exe" }, "washer": { "game_program": "none.exe" }, "play": { "name": "%s", "room_server": "http://127.0.0.1:47690" } }' "$name" > "$home/settings.json"
	APPDATA=$(cygpath -w "$work/$name") timeout 100 "$GODOT" $window --path "$project" --xr-mode off --audio-driver Dummy \
		res://tests/Avatars.Api/avatar_test.tscn -- "$@" > "$work/$name.log" 2>&1
}
work=$1
start alone
start host --role=host & start guest --role=guest & wait
node --no-warnings "$project/server/rooms/test/local.mjs" 47690 > "$work/service.log" 2>&1 & service=$!
rm -f "$work/code"
code=$(cygpath -w "$work/code")
start far_host --role=host --internet="$code" & far=$!
start far_guest --role=guest --internet="$code"
wait $far
kill $service
for name in alone host guest far_host far_guest; do
	echo "== $name"
	grep -E "^(ok|FAIL|PASS|SCRIPT ERROR|ERROR)|\[Avatars\].*(sending|arrived|cannot)" "$work/$name.log"
done
[ "$(cat "$work"/*.log | grep -c '^PASS')" = 5 ]
