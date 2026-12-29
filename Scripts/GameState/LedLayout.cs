using System;

namespace Xrcade.GameState;

/// <summary>
/// Where a game hands its LED colours over: the function it calls and the buffer it passes, from the
/// "leds" part of its <see cref="GameProfile"/>.
/// </summary>
/// <param name="Module">DLL the game asks for the function, e.g. "led_driver.dll".</param>
/// <param name="Function">Exported name of the function.</param>
/// <param name="Argument">Which argument points to the buffer, 1 for the first.</param>
/// <param name="Offset">Bytes in front of the first LED.</param>
/// <param name="Count">Number of LEDs.</param>
/// <param name="Format">Bytes of one LED in order: r, g, b and x for a byte without a meaning.</param>
/// <param name="Planar">The first byte of all LEDs comes first, then the second of all, and so on.</param>
/// <param name="When">Only these calls carry the colours; null: every call.</param>
/// <param name="Open">Function that opens the LED board and the result the game expects; null: none.</param>
public sealed record LedLayout(string Module, string Function, int Argument, int Offset, int Count, string Format,
    bool Planar = false, LedCondition When = null, LedOpen Open = null)
{
    public const int MaxBytes = 4096;

    /// <summary>Size of all LEDs in the game's buffer.</summary>
    public int Bytes => Count * Format.Length;

    /// <summary>Turns the game's bytes into R, G, B, 255 per LED.</summary>
    public void ToRgba(ReadOnlySpan<byte> raw, Span<byte> rgba)
    {
        // Distance from one LED to the next, and from one colour to the next.
        var (next, plane) = Planar ? (1, Count) : (Format.Length, 1);
        int r = Format.IndexOf('r') * plane, g = Format.IndexOf('g') * plane, b = Format.IndexOf('b') * plane;
        for (int led = 0; led < Count; led++)
        {
            var from = raw[(led * next)..];
            var to = rgba.Slice(led * 4, 4);
            (to[0], to[1], to[2], to[3]) = (from[r], from[g], from[b], 255);
        }
    }
}

/// <summary>Picks calls by an integer argument, for a function that also sends other things.</summary>
/// <param name="Argument">Which argument to compare, 1 for the first.</param>
/// <param name="Value">What it has to be.</param>
/// <param name="Bits">Size of the argument, 8, 16 or 32. The rest of its register is garbage.</param>
public sealed record LedCondition(int Argument, uint Value, int Bits = 32);

/// <summary>Function that opens the LED board.</summary>
/// <param name="Function">Exported name of the function in the module.</param>
/// <param name="Result">What the game needs to see for success.</param>
public sealed record LedOpen(string Function, uint Result = 1);

/// <summary>A running game whose LED frames can be read, see <see cref="LedHook"/>.</summary>
public sealed record LedFeed(int Pid, LedLayout Layout);
