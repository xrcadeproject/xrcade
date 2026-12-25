#!/bin/sh
# Makes the sample cabinet and room in a copy of the project, exports them, and imports them here.
# Run from the project folder after a build and an import:
#   GODOT=<Godot console executable> sh tests/Packages.Api/run.sh <empty work folder>
# With EXE=<XRCade.exe of a copy of the release build> the import runs in that program. Its folder "cabinets" is emptied.
set -e
here=$(pwd -W 2>/dev/null || pwd)
work=$1
[ -n "$work" ] && [ -n "$GODOT" ] || { echo "GODOT and a work folder are needed"; exit 2; }
kit=res://addons/xrcade_kit
mkdir -p "$work/maker" "$work/appdata"
export APPDATA="$(cygpath -w "$work/appdata" 2>/dev/null || echo "$work/appdata")"

# Game programs that do not exist: XRCade must not attach to a game that runs on this PC.
no_games() {
	mkdir -p "$work/appdata/Godot/app_userdata/xrcade"
	echo '{ "ring": { "game_program": "none_ring.exe" }, "washer": { "game_program": "none_washer.exe" }, "play": { "local": false } }' > "$work/appdata/Godot/app_userdata/xrcade/settings.json"
}
no_games

git ls-files -co --exclude-standard | grep -vE '^(native|_vrtest|mods)/' | tar cf - -T - | tar xf - -C "$work/maker"
cp -r .godot "$work/maker/"
godot() { "$GODOT" --headless --xr-mode off --audio-driver Dummy "$@"; }

cd "$work/maker"
godot --path . --script $kit/new_package.gd -- --type=cabinet --id=sample_cabinet "--name=Sample cabinet" --author=XRCade
godot --path . --script $kit/new_package.gd -- --type=room --id=sample_room "--name=Sample room" --author=XRCade
# Settings in the manifest of the room, beside the switch the template has in its inspector.
sed -i 's/"walk_area": \(\[[^]]*\]\)/"walk_area": \1, "settings": [{"name": "sign", "label": "Sign glow", "type": "number", "default": 2, "min": 0, "max": 4, "step": 1}, {"name": "tint", "label": "Tint", "type": "choice", "options": ["Warm", "Cold"]}]/' mods/sample_room/manifest.json
godot --path . --import > "$work/import.log" 2>&1
godot --path . --script $kit/export_package.gd -- --id=sample_cabinet "--out=$work/sample_cabinet.xrcade"
godot --path . --script $kit/export_package.gd -- --id=sample_room "--out=$work/sample_room.xrcade"
sed -i 's/"1.0.0"/"2.0.0"/; s/"Sample cabinet"/"Sample cabinet v2"/' mods/sample_cabinet/manifest.json
godot --path . --script $kit/export_package.gd -- --id=sample_cabinet "--out=$work/sample_cabinet_2.xrcade"
sed -i 's/"1.0.0"/"2.0.0"/; s/"settings": \[/"settings": [{"name": "fog", "label": "Fog", "type": "bool", "default": true}, /' mods/sample_room/manifest.json
godot --path . --script $kit/export_package.gd -- --id=sample_room "--out=$work/sample_room_2.xrcade"
# Releases as the exporter writes them. The third one of the cabinet has a serial port, which the first ones have not.
hub="$work/hub/maker/sample-cabinet"
rm -rf "$work/hub"
godot --path . --script $kit/export_package.gd -- --id=sample_cabinet --release "--out=$hub/v2.0.0"
sed -i 's/"2.0.0"/"4.0.0"/' mods/sample_cabinet/manifest.json
godot --path . --script $kit/export_package.gd -- --id=sample_cabinet --release "--out=$hub/v4.0.0"
sed -i 's/"4.0.0"/"5.0.0"/' mods/sample_cabinet/manifest.json
printf '\n[node name="Port" type="Node" parent="."]\nscript = ExtResource("9_port")\n' >> mods/sample_cabinet/cabinet.tscn
sed -i '0,/^\[ext_resource/s//[ext_resource type="Script" path="res:\/\/Scripts\/Api\/GameSerialPort.cs" id="9_port"]\n&/' mods/sample_cabinet/cabinet.tscn
godot --path . --script $kit/export_package.gd -- --id=sample_cabinet --release "--out=$hub/v5.0.0"
sed -i 's/"5.0.0"/"6.0.0-preview.1"/' mods/sample_cabinet/manifest.json
godot --path . --script $kit/export_package.gd -- --id=sample_cabinet --release "--out=$hub/v6.0.0-preview.1"
godot --path . --script res://tests/Packages.Api/make_files.gd -- "--out=$work"

# XRCade as players have it: without the cabinets in mods/ and what Godot imported from them.
if [ -z "$EXE" ] && [ -n "$(ls "$here/mods" 2>/dev/null)" ]; then
	mkdir -p "$work/app"
	(cd "$here" && git ls-files -co --exclude-standard | grep -vE '^(native/.*/build|_vrtest|mods)/' | tar cf - -T - | tar xf - -C "$work/app" && cp -r .godot "$work/app/")
	find "$here/mods" -name '*.import' -exec grep -hoE '\.godot/imported/[^"]+' {} + | sort -u | while read -r file; do rm -f "$work/app/$file"; done
	app=$work/app
fi
rm -rf "$work/appdata/Godot"
no_games
# A release build takes no --script. The same test runs there as an autoload from an override.cfg beside it.
if [ -n "$EXE" ]; then
	{
		echo 'extends Node'
		echo 'var root: Window: get = _root'
		echo 'var current_scene: Node: get = _current_scene'
		echo 'func _root() -> Window: return get_tree().root'
		echo 'signal process_frame'
		echo 'func _current_scene() -> Node: return get_tree().current_scene'
		echo 'func _process(_delta: float) -> void: process_frame.emit()'
		echo 'func create_timer(seconds: float) -> SceneTreeTimer: return get_tree().create_timer(seconds)'
		echo 'func quit(code := 0) -> void: get_tree().quit(code)'
		echo 'func change_scene_to_file(path: String) -> int: return get_tree().change_scene_to_file(path)'
		sed -e '1d' -e 's/^func _initialize()/func _ready()/' "$here/tests/Packages.Api/package_test.gd"
	} > "$work/in_build.gd"
	sed "1s|.*|extends \"$(cygpath -m "$work" 2>/dev/null || echo "$work")/in_build.gd\"|" "$here/tests/Packages.Api/github_test.gd" > "$work/in_build_github.gd"
	sed "1s|.*|extends \"$(cygpath -m "$work" 2>/dev/null || echo "$work")/in_build_github.gd\"|" "$here/tests/Packages.Api/official_test.gd" > "$work/in_build_official.gd"
	printf '[autoload]\nPackageTest="*%s/in_build.gd"\n' "$(cygpath -m "$work" 2>/dev/null || echo "$work")" > "$(dirname "$EXE")/override.cfg"
	trap 'rm -f "$(dirname "$EXE")/override.cfg"' EXIT
fi
run_test() {
	case " $* " in *" --step=import "*|*" --step=update "*|*" --step=remove "*) script=package_test.gd ;; *" --step=none "*|*" --step=bundled "*|*" --step=official "*|*" --step=removed "*) script=official_test.gd ;; *) script=github_test.gd ;; esac
	if [ -n "$EXE" ]; then
		case $script in github*) name=in_build_github.gd ;; official*) name=in_build_official.gd ;; *) name=in_build.gd ;; esac
		sed -i "s|in_build[a-z_]*\.gd|$name|" "$(dirname "$EXE")/override.cfg"
		timeout 50 "$EXE" --xr-mode off --audio-driver Dummy "$@"
	else godot --path "${app:-$here}" --script "${app:-$here}/tests/Packages.Api/$script" "$@"; fi
}
[ -z "$EXE" ] || rm -rf "$(dirname "$EXE")/cabinets"
for step in import update remove; do
	# Values of the wrong type, as after editing the file by hand.
	if [ $step = remove ]; then sed -i 's/"sample_room": {/"sample_room": { "sign": "much", "tint": 7,/' "$work/appdata/Godot/app_userdata/xrcade/settings.json"; fi
	run_test -- --step=$step "--files=$work" > "$work/$step.log" 2>&1 || failed=1
	grep -E '^(FAIL|packages |SCRIPT ERROR)' "$work/$step.log" || { echo "$step: no result, see $work/$step.log"; failed=1; }
	# A script error ends a part of the test without a word.
	! grep -q '^SCRIPT ERROR' "$work/$step.log" || failed=1
done

for version in 9.0.0 9.1.0-preview.1; do
	mkdir -p "$work/hub/xrcadeproject/xrcade/v$version"
	echo "{ \"format\": 1, \"version\": \"$version\" }" > "$work/hub/xrcadeproject/xrcade/v$version/xrcade-app.json"
done

# The same with releases on GitHub, which a program on this PC stands in for.
rm -rf "$work/appdata/Godot"
no_games
node "$here/tests/Packages.Api/github_server.mjs" "$work/hub" & server=$!
trap 'kill $server 2>/dev/null; [ -z "$EXE" ] || rm -f "$(dirname "$EXE")/override.cfg"' EXIT
while [ ! -s "$work/hub/port" ]; do sleep 0.2; done
settings="$work/appdata/Godot/app_userdata/xrcade/settings.json"
for step in add panel found updated broken back automatic automatic_used scripts channel offline none bundled official removed; do
	bundled=""
	case $step in none|bundled) rm -rf "$work/appdata/Godot"; no_games ;; esac
	case $step in bundled|official|removed) bundled="$work/cabinets" ;; esac
	case $step in add|panel) latest=1.0.0 ;; found) latest=2.0.0 ;; updated|broken|back) latest=3.0.0 ;; automatic) latest=4.0.0 ;; *) latest=5.0.0 ;; esac
	itself='{}'; [ $step != channel ] || itself='{ "latest": "9.0.0", "preview": "9.1.0-preview.1" }'
	cat > "$work/hub/hub.json" <<HUB
{ "maker/sample-cabinet": { "latest": "$latest", "preview": "6.0.0-preview.1" }, "xrcadeproject/xrcade": $itself, "maker/room": { "latest": "1.0.0" }, "maker/empty": {}, "maker/other": { "latest": "1.0.0" }, "maker/old-name": { "moved": "maker/sample-cabinet" },
  "maker/changed": { "latest": "1.0.0" }, "maker/future": { "latest": "1.0.0" }, "maker/evil": { "latest": "1.0.0" }, "someone/ring": { "latest": "1.0.0" },
  "someone/washer": { "latest": "1.0.0" }, "xrcadeproject/maidxr-cabinet": { "latest": "1.1.0" } }
HUB
	if [ -n "$EXE" ]; then
		rm -rf "$(dirname "$EXE")/cabinets"
		[ -z "$bundled" ] || cp -r "$bundled" "$(dirname "$EXE")/cabinets"
	fi
	# A new day for the check, and no answer in the last step.
	port=$(cat "$work/hub/port"); [ $step != offline ] || port=9
	node -e 'const fs = require("fs"), [file, port, bundled] = process.argv.slice(1), all = JSON.parse(fs.readFileSync(file)); all.packages = { ...all.packages, github: "http://127.0.0.1:" + port, last_check: "0", bundled }; fs.writeFileSync(file, JSON.stringify(all))' "$settings" $port "$bundled"
	run_test -- --step=$step "--files=$work" > "$work/$step.log" 2>&1 || failed=1
	# The update that does not load has a script with an error.
	[ $step != broken ] || sed -i '/^SCRIPT ERROR: Parse Error: Cannot assign/d' "$work/$step.log"
	grep -E '^(FAIL|packages |SCRIPT ERROR)' "$work/$step.log" || { echo "$step: no result, see $work/$step.log"; failed=1; }
	! grep -q '^SCRIPT ERROR' "$work/$step.log" || failed=1
done
exit ${failed:-0}
