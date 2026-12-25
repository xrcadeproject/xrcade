using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Godot;
using Xrcade.Api;
using Xrcade.Cabinets;
using Xrcade.Cards;
using Xrcade.GameState;

namespace Xrcade.Packages;

/// <summary>
/// What of XRCade is open to packages, for <see cref="ScriptGuard"/>: every class with [GlobalClass], the two autoloads
/// and a few nodes the built-in cabinets use. A new node for creators is open as soon as it has [GlobalClass].
/// </summary>
internal static class PackageApi
{
    /// <summary>Open although the editor does not offer them in its list of nodes.</summary>
    private static readonly Type[] MoreNodes = { typeof(CaptureIdleScreen), typeof(GameCircleFit), typeof(ScoreBanner), typeof(CardReader), typeof(Area3DToKeyPress) };

    /// <summary>Public for other parts of XRCade, not for packages.</summary>
    private static readonly HashSet<string> Closed = new(StringComparer.Ordinal) { "GameProgramOverride", "GameProcess", "Offer", "Withdraw", "Instance" };

    /// <summary>The capture, for cabinets that do more with the picture than GameScreen. What it captures is closed, see <see cref="GuardPolicy"/>.</summary>
    private const string Capture = "res://addons/gpu_capture/process_capture.gd";
    private static readonly string[] CaptureNames =
    {
        "capture_started", "capture_stopped", "frame_size_changed", "frame_received", "is_capturing", "get_frame_size", "texture",
        "apply_to", "apply_to_material", "material_property", "shader_parameter", "status",
    };

    private const string PhaseNames = "res://Scripts/GameState/game_phase.gd";
    private static readonly Lazy<GuardRules> Built = new(Build);

    /// <summary>Safe on any thread.</summary>
    public static GuardRules Rules => Built.Value;

    private static GuardRules Build()
    {
        var types = typeof(PackageApi).Assembly.GetTypes().Where(t => t.IsDefined(typeof(GlobalClassAttribute), false)).Concat(MoreNodes).ToList();
        var autoloads = new Dictionary<string, Type> { ["XRCade"] = typeof(XRCadeApi), ["GameStates"] = typeof(GameStates) };
        var names = types.Concat(autoloads.Values).SelectMany(NamesOf).Concat(Enum.GetNames<GamePhase>()).Concat(CaptureNames).Where(n => !Closed.Contains(n));
        var taken = ProjectSettings.GetGlobalClassList().Select(c => c["class"].AsString())
            .Concat(ProjectSettings.Singleton.GetPropertyList().Select(p => p["name"].AsString()).Where(n => n.StartsWith("autoload/", StringComparison.Ordinal)).Select(n => n[9..]));
        var open = types.Select(t => t.Name).Concat(autoloads.Keys).Append(nameof(GamePhase)).ToHashSet(StringComparer.Ordinal);
        return new GuardRules
        {
            ApiNames = names.ToHashSet(StringComparer.Ordinal),
            ApiClasses = open,
            Scripts = types.SelectMany(PathsOf).Append(PhaseNames).Append(Capture).ToHashSet(StringComparer.Ordinal),
            TakenNames = taken.Where(n => !open.Contains(n)).ToHashSet(StringComparer.Ordinal),
            UidPath = PathOfUid,
            Unpack = Unpack,
        };
    }

    // A class in several files has a path for each of them.
    private static IEnumerable<string> PathsOf(Type type) => type.GetCustomAttributes<ScriptPathAttribute>(false).Select(a => a.Path);

    /// <summary>What a script can name on an object of this class: the public members, exported fields and signals of XRCade's own code.</summary>
    private static IEnumerable<string> NamesOf(Type type)
    {
        const string signalEnding = "EventHandler";
        const BindingFlags all = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
        for (; type != null && type.Assembly == typeof(PackageApi).Assembly; type = type.BaseType)
        {
            foreach (var member in type.GetMembers(all))
            {
                bool open = member.IsDefined(typeof(ExportAttribute), false) || member switch
                {
                    MethodInfo m => m.IsPublic && !m.IsSpecialName && !m.IsVirtual,
                    PropertyInfo p => p.GetMethod is { IsPublic: true },
                    FieldInfo f => f.IsPublic,
                    _ => false,
                };
                if (open)
                    yield return member.Name;
            }
            foreach (var nested in type.GetNestedTypes().Where(n => n.IsDefined(typeof(SignalAttribute), false)))
                yield return nested.Name[..^signalEnding.Length];
        }
    }

    // The uids of packages are known to Godot too. Only a file of XRCade counts here.
    private static string PathOfUid(string uid)
    {
        long id = ResourceUid.TextToId(uid);
        string path = id != ResourceUid.InvalidId && ResourceUid.HasId(id) ? ResourceUid.GetIdPath(id) : null;
        return path == null || path.StartsWith("res://mods/", StringComparison.Ordinal) ? null : path;
    }

    private static byte[] Unpack(byte[] block, int size)
    {
        try { return GD.Decompress(block, size, Godot.FileAccess.CompressionMode.Zstd); }
        catch (Exception e) when (e is ArgumentException or InvalidDataException) { return null; }
    }
}
