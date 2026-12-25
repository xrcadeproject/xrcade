using System;
using System.Collections.Generic;
using System.Linq;
using Godot;

namespace Xrcade.Avatars;

/// <summary>Where a player's head and hands are, in the world.</summary>
public struct AvatarMotion
{
    /// <summary>The headset, looking along -Z.</summary>
    public Transform3D Eyes;
    /// <summary>Height of the floor below the player.</summary>
    public float Floor;
    /// <summary>How high the player's eyes are when they stand upright.</summary>
    public float EyeHeight;
    public HandMotion Left, Right;
    public BodyMotion Body;
    /// <summary>0 to 1.</summary>
    public float MouthOpen;
}

/// <summary>Joints that body trackers can hold.</summary>
public enum BodyPart
{
    Hips, Chest, LeftFoot, RightFoot, LeftKnee, RightKnee, LeftElbow, RightElbow,
}

/// <summary>Where trackers hold the joints of a body, in the world. Not turned means: as in the T-pose of a body that faces +Z.</summary>
public struct BodyMotion
{
    public const int Parts = 8;
    /// <summary>One bit for each <see cref="BodyPart"/> that is held.</summary>
    public byte Held;
    /// <summary>One for each part, or null.</summary>
    public Transform3D[] Joints;

    public readonly bool Has(BodyPart part) => Joints != null && (Held & (1 << (int)part)) != 0;
    public readonly Transform3D this[BodyPart part] => Joints[(int)part];

    public void Set(BodyPart part, Transform3D joint)
    {
        Joints ??= new Transform3D[Parts];
        Joints[(int)part] = joint;
        Held |= (byte)(1 << (int)part);
    }
}

public struct HandMotion
{
    public bool Tracked;
    /// <summary>Middle of the palm. Fingers point along -Z, the thumb side is up.</summary>
    public Transform3D Palm;
    /// <summary>How far trigger and grip are pressed, 0 to 1.</summary>
    public float Trigger, Grip;
}

/// <summary>
/// A VRM avatar that moves like a player of whom head and hands are known. What no body tracker holds is worked
/// out: the back bends when the player crouches, elbows hang down, and the feet stand still until they have
/// to step. The skeleton is the one of Godot's humanoid profile, in T-pose, facing +Z.
/// </summary>
public partial class AvatarModel : Node3D
{
    /// <summary>Render layer 22: the player's own body without its head. Only the player's eyes look at it.</summary>
    public const uint OwnEyesLayer = 1u << 21;

    /// <summary>Joints that are placed one by one, parents first.</summary>
    private enum Joint
    {
        Hips, Spine, Chest, UpperChest, Neck, Head,
        LeftShoulder, LeftUpperArm, LeftLowerArm, LeftHand, RightShoulder, RightUpperArm, RightLowerArm, RightHand,
        LeftUpperLeg, LeftLowerLeg, LeftFoot, RightUpperLeg, RightLowerLeg, RightFoot, Count,
    }

    private struct Bone
    {
        public int Index;
        /// <summary>Position of the joint and turn of its axes in the T-pose.</summary>
        public Vector3 Rest;
        public Quaternion RestTurn;
        /// <summary>The nearest joint above that is placed too, or -1.</summary>
        public int Above;
        /// <summary>The bone's real parent in the T-pose. There may be bones between it and <see cref="Above"/>.</summary>
        public Transform3D ParentRest;
        /// <summary>Now: position, and the turn away from the T-pose.</summary>
        public Vector3 At;
        public Quaternion Turn;
        public readonly bool Exists => Index >= 0;
    }

    private sealed class Finger
    {
        public int[] Bones;
        public Quaternion[] Rest;
        public Vector3[] Axis;
        public float Curl = -1;
    }

    private readonly record struct Morph(MeshInstance3D Mesh, int Index, float Weight);

    private const float BodyTurnSpeed = 4f, HandSpeed = 12f, MostStretch = 1.3f, MostLegStretch = 1.1f, MostLean = 1.1f;
    private const float RelaxedCurl = 0.2f, FullCurl = 1.35f;
    private static readonly string[] FingerNames = { "Index", "Middle", "Ring", "Little" };
    private static readonly string[] FingerParts = { "Proximal", "Intermediate", "Distal" };

    private readonly Bone[] _bones = new Bone[(int)Joint.Count];
    private readonly Finger[][] _fingers = new Finger[2][];
    private readonly float[] _reach = new float[2], _palm = new float[2];
    private readonly AvatarFeet _feet = new();
    private readonly List<MeshInstance3D> _wholeBody = new(), _forOwnEyes = new();
    private Morph[] _mouth, _lids;
    private Skeleton3D _skeleton;
    private Vector3 _eyesFromHead;
    private float _eyeHeight, _aboveEyes, _yaw, _mouthOpen;
    private double _untilBlink = 2, _blink;
    private bool _ownBody = true;

    /// <summary>Middle of the head, in the world.</summary>
    public Vector3 HeadPosition { get; private set; }
    /// <summary>Highest point of the avatar above its eyes, in metres as it is shown.</summary>
    public float AboveEyes => _aboveEyes * Scale.Y;

    /// <summary>From the wrist to the middle of the palm, in metres as it is shown.</summary>
    public float PalmLength => _palm[0] * Scale.Y;

    /// <summary>For tests: where a bone is in the world, by its name in the humanoid profile.</summary>
    public Transform3D BoneInWorld(string name) =>
        _skeleton.GlobalTransform * _skeleton.GetBoneGlobalPose(Math.Max(0, _skeleton.FindBone(name)));

    /// <summary>The player sees their own body. For <see cref="AvatarView.Own"/>.</summary>
    public bool ShowsOwnBody
    {
        get => _ownBody;
        set
        {
            _ownBody = value;
            foreach (var mesh in _forOwnEyes)
                mesh.Layers = (mesh.Layers & ~OwnEyesLayer) | (value ? OwnEyesLayer : 0);
            // A shadow without a body would only irritate.
            foreach (var mesh in _wholeBody)
                mesh.CastShadow = value ? GeometryInstance3D.ShadowCastingSetting.On : GeometryInstance3D.ShadowCastingSetting.Off;
        }
    }

    // ---- setting up ---------------------------------------------------------------

    /// <summary>Takes over a loaded scene. Null when it is no body, then the scene stays with the caller.</summary>
    internal static AvatarModel From(Node root, AvatarView view)
    {
        if (root?.FindChildren("*", nameof(Skeleton3D), true, false).OfType<Skeleton3D>().FirstOrDefault(s => s.FindBone("Hips") >= 0) is not { } skeleton)
            return null;
        var model = new AvatarModel { Name = "AvatarModel", TopLevel = true, _skeleton = skeleton };
        if (!model.FindBones() || !model.FindEyes(root))
        {
            model.Free();
            return null;
        }
        model.FindFace(root);
        model.FindMeshes(root, view);
        model.AddChild(root);
        return model;
    }

    private bool FindBones()
    {
        for (int i = 0; i < _bones.Length; i++)
        {
            int index = _skeleton.FindBone(((Joint)i).ToString());
            ref var bone = ref _bones[i];
            bone.Index = index;
            bone.Above = -1;
            bone.Turn = bone.RestTurn = Quaternion.Identity;
            bone.ParentRest = Transform3D.Identity;
            if (index < 0)
                continue;
            var rest = _skeleton.GetBoneGlobalRest(index);
            bone.Rest = bone.At = rest.Origin;
            bone.RestTurn = rest.Basis.GetRotationQuaternion();
            int parent = _skeleton.GetBoneParent(index);
            if (parent >= 0)
                bone.ParentRest = _skeleton.GetBoneGlobalRest(parent).Orthonormalized();
            for (; parent >= 0 && bone.Above < 0; parent = _skeleton.GetBoneParent(parent))
                bone.Above = Array.FindIndex(_bones, 0, i, b => b.Exists && b.Index == parent);
        }
        var needed = new[]
        {
            Joint.Hips, Joint.Head, Joint.LeftUpperArm, Joint.LeftLowerArm, Joint.LeftHand, Joint.RightUpperArm, Joint.RightLowerArm, Joint.RightHand,
            Joint.LeftUpperLeg, Joint.LeftLowerLeg, Joint.LeftFoot, Joint.RightUpperLeg, Joint.RightLowerLeg, Joint.RightFoot,
        };
        if (needed.Any(j => !_bones[(int)j].Exists))
            return false;
        // Everything below divides by the length of limbs and by the height of the head.
        bool HasLength(Joint a, Joint b) => _bones[(int)a].Rest.DistanceTo(_bones[(int)b].Rest) is > 0.001f and < 1000;
        if (!HasLength(Joint.Hips, Joint.Head) || _bones[(int)Joint.Head].Rest.Y < 0.01f)
            return false;
        foreach (string side in new[] { "Left", "Right" })
        {
            var of = (string name) => Enum.Parse<Joint>(side + name);
            if (!HasLength(of("UpperArm"), of("LowerArm")) || !HasLength(of("LowerArm"), of("Hand"))
                || !HasLength(of("UpperLeg"), of("LowerLeg")) || !HasLength(of("LowerLeg"), of("Foot")))
                return false;
        }
        for (int side = 0; side < 2; side++)
            FindFingers(side);
        return true;
    }

    private void FindFingers(int side)
    {
        string name = side == 0 ? "Left" : "Right";
        // Palms look down in the T-pose, so fingers curl around the axis that points forward.
        var curl = new Vector3(0, 0, side == 0 ? -1 : 1);
        _fingers[side] = FingerNames.Select(finger =>
        {
            var bones = FingerParts.Select(part => _skeleton.FindBone(name + finger + part)).Where(b => b >= 0).ToArray();
            return new Finger
            {
                Bones = bones,
                Rest = bones.Select(b => _skeleton.GetBoneRest(b).Basis.GetRotationQuaternion()).ToArray(),
                Axis = bones.Select(b => _skeleton.GetBoneGlobalRest(b).Basis.GetRotationQuaternion().Inverse() * curl).ToArray(),
            };
        }).ToArray();
        Vector3 wrist = Of(side, Joint.LeftHand).Rest;
        int knuckle = _skeleton.FindBone(name + "MiddleProximal");
        _palm[side] = knuckle >= 0 ? wrist.DistanceTo(_skeleton.GetBoneGlobalRest(knuckle).Origin) * 0.8f
            : wrist.DistanceTo(Of(side, Joint.LeftLowerArm).Rest) * 0.3f;
    }

    private bool FindEyes(Node root)
    {
        ref var head = ref _bones[(int)Joint.Head];
        int left = _skeleton.FindBone("LeftEye"), right = _skeleton.FindBone("RightEye");
        float size = head.Rest.Y;
        Vector3 guess = new(0, 0.05f * size, 0.06f * size);
        if (left >= 0 && right >= 0)
            _eyesFromHead = (_skeleton.GetBoneGlobalRest(left).Origin + _skeleton.GetBoneGlobalRest(right).Origin) / 2 - head.Rest;
        else if (root.FindChild("LookOffset", true, false) is Node3D look)
            _eyesFromHead = look.Position;
        // Some files leave it empty, others hold nonsense.
        if (!_eyesFromHead.IsFinite() || _eyesFromHead.Length() < 0.01f * size || _eyesFromHead.Length() > 0.5f * size || _eyesFromHead.Y < 0)
            _eyesFromHead = guess;
        _eyeHeight = head.Rest.Y + _eyesFromHead.Y;
        return _eyeHeight > 0.01f;
    }

    private void FindFace(Node root)
    {
        var player = root.FindChild("AnimationPlayer", true, false) as AnimationPlayer;
        _mouth = Morphs(root, player, "aa");
        _lids = Morphs(root, player, "blink");
        if (_lids.Length == 0)
            _lids = Morphs(root, player, "blinkLeft").Concat(Morphs(root, player, "blinkRight")).ToArray();
        // Its animations are only read here.
        player?.Free();
    }

    private static Morph[] Morphs(Node root, AnimationPlayer player, string expression)
    {
        if (player == null || !player.HasAnimation(expression))
            return Array.Empty<Morph>();
        var animation = player.GetAnimation(expression);
        var found = new List<Morph>();
        for (int track = 0; track < animation.GetTrackCount(); track++)
        {
            int keys = animation.TrackGetKeyCount(track);
            if (animation.TrackGetType(track) != Animation.TrackType.BlendShape || keys == 0)
                continue;
            var path = animation.TrackGetPath(track);
            if (path.GetSubNameCount() == 1 && root.GetNodeOrNull(new NodePath(path.GetConcatenatedNames())) is MeshInstance3D { Mesh: not null } mesh
                && mesh.FindBlendShapeByName(path.GetSubName(0)) is >= 0 and var index)
                found.Add(new Morph(mesh, index, animation.TrackGetKeyValue(track, keys - 1).AsSingle()));
        }
        return found.ToArray();
    }

    private void FindMeshes(Node root, AvatarView view)
    {
        float top = _eyeHeight;
        foreach (var mesh in root.FindChildren("*", nameof(MeshInstance3D), true, false).OfType<MeshInstance3D>().Where(m => m.Mesh != null))
        {
            top = Math.Max(top, mesh.GetAabb().End.Y);
            if (view == AvatarView.Other)
            {
                mesh.Layers = 1;
                continue;
            }
            if ((mesh.Layers & OwnEyesLayer) != 0)
                _forOwnEyes.Add(mesh);
            // The body without a head is a second one in the same place: one shadow is enough.
            if ((mesh.Layers & GameCamera.CameraOnlyLayer) != 0)
                _wholeBody.Add(mesh);
            else
                mesh.CastShadow = GeometryInstance3D.ShadowCastingSetting.Off;
        }
        _aboveEyes = Math.Min(top - _eyeHeight, _eyeHeight);
    }

    /// <summary>
    /// Where a joint is when the player stands upright: below the eyes, on this floor, turned to where they look.
    /// Feet are where the tracker is, because nobody stands exactly like the avatar.
    /// </summary>
    public Transform3D Upright(BodyPart part, Transform3D eyes, float floor, float eyeHeight, Vector3 tracker)
    {
        var joint = part switch
        {
            BodyPart.Hips => Joint.Hips, BodyPart.Chest => _bones[(int)Joint.Chest].Exists ? Joint.Chest : Joint.Neck,
            BodyPart.LeftFoot => Joint.LeftFoot, BodyPart.RightFoot => Joint.RightFoot, BodyPart.LeftKnee => Joint.LeftLowerLeg,
            BodyPart.RightKnee => Joint.RightLowerLeg, BodyPart.LeftElbow => Joint.LeftLowerArm, _ => Joint.RightLowerArm,
        };
        var turn = new Basis(Vector3.Up, AvatarBody.Facing(eyes.Orthonormalized()) + Mathf.Pi);
        Vector3 rest = (_bones[(int)joint].Rest - new Vector3(0, 0, _bones[(int)Joint.Head].Rest.Z + _eyesFromHead.Z)) * (Math.Clamp(eyeHeight, 0.3f, 3f) / _eyeHeight);
        Vector3 at = new Vector3(eyes.Origin.X, floor, eyes.Origin.Z) + turn * rest;
        return new Transform3D(turn, part is BodyPart.Hips or BodyPart.Chest ? at : new Vector3(tracker.X, part >= BodyPart.LeftElbow ? tracker.Y : at.Y, tracker.Z));
    }

    // ---- moving -----------------------------------------------------------------------

    /// <param name="jump">The player has just appeared there: nothing moves over slowly.</param>
    public void Follow(in AvatarMotion motion, double delta, bool jump)
    {
        float dt = (float)delta;
        var view = motion.Eyes.Orthonormalized();
        // Hips tell better than the head where the body faces. They look along +Z.
        float facing = AvatarBody.Facing(motion.Body.Has(BodyPart.Hips) ? motion.Body[BodyPart.Hips].Orthonormalized().RotatedLocal(Vector3.Up, Mathf.Pi) : view);
        _yaw = jump ? facing : Mathf.LerpAngle(_yaw, facing, 1 - Mathf.Exp(-BodyTurnSpeed * dt));
        float scale = Math.Clamp(motion.EyeHeight, 0.3f, 3f) / _eyeHeight;
        // The avatar faces +Z, a player looks along -Z.
        var turn = new Quaternion(Vector3.Up, _yaw + Mathf.Pi);
        var origin = new Vector3(view.Origin.X, motion.Floor, view.Origin.Z);
        GlobalTransform = new Transform3D(new Basis(turn).Scaled(Vector3.One * scale), origin);
        var toModel = new Transform3D(new Basis(turn.Inverse()).Scaled(Vector3.One / scale), Vector3.Zero).TranslatedLocal(-origin);
        var unturn = turn.Inverse();

        PlaceBack(toModel * view.Origin, unturn * view.Basis.GetRotationQuaternion() * new Quaternion(Vector3.Up, Mathf.Pi));
        if (motion.Body.Has(BodyPart.Hips) || motion.Body.Has(BodyPart.Chest))
            HoldBack(motion.Body, toModel, unturn);
        PlaceLegs(origin, scale, toModel, unturn, motion.Body, dt, jump);
        PlaceArm(0, motion.Left, motion.Body, toModel, unturn, dt, jump);
        PlaceArm(1, motion.Right, motion.Body, toModel, unturn, dt, jump);
        for (int i = 0; i < _bones.Length; i++)
            Write(i);
        MoveFace(motion.MouthOpen, delta);
        HeadPosition = GlobalTransform * (_bones[(int)Joint.Head].At + _bones[(int)Joint.Head].Turn * _eyesFromHead with { Z = 0 });
    }

    /// <summary>Head, back and hips. The head is where the headset is, the rest hangs below it.</summary>
    private void PlaceBack(Vector3 eyes, Quaternion look)
    {
        Vector3 head = eyes - look * _eyesFromHead;
        ref var hips = ref _bones[(int)Joint.Hips];
        float standing = _bones[(int)Joint.Head].Rest.Y;
        float lean = MostLean * Math.Clamp(1.3f * (1 - head.Y / standing), 0, 1);
        Vector3 ahead = look * Vector3.Back;
        float aside = Math.Abs(ahead.Y) < 0.95f ? Mathf.Atan2(ahead.X, ahead.Z) : 0;
        aside = Math.Clamp(aside, -1.2f, 1.2f);
        var bent = new Quaternion(Vector3.Right, lean);
        var chest = new Quaternion(Vector3.Up, aside * 0.35f) * new Quaternion(Vector3.Right, lean * 1.15f);

        hips.Turn = new Quaternion(Vector3.Right, lean * 0.8f);
        hips.At = hips.Rest;
        Turn(Joint.Spine, bent);
        Turn(Joint.Chest, bent.Slerp(chest, 0.6f));
        Turn(Joint.UpperChest, chest);
        Turn(Joint.Neck, chest.Slerp(look, 0.5f));
        Turn(Joint.Head, look);
        Vector3 shift = head - _bones[(int)Joint.Head].At;
        for (var joint = Joint.Hips; joint <= Joint.Head; joint++)
            _bones[(int)joint].At += shift;
    }

    /// <summary>Puts hips and chest where trackers hold them, and bends the back between them and the head.</summary>
    private void HoldBack(in BodyMotion body, Transform3D toModel, Quaternion unturn)
    {
        ref var hips = ref _bones[(int)Joint.Hips];
        Vector3 head = _bones[(int)Joint.Head].At;
        Quaternion look = _bones[(int)Joint.Head].Turn;
        if (body.Has(BodyPart.Hips))
        {
            hips.At = toModel * body[BodyPart.Hips].Origin;
            hips.Turn = unturn * body[BodyPart.Hips].Basis.GetRotationQuaternion();
        }
        // Without a tracker the chest turns a little with the head.
        Quaternion chest = body.Has(BodyPart.Chest) ? unturn * body[BodyPart.Chest].Basis.GetRotationQuaternion() : hips.Turn.Slerp(look, 0.3f);
        Turn(Joint.Spine, hips.Turn.Slerp(chest, 0.4f));
        Turn(Joint.Chest, hips.Turn.Slerp(chest, 0.8f));
        Turn(Joint.UpperChest, chest);
        Turn(Joint.Neck, chest.Slerp(look, 0.5f));
        Turn(Joint.Head, look);

        // First the back leans towards the head, then the joints share what is left.
        Vector3 has = _bones[(int)Joint.Head].At - hips.At, wants = head - hips.At;
        if (has.LengthSquared() > 1e-6f && wants.LengthSquared() > 1e-6f)
        {
            var lean = new Quaternion(has.Normalized(), wants.Normalized());
            for (var joint = Joint.Spine; joint <= Joint.Neck; joint++)
                Turn(joint, lean * _bones[(int)joint].Turn);
            Turn(Joint.Head, look);
        }
        Vector3 off = head - _bones[(int)Joint.Head].At;
        float height = _bones[(int)Joint.Head].Rest.Y - hips.Rest.Y;
        for (var joint = Joint.Spine; joint <= Joint.Head; joint++)
        {
            ref var bone = ref _bones[(int)joint];
            bone.At += off * Math.Clamp((bone.Rest.Y - hips.Rest.Y) / Math.Max(height, 1e-4f), 0, 1);
        }
    }

    private void PlaceLegs(Vector3 origin, float scale, Transform3D toModel, Quaternion unturn, in BodyMotion body, float dt, bool jump)
    {
        ref var hips = ref _bones[(int)Joint.Hips];
        // Below the hips when upright; a player who bends keeps the feet below the middle of the body.
        Vector3 middle = GlobalTransform * new Vector3(hips.At.X, 0, hips.At.Z * 0.5f);
        var left = Of(0, Joint.LeftFoot).Rest;
        _feet.Follow(middle with { Y = origin.Y }, _yaw + Mathf.Pi, Math.Max(0.02f, Math.Abs(left.X)) * scale, scale * _eyeHeight, dt, jump);
        for (int side = 0; side < 2; side++)
        {
            ref var upper = ref Of(side, Joint.LeftUpperLeg);
            ref var lower = ref Of(side, Joint.LeftLowerLeg);
            ref var foot = ref Of(side, Joint.LeftFoot);
            Hang(ref upper);
            var step = _feet[side];
            var turn = new Quaternion(Vector3.Up, step.Yaw - _yaw - Mathf.Pi);
            Vector3 target = toModel * step.At + Vector3.Up * foot.Rest.Y;
            float stretch = 1;
            if (body.Has(BodyPart.LeftFoot + side))
            {
                target = toModel * body[BodyPart.LeftFoot + side].Origin;
                turn = unturn * body[BodyPart.LeftFoot + side].Basis.GetRotationQuaternion();
                stretch = MostLegStretch;
            }
            Vector3 knee = (turn * Vector3.Back + new Vector3(side == 0 ? 0.15f : -0.15f, 0, 0)).Normalized();
            if (body.Has(BodyPart.LeftKnee + side))
                knee = toModel * body[BodyPart.LeftKnee + side].Origin - upper.At;
            Bend(ref upper, ref lower, ref foot, target, knee, Vector3.Down, Vector3.Back, stretch);
            foot.Turn = turn;
        }
    }

    private void PlaceArm(int side, in HandMotion motion, in BodyMotion body, Transform3D toModel, Quaternion unturn, float dt, bool jump)
    {
        _reach[side] = jump ? motion.Tracked ? 1 : 0 : Mathf.MoveToward(_reach[side], motion.Tracked ? 1 : 0, HandSpeed / 3 * dt);
        float outward = side == 0 ? 1 : -1;
        ref var shoulder = ref Of(side, Joint.LeftShoulder);
        ref var upper = ref Of(side, Joint.LeftUpperArm);
        ref var lower = ref Of(side, Joint.LeftLowerArm);
        ref var hand = ref Of(side, Joint.LeftHand);
        Hang(ref shoulder);
        Hang(ref upper);
        CurlFingers(side, motion);

        // Without a controller the arm hangs down, a little bent.
        var hips = _bones[(int)Joint.Hips].Turn.Slerp(Quaternion.Identity, 0.7f);
        var hanging = hips * new Quaternion(Vector3.Back, -outward * 1.25f);
        var forearm = hips * new Quaternion(Vector3.Right, -0.25f) * new Quaternion(Vector3.Back, -outward * 1.35f);
        Vector3 out0 = new(outward, 0, 0);
        if (_reach[side] > 0 && motion.Tracked)
        {
            var palm = motion.Palm.Orthonormalized();
            var held = unturn * palm.Basis.GetRotationQuaternion();
            Vector3 fingers = held * Vector3.Forward;
            // The palms of the hands on two controllers look at each other.
            var turn = Frame(fingers, held * new Vector3(outward, 0, 0)) * Frame(out0, Vector3.Down).Inverse();
            Vector3 wrist = toModel * palm.Origin - fingers * _palm[side];
            var elbow = new Vector3(outward * 0.55f, -1, -0.45f);
            if (body.Has(BodyPart.LeftElbow + side))
                elbow = toModel * body[BodyPart.LeftElbow + side].Origin - upper.At;
            Bend(ref upper, ref lower, ref hand, wrist, elbow, out0, Vector3.Forward, MostStretch);
            hand.Turn = turn;
            // The forearm takes half of the hand's roll, as real ones do.
            Vector3 along = (hand.At - lower.At).Normalized();
            lower.Turn = Quaternion.Identity.Slerp(Roll(turn * lower.Turn.Inverse(), along), 0.5f) * lower.Turn;
        }
        else
        {
            (upper.Turn, lower.Turn, hand.Turn) = (hanging, forearm, forearm);
            lower.At = upper.At + hanging * (lower.Rest - upper.Rest);
            hand.At = lower.At + forearm * (hand.Rest - lower.Rest);
            return;
        }
        if (_reach[side] >= 1)
            return;
        // On the way between hanging and held.
        float t = Mathf.SmoothStep(0, 1, _reach[side]);
        (upper.Turn, lower.Turn, hand.Turn) = (hanging.Slerp(upper.Turn, t), forearm.Slerp(lower.Turn, t), forearm.Slerp(hand.Turn, t));
        lower.At = upper.At + upper.Turn * (lower.Rest - upper.Rest);
        hand.At = lower.At + lower.Turn * (hand.Rest - lower.Rest);
    }

    /// <summary>
    /// Places the middle joint of an arm or leg so that its end arrives at the target.
    /// </summary>
    /// <param name="toward">Where the elbow or knee points.</param>
    /// <param name="along">Direction of the straight limb in the T-pose, and <paramref name="front"/>: where its joint points there.</param>
    /// <param name="stretch">How much longer the limb may get to reach a target that is too far away.</param>
    private static void Bend(ref Bone upper, ref Bone lower, ref Bone end, Vector3 target, Vector3 toward, Vector3 along, Vector3 front, float stretch)
    {
        float a = upper.Rest.DistanceTo(lower.Rest), b = lower.Rest.DistanceTo(end.Rest);
        Vector3 way = target - upper.At;
        float distance = way.Length();
        Vector3 direction = distance > 1e-5f ? way / distance : along;
        float longer = Math.Clamp(distance / ((a + b) * 0.999f), 1, stretch);
        (a, b) = (a * longer, b * longer);
        distance = Math.Clamp(distance, Math.Abs(a - b) * 1.001f + 1e-5f, (a + b) * 0.9995f);
        Vector3 aside = toward - direction * toward.Dot(direction);
        aside = aside.LengthSquared() > 1e-6f ? aside.Normalized() : direction.Cross(Vector3.Right).Normalized();
        float cos = Math.Clamp((a * a + distance * distance - b * b) / (2 * a * distance), -1, 1);
        lower.At = upper.At + (direction * cos + aside * MathF.Sqrt(1 - cos * cos)) * a;
        end.At = upper.At + direction * distance;
        // From the real directions of the bones, which are not exactly straight in every avatar.
        upper.Turn = Frame(lower.At - upper.At, aside) * Frame(lower.Rest - upper.Rest, front).Inverse();
        lower.Turn = Frame(end.At - lower.At, aside) * Frame(end.Rest - lower.Rest, front).Inverse();
    }

    /// <summary>Axes with one along <paramref name="main"/> and one as near to <paramref name="second"/> as possible.</summary>
    private static Quaternion Frame(Vector3 main, Vector3 second)
    {
        Vector3 x = main.Normalized(), y = second - x * second.Dot(x);
        if (y.LengthSquared() < 1e-8f)
            y = x.Cross(Math.Abs(x.Y) < 0.9f ? Vector3.Up : Vector3.Right);
        y = y.Normalized();
        return new Basis(x, y, x.Cross(y)).GetRotationQuaternion();
    }

    /// <summary>The part of a turn that goes around an axis.</summary>
    private static Quaternion Roll(Quaternion turn, Vector3 axis)
    {
        float around = new Vector3(turn.X, turn.Y, turn.Z).Dot(axis);
        var roll = new Quaternion(axis.X * around, axis.Y * around, axis.Z * around, turn.W);
        return roll.LengthSquared() > 1e-8f ? roll.Normalized() : Quaternion.Identity;
    }

    private void CurlFingers(int side, in HandMotion motion)
    {
        for (int i = 0; i < _fingers[side].Length; i++)
        {
            var finger = _fingers[side][i];
            float press = !motion.Tracked ? 0.15f : Math.Clamp(i == 0 ? motion.Trigger : motion.Grip, 0, 1);
            float curl = Mathf.Lerp(RelaxedCurl, FullCurl, press);
            if (Math.Abs(curl - finger.Curl) < 0.01f)
                continue;
            finger.Curl = curl;
            for (int part = 0; part < finger.Bones.Length; part++)
                _skeleton.SetBonePoseRotation(finger.Bones[part], finger.Rest[part] * new Quaternion(finger.Axis[part], curl));
        }
    }

    private void MoveFace(float mouth, double delta)
    {
        _mouthOpen = Mathf.Lerp(_mouthOpen, Math.Clamp(mouth, 0, 1), 1 - Mathf.Exp(-25 * (float)delta));
        foreach (var (mesh, index, weight) in _mouth)
            mesh.SetBlendShapeValue(index, _mouthOpen * weight);
        const double BlinkSeconds = 0.16;
        if ((_untilBlink -= delta) < 0)
        {
            _untilBlink = 2 + 4 * Random.Shared.NextDouble();
            _blink = BlinkSeconds;
        }
        else if (_blink <= 0)
        {
            return;
        }
        _blink -= delta;
        float closed = _blink > 0 ? (float)Math.Sin(Math.PI * _blink / BlinkSeconds) : 0;
        foreach (var (mesh, index, weight) in _lids)
            mesh.SetBlendShapeValue(index, closed * weight);
    }

    // ---- joints -------------------------------------------------------------------------

    /// <summary>The joint of the left side, or its counterpart on the right one.</summary>
    private ref Bone Of(int side, Joint left) => ref _bones[(int)left + (side == 0 ? 0 : left >= Joint.LeftUpperLeg ? 3 : 4)];

    private void Turn(Joint joint, Quaternion turn)
    {
        ref var bone = ref _bones[(int)joint];
        Hang(ref bone);
        if (bone.Exists)
            bone.Turn = turn;
    }

    /// <summary>Lets a joint follow the one above it.</summary>
    private void Hang(ref Bone bone)
    {
        if (!bone.Exists || bone.Above < 0)
            return;
        ref var above = ref _bones[bone.Above];
        bone.At = above.At + above.Turn * (bone.Rest - above.Rest);
        bone.Turn = above.Turn;
    }

    private void Write(int i)
    {
        ref var bone = ref _bones[i];
        if (!bone.Exists)
            return;
        var (turn, at, rest) = bone.Above < 0 ? (Quaternion.Identity, Vector3.Zero, Vector3.Zero)
            : (_bones[bone.Above].Turn, _bones[bone.Above].At, _bones[bone.Above].Rest);
        var parentTurn = turn * bone.ParentRest.Basis.GetRotationQuaternion();
        Vector3 parentAt = at + turn * (bone.ParentRest.Origin - rest);
        _skeleton.SetBonePoseRotation(bone.Index, (parentTurn.Inverse() * bone.Turn * bone.RestTurn).Normalized());
        _skeleton.SetBonePosePosition(bone.Index, parentTurn.Inverse() * (bone.At - parentAt));
    }
}
