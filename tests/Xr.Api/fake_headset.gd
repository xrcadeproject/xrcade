extends XRInterfaceExtension
## Stands in for a headset, see resolution_test.gd.
# Two eyes with asymmetric views, drawn into a texture array like a headset's swapchain.
var size := Vector2(800, 880)
var on := false
var tex := RID()
var head := XRPositionalTracker.new()
func make():
	var i := Image.create(int(size.x), int(size.y), false, Image.FORMAT_RGBA8)
	i.fill(Color.MAGENTA)
	tex = RenderingServer.texture_2d_layered_create([i, i.duplicate()], RenderingServer.TEXTURE_LAYERED_2D_ARRAY)
	head.type = XRServer.TRACKER_HEAD
	head.name = &"head"
	XRServer.add_tracker(head)
	head.set_pose(&"default", Transform3D(Basis(), Vector3(0, 1.5, 0)), Vector3.ZERO, Vector3.ZERO, XRPose.XR_TRACKING_CONFIDENCE_HIGH)
func _get_name(): return &"FakeXR"
func _get_capabilities(): return XRInterface.XR_STEREO
func _is_initialized(): return on
func _initialize():
	on = true
	XRServer.primary_interface = self
	return true
func _uninitialize(): on = false
func _get_tracking_status(): return XRInterface.XR_NORMAL_TRACKING
func _get_render_target_size(): return size
func _get_view_count(): return 2
func _get_color_texture(): return tex
func _get_camera_transform(): return Transform3D(Basis(), Vector3(0, 1.5, 0))
func _get_camera_offsets(_t): return [Transform3D(Basis(), Vector3(-0.032, 0, 0)), Transform3D(Basis(), Vector3(0.032, 0, 0))] as Array[Transform3D]
func _get_camera_projections(_t, _aspect, near, far):
	return [Projection.create_frustum(-1.2 * near, 0.9 * near, -1.15 * near, 1.15 * near, near, far),
		Projection.create_frustum(-0.9 * near, 1.2 * near, -1.15 * near, 1.15 * near, near, far)] as Array[Projection]
func _pre_draw_viewport(_rt): return true
func _post_draw_viewport(_rt, _rect): pass
func _process(): pass
func _pre_render(): pass
func _end_frame(): pass
