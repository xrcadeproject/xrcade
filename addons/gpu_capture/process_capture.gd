@tool
@icon("res://addons/gpu_capture/icons/process_capture.svg")
class_name ProcessCapture
extends Node
## Captures the frames of another running Windows application into a Godot texture.
##
## Finds the target process, loads the capture hook into it at runtime and receives every
## frame it presents through shared GPU textures: no copy through system memory, and nothing
## in the target's install folder changes. The hook is removed again when this node leaves the
## tree, and the target keeps running.
##
## Use [member texture] like any other texture, or set [member apply_to] and the node assigns it
## for you. Works on every Godot renderer (Compatibility/OpenGL, Forward+ and Mobile on
## Direct3D 12 or Vulkan). The target must be a Direct3D 11 or
## Direct3D 9 application, 32 or 64 bit.
##
## [codeblock]
## var capture := ProcessCapture.new()
## capture.target = "notepad_game.exe"
## capture.apply_to = $Screen   # a MeshInstance3D, Sprite3D, Sprite2D, TextureRect...
## add_child(capture)
## [/codeblock]

## Emitted once the hook is running in the target process.
signal capture_started(pid: int)
## Emitted when the target exits or the hook was removed.
signal capture_stopped(pid: int)
## Emitted when the size of the captured frames becomes known or changes.
signal frame_size_changed(size: Vector2i)
## Emitted (at most once per Godot frame) when a new captured frame is ready.
signal frame_received

enum TargetMode {
	EXECUTABLE_NAME, ## [member target] is an executable file name, e.g. [code]game.exe[/code].
	WINDOW_TITLE, ## [member target] is part of a visible window title (case-insensitive).
	PROCESS_ID, ## [member target] is a process id.
}

## GpuCaptureInjector takes the x86_32 file next to it when the target is a 32-bit process.
const HOOK_FILE := "gpu_capture_hook.windows.x86_64.dll"

## How [member target] is matched.
@export var target_mode := TargetMode.EXECUTABLE_NAME
## The application to capture: executable name, part of its window title, or process id.
@export var target := "":
	set(v):
		if v != target:
			target = v
			_reset_target()
			update_configuration_warnings()
## Start capturing as soon as the node is ready and keep looking for the target.
## When off, call [method start].
@export var autostart := true
## Node that shows the capture. MeshInstance3D / GeometryInstance3D: the texture goes into the
## material it already uses (override, or surface 0), or a new unshaded material if it has
## none. Nodes with a [code]texture[/code] property (Sprite2D, Sprite3D, TextureRect, ...) get
## the texture.
@export var apply_to: Node:
	set(v):
		apply_to = v
		if is_inside_tree() and not Engine.is_editor_hint():
			_apply_texture()
## Material that shows the capture, used in place of [member apply_to]. Handy when several
## meshes share one material.
@export var apply_to_material: Material:
	set(v):
		apply_to_material = v
		if is_inside_tree() and not Engine.is_editor_hint():
			_apply_texture()
## StandardMaterial3D / ORMMaterial3D property that receives the texture, e.g.
## [code]albedo_texture[/code] or [code]emission_texture[/code] for a glowing screen.
@export var material_property := &"albedo_texture"
## ShaderMaterial parameter that receives the texture.
@export var shader_parameter := &"capture_texture"
## Redraw the window only when a new frame was captured (desktop only, ignored in XR).
## Cuts Godot's GPU use to almost nothing for scenes that only show the capture.
@export var draw_only_on_new_frames := false

@export_group("Hook")
## Wait until the target has run this long before loading the hook (lets launchers and
## anti-tamper loaders finish).
@export_range(0.0, 60.0, 0.5, "suffix:s") var inject_delay := 2.0
## Cap the target's frame rate while it is captured (0 = leave it alone). Frames above what
## the viewer shows only cost GPU time. The cap is lifted when the hook is removed.
@export_range(0, 1000, 1, "suffix:fps") var target_fps_limit := 0
## Also publish the frames as a Spout sender, for other Spout apps (OBS, Resolume, ...).
@export var also_publish_spout := false
## Remove the hook when this node leaves the tree.
@export var remove_hook_on_exit := true
## Where the hook writes its log. Empty = next to the hook DLL.
@export var hook_log_path := "user://gpu_capture_hook.log"

@export_group("Advanced")
## Shared-texture stream to receive. Empty = one per target process ("GpuCapture_<pid>").
## Set it to receive from a sender that something else started.
@export var sender_name := ""
## OpenGL: import the textures with GL_EXT_external_objects (zero copy). Off = WGL interop.
@export var allow_gl_external_objects := true
## Vulkan: import the textures directly. Off = copy through system memory (slow, for testing).
@export var allow_vulkan_import := true

## The captured frames. The same Texture2D object for the node's whole life.
var texture: Texture2D:
	get:
		return receiver.texture if receiver else null
## The underlying [GpuCaptureReceiver], for statistics.
var receiver: GpuCaptureReceiver
## Process id being captured, or 0.
var pid := 0
## Human-readable state, for a HUD or the log.
var status := "idle"

## A target that could not be hooked is tried again this often, this many times.
const HOOK_RETRY_MSEC := 3000
const MAX_HOOK_ATTEMPTS := 5

var _running := false
var _hooked_by_us := false
var _failed_pid := 0
var _failed_attempts := 0
var _retry_at_msec := 0
var _poll := 0.0
# Looking through all processes takes milliseconds, too long for a frame: a worker thread does it.
var _search_task := -1
var _search := {}
var _pid_age := 0.0
var _last_frames := 0
var _size := Vector2i.ZERO
var _render_loop_was := true


func _ready() -> void:
	if Engine.is_editor_hint():
		return
	receiver = GpuCaptureReceiver.new()
	receiver.name = "Receiver"
	receiver.allow_gl_external_objects = allow_gl_external_objects
	receiver.allow_vulkan_import = allow_vulkan_import
	receiver.active = false
	add_child(receiver, false, Node.INTERNAL_MODE_FRONT)
	# Run before other nodes so they see the newest frame in the same Godot frame.
	process_priority = -100
	receiver.process_priority = -101
	_apply_texture()
	if autostart:
		start()


## Start looking for the target and capture it when found.
func start() -> void:
	_running = true
	_poll = 0.0
	if draw_only_on_new_frames and not get_viewport().use_xr:
		_render_loop_was = RenderingServer.render_loop_enabled
		RenderingServer.render_loop_enabled = false
		OS.low_processor_usage_mode = true


## Stop capturing and stop the hook in the target.
func stop() -> void:
	_running = false
	remove_hook()
	pid = 0 # start() looks for the target again and wakes the hook up
	receiver.active = false
	if draw_only_on_new_frames:
		RenderingServer.render_loop_enabled = _render_loop_was
	status = "stopped"


## Stop the hook in the target now and free everything it holds there. The DLL stays loaded, asleep,
## until the target exits. Returns false if it did not stop.
func remove_hook() -> bool:
	if pid == 0 or not _hooked_by_us:
		return true
	var ok := GpuCaptureInjector.eject(pid, _hook_path())
	if ok:
		_hooked_by_us = false
		capture_stopped.emit(pid)
	else:
		push_warning("ProcessCapture: stopping the hook failed: " + GpuCaptureInjector.get_last_error())
	return ok


## True while frames are arriving from the target.
func is_capturing() -> bool:
	return receiver != null and receiver.is_connected_to_sender()


## Size of the captured frames, or (0, 0) before the first frame.
func get_frame_size() -> Vector2i:
	return _size


func _process(delta: float) -> void:
	if receiver == null or Engine.is_editor_hint():
		return
	var frames: int = receiver.get_frames_received()
	var new_frame := frames != _last_frames
	_last_frames = frames
	if new_frame:
		var s: Vector2i = receiver.get_sender_size()
		if s != _size:
			_size = s
			frame_size_changed.emit(s)
		frame_received.emit()
	if draw_only_on_new_frames and _running and not get_viewport().use_xr and \
			(new_frame or not RenderingServer.render_loop_enabled and Engine.get_process_frames() % 60 == 0):
		RenderingServer.force_draw()

	if not _running:
		return
	if _search_task != -1:
		if not WorkerThreadPool.is_task_completed(_search_task):
			return
		_finish_search()
		# The target may have been changed meanwhile.
		if _search.target == target and _search.mode == target_mode:
			_update_target(_search.pid, _search.loaded)
			return
		_poll = 0.0
	_poll -= delta
	if _poll > 0.0:
		return
	_poll = 0.5
	if pid != 0 and (_hooked_by_us or receiver.is_connected_to_sender()) and _is_same_process():
		status = receiver.get_status()
		return
	_search = {target = target, mode = target_mode, pid = 0, loaded = false}
	_search_task = WorkerThreadPool.add_task(_look_for_target.bind(_search, _hook_path().get_file()), false, "Find capture target")


func _finish_search() -> void:
	if _search_task != -1:
		WorkerThreadPool.wait_for_task_completion(_search_task)
		_search_task = -1


# Windows gives the ids of ended processes to new ones, which are younger.
func _is_same_process() -> bool:
	var age := GpuCaptureInjector.get_process_age(pid)
	# An ended process (-1) may still be listed for a moment, so the last age stays: it must not pass next time.
	if age < 0.0 or age < _pid_age:
		return false
	_pid_age = age
	return true


# On a worker thread: only reads its arguments.
static func _look_for_target(search: Dictionary, hook_file: String) -> void:
	var found := _find_target(search.target, search.mode)
	search.loaded = found != 0 and GpuCaptureInjector.is_module_loaded(found, hook_file)
	search.pid = found


func _update_target(found: int, loaded: bool) -> void:
	if found == 0:
		if pid != 0:
			capture_stopped.emit(pid)
		pid = 0
		_hooked_by_us = false
		receiver.active = sender_name != ""
		if sender_name != "":
			receiver.sender_name = sender_name
		status = "waiting for %s" % _describe_target()
		return
	if found == pid and (_hooked_by_us or receiver.is_connected_to_sender()):
		status = receiver.get_status()
		return
	if found == _failed_pid and (_failed_attempts >= MAX_HOOK_ATTEMPTS or Time.get_ticks_msec() < _retry_at_msec):
		return

	var hook := _hook_path()
	var stream := sender_name if sender_name != "" else "GpuCapture_%d" % found
	var age := GpuCaptureInjector.get_process_age(found)
	if not loaded and age < inject_delay:
		status = "found %s (pid %d), hooking in %.0f s" % [_describe_target(), found, inject_delay - age]
		return
	var log_file := ProjectSettings.globalize_path(hook_log_path) if hook_log_path != "" else ""
	var transport := 3 if also_publish_spout else 2
	if GpuCaptureInjector.inject(found, hook, stream, log_file, transport, target_fps_limit):
		# "already loaded": still sending for someone else, under its old settings.
		_attach(found, stream, GpuCaptureInjector.get_last_error() != "already loaded")
	else:
		if found != _failed_pid:
			_failed_pid = found
			_failed_attempts = 0
		_failed_attempts += 1
		_retry_at_msec = Time.get_ticks_msec() + HOOK_RETRY_MSEC
		status = "could not hook pid %d: %s" % [found, GpuCaptureInjector.get_last_error()]
		push_warning("ProcessCapture: " + status)


func _attach(p_pid: int, stream: String, by_us: bool) -> void:
	pid = p_pid
	_pid_age = 0.0
	_hooked_by_us = by_us
	receiver.sender_name = stream
	receiver.active = true
	status = "hooked pid %d" % pid
	capture_started.emit(pid)


static func _find_target(what: String, mode: TargetMode) -> int:
	if what == "":
		return 0
	match mode:
		TargetMode.EXECUTABLE_NAME:
			return GpuCaptureInjector.find_process(what)
		TargetMode.WINDOW_TITLE:
			return GpuCaptureInjector.find_process_by_window(what)
		TargetMode.PROCESS_ID:
			var p := int(what)
			return p if GpuCaptureInjector.get_process_age(p) >= 0.0 else 0
	return 0


func _describe_target() -> String:
	match target_mode:
		TargetMode.WINDOW_TITLE:
			return "a window titled \"%s\"" % target
		TargetMode.PROCESS_ID:
			return "pid %s" % target
	return target if target != "" else "<no target set>"


func _reset_target() -> void:
	_failed_pid = 0
	_failed_attempts = 0
	_poll = 0.0
	if is_inside_tree() and pid != 0:
		remove_hook()
		pid = 0


func _hook_path() -> String:
	# Editor and runs from the project: next to the extension. Exported games: Godot copies it
	# next to the executable (see [dependencies] in gpu_capture.gdextension).
	var in_project := ProjectSettings.globalize_path("res://addons/gpu_capture/bin/" + HOOK_FILE)
	if FileAccess.file_exists(in_project):
		return in_project
	return OS.get_executable_path().get_base_dir().path_join(HOOK_FILE)


func _apply_texture() -> void:
	if receiver == null:
		return
	var tex := receiver.texture
	if apply_to_material:
		_set_material_texture(apply_to_material, tex)
	if apply_to == null:
		return
	if apply_to is GeometryInstance3D:
		var gi := apply_to as GeometryInstance3D
		var mat := gi.material_override
		if mat == null and gi is MeshInstance3D and (gi as MeshInstance3D).mesh:
			mat = (gi as MeshInstance3D).get_active_material(0)
		if mat is ShaderMaterial or mat is BaseMaterial3D:
			_set_material_texture(mat, tex)
		else:
			var m := StandardMaterial3D.new()
			m.shading_mode = BaseMaterial3D.SHADING_MODE_UNSHADED
			m.albedo_texture = tex
			gi.material_override = m
	elif "texture" in apply_to:
		apply_to.set("texture", tex)
	elif apply_to is CanvasItem and (apply_to as CanvasItem).material is ShaderMaterial:
		((apply_to as CanvasItem).material as ShaderMaterial).set_shader_parameter(shader_parameter, tex)
	else:
		push_warning("ProcessCapture: don't know how to show the capture on %s" % apply_to)


func _set_material_texture(mat: Material, tex: Texture2D) -> void:
	if mat is ShaderMaterial:
		(mat as ShaderMaterial).set_shader_parameter(shader_parameter, tex)
	elif mat is BaseMaterial3D:
		if material_property == &"emission_texture":
			(mat as BaseMaterial3D).emission_enabled = true
		mat.set(material_property, tex)
	else:
		push_warning("ProcessCapture: can't put the capture into %s" % mat)


func _exit_tree() -> void:
	if Engine.is_editor_hint():
		return
	_finish_search()
	if remove_hook_on_exit:
		remove_hook()
	if draw_only_on_new_frames and not RenderingServer.render_loop_enabled:
		RenderingServer.render_loop_enabled = _render_loop_was


func _get_configuration_warnings() -> PackedStringArray:
	var w := PackedStringArray()
	if target == "" and sender_name == "":
		w.append("Set target to the application to capture.")
	if OS.get_name() != "Windows":
		w.append("GPU Capture only works on Windows.")
	return w
