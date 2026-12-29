using Godot;
using System.Collections.Generic;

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

	/// <summary>How many times OpenXR was asked to start in this process. Never more than one.</summary>
	public static int InitializeAttempts { get; private set; }

	/// <summary>Whether OpenXR is initialized and can be shared by another scene.</summary>
	public static bool SessionReady => _shared != null && _shared.IsInitialized();

	/// <summary>Process-wide count, readable from a node's script as well as from C#.</summary>
	public int GetInitializeAttempts() => InitializeAttempts;

	private static OpenXRInterface _shared;
	private static bool _attachAttempted;
	private static bool _handlersAttached;
	private static bool _pictureScaleSet;
	private static bool _sessionBegun;
	private static bool _hasFocus;
	private static readonly List<XRStartup> Listeners = new();

	private bool _registered;
	private bool _startedEmitted;
	private bool _announceStart;

	/// <summary>Match the physics tick rate to the headset refresh rate.</summary>
	[Export] public bool SyncPhysicsToRefreshRate = true;

	[Signal] public delegate void XRStartedEventHandler();
	[Signal] public delegate void XREndedEventHandler();
	[Signal] public delegate void FocusLostEventHandler();
	[Signal] public delegate void FocusGainedEventHandler();
	[Signal] public delegate void PoseRecenteredEventHandler();

	public override void _Ready()
	{
		if (!_attachAttempted)
		{
			_attachAttempted = true;
			_shared = XRServer.FindInterface("OpenXR") as OpenXRInterface;
			if (_shared == null)
			{
				GD.PushWarning("XRStartup: OpenXR interface not found, running without XR.");
				return;
			}

			if (!_shared.IsInitialized())
			{
				InitializeAttempts++;
				if (!_shared.Initialize())
				{
					GD.PushWarning("XRStartup: OpenXR failed to initialize, running without XR.");
					_shared = null;
					return;
				}
			}

			AttachHandlers();
			// The headset drives frame pacing; desktop v-sync would cap us at the monitor rate.
			DisplayServer.WindowSetVsyncMode(DisplayServer.VSyncMode.Disabled);
			if (!_pictureScaleSet)
			{
				_pictureScaleSet = true;
				PictureScale = Xrcade.Settings.GraphicsSettings.RenderScale.Value / 100f;
				_shared.RenderTargetSizeMultiplier = PictureScale;
			}
			_sessionBegun = _shared.GetSessionState() is OpenXRInterface.SessionState.Synchronized
				or OpenXRInterface.SessionState.Visible or OpenXRInterface.SessionState.Focused;
		}

		if (_shared == null || !_shared.IsInitialized())
			return;

		Listeners.Add(this);
		_registered = true;
		GetViewport().UseXR = true;
		if (_sessionBegun)
		{
			// A scene loaded after the headset's session began gets its XRStarted once its own
			// deferred _Ready hooks (settings, physics ticks) had a chance to connect.
			_announceStart = true;
			SetProcess(true);
		}
	}

	public override void _ExitTree()
	{
		if (_registered)
		{
			Listeners.Remove(this);
			_registered = false;
		}
		SetProcess(false);
	}

	public override void _Process(double delta)
	{
		if (!_announceStart)
			return;
		_announceStart = false;
		SetProcess(false);
		if (!_sessionBegun || _shared == null || !_shared.IsInitialized())
			return;
		AnnounceStarted();
	}

	private static void AttachHandlers()
	{
		if (_handlersAttached)
			return;
		_handlersAttached = true;
		_shared.SessionBegun += OnSessionBegun;
		_shared.SessionVisible += OnSessionVisible;
		_shared.SessionFocussed += OnSessionFocussed;
		_shared.SessionStopping += OnSessionStopping;
		_shared.PoseRecentered += OnPoseRecentered;
	}

	private static List<XRStartup> Snapshot()
	{
		var alive = new List<XRStartup>(Listeners.Count);
		foreach (XRStartup listener in Listeners)
		{
			if (listener != null && GodotObject.IsInstanceValid(listener))
				alive.Add(listener);
		}
		return alive;
	}

	private static void OnSessionBegun()
	{
		_sessionBegun = true;
		foreach (XRStartup listener in Snapshot())
			listener.AnnounceStarted();
	}

	private void AnnounceStarted()
	{
		if (_startedEmitted)
			return;
		_startedEmitted = true;
		_announceStart = false;
		ApplyRefreshRate();
		EmitSignal(SignalName.XRStarted);
	}

	/// <summary>Asks the headset for the best rate up to <see cref="MaximumRefreshRate"/>.</summary>
	public void ApplyRefreshRate()
	{
		if (_shared == null || !_shared.IsInitialized())
			return;
		float rate = PickRefreshRate();
		if (rate <= 0f)
			return;
		_shared.DisplayRefreshRate = rate;
		if (SyncPhysicsToRefreshRate)
			Engine.PhysicsTicksPerSecond = Mathf.RoundToInt(rate);
		GD.Print($"XRStartup: display refresh rate {rate:0.#} Hz");
	}

	private float PickRefreshRate()
	{
		float best = 0f;
		foreach (Variant v in _shared.GetAvailableDisplayRefreshRates())
		{
			float r = v.AsSingle();
			// Headsets report rates such as 119.99999 or 90.00001.
			if (r > best && (MaximumRefreshRate <= 0f || r <= MaximumRefreshRate + 0.5f))
				best = r;
		}
		return best > 0f ? best : _shared.DisplayRefreshRate;
	}

	// "visible" after "focussed" means the user opened the system menu / removed the headset.
	private static void OnSessionVisible()
	{
		if (!_hasFocus)
			return;
		_hasFocus = false;
		foreach (XRStartup listener in Snapshot())
			listener.EmitSignal(SignalName.FocusLost);
	}

	private static void OnSessionFocussed()
	{
		_hasFocus = true;
		foreach (XRStartup listener in Snapshot())
			listener.EmitSignal(SignalName.FocusGained);
	}

	private static void OnSessionStopping()
	{
		_sessionBegun = false;
		foreach (XRStartup listener in Snapshot())
		{
			listener._startedEmitted = false;
			listener._announceStart = false;
			listener.EmitSignal(SignalName.XREnded);
		}
	}

	private static void OnPoseRecentered()
	{
		XRServer.CenterOnHmd(XRServer.RotationMode.ResetButKeepTilt, true);
		foreach (XRStartup listener in Snapshot())
			listener.EmitSignal(SignalName.PoseRecentered);
	}
}
