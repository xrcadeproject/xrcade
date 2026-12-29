using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Xrcade.Spectator;

/// <summary>Position and rotation of one third-person spectator camera. No Godot types.</summary>
public readonly record struct CameraPose(float X, float Y, float Z, float Qx, float Qy, float Qz, float Qw)
{
    /// <summary>Behind the player's right shoulder, looking at the cabinet.</summary>
    public static CameraPose Default { get; } = LookingAt(0.9f, 1.75f, 0.9f, 0f, 1.2f, -1.5f);

    public bool IsFinite =>
        float.IsFinite(X) && float.IsFinite(Y) && float.IsFinite(Z)
        && float.IsFinite(Qx) && float.IsFinite(Qy) && float.IsFinite(Qz) && float.IsFinite(Qw);

    public float QuaternionLength => MathF.Sqrt(Qx * Qx + Qy * Qy + Qz * Qz + Qw * Qw);

    public CameraPose Normalized()
    {
        float length = QuaternionLength;
        return length > 1e-6f
            ? new CameraPose(X, Y, Z, Qx / length, Qy / length, Qz / length, Qw / length)
            : this;
    }

    /// <summary>A camera at the point, looking at the target with up +Y (Godot looks along -Z).</summary>
    public static CameraPose LookingAt(float px, float py, float pz, float tx, float ty, float tz)
    {
        float dx = tx - px, dy = ty - py, dz = tz - pz;
        float length = MathF.Sqrt(dx * dx + dy * dy + dz * dz);
        if (length < 1e-6f)
            return new CameraPose(px, py, pz, 0f, 0f, 0f, 1f);
        float zx = -dx / length, zy = -dy / length, zz = -dz / length;
        float xx = zz, xy = 0f, xz = -zx;
        float xLength = MathF.Sqrt(xx * xx + xz * xz);
        if (xLength < 1e-6f)
        {
            xx = 1f;
            xz = 0f;
        }
        else
        {
            xx /= xLength;
            xz /= xLength;
        }
        float yx = zy * xz - zz * xy;
        float yy = zz * xx - zx * xz;
        float yz = zx * xy - zy * xx;
        return FromBasis(xx, yx, zx, xy, yy, zy, xz, yz, zz, px, py, pz).Normalized();
    }

    /// <summary>Converts orthonormal basis columns x, y, z to a quaternion.</summary>
    private static CameraPose FromBasis(
        float xx, float yx, float zx,
        float xy, float yy, float zy,
        float xz, float yz, float zz,
        float px, float py, float pz)
    {
        float trace = xx + yy + zz;
        float qx, qy, qz, qw;
        if (trace > 0f)
        {
            float s = MathF.Sqrt(trace + 1f) * 2f;
            qw = 0.25f * s;
            qx = (yz - zy) / s;
            qy = (zx - xz) / s;
            qz = (xy - yx) / s;
        }
        else if (xx > yy && xx > zz)
        {
            float s = MathF.Sqrt(1f + xx - yy - zz) * 2f;
            qw = (yz - zy) / s;
            qx = 0.25f * s;
            qy = (yx + xy) / s;
            qz = (zx + xz) / s;
        }
        else if (yy > zz)
        {
            float s = MathF.Sqrt(1f + yy - xx - zz) * 2f;
            qw = (zx - xz) / s;
            qx = (yx + xy) / s;
            qy = 0.25f * s;
            qz = (zy + yz) / s;
        }
        else
        {
            float s = MathF.Sqrt(1f + zz - xx - yy) * 2f;
            qw = (xy - yx) / s;
            qx = (zx + xz) / s;
            qy = (zy + yz) / s;
            qz = 0.25f * s;
        }
        return new CameraPose(px, py, pz, qx, qy, qz, qw);
    }
}

/// <summary>Third-person spectator cameras of one room, with their saved text. No Godot types.</summary>
public sealed class CameraList
{
    public const int Min = 1, Max = 4;

    private readonly List<CameraPose> _poses = new();

    public int Count => _poses.Count;
    public int Selected { get; private set; }
    public CameraPose this[int index] => _poses[index];
    public IReadOnlyList<CameraPose> Poses => _poses;

    public CameraList() : this(new[] { CameraPose.Default }, 0) { }

    public CameraList(IEnumerable<CameraPose> poses, int selected)
    {
        foreach (CameraPose pose in poses)
        {
            if (_poses.Count >= Max)
                break;
            _poses.Add(pose.Normalized());
        }
        if (_poses.Count == 0)
            _poses.Add(CameraPose.Default);
        Selected = Math.Clamp(selected, 0, _poses.Count - 1);
    }

    public static CameraList Default() => new();

    public static string LabelOf(int index) => $"Camera {index + 1}";

    /// <summary>
    /// Reads the saved cameras of a room. Null text means nothing is saved: the old third-person pose
    /// is used when it exists, otherwise the default pose. Broken text returns the default camera.
    /// </summary>
    public static CameraList FromSaved(string text, int selected, CameraPose legacy, bool hasLegacy, out bool broken)
    {
        broken = false;
        if (text == null)
        {
            bool validLegacy = hasLegacy && legacy.IsFinite && legacy.QuaternionLength > 1e-6f;
            return new CameraList(new[] { validLegacy ? legacy : CameraPose.Default }, 0);
        }
        if (!TryParse(text, out List<CameraPose> poses))
        {
            broken = true;
            return Default();
        }
        return new CameraList(poses, selected);
    }

    /// <summary>Adds a camera and selects it. False when there are already <see cref="Max"/>.</summary>
    public bool Add(CameraPose pose)
    {
        if (_poses.Count >= Max)
            return false;
        _poses.Add(pose.Normalized());
        Selected = _poses.Count - 1;
        return true;
    }

    /// <summary>Removes the selected camera. False when only <see cref="Min"/> is left.</summary>
    public bool RemoveSelected()
    {
        if (_poses.Count <= Min)
            return false;
        _poses.RemoveAt(Selected);
        if (Selected >= _poses.Count)
            Selected = _poses.Count - 1;
        return true;
    }

    public void Select(int index) => Selected = Math.Clamp(index, 0, _poses.Count - 1);

    public void Set(int index, CameraPose pose)
    {
        if (index < 0 || index >= _poses.Count)
            return;
        _poses[index] = pose.Normalized();
    }

    public string Write() => string.Join(";", _poses.Select(pose =>
        string.Join(",", new[] { pose.X, pose.Y, pose.Z, pose.Qx, pose.Qy, pose.Qz, pose.Qw }.Select(Format))));

    private static string Format(float value) => value.ToString("R", CultureInfo.InvariantCulture);

    private static bool TryParse(string text, out List<CameraPose> poses)
    {
        poses = new List<CameraPose>();
        if (string.IsNullOrWhiteSpace(text))
            return false;
        foreach (string part in text.Split(';'))
        {
            string entry = part.Trim();
            if (entry.Length == 0)
                return false;
            string[] fields = entry.Split(',');
            if (fields.Length != 7)
                return false;
            var values = new float[7];
            for (int i = 0; i < 7; i++)
            {
                if (!float.TryParse(fields[i].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out float value) || !float.IsFinite(value))
                    return false;
                values[i] = value;
            }
            if (MathF.Sqrt(values[3] * values[3] + values[4] * values[4] + values[5] * values[5] + values[6] * values[6]) < 1e-6f)
                return false;
            if (poses.Count < Max)
                poses.Add(new CameraPose(values[0], values[1], values[2], values[3], values[4], values[5], values[6]));
        }
        return poses.Count > 0;
    }
}
