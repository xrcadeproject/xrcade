using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using Xrcade.Api;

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
		public readonly Dictionary<Area3D, Contact> On = new();
		// Strength of the held note the hand is on. Null: on none.
		public double? Held;
		public float Level;
	}

	// A button or cell with a hand on it.
	private sealed class Contact
	{
		/// <summary>How many areas of the hand are on it.</summary>
		public int Count;
		public CabinetSettings Cabinet;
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
		side.On.TryGetValue(area, out var contact);
		string name = surface == Surface.Button ? CabinetSettings.ButtonVibration : CabinetSettings.GlassVibration;
		if (!touched)
		{
			if (contact == null || --contact.Count > 0)
				return;
			side.On.Remove(area);
			if (surface == Surface.Button || side.On.Count == 0)
				side.Mixer.Play(surface == Surface.Button ? HapticMixer.Effect.ButtonLeave : HapticMixer.Effect.GlassLeave, 1, Now, StrengthOf(contact.Cabinet, name));
			return;
		}
		if (contact != null)
		{
			contact.Count++;
			return;
		}
		var cabinet = CabinetSettings.Around(area);
		side.On[area] = new Contact { Count = 1, Cabinet = cabinet };
		bool first = side.On.Count == 1;
		side.Mixer.Play(surface == Surface.Button ? HapticMixer.Effect.ButtonPress
			: first ? HapticMixer.Effect.GlassTouch : HapticMixer.Effect.Crossing, SolidHand.SpeedOf(handArea) / HardestHit, Now, StrengthOf(cabinet, name));
		if (!FollowGame)
			return;
		var kind = HandNotes.Of(area);
		if (kind == HandNotes.Kind.Swipe)
			side.Mixer.Play(HapticMixer.Effect.SwipeTick, 1, Now, NoteStrength(cabinet, area));
		else if (kind is HandNotes.Kind.Tap or HandNotes.Kind.Hold && side.Held == null)
			side.Mixer.Play(HapticMixer.Effect.NoteHit, 1, Now, NoteStrength(cabinet, area));
	}

	private static double StrengthOf(CabinetSettings cabinet, string name) => IsInstanceValid(cabinet) ? cabinet.VibrationOf(name) ?? 1 : 1;

	private static double NoteStrength(CabinetSettings cabinet, Area3D area) => IsInstanceValid(cabinet)
		? cabinet.VibrationOf(HandNotes.TypeOf(area)) ?? cabinet.VibrationOf(HandNotes.Of(area).ToString().ToLowerInvariant()) ?? 1 : 1;

	private static double PullStrength(Side side, Area3D note) =>
		NoteStrength(side.On.TryGetValue(note, out var contact) ? contact.Cabinet : CabinetSettings.Around(note), note);

	/// <summary>How far a hand pulls at the note it sticks to, from 0 to 1.</summary>
	public void SetPull(Node3D controller, float pull, Area3D note)
	{
		if (Array.Find(_sides, s => s.Controller == controller) is not { } side)
			return;
		side.Mixer.Pull = pull;
		if (note != null)
			side.Mixer.PullStrength = PullStrength(side, note);
	}

	/// <summary>How strong a controller vibrates in this frame, before the player's settings. 0: not at all.</summary>
	public float LevelOf(Node3D controller) => Array.Find(_sides, s => s.Controller == controller)?.Level ?? 0f;

	/// <summary>A hand was pulled off the note it stuck to.</summary>
	public void SnapOff(Node3D controller, Area3D note)
	{
		if (Array.Find(_sides, s => s.Controller == controller) is { } side)
			side.Mixer.Play(HapticMixer.Effect.SnapOff, 1, Now, PullStrength(side, note));
	}

	/// <summary>The strength of the notes of a kind that the hand is on. Null: none.</summary>
	private static double? Strongest(Side side, HandNotes.Kind kind)
	{
		double? strongest = null;
		if (!FollowGame)
			return null;
		foreach (var (area, contact) in side.On)
		{
			if (IsInstanceValid(area) && HandNotes.Of(area) == kind)
				strongest = Math.Max(strongest ?? 0, NoteStrength(contact.Cabinet, area));
		}
		return strongest;
	}

	public override void _Process(double delta)
	{
		double frame = Math.Clamp(delta, 0.005, 0.03);
		foreach (var side in _sides)
		{
			double? held = Strongest(side, HandNotes.Kind.Hold);
			if (side.Held is { } before && held == null && side.On.Count > 0)
				side.Mixer.Play(HapticMixer.Effect.HoldEnd, 1, Now, before);
			side.Held = held;
			side.Mixer.Holding = held ?? 0;
			side.Mixer.Tracing = Strongest(side, HandNotes.Kind.Trace) ?? 0;
			side.Mixer.DurationScale = DurationScale;
			var next = side.Mixer.Next(Now, frame);
			side.Level = (float)(next?.Amplitude ?? 0);
			if (next is not { } output || !Enabled || AmplitudeScale <= 0f || side.Controller == null)
				continue;
			side.Controller.TriggerHapticPulse("haptic", output.Frequency, Math.Min(1.0, output.Amplitude * AmplitudeScale), output.Seconds, 0);
		}
	}
}
