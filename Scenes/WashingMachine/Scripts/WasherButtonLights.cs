using System;
using System.Collections.Generic;
using System.Numerics;

namespace Xrcade.WashingMachine;

/// <summary>
/// Colours of the eight ring buttons as the LED board would show them: changes wait for the update
/// command, and a fade starts from what each button shows at that moment. Colours are 0 to 1.
/// </summary>
public sealed class WasherButtonLights
{
    public const int Count = 8;
    private const byte CabinetLevels = 0x39, One = 0x31, Several = 0x32, Fade = 0x33, Update = 0x3C;

    private readonly Vector3[] _shown = new Vector3[Count], _from = new Vector3[Count], _to = new Vector3[Count];
    private readonly float[] _elapsed = new float[Count], _duration = new float[Count];
    private readonly List<byte[]> _waiting = new();

    /// <summary>Levels of the body, screen and side lights; null until the game sends them.</summary>
    public Vector3? Cabinet { get; private set; }

    public Vector3 this[int button] => _shown[button];

    /// <summary>The commands that bring back what is shown now, or will be once running fades end.</summary>
    public IEnumerable<byte[]> Snapshot()
    {
        for (int i = 0; i < Count; i++)
        {
            Vector3 c = (_duration[i] > 0f ? _to[i] : _shown[i]) * 255f;
            yield return new[] { One, (byte)i, ToByte(c.X), ToByte(c.Y), ToByte(c.Z) };
        }
        yield return new[] { Update };
        if (Cabinet is { } level)
            yield return new[] { CabinetLevels, ToByte(level.X * 255f), ToByte(level.Y * 255f), ToByte(level.Z * 255f) };
    }

    public void Execute(byte[] command)
    {
        switch (command[0])
        {
            case CabinetLevels when command.Length >= 4:
                Cabinet = Colour(command, 1);
                break;
            case One when command.Length >= 5:
            case Several when command.Length >= 7:
            case Fade when command.Length >= 8:
                _waiting.Add(command);
                break;
            case Update:
                foreach (var change in _waiting)
                    Apply(change);
                _waiting.Clear();
                break;
        }
    }

    /// <summary>Moves running fades on. Returns true when a button changed.</summary>
    public bool Advance(float seconds)
    {
        bool changed = false;
        for (int i = 0; i < Count; i++)
        {
            if (_duration[i] <= 0f)
                continue;
            _elapsed[i] += seconds;
            float progress = Math.Min(_elapsed[i] / _duration[i], 1f);
            _shown[i] = Vector3.Lerp(_from[i], _to[i], progress);
            if (progress >= 1f)
                _duration[i] = 0f;
            changed = true;
        }
        return changed;
    }

    private void Apply(byte[] c)
    {
        if (c[0] == One)
        {
            Set(c[1], c[1] + 1, Colour(c, 2), 0f);
            return;
        }
        // The board's fade time: 4095 steps, speed steps every 8 ms.
        float seconds = c[0] == Fade && c[7] > 0 ? 4095f / c[7] * 0.008f : 0f;
        Set(c[1], c[2], Colour(c, 4), seconds);
    }

    private void Set(int first, int end, Vector3 colour, float seconds)
    {
        for (int i = first; i < Math.Min(end, Count); i++)
        {
            _from[i] = _shown[i];
            _to[i] = colour;
            _elapsed[i] = 0f;
            _duration[i] = seconds;
            if (seconds <= 0f)
                _shown[i] = colour;
        }
    }

    private static byte ToByte(float value) => (byte)MathF.Round(value);

    private static Vector3 Colour(byte[] c, int at) => new Vector3(c[at], c[at + 1], c[at + 2]) / 255f;
}
