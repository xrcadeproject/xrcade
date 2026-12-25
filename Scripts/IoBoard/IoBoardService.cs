using System;
using System.Collections.Generic;
using System.IO;
using Godot;
using Xrcade.Cabinets;
using Xrcade.Serial;
using Xrcade.Settings;

namespace Xrcade.IoBoard;

/// <summary>
/// Hands out the connection to a game's I/O board. Everything that uses the board of one game shares one
/// <see cref="IoBoardLink"/>, which ends with its last user. Main thread only.
/// </summary>
public static class IoBoardService
{
    private const string ProjectDll = "res://native/io_hook/bin/" + IoBoardLink.DllFileName;

    private sealed class Shared
    {
        public IoBoardLink Link;
        public int Users;
    }

    private static readonly Dictionary<(string Game, string IoProgram, bool Virtual), Shared> Links = new();

    /// <summary>One user's hold on a shared link. Whoever presses something releases it before the lease ends.</summary>
    public sealed class Lease : IDisposable
    {
        private readonly (string, string, bool) _key;
        private bool _ended;
        public IoBoardLink Link { get; }

        internal Lease((string, string, bool) key, IoBoardLink link)
        {
            _key = key;
            Link = link;
        }

        public void Dispose()
        {
            if (_ended)
                return;
            _ended = true;
            var shared = Links[_key];
            if (--shared.Users > 0)
                return;
            Links.Remove(_key);
            shared.Link.Dispose();
        }
    }

    public static string IoProgramPath(string cabinetId) => cabinetId + ".io_program";
    public static string VirtualBoardPath(string cabinetId) => cabinetId + ".io_virtual_board";

    /// <summary>The board of the game chosen for a cabinet; null while none is chosen.</summary>
    public static Lease OfCabinet(string cabinetId) => cabinetId.Length == 0 ? null : Of(GameProgram.Of(cabinetId), cabinetId);

    /// <param name="cabinetId">Whose I/O board settings apply; empty: none.</param>
    public static Lease Of(string game, string cabinetId)
    {
        game = SerialHookNames.NormalizeExe(game);
        if (game.Length == 0)
            return null;
        var key = (game,
            cabinetId.Length == 0 ? "" : SerialHookNames.NormalizeExe(Config.GetString(IoProgramPath(cabinetId), "")),
            cabinetId.Length > 0 && Config.GetBool(VirtualBoardPath(cabinetId), false));
        if (!Links.TryGetValue(key, out var shared))
            Links[key] = shared = new Shared { Link = new IoBoardLink(new IoBoardLink.Setup(key.game, key.Item2, key.Item3, FindDll(), Log)) };
        shared.Users++;
        return new Lease(key, shared.Link);
    }

    /// <summary>True when a change of this setting may lead to another link.</summary>
    public static bool Affects(string configPath, string cabinetId) =>
        cabinetId.Length > 0 && (configPath == cabinetId || configPath == cabinetId + ".game_program"
            || configPath == IoProgramPath(cabinetId) || configPath == VirtualBoardPath(cabinetId));

    // Like the serial hook: beside the executable in an exported build, else in the project.
    private static string FindDll()
    {
        string besideExe = Path.Combine(Path.GetDirectoryName(OS.GetExecutablePath()) ?? "", IoBoardLink.DllFileName);
        string inProject = ProjectSettings.GlobalizePath(ProjectDll);
        return !File.Exists(besideExe) && File.Exists(inProject) ? inProject : besideExe;
    }

    internal static void Log(string message, bool warning)
    {
        string line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [IoBoard] {message}";
        if (warning)
            GD.PushWarning(line);
        else
            GD.Print(line);
    }
}
