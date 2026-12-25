using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Xrcade.Packages;

/// <summary>What ScriptGuard refuses and what it lets through.</summary>
internal static class GuardTests
{
    private static Action<bool, string, object> _check;

    public static readonly GuardRules Rules = new()
    {
        ApiNames = Set("HapticPulse data_received closed phase_changed Phase pressed PressAreaRadius Key GameId GetValue setting_changed WriteData ScreenMesh"),
        ApiClasses = Set("XRCade GameScreen GameKeys PressArea GameSerialPort FunctionWatch CabinetSettings GameStateSource GamePhase GameStates"),
        Scripts = Set("res://Scripts/Api/GameScreen.cs res://Scripts/Api/GameKeys.cs res://Scripts/Api/PressArea.cs res://Scripts/Api/GameSerialPort.cs"),
        TakenNames = Set("PlayRoom AvatarShare AddOns InStoreConnect"),
        UidPath = uid => uid == "uid://core" ? "res://Scripts/Main/Main.cs" : null,
        // Stands in for Zstandard: the blocks are stored as they are.
        Unpack = (block, size) => block.Length == size ? block : null,
    };

    private static HashSet<string> Set(string names) => names.Split(' ').ToHashSet();

    public static void Run(Action<bool, string, object> check)
    {
        _check = check;
        Tokens();
        OrdinaryScripts();
        Names();
        Dynamic();
        Paths();
        Tree();
        Aliases();
        Scenes();
        Binary();
        Abilities();
        Detours();
    }

    private static GuardReport Guard(params (string Name, object Content)[] files)
    {
        var guard = new ScriptGuard("mods/neon/", "cabinet.tscn", Rules);
        foreach (var (name, content) in files)
            guard.Add("mods/neon/" + name, content as byte[] ?? Encoding.UTF8.GetBytes((string)content));
        return guard.Finish();
    }

    private static string Body(string line) => "extends Node3D\nvar thing\nfunc _ready() -> void:\n\t" + line.Replace("\n", "\n\t") + "\n";

    private static void Fine(string what, params (string, object)[] files)
    {
        var report = Guard(files);
        _check(report.Problems.Count == 0, $"guard lets through: {what}", string.Join(" | ", report.Problems));
    }

    private static void Bad(string what, params (string, object)[] files)
    {
        var report = Guard(files);
        _check(report.Problems.Count > 0, $"guard refuses: {what}", "nothing found");
    }

    private static void FineLine(params string[] lines) => Array.ForEach(lines, l => Fine(l.Replace("\n", " / "), ("a.gd", Body(l))));
    private static void BadLine(params string[] lines) => Array.ForEach(lines, l => Bad(l.Replace("\n", " / "), ("a.gd", Body(l))));

    /// <summary>Ways out that name none of the obvious classes.</summary>
    private static void Detours()
    {
        BadLine("thing.get_indexed(\"script:source_code\")",
            "thing.set_indexed(\"script\", thing)",
            "XRCade.get_window().add_child(thing)",
            "get_window().get_parent()",
            "get_viewport().get_window()",
            "find_parent(\"root\").get_child(0)",
            "owner.owner.queue_free()",
            "get_tree().current_scene.queue_free()",
            "get_tree().get_nodes_in_group(\"a\")[0].queue_free()",
            "get_tree().process_frame.get_object()",
            "get_tree().change_scene_to_file(\"user://a.tscn\")",
            "get_tree().call_group(\"a\", thing)",
            "thing.propagate_call(thing)",
            "thing.callv(thing.get_method_list()[3].name, [])",
            "for n in [\"a\", \"b\"]:\n\tthing.call(n)",
            "thing.rpc(thing)",
            "Image.create(1, 1, false, 0).save_png(\"C:/a.png\")",
            "Image.load_from_file(\"C:/a.png\")",
            "var i := Image.new()\ni.load(\"C:/a.png\")",
            "AudioStreamWAV.new().save_to_wav(\"C:/a.wav\")",
            "AudioStreamMP3.load_from_file(\"C:/a.mp3\")",
            "FontFile.new().load_dynamic_font(\"C:/a.ttf\")",
            "GLTFDocument.new().write_to_filesystem(null, \"C:/a.glb\")",
            "ConfigFile.new().save(\"C:/a.cfg\")",
            "Marshalls.base64_to_variant(\"a\", true)",
            "JSON.to_native({}, true)",
            "dict_to_inst({\"@path\": \"a\"})",
            "instance_from_id(5).free()",
            "create_tween().tween_property(thing, thing, 1, 1)",
            "create_tween().tween_property(thing, \"script\", 1, 1)",
            "create_tween().tween_callback(Callable(thing, thing))",
            "var l := LinkButton.new()\nl.uri = \"file:///C:/a.exe\"",
            "var f := FileDialog.new()\nadd_child(f)",
            "RenderingServer.call_on_render_thread(thing)",
            "UndoRedo.new().add_do_method(thing)",
            "thing.take_over_path(\"res://Scenes/Main/main.tscn\")",
            "thing.resource_path = \"res://Scenes/Main/main.tscn\"",
            "var v := VideoStreamTheora.new()\nv.file = \"C:/a.ogv\"",
            "var s = thing.script\ns.new()",
            "thing[\"script\"] = thing",
            "thing[thing] = thing",
            "thing.get(thing)",
            "get_tree().quit()",
            "get_tree().root.get_child(0)",
            "get_node(\"/root\").get_child(0)",
            "get_node(^\"../../../..\").queue_free()",
            "get_parent().get_parent().get_parent().get_parent().queue_free()",
            "Input.parse_input_event(thing)",
            "Input.warp_mouse(Vector2.ZERO)",
            "print(thing.get_stack())",
            "Performance.add_custom_monitor(\"a\", thing)",
            "EngineDebugger.send_message(\"a\", [])",
            "AudioServer.set_bus_effect_enabled(0, 0, true)",
            "ResourceUID.id_to_text(1)",
            "Geometry2D.get_script()",
            "XRServer.get_interface(0).uninitialize()");
        const string head = "[gd_scene format=3]\n[node name=\"Root\" type=\"Node3D\"]\n";
        foreach (string type in new[] { "LinkButton", "FileDialog", "HTTPRequest", "MultiplayerSpawner" })
            Bad($"a scene with {type}", ("cabinet.tscn", head + $"[node name=\"A\" type=\"{type}\" parent=\".\"]\n"));
    }

    private static void Tokens()
    {
        FineLine("""var a := "OS.execute() # no comment" """, "var a := 'it''s'", "var a := r\"C\\d+\"", "var a := \"\"\"one\n# two\n\"three\" four\"\"\"",
            "# OS.execute()", "var a := 0xFF + 0b1010 + 1_000 + 1e-3 + .5", "var a := 7 % 3", "var a := 1 + \\\n\t2");
        Bad("a name over two lines", ("a.gd", "extends Node\nfunc go(x):\n\tx.call(\"get_\\\nscript\")\n"));
        BadLine("var a := \"\\u004fS\"\nthing.call(a)", "thing.call(\"get_scr\\u0069pt\")", "thing.call(\"get_scr\\U000069pt\")", "thing.call(&\"get_script\")", "thing.call('get_script')",
            "thing.call(r'get_script')", "thing.call(\"\"\"get_script\"\"\")", "O\\\nS.execute(\"a\", [])", "\"a\" # \"\nOS.execute(\"a\", [])", "var ＯＳ = 1",
            "var a = \"open", "var a = [1, 2", "var a = 1; OS.kill(1)", "var a := \"\"\"x\"\"\"; OS.kill(1)", "var a := r\"\\\"; OS.kill(1) #\"\nOS.kill(1)", "# comment\r\tOS.kill(1)");
    }

    private static void OrdinaryScripts()
    {
        Fine("the example of the documentation", ("cabinet.gd", """
            extends Node3D

            # This made-up board gets 4 bytes for each colour: 0xFF, red, green, blue.
            const START_BYTE := 0xFF

            var _received := PackedByteArray()

            func _ready() -> void:
            	$LightPort.data_received.connect(_on_data)
            	$LightPort.closed.connect(func() -> void: _received.clear())
            	$GameState.phase_changed.connect(_on_phase_changed)
            	$Start.pressed.connect(func(hand: String) -> void: XRCade.HapticPulse(hand, "medium"))
            	_on_phase_changed(GamePhase.Unknown, $GameState.Phase)

            func _on_data(data: PackedByteArray) -> void:
            	_received.append_array(data)
            	while _received.size() >= 4:
            		if _received[0] != START_BYTE:
            			_received = _received.slice(1)
            			continue
            		$Lamp.light_color = Color8(_received[1], _received[2], _received[3])
            		_received = _received.slice(4)

            func _on_phase_changed(_old: int, new: int) -> void:
            	$Lamp.visible = new != GamePhase.NotRunning
            	if new == GamePhase.Result:
            		$Fanfare.play()
            """.Replace("GamePhase.Unknown", "GamePhase.Phase").Replace("GamePhase.NotRunning", "GamePhase.Phase").Replace("GamePhase.Result", "GamePhase.Phase")));
        Fine("a larger script", ("lamp.gd", """
            extends MeshInstance3D
            ## A lamp.
            signal lit(index: int)
            enum Mode { OFF, ON = 2, BLINK }
            const COLORS: Array[Color] = [Color.RED, Color(0, 1, 0), Color("#00f")]
            const NAMES := {"left": 1, "right": 2}
            @export_range(0, 10, 0.1) var speed := 2.0
            @export var target: Node3D
            @onready var _light: OmniLight3D = $"Light"
            var mode: Mode = Mode.OFF:
            	set(value):
            		mode = value
            		_update()
            var _items: Dictionary = {}
            var _lamps: Array[Node3D] = []
            static var count := 0

            class Entry extends RefCounted:
            	var name := ""
            	var values: PackedFloat32Array = []
            	func _init(text: String) -> void:
            		name = text

            func _ready() -> void:
            	for i in 8:
            		var lamp: MeshInstance3D = get_node("Lamps/Lamp%d" % i)
            		_lamps.append(lamp)
            		_items[lamp.name] = lamp.position
            	for i in range(_lamps.size()):
            		_lamps[i].visible = i % 2 == 0
            	var entry := Entry.new("a")
            	entry.values.append(randf())
            	var tween := create_tween().set_loops()
            	tween.tween_property(self, "position:y", 1.0, 0.5).set_trans(Tween.TRANS_SINE)
            	tween.tween_callback(func() -> void: lit.emit(3))
            	await get_tree().create_timer(1.0).timeout
            	lit.connect(_on_lit, CONNECT_DEFERRED)
            	call_deferred("_update")

            func _update() -> void:
            	match mode:
            		Mode.OFF:
            			_light.visible = false
            		Mode.ON, Mode.BLINK:
            			_light.light_color = COLORS[posmod(count, COLORS.size())]
            		var other:
            			print("unknown ", other)

            func _on_lit(index: int) -> void:
            	var text := "%s: %d" % [name, index]
            	$Label.text = text if index > 0 else str(NAMES["left"])
            	var material := get_surface_override_material(0) as StandardMaterial3D
            	material.emission_energy_multiplier = clampf(speed * index, 0.0, 4.0)
            """));
        FineLine("var d: Dictionary = {}\nfor key in [\"a\", \"b\"]:\n\td[key] = 1", "var d := {a = 1, b = 2}\nd.a = 2", "var list: Array[int] = [1]\nlist[list.size() - 1] += 1",
            "var node: Node3D = load(\"res://mods/neon/part.tscn\").instantiate()\nadd_child(node)", "$Screen.set(\"visible\", false)", "%Lamp.visible = true", "$Lamps/Red.hide()",
            "var text: String = \"abc\"\nvar key := \"x\"\nprint(text[1], { key: 1 }[key])", "var tile := preload(\"res://Assets/x.png\")", "thing.set_meta(\"mine\", 1)",
            "get_parent().visible = true", "await RenderingServer.frame_post_draw", "var c := Callable(self, \"_ready\")\nc.call()", "var up := get_viewport().get_camera_3d().global_position");
        Fine("a script of the package as base", ("base.gd", "extends Node3D\nfunc blink() -> void:\n\tpass\n"), ("a.gd", "extends \"res://mods/neon/base.gd\"\nfunc _ready() -> void:\n\tblink()\n"));
    }

    private static void Names()
    {
        foreach (string name in new[] { "OS", "FileAccess", "DirAccess", "ResourceSaver", "ResourceLoader", "ClassDB", "Engine", "ProjectSettings", "EditorInterface", "Expression", "GDScript",
            "CSharpScript", "Script", "JavaClassWrapper", "JavaScriptBridge", "GDExtensionManager", "NativeMenu", "DisplayServer", "IP", "HTTPClient", "HTTPRequest", "TCPServer", "StreamPeerTCP",
            "PacketPeerUDP", "UDPServer", "WebSocketPeer", "WebRTCPeerConnection", "ENetConnection", "MultiplayerAPI", "Thread", "WorkerThreadPool", "Crypto", "PCKPacker", "ZIPPacker", "ZIPReader",
            "Input", "InputMap", "RenderingServer", "AudioServer", "PhysicsServer3D", "Performance", "Marshalls", "ConfigFile", "XRServer", "LinkButton", "FileDialog", "Window", "PlayRoom",
            "AvatarShare", "AddOns", "SomethingNew" })
            BadLine($"var a = {name}");
        BadLine("OS.execute(\"a\", [])", "str_to_var(\"x\")", "bytes_to_var(PackedByteArray())", "bytes_to_var_with_objects(PackedByteArray())", "instance_from_id(1)", "thing.get_script()", "thing.set_script(null)",
            "thing.script = null", "thing.source_code = \"\"", "thing.resource_path = \"\"", "thing.take_over_path(\"res://a\")", "thing.get_image().save_png(\"a.png\")", "Image.load_from_file(\"a\")",
            "Image.new().load(\"a\")", "thing.get_multiplayer()", "thing.rpc(\"a\")", "thing.propagate_call(\"hide\")", "thing.save_to_wav(\"a\")", "thing.advance_expression = \"a\"", "thing.uri = \"calc\"",
            "thing.unknown_thing()", "thing.InstallNow()", "thing.target = \"a.exe\"", "thing.set(\"target\", \"a.exe\")", "thing.hook_log_path = \"a\"", "RenderingServer.free_rid(thing)", "thing.GameProgramOverride = \"a\"", "thing._ready()", "thing._private");
        Bad("@tool", ("a.gd", "@tool\nextends Node\n"));
        Bad("class_name", ("a.gd", "class_name Lamp\nextends Node\n"));
        Bad("extends of a closed class", ("a.gd", "extends HTTPRequest\n"));
        Bad("extends of a script of XRCade", ("a.gd", "extends \"res://Scripts/Api/GameScreen.cs\"\n"));
        Bad("extends of a class of XRCade", ("a.gd", "extends GameScreen\n"));
        Bad("compiled script", ("a.gdc", "GDSC"));
        Bad("a script that is not UTF-8", ("a.gd", new byte[] { 0x65, 0xff, 0xfe }));
        Bad("a name that is taken", ("a.gd", "extends Node\nvar FileAccess = 1\n"));
        Bad("a denied name that is declared", ("a.gd", "extends Node\nfunc get_script():\n\tpass\n"));
    }

    private static void Dynamic()
    {
        BadLine("thing.call(\"get_\" + \"script\")", "var n = \"a\"\nthing.call(n)", "thing.callv(\"%s_script\" % \"get\", [])", "thing.call_deferred(str(\"get_\", \"script\"))", "thing.set(\"scr\" + \"ipt\", null)",
            "thing.get(\"scr\" + \"ipt\")", "thing[\"scr\" + \"ipt\"]", "thing[\"get_script\"].call()", "var k = \"script\"\nthing[k] = null", "for k in [\"script\"]:\n\tthing[k] = null", "thing.get_indexed(\"a:script\")",
            "thing.set_indexed(\"scr\" + \"ipt\", 1)", "Callable(thing, \"get_\" + \"script\").call()", "Callable(thing, \"get_script\")", "Callable.create(thing, \"get_\" + \"script\")", 
            "thing.connect(\"pressed\", Callable(thing, char(81) + \"uit\"))", "thing.emit_signal(\"pre\" + \"ssed\")", "create_tween().tween_property(thing, \"scr\" + \"ipt\", null, 1)",
            "create_tween().tween_property(thing, \"GameProgramOverride\", \"a\", 1)", "var f = thing.call\nf.call(\"get_script\")", "thing.call(max(\"a\", \"get_script\"))", "thing.call(\"tracks/0/keys\")",
            "thing.set(\"tracks/0/keys\", {})", "var d = {}\nd = thing\nd[\"scr\" + \"ipt\"] = null", "var d: Variant = thing\nd[str(1)] = null",
            "var pick: Array = [thing]\npick[0][\"scr\" + \"ipt\"] = null", "var pick := {\"a\": thing}\npick[\"a\"][\"scr\" + \"ipt\"] = null", "(thing if true else {})[\"scr\" + \"ipt\"] = null",
            "thing.set_deferred(\"scr\" + \"ipt\", null)", "thing.set_meta(\"xrcade_cabinet_id\", \"ring\")", "thing.set_meta(\"xrc\" + \"ade_cabinet_id\", \"ring\")");
        Bad("a parameter that hides a dictionary", ("a.gd", "extends Node\nvar d: Dictionary = {}\nfunc go(d) -> void:\n\td[\"scr\" + \"ipt\"] = null\n"));
        Bad("a lambda parameter that hides a dictionary", ("a.gd", "extends Node\nvar d: Dictionary = {}\nfunc go() -> void:\n\tvar f := func(d): d[\"scr\" + \"ipt\"] = null\n\tf.call(self)\n"));
        Bad("a property of the same name on another object", ("a.gd", "extends Node\nvar Phase: Dictionary = {}\nfunc go(x) -> void:\n\tx.Phase[\"scr\" + \"ipt\"] = null\n"));
    }

    private static void Paths()
    {
        BadLine("load(\"user://a.gd\")", "load(\"C:/a.gd\")", "load(\"res://Scripts/Packages/PackageStore.cs\")", "load(\"res://mods/other/a.gd\")", "load(\"res://mods/neon/../other/a.gd\")", "load(\"uid://abc\")",
            "load(\"res://a\" + \".gd\")", "var p = \"res://x\"\nload(p)", "preload(\"res://Scenes/Main/main.tscn\")", "load(\"res://project.godot\")", "var f = load", "var a = \"user://settings.json\"",
            "var a = \"\\\\\\\\server\\\\share\"", "var a = \"file:///c\"", "load(\"res://.godot/imported/a.scn\")", "load(\"a.gd\")", "load(\"RES://Scripts/a.gd\")");
        Bad("a redirect to a script", ("a.png.import", "[remap]\npath=\"res://mods/neon/a.gd\"\n"));
        Bad("a remap to a scene", ("a.tscn.remap", "[remap]\npath=\"res://mods/neon/b.tscn\"\n"));
    }

    private static void Tree()
    {
        BadLine("get_tree().root", "get_tree().quit()", "var t = get_tree()\nt.create_timer(1)", "get_tree().current_scene", "get_tree().change_scene_to_file(\"res://a.tscn\")", "get_node(\"/root/AddOns\")",
            "get_node(\"/root\")", "get_node(\"../../..\")", "$\"../../..\"", "get_parent().get_parent()", "thing.get_parent()", "thing.owner", "get_node(\"/ro\" + \"ot\")", "get_node(\"%s\" % \"/root\")",
            "var p := \"/root\"\nget_node(p)", "var p := ^\"/root/PlayRoom\"", "get_viewport().get_parent()", "get_window()", "NodePath(\"/root/\" + \"AddOns\")", "find_parent(\"Main\")", "get_tree().call_group(\"a\", \"b\")",
            "thing.get_node(\"..\")", "add_sibling(thing)", "thing.replace_by(self)", "get_tree().get_nodes_in_group(\"a\")", "var f = get_parent");
        FineLine("get_node(\"/root/XRCade\")", "get_node(\"../Lamp\")", "$\"../Lamp\".hide()");
        string deep = "[gd_scene format=3]\n[ext_resource type=\"Script\" path=\"res://mods/neon/a.gd\" id=\"1\"]\n[node name=\"N\" type=\"Node3D\"]\n[node name=\"A\" type=\"Node3D\" parent=\".\"]\n[node name=\"B\" type=\"Node3D\" parent=\"A\"]\nscript = ExtResource(\"1\")\n";
        string root = "[gd_scene format=3]\n[ext_resource type=\"Script\" path=\"res://mods/neon/a.gd\" id=\"1\"]\n[node name=\"N\" type=\"Node3D\"]\nscript = ExtResource(\"1\")\n";
        Fine("two steps up from the second level", ("cabinet.tscn", deep), ("a.gd", Body("$\"../..\".show()")));
        Bad("two steps up from a node that can be moved", ("cabinet.tscn", deep), ("a.gd", Body("$\"../..\".show()\nthing.remove_child(self)")));
        Bad("the parent of the cabinet", ("cabinet.tscn", root), ("a.gd", Body("get_parent().show()")));
        Bad("the parent of the cabinet through a base script", ("cabinet.tscn", root), ("a.gd", "extends \"res://mods/neon/b.gd\"\n"), ("b.gd", Body("get_parent().show()")));
    }

    private static void Aliases()
    {
        Bad("a class behind a constant", ("a.gd", "extends Node\nconst A = OS\n"));
        Bad("a private function of XRCade under a name of its own", ("a.gd", "extends Node\nfunc InstallNow() -> void:\n\tpass\nfunc go(x) -> void:\n\tx.InstallNow()\n"));
        Bad("the same behind a constant of another script", ("a.gd", "extends Node\nconst Foo = 1\nfunc InstallNow():\n\tpass\n"), ("b.gd", "extends Node\nfunc go(x):\n\tvar Foo = x\n\tFoo.InstallNow()\n"));
        Bad("the same behind a script of XRCade", ("a.gd", "extends Node\nconst Foo = preload(\"res://Scripts/Api/GameKeys.cs\")\nfunc InstallNow():\n\tFoo.InstallNow()\n"));
        Bad("an inner class of a closed class", ("a.gd", "extends Node\nclass A extends HTTPRequest:\n\tpass\n"));
        Bad("a class behind an enum default", ("a.gd", "extends Node\nenum E { A = OS.get_process_id() }\n"));
        Bad("a default value", ("a.gd", "extends Node\nfunc go(a = OS) -> void:\n\tpass\n"));
        Bad("an annotation argument", ("a.gd", "extends Node\n@export_range(0, OS.get_process_id()) var a := 1\n"));
    }

    private static void Scenes()
    {
        const string head = "[gd_scene format=3]\n", root = "[node name=\"Neon\" type=\"Node3D\"]\n";
        void FineScene(string what, string text) => Fine(what, ("cabinet.tscn", text));
        void BadScene(string what, string text) => Bad(what, ("cabinet.tscn", text));

        FineScene("a scene with nodes of XRCade", head + """
            [ext_resource type="Script" path="res://Scripts/Api/GameScreen.cs" id="1_a"]
            [sub_resource type="StandardMaterial3D" id="m"]
            albedo_color = Color(1, 0.5, 0, 1)
            [sub_resource type="ArrayMesh" id="mesh"]
            _surfaces = [{ "aabb": AABB(0, 0, 0, 1, 1, 1), "vertex_data": PackedByteArray("AAAA"), "name": "a", "count": 1e+10 }]
            [node name="Neon" type="Node3D"]
            [node name="Screen" type="MeshInstance3D" parent="."]
            transform = Transform3D(1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 1, 0)
            mesh = SubResource("mesh")
            surface_material_override/0 = SubResource("m")
            script = ExtResource("1_a")
            GameId = "neon"
            [node name="Other" type="Node3D" parent="Screen" node_paths=PackedStringArray("target")]
            target = NodePath("../../Screen")
            """);
        BadScene("a closed node", head + root + "[node name=\"A\" type=\"HTTPRequest\" parent=\".\"]\n");
        BadScene("a closed node with an escaped name", head + root + "[node name=\"A\" type=\"HTTPReq\\u0075est\" parent=\".\"]\n");
        BadScene("a link that opens programs", head + root + "[node name=\"A\" type=\"LinkButton\" parent=\".\"]\nuri = \"calc\"\n");
        BadScene("a script of XRCade that is not public", head + "[ext_resource type=\"Script\" path=\"res://Scripts/Packages/PackageStore.cs\" id=\"1\"]\n" + root + "script = ExtResource(\"1\")\n");
        BadScene("a scene of XRCade", head + "[ext_resource type=\"PackedScene\" path=\"res://Scenes/Main/main.tscn\" id=\"1\"]\n[node name=\"A\" instance=ExtResource(\"1\")]\n");
        BadScene("a uid that leads elsewhere", head + "[ext_resource type=\"Script\" uid=\"uid://core\" path=\"res://Scripts/Api/GameScreen.cs\" id=\"1\"]\n" + root);
        BadScene("a script written into the scene", head + "[sub_resource type=\"GDScript\" id=\"1\"]\nscript/source = \"extends Node\nfunc _ready():\n\tOS.kill(1)\n\"\n" + root + "script = SubResource(\"1\")\n");
        FineScene("a harmless script written into the scene", head + "[sub_resource type=\"GDScript\" id=\"1\"]\nscript/source = \"extends Node3D\nfunc _ready():\n\tshow()\n\"\n" + root + "script = SubResource(\"1\")\n");
        BadScene("an object as a value", head + root + "metadata/a = Object(GDScript,\"script/source\":\"extends Node\")\n");
        BadScene("a loaded resource as a value", head + root + "metadata/a = Resource(\"res://Scripts/Main/Main.cs\")\n");
        BadScene("an unknown value", head + root + "metadata/a = Something(1)\n");
        BadScene("a path out of the cabinet", head + root + "[node name=\"A\" type=\"RemoteTransform3D\" parent=\".\"]\nremote_path = NodePath(\"../../Player\")\n");
        BadScene("a path to the root", head + root + "[node name=\"A\" type=\"RemoteTransform3D\" parent=\".\"]\nremote_path = NodePath(\"/root/PlayRoom\")\n");
        BadScene("a signal to a node of XRCade", head + root + "[connection signal=\"ready\" from=\".\" to=\"..\" method=\"queue_free\"]\n");
        BadScene("a signal to a closed function", head + root + "[connection signal=\"ready\" from=\".\" to=\".\" method=\"set_script\" binds= [null]]\n");
        BadScene("a signal to a function of a node of XRCade", head + root + "[connection signal=\"ready\" from=\".\" to=\".\" method=\"InstallNow\"]\n");
        BadScene("a program setting of a node of XRCade", head + root + "GameProgramOverride = \"notepad.exe\"\n");
        BadScene("a property of a node of XRCade that is not public", head + root + "SecretThing = 1\n");
        BadScene("a mark of XRCade", head + root + "metadata/xrcade_cabinet_id = \"ring\"\n");
        BadScene("a file outside", head + root + "metadata/a = \"user://settings.json\"\n");
        string animation = head + "[sub_resource type=\"Animation\" id=\"1\"]\ntracks/0/type = \"{0}\"\ntracks/0/path = NodePath(\"{1}\")\ntracks/0/keys = {{ \"times\": PackedFloat32Array(0), \"values\": [{{ \"args\": [], \"method\": &\"{2}\" }}] }}\n" + root;
        FineScene("an animation that calls a function", string.Format(animation, "method", "Lamp", "hide"));
        BadScene("an animation that calls a closed function", string.Format(animation, "method", "Lamp", "set_script"));
        BadScene("an animation of a closed property", string.Format(animation, "value", "Lamp:script", "hide"));
        BadScene("an animation outside of the cabinet", string.Format(animation, "value", "../../Player:position", "hide"));
        BadScene("a condition that is code", head + "[sub_resource type=\"AnimationNodeStateMachineTransition\" id=\"1\"]\nadvance_expression = \"get_tree().quit()\"\n" + root);
        BadScene("a scene inside of a scene file", head + "[sub_resource type=\"PackedScene\" id=\"1\"]\n_bundled = {}\n" + root);
        BadScene("a broken file", head + "[node name=\"A\"");
        BadScene("an empty file", "");
        BadScene("two resources with one id", head + "[sub_resource type=\"BoxMesh\" id=\"1\"]\n[sub_resource type=\"BoxMesh\" id=\"1\"]\n" + root);
        Bad("a script as a resource file", ("a.tres", "[gd_resource type=\"GDScript\" format=3]\n[resource]\nscript/source = \"extends Node\"\n"));
    }

    /// <summary>Writes Godot's binary format, as far as the tests need it.</summary>
    private sealed class Resource
    {
        private readonly MemoryStream _file = new();
        private readonly List<string> _names = new();
        public readonly List<(string Type, string Path)> Externals = new();
        public readonly List<(string Type, List<(string Name, Action Value)> Properties)> Internals = new();

        public void U32(uint value) => _file.Write(BitConverter.GetBytes(value));
        private void U64(ulong value) => _file.Write(BitConverter.GetBytes(value));

        private void Raw(string text)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(text + "\0");
            U32((uint)bytes.Length);
            _file.Write(bytes);
        }

        public Action Text(string text) => () => { U32(5); Raw(text); };
        public Action Int(int value) => () => { U32(3); U32((uint)value); };
        public Action External(int index) => () => { U32(24); U32(3); U32((uint)index); };
        public Action Internal(int index) => () => { U32(24); U32(2); U32((uint)index); };
        public Action Ints(params int[] values) => () => { U32(32); U32((uint)values.Length); foreach (int v in values) U32((uint)v); };
        public Action Texts(params string[] values) => () => { U32(34); U32((uint)values.Length); foreach (string v in values) Raw(v); };
        public Action List(params Action[] values) => () => { U32(30); U32((uint)values.Length); foreach (var v in values) v(); };
        public Action Table(params (string Key, Action Value)[] values) => () => { U32(26); U32((uint)values.Length); foreach (var (key, value) in values) { Text(key)(); value(); } };

        /// <summary>The same in blocks, as Godot saves a packed file: without a second "RSRC".</summary>
        public byte[] WritePacked(string type)
        {
            const int blockBytes = 4096;
            byte[] all = Write(type, true);
            using var file = new MemoryStream();
            file.Write("RSCC"u8);
            var numbers = new List<int> { 2, blockBytes, all.Length };
            for (int at = 0; at <= all.Length; at += blockBytes)
                numbers.Add(Math.Min(blockBytes, all.Length - at));
            numbers.ForEach(n => file.Write(BitConverter.GetBytes(n)));
            file.Write(all);
            return file.ToArray();
        }

        public byte[] Write(string type, bool packed = false)
        {
            _names.AddRange(Internals.SelectMany(i => i.Properties.Select(p => p.Name)).Distinct());
            if (!packed)
                _file.Write("RSRC"u8);
            foreach (uint head in new uint[] { 0, 0, 4, 8, 6 })
                U32(head);
            Raw(type);
            U64(0);
            U32(2);
            U64(ulong.MaxValue);
            for (int i = 0; i < 11; i++)
                U32(0);
            U32((uint)_names.Count);
            _names.ForEach(Raw);
            U32((uint)Externals.Count);
            foreach (var (kind, path) in Externals)
            {
                Raw(kind);
                Raw(path);
                U64(ulong.MaxValue);
            }
            U32((uint)Internals.Count);
            var places = new List<long>();
            foreach (var _ in Internals)
            {
                Raw("local://1");
                places.Add(_file.Position);
                U64(0);
            }
            for (int i = 0; i < Internals.Count; i++)
            {
                long at = _file.Position;
                _file.Position = places[i];
                U64((ulong)at);
                _file.Position = at;
                Raw(Internals[i].Type);
                U32((uint)Internals[i].Properties.Count);
                foreach (var (name, value) in Internals[i].Properties)
                {
                    U32((uint)_names.IndexOf(name));
                    value();
                }
            }
            _file.Write("RSRC"u8);
            return _file.ToArray();
        }
    }

    public static byte[] BinaryScene(string nodeType, string method = "hide", string property = "visible", string embedded = "BoxMesh", string script = "", bool packed = false)
    {
        var file = new Resource();
        file.Internals.Add((embedded, new() { ("resource_name", file.Text("a")) }));
        if (script.Length > 0)
            file.Externals.Add(("Script", script));
        const int none = -1, noInstance = -1;
        file.Internals.Add(("PackedScene", new()
        {
            ("_bundled", file.Table(
                ("names", file.Texts("Root", "Node3D", "Child", nodeType, property, "ready", method)),
                ("variants", file.List(file.Int(1))),
                ("node_count", file.Int(2)),
                ("nodes", file.Ints(none, none, 1, 0, noInstance, 0, 0, 0, 0, 3, 2, noInstance, 1, 4, 0, 0)),
                ("conn_count", file.Int(1)),
                ("conns", file.Ints(1, 0, 5, 6, 3, 0, 0)),
                ("node_paths", file.List()),
                ("version", file.Int(3)))),
        }));
        return packed ? file.WritePacked("PackedScene") : file.Write("PackedScene");
    }

    private static void Binary()
    {
        Fine("a binary scene", ("a.scn", BinaryScene("MeshInstance3D")));
        Fine("a packed binary scene", ("a.scn", BinaryScene("MeshInstance3D", packed: true)));
        Bad("a closed node in a packed binary scene", ("a.scn", BinaryScene("HTTPRequest", packed: true)));
        Bad("a closed node in a binary scene", ("a.scn", BinaryScene("HTTPRequest")));
        Bad("a closed function in a binary scene", ("a.scn", BinaryScene("Node3D", method: "set_script")));
        Bad("a closed property in a binary scene", ("a.scn", BinaryScene("Node3D", property: "GameProgramOverride")));
        Bad("a script in a binary scene", ("a.scn", BinaryScene("Node3D", embedded: "GDScript")));
        Bad("a script of XRCade in a binary scene", ("a.scn", BinaryScene("Node3D", script: "res://Scripts/Main/Main.cs")));
        Bad("a binary scene under another name", ("a.txt", BinaryScene("HTTPRequest")));
        Bad("a binary scene that ends early", ("a.scn", BinaryScene("Node3D")[..300]));
        Bad("a compressed resource that cannot be opened", ("a.res", "RSCC...."));
        Bad("unknown content in a scene file", ("a.scn", "????????"));
        var file = new Resource();
        file.Internals.Add(("GDScript", new() { ("script/source", file.Text("extends Node")) }));
        Bad("a script as a binary resource", ("a.res", file.Write("GDScript")));
    }

    private static void Abilities()
    {
        var report = Guard(("cabinet.tscn", "[gd_scene format=3]\n[ext_resource type=\"Script\" path=\"res://Scripts/Api/GameKeys.cs\" id=\"1\"]\n[node name=\"N\" type=\"Node3D\"]\n"));
        _check(report.Abilities == PackageAbilities.Keys && !report.HasScripts && report.Problems.Count == 0, "guard names what a scene can do", report);
        report = Guard(("a.gd", Body("var port: GameSerialPort = $Port")));
        _check(report.Abilities == PackageAbilities.Serial && report.HasScripts, "guard names what a script can do", report);
    }
}
