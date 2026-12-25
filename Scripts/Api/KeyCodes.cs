using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using Xrcade.Settings;

namespace Xrcade.Api;

/// <summary>
/// Keys by the names creators and players use: "A", "1", "F1", "Enter", "Num 5", or a name of
/// <see cref="VirtualKeyCode"/> such as "OEM_1".
/// </summary>
public static class KeyCodes
{
    /// <summary>They act on Windows and not on the game.</summary>
    private static readonly HashSet<VirtualKeyCode> Refused = new()
    {
        VirtualKeyCode.NULL, VirtualKeyCode.LWIN, VirtualKeyCode.RWIN, VirtualKeyCode.APPS, VirtualKeyCode.SLEEP,
    };

    private static readonly Dictionary<string, VirtualKeyCode> ByName = Build();

    private static Dictionary<string, VirtualKeyCode> Build()
    {
        var names = new Dictionary<string, VirtualKeyCode>(StringComparer.OrdinalIgnoreCase);
        foreach (string name in Enum.GetNames<VirtualKeyCode>())
            names.TryAdd(name, Enum.Parse<VirtualKeyCode>(name));
        foreach (var key in names.Values.Distinct().ToArray())
            names.TryAdd(KeyNames.Name(key), key);
        return names;
    }

    public static bool IsUsable(VirtualKeyCode key) => Enum.IsDefined(key) && !Refused.Contains(key);

    public static bool IsKey(string name) => Parse(name) != VirtualKeyCode.NULL;

    /// <summary>The key with this name, NULL when there is none.</summary>
    public static VirtualKeyCode Parse(string name) =>
        ByName.TryGetValue(name?.Trim() ?? "", out var key) && IsUsable(key) ? key : VirtualKeyCode.NULL;

    /// <summary>A name, or a Windows virtual key code as a number.</summary>
    public static VirtualKeyCode Parse(Variant key)
    {
        if (key.VariantType is Variant.Type.Int)
        {
            long code = key.AsInt64();
            return code is > 0 and < 256 && IsUsable((VirtualKeyCode)code) ? (VirtualKeyCode)code : VirtualKeyCode.NULL;
        }
        return key.VariantType is Variant.Type.String or Variant.Type.StringName ? Parse(key.AsString()) : VirtualKeyCode.NULL;
    }
}
