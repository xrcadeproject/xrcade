using System;
using Godot;

namespace Xrcade.Avatars;

/// <summary>
/// Trackers on the player's body, as SteamVR gives them through OpenXR: real ones, or programs that act like them.
/// How each one sits on the body is measured once while the player stands upright.
/// </summary>
public sealed class BodyTrackers
{
    /// <summary>The pose in openxr_action_map.tres.</summary>
    private const string Pose = "default_pose", Path = "/user/vive_tracker_htcx/role/";
    // In the order of BodyPart.
    private static readonly string[] Roles = { "waist", "chest", "left_foot", "right_foot", "left_knee", "right_knee", "left_elbow", "right_elbow" };

    private readonly Transform3D?[] _then = new Transform3D?[BodyMotion.Parts];
    private Transform3D _eyes;
    private float _floor;

    public bool IsCalibrated { get; private set; }

    /// <summary>Trackers that are seen now.</summary>
    public int Found
    {
        get
        {
            int found = 0;
            for (int i = 0; i < Roles.Length; i++)
                found += Place(i) != null ? 1 : 0;
            return found;
        }
    }

    public static string NameOf(BodyPart part) => Path + Roles[(int)part];

    /// <summary>In the room the player stands in, before the player moves that room through the world.</summary>
    private static Transform3D? Place(int part) =>
        XRServer.GetTracker(Path + Roles[part]) is XRPositionalTracker tracker && tracker.GetPose(Pose) is { HasTrackingData: true } pose
            ? pose.GetAdjustedTransform().Orthonormalized() : null;

    /// <param name="origin">The player's XROrigin3D, <paramref name="eyes"/> and <paramref name="floor"/>: in the world too.</param>
    public bool Calibrate(Transform3D origin, Transform3D eyes, float floor)
    {
        bool any = false;
        for (int i = 0; i < Roles.Length; i++)
        {
            _then[i] = Place(i);
            any |= _then[i] != null;
        }
        _eyes = origin.AffineInverse() * eyes;
        _floor = (origin.AffineInverse() * (eyes.Origin with { Y = floor })).Y;
        return IsCalibrated = any;
    }

    /// <summary>The joints of this avatar now. Measured for each avatar, because their hips are not equally high.</summary>
    public BodyMotion Read(Transform3D origin, AvatarModel model, float eyeHeight)
    {
        var body = new BodyMotion();
        if (!IsCalibrated)
            return body;
        for (int i = 0; i < Roles.Length; i++)
        {
            if (_then[i] is not { } then || Place(i) is not { } now)
                continue;
            var part = (BodyPart)i;
            var joint = model.Upright(part, _eyes, _floor, eyeHeight, then.Origin);
            body.Set(part, origin * now * then.AffineInverse() * joint);
        }
        return body;
    }
}
