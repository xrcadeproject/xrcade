using Godot;
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

public partial class XRHaptic : Node
{
	public static XRHaptic instance;

	/// <summary>Turns all controller vibration on or off (player setting).</summary>
	public static bool Enabled = true;
	/// <summary>Multiplies the amplitude of every pulse; the result is clamped to 0..1 (player setting).</summary>
	public static float AmplitudeScale = 1f;
	/// <summary>Multiplies the length of every pulse (player setting).</summary>
	public static float DurationScale = 1f;
	private XROrigin3D origin;
	private static XRNode3D leftHandNode, rightHandNode;
	private static bool initialized = false;	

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

	private static Dictionary<string, List<double[]>> hapticSequencePreset = new Dictionary<string, List<double[]>>()
	{
		{ "Touch", new List<double[]> { new double[] { 0, 0.75, 0.1 } } },
		{ "Light", new List<double[]> { // List = vibration sequences
			new double[] { 0, 0.3, 0.01 }, // { frequency, amplitude, duration }
			new double[] { 0, 0, 0.01 },
			new double[] { 1000, 1, 0.0075 },
			} 
		},
		{ "Medium", new List<double[]> {
			new double[] { 0, 0.6, 0.02 },
			new double[] { 0, 0, 0.01 },
			new double[] { 1000, 1, 0.0075 },
			}
		},
		{ "Heavy", new List<double[]> {
			new double[] { 0, 1, 0.04 },
			new double[] { 0, 0, 0.01 },
			new double[] { 1000, 1, 0.0075 },
			}
		},
	};

	public override void _Ready()
	{
		initialize();
	}

	private void initialize()
	{
		if (initialized)
			return;
		instance = this;
		origin = this.GetParent<XROrigin3D>();
		leftHandNode = origin.GetNode<XRNode3D>("LeftHand");
		rightHandNode = origin.GetNode<XRNode3D>("RightHand");
		initialized = true;
	}

	public async void SendHapticPulse(Hand hand, HapticType type)
	{
		if (!Enabled || AmplitudeScale <= 0f)
			return;
		initialize();
		XRNode3D controller = hand == Hand.Left ? leftHandNode : rightHandNode;
		if (controller == null)
			return;
		string hapticName = type.ToString();
		// double lastHapticTime = 0;
		foreach (var hapticData in hapticSequencePreset[hapticName])
		{
			double amplitude = Math.Clamp(hapticData[1] * AmplitudeScale, 0.0, 1.0);
			double duration = hapticData[2] * DurationScale;
			controller.TriggerHapticPulse("haptic", hapticData[0], amplitude, duration, 0);
			await ToSignal(instance.GetTree().CreateTimer(duration), "timeout");
			// lastHapticTime += hapticData[2];
		}
	}
}
