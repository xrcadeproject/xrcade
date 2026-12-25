using System;
using Godot;

namespace Xrcade.Avatars;

/// <summary>Two feet that stand where they are until the body has moved or turned away, then step after it one by one.</summary>
public sealed class AvatarFeet
{
    public struct Foot
    {
        /// <summary>On the floor below the ankle, higher during a step.</summary>
        public Vector3 At;
        public float Yaw;
        internal Vector3 From, To;
        internal float YawFrom, YawTo, Step;
        internal bool Moves;
    }

    private const float StepSeconds = 0.24f, StepAhead = 0.12f, MostTurn = 0.6f;
    // Relative to the height of the eyes.
    private const float FarStanding = 0.09f, FarSettled = 0.035f, StepHeight = 0.05f, OutOfReach = 0.55f;
    private const float RestSeconds = 0.5f;

    private readonly Foot[] _feet = new Foot[2];
    private Vector3 _middle, _speed;
    private float _still;
    private int _last;

    /// <summary>0 is the left one.</summary>
    public ref readonly Foot this[int side] => ref _feet[side];

    /// <param name="middle">Point on the floor below the body.</param>
    /// <param name="yaw">Turn of the body, which faces +Z at 0.</param>
    /// <param name="apart">Distance of each foot from the middle.</param>
    public void Follow(Vector3 middle, float yaw, float apart, float height, float dt, bool jump)
    {
        if (jump)
            _speed = Vector3.Zero;
        else if (dt > 0)
            _speed = _speed.Lerp((middle - _middle) / dt, 1 - Mathf.Exp(-10 * dt));
        _middle = middle;
        _still = _speed.Length() < 0.1f * height ? _still + dt : 0;
        var aside = new Vector3(Mathf.Cos(yaw), 0, -Mathf.Sin(yaw)) * apart;
        for (int side = 0; side < 2; side++)
        {
            ref var foot = ref _feet[side];
            Vector3 place = middle + (side == 0 ? aside : -aside);
            float far = new Vector2(place.X - foot.At.X, place.Z - foot.At.Z).Length() / height;
            if (jump || far > OutOfReach)
            {
                foot = new Foot { At = place, Yaw = yaw };
                continue;
            }
            float turned = Math.Abs(Mathf.AngleDifference(foot.Yaw, yaw));
            // A player who has stopped brings the feet together.
            bool leaves = far > FarStanding || turned > MostTurn || (_still > RestSeconds && (far > FarSettled || turned > MostTurn / 3));
            ref readonly var other = ref _feet[1 - side];
            if (!foot.Moves && leaves && !other.Moves && (side != _last || !NeedsStep(1 - side, middle, -aside * (side == 0 ? 1 : -1), yaw, height)))
            {
                (foot.Moves, foot.Step, foot.From, foot.YawFrom) = (true, 0, foot.At, foot.Yaw);
                _last = side;
            }
            if (!foot.Moves)
            {
                foot.At.Y = middle.Y;
                continue;
            }
            // The target moves with the body until the foot is down. Fast players step faster.
            foot.To = place + _speed * StepAhead;
            foot.YawTo = yaw;
            foot.Step = Math.Min(1, foot.Step + dt / StepSeconds * (1 + _speed.Length() / height));
            float t = Mathf.SmoothStep(0, 1, foot.Step);
            foot.At = foot.From.Lerp(foot.To, t) with { Y = middle.Y + StepHeight * height * Mathf.Sin(Mathf.Pi * t) };
            foot.Yaw = Mathf.LerpAngle(foot.YawFrom, foot.YawTo, t);
            foot.Moves = foot.Step < 1;
        }
    }

    private bool NeedsStep(int side, Vector3 middle, Vector3 aside, float yaw, float height)
    {
        ref readonly var foot = ref _feet[side];
        Vector3 place = middle + aside;
        return new Vector2(place.X - foot.At.X, place.Z - foot.At.Z).Length() > FarStanding * height
            || Math.Abs(Mathf.AngleDifference(foot.Yaw, yaw)) > MostTurn;
    }
}
