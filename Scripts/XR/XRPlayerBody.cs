using Godot;
using Xrcade.UI;

/// <summary>
/// Native room-scale player body. Replaces godot-xr-tools' PlayerBody,
/// MovementDirect and MovementTurn.
///
/// Place it as a top-level CharacterBody3D child of the XROrigin3D with a
/// CollisionShape3D (capsule) child. Each physics frame it follows the
/// headset horizontally, applies thumbstick locomotion and gravity, and
/// moves the origin by whatever the body actually travelled, so walls and
/// floors are respected.
/// </summary>
public partial class XRPlayerBody : CharacterBody3D
{
	[ExportGroup("Rig")]
	[Export] public XROrigin3D Origin;
	[Export] public XRCamera3D Camera;
	[Export] public CollisionShape3D Collider;
	[Export] public float BodyRadius = 0.3f;
	[Export] public float MinHeight = 0.6f;
	[Export] public float MaxHeight = 2.5f;

	[ExportGroup("Direct movement")]
	[Export] public XRController3D MoveController;
	[Export] public string MoveAction = "primary";
	[Export] public float MaxSpeed = 1.0f;

	[ExportGroup("Turning")]
	[Export] public XRController3D TurnController;
	[Export] public string TurnAction = "primary";
	[Export] public bool SmoothTurn = false;
	[Export(PropertyHint.Range, "5,90,1")] public float SnapTurnDegrees = 30f;
	[Export] public float SmoothTurnDegreesPerSecond = 120f;

	/// <summary>Moves with the turning stick and turns with the moving one.</summary>
	[Export] public bool SwapSticks = false;

	[ExportGroup("Input")]
	[Export(PropertyHint.Range, "0,0.9,0.01")] public float Deadzone = 0.2f;

	[ExportGroup("Comfort")]
	/// <summary>Freezes thumbstick movement and turning (cabinet lock). Room-scale walking still works.</summary>
	[Export] public bool LocomotionLocked = false;
	/// <summary>Raises (or lowers) the view above the floor, in metres. Lets seated or short players reach the cabinet.</summary>
	[Export(PropertyHint.Range, "-1,1,0.01")] public float HeightOffset = 0f;

	private const float SnapPress = 0.6f;
	private const float SnapRelease = 0.3f;

	private float _gravity;
	private bool _snapLatched;
	private CapsuleShape3D _capsule;

	public override void _Ready()
	{
		Origin ??= GetParent() as XROrigin3D;
		Camera ??= Origin?.GetNodeOrNull<XRCamera3D>("XRCamera3D");
		Collider ??= GetNodeOrNull<CollisionShape3D>("CollisionShape3D");

		if (Origin == null || Camera == null)
		{
			GD.PushError("XRPlayerBody: Origin and Camera must be set.");
			SetPhysicsProcess(false);
			return;
		}

		TopLevel = true;
		UpDirection = Vector3.Up;
		_gravity = (float)ProjectSettings.GetSetting("physics/3d/default_gravity", 9.8f);

		if (Collider != null)
		{
			_capsule = Collider.Shape as CapsuleShape3D ?? new CapsuleShape3D();
			Collider.Shape = _capsule;
		}

		GlobalTransform = new Transform3D(Basis.Identity, Origin.GlobalPosition);
	}

	public override void _PhysicsProcess(double delta)
	{
		float dt = (float)delta;

		HandleTurn(dt);
		UpdateCollider();

		// Follow the headset horizontally (room-scale), feet stay on the body.
		Vector3 head = Camera.GlobalPosition;
		Vector3 start = new Vector3(head.X, GlobalPosition.Y, head.Z);
		GlobalPosition = start;

		Vector3 horizontal = GetMoveDirection() * MaxSpeed;
		float vertical = IsOnFloor() ? 0f : Velocity.Y - _gravity * dt;
		Velocity = new Vector3(horizontal.X, vertical, horizontal.Z);
		MoveAndSlide();

		// Carry the origin along with whatever the body actually moved, keeping the
		// view HeightOffset above the body (the origin starts at the body position).
		Vector3 origin = Origin.GlobalPosition + (GlobalPosition - start);
		origin.Y = GlobalPosition.Y + HeightOffset;
		Origin.GlobalPosition = origin;
	}

	private Vector3 GetMoveDirection()
	{
		var (hand, action) = SwapSticks ? (TurnController, TurnAction) : (MoveController, MoveAction);
		if (LocomotionLocked || hand == null || !hand.GetIsActive() || UiPointer.CapturesStick(hand))
			return Vector3.Zero;

		Vector2 stick = ApplyDeadzone(hand.GetVector2(action));
		if (stick == Vector2.Zero)
			return Vector3.Zero;

		Basis cam = Camera.GlobalTransform.Basis;
		Vector3 forward = Flatten(-cam.Z);
		Vector3 right = Flatten(cam.X);
		Vector3 dir = right * stick.X + forward * stick.Y;
		return dir.LengthSquared() > 1f ? dir.Normalized() : dir;
	}

	private void HandleTurn(float dt)
	{
		var (hand, action) = SwapSticks ? (MoveController, MoveAction) : (TurnController, TurnAction);
		if (LocomotionLocked || hand == null || !hand.GetIsActive() || UiPointer.CapturesStick(hand))
			return;

		float x = hand.GetVector2(action).X;

		if (SmoothTurn)
		{
			if (Mathf.Abs(x) > Deadzone)
				RotateAroundHead(-x * Mathf.DegToRad(SmoothTurnDegreesPerSecond) * dt);
			return;
		}

		if (_snapLatched)
		{
			if (Mathf.Abs(x) < SnapRelease)
				_snapLatched = false;
			return;
		}

		if (Mathf.Abs(x) > SnapPress)
		{
			RotateAroundHead(-Mathf.Sign(x) * Mathf.DegToRad(SnapTurnDegrees));
			_snapLatched = true;
		}
	}

	// Turn the play space around the player's head so the view doesn't swing sideways.
	private void RotateAroundHead(float angle)
	{
		Vector3 pivot = Camera.GlobalPosition;
		Transform3D t = Origin.GlobalTransform;
		t.Origin -= pivot;
		t = t.Rotated(Vector3.Up, angle);
		t.Origin += pivot;
		Origin.GlobalTransform = t;
	}

	private void UpdateCollider()
	{
		if (_capsule == null)
			return;
		float height = Mathf.Clamp(Camera.Position.Y, MinHeight, MaxHeight);
		_capsule.Radius = BodyRadius;
		_capsule.Height = Mathf.Max(height, BodyRadius * 2f);
		Collider.Position = new Vector3(0f, _capsule.Height * 0.5f, 0f);
	}

	private Vector2 ApplyDeadzone(Vector2 v)
	{
		float len = v.Length();
		if (len <= Deadzone)
			return Vector2.Zero;
		return v / len * Mathf.Min((len - Deadzone) / (1f - Deadzone), 1f);
	}

	private static Vector3 Flatten(Vector3 v)
	{
		v.Y = 0f;
		return v.LengthSquared() > 1e-6f ? v.Normalized() : Vector3.Zero;
	}
}
