using System;
using System.Collections.Generic;
using System.Linq;
using Godot;

/// <summary>
/// Vibration of both controllers. Touches come in through <see cref="Feel"/>, the notes of the game through
/// <see cref="HandNotes"/>, and <see cref="HapticMixer"/> decides what it feels like. Sent anew every frame.
/// </summary>
public partial class XRHaptic : Node
{
	public static XRHaptic instance;

	/// <summary>Turns all controller vibration on or off (player setting).</summary>
	public static bool Enabled = true;
	/// <summary>Multiplies the amplitude of every vibration; the result is clamped to 0..1 (player setting).</summary>
	public static float AmplitudeScale = 1f;
	/// <summary>Multiplies the length of every impact (player setting).</summary>
	public static float DurationScale = 1f;
	/// <summary>Notes of the game are felt: a hit, a hold, its end (player setting).</summary>
	public static bool FollowGame = true;

	public enum Hand
	{
		Left,
		Right
	}
	public enum HapticType
	{
		/// <summary>A hand touches a game sensor.</summary>
		Touch,
		Light,
		Medium,
		Heavy
	}
	/// <summary>What a hand touches. The names are part of the API for cabinets.</summary>
	public enum Surface
	{
		Glass,
		Button
	}

	// Delay, seconds, frequency (0: the controller's own) and amplitude of each pulse.
	private static readonly Dictionary<HapticType, (double Delay, double Seconds, double Frequency, double Amplitude)[]> Plain = new()
	{
		[HapticType.Touch] = new (double, double, double, double)[] { (0, 0.012, 230, 0.75), (0.012, 0.028, 170, 0.3) },
		[HapticType.Light] = new (double, double, double, double)[] { (0, 0.010, 0, 0.3), (0.020, 0.0075, 0, 0.8) },
		[HapticType.Medium] = new (double, double, double, double)[] { (0, 0.020, 0, 0.6), (0.030, 0.0075, 0, 1.0) },
		[HapticType.Heavy] = new (double, double, double, double)[] { (0, 0.040, 0, 1.0), (0.050, 0.0075, 0, 1.0) },
	};

	private const float HardestHit = 2f; // m/s

	private sealed class Side
	{
		public XRNode3D Controller;
		public readonly HapticMixer Mixer = new();
		// How many areas of the hand are on each button or cell.
		public readonly Dictionary<Area3D, int> On = new();
	}

	private readonly Side[] _sides = { new(), new() };

	public override void _Ready()
	{
		instance = this;
		var origin = GetParent<XROrigin3D>();
		_sides[(int)Hand.Left].Controller = origin.GetNode<XRNode3D>("LeftHand");
		_sides[(int)Hand.Right].Controller = origin.GetNode<XRNode3D>("RightHand");
		// After the hands.
		ProcessPriority = 20;
	}

	public override void _ExitTree()
	{
		if (instance == this)
			instance = null;
	}

	private static double Now => Time.GetTicksUsec() / 1e6;

	public void SendHapticPulse(Hand hand, HapticType type)
	{
		foreach (var pulse in Plain[type])
			_sides[(int)hand].Mixer.Play(pulse.Delay, pulse.Seconds, pulse.Frequency, pulse.Amplitude, Now);
	}

	/// <summary>A hand's area came onto a button or touch cell, or left it.</summary>
	public void Feel(Area3D handArea, Area3D area, Surface surface, bool touched)
	{
		var controller = Xrcade.UI.XRHands.ControllerOf(handArea);
		var side = Array.Find(_sides, s => s.Controller == controller);
		if (controller == null || side == null)
			return;
		foreach (var gone in side.On.Keys.Where(a => !IsInstanceValid(a) || !a.IsInsideTree()).ToArray())
			side.On.Remove(gone);
		int count = side.On.GetValueOrDefault(area);
		if (!touched)
		{
			if (count > 1)
				side.On[area] = count - 1;
			else if (side.On.Remove(area) && (surface == Surface.Button || side.On.Count == 0))
				side.Mixer.Play(surface == Surface.Button ? HapticMixer.Effect.ButtonLeave : HapticMixer.Effect.GlassLeave, 1, Now);
			return;
		}
		side.On[area] = count + 1;
		if (count > 0)
			return;
		bool first = side.On.Count == 1;
		side.Mixer.Play(surface == Surface.Button ? HapticMixer.Effect.ButtonPress
			: first ? HapticMixer.Effect.GlassTouch : HapticMixer.Effect.Crossing, SolidHand.SpeedOf(handArea) / HardestHit, Now);
		if (FollowGame && HandNotes.Of(area) != HandNotes.Kind.None && !side.Mixer.Holding)
			side.Mixer.Play(HapticMixer.Effect.NoteHit, 1, Now);
	}

	/// <summary>How far a hand pulls at what it sticks to, from 0 to 1.</summary>
	public void SetPull(Node3D controller, float pull)
	{
		if (Array.Find(_sides, s => s.Controller == controller) is { } side)
			side.Mixer.Pull = pull;
	}

	/// <summary>A hand was pulled off what it stuck to.</summary>
	public void SnapOff(Node3D controller)
	{
		if (Array.Find(_sides, s => s.Controller == controller) is { } side)
			side.Mixer.Play(HapticMixer.Effect.SnapOff, 1, Now);
	}

	public override void _Process(double delta)
	{
		double frame = Math.Clamp(delta, 0.005, 0.03);
		foreach (var side in _sides)
		{
			bool holding = FollowGame && side.On.Keys.Any(a => IsInstanceValid(a) && HandNotes.Of(a) == HandNotes.Kind.Hold);
			if (side.Mixer.Holding && !holding && side.On.Count > 0)
				side.Mixer.Play(HapticMixer.Effect.HoldEnd, 1, Now);
			side.Mixer.Holding = holding;
			side.Mixer.DurationScale = DurationScale;
			if (side.Mixer.Next(Now, frame) is not { } output || !Enabled || AmplitudeScale <= 0f || side.Controller == null)
				continue;
			side.Controller.TriggerHapticPulse("haptic", output.Frequency, Math.Min(1.0, output.Amplitude * AmplitudeScale), output.Seconds, 0);
		}
	}
}
