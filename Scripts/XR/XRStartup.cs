using Godot;

/// <summary>
/// Native OpenXR bootstrap. Replaces godot-xr-tools' StartXR.
/// Enables XR on the main viewport, picks the best display refresh rate,
/// matches physics ticks to it and forwards OpenXR session events.
/// </summary>
public partial class XRStartup : Node
{
	/// <summary>Highest refresh rate to request from the headset (0 = no limit).</summary>
	[Export] public float MaximumRefreshRate = 144f;

	/// <summary>
	/// Size of the headset's pictures relative to what the headset asks for. Set once per run, before
	/// the first picture: see <see cref="Xrcade.Settings.GraphicsSettings.RenderScale"/>.
	/// </summary>
	public static float PictureScale { get; private set; } = 1f;

	private static bool _pictureScaleSet;

	/// <summary>Match the physics tick rate to the headset refresh rate.</summary>
	[Export] public bool SyncPhysicsToRefreshRate = true;

	[Signal] public delegate void XRStartedEventHandler();
	[Signal] public delegate void XREndedEventHandler();
	[Signal] public delegate void FocusLostEventHandler();
	[Signal] public delegate void FocusGainedEventHandler();
	[Signal] public delegate void PoseRecenteredEventHandler();

	private OpenXRInterface _xr;
	private bool _hasFocus;

	public override void _Ready()
	{
		_xr = XRServer.FindInterface("OpenXR") as OpenXRInterface;
		if (_xr == null)
		{
			GD.PushWarning("XRStartup: OpenXR interface not found, running without XR.");
			return;
		}

		if (!_xr.IsInitialized() && !_xr.Initialize())
		{
			GD.PushWarning("XRStartup: OpenXR failed to initialize, running without XR.");
			_xr = null;
			return;
		}

		_xr.SessionBegun += OnSessionBegun;
		_xr.SessionVisible += OnSessionVisible;
		_xr.SessionFocussed += OnSessionFocussed;
		_xr.SessionStopping += OnSessionStopping;
		_xr.PoseRecentered += OnPoseRecentered;

		// The headset drives frame pacing; desktop v-sync would cap us at the monitor rate.
		DisplayServer.WindowSetVsyncMode(DisplayServer.VSyncMode.Disabled);
		if (!_pictureScaleSet)
		{
			_pictureScaleSet = true;
			PictureScale = Xrcade.Settings.GraphicsSettings.RenderScale.Value / 100f;
			_xr.RenderTargetSizeMultiplier = PictureScale;
		}
		GetViewport().UseXR = true;
	}

	public override void _ExitTree()
	{
		if (_xr == null)
			return;
		_xr.SessionBegun -= OnSessionBegun;
		_xr.SessionVisible -= OnSessionVisible;
		_xr.SessionFocussed -= OnSessionFocussed;
		_xr.SessionStopping -= OnSessionStopping;
		_xr.PoseRecentered -= OnPoseRecentered;
	}

	private void OnSessionBegun()
	{
		ApplyRefreshRate();
		EmitSignal(SignalName.XRStarted);
	}

	/// <summary>Asks the headset for the best rate up to <see cref="MaximumRefreshRate"/>.</summary>
	public void ApplyRefreshRate()
	{
		if (_xr == null || !_xr.IsInitialized())
			return;
		float rate = PickRefreshRate();
		if (rate <= 0f)
			return;
		_xr.DisplayRefreshRate = rate;
		if (SyncPhysicsToRefreshRate)
			Engine.PhysicsTicksPerSecond = Mathf.RoundToInt(rate);
		GD.Print($"XRStartup: display refresh rate {rate:0.#} Hz");
	}

	private float PickRefreshRate()
	{
		float best = 0f;
		foreach (Variant v in _xr.GetAvailableDisplayRefreshRates())
		{
			float r = v.AsSingle();
			// Headsets report rates such as 119.99999 or 90.00001.
			if (r > best && (MaximumRefreshRate <= 0f || r <= MaximumRefreshRate + 0.5f))
				best = r;
		}
		return best > 0f ? best : _xr.DisplayRefreshRate;
	}

	// "visible" after "focussed" means the user opened the system menu / removed the headset.
	private void OnSessionVisible()
	{
		if (!_hasFocus)
			return;
		_hasFocus = false;
		EmitSignal(SignalName.FocusLost);
	}

	private void OnSessionFocussed()
	{
		_hasFocus = true;
		EmitSignal(SignalName.FocusGained);
	}

	private void OnSessionStopping()
	{
		EmitSignal(SignalName.XREnded);
	}

	private void OnPoseRecentered()
	{
		XRServer.CenterOnHmd(XRServer.RotationMode.ResetButKeepTilt, true);
		EmitSignal(SignalName.PoseRecentered);
	}
}
