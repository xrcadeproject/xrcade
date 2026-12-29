using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;

namespace Xrcade.Cabinets;

/// <summary>
/// The file that starts a game, as a double click would. Mostly that is a batch file with the loader and its
/// options, not the game itself, so batch files that name the game are looked for around it. Nothing is changed there.
/// </summary>
public static class GameStartFile
{
    private const int MaxLevelsUp = 4;
    private const long MaxBytes = 64 * 1024;

    private static readonly string[] BatchTypes = { ".bat", ".cmd" };
    /// <summary>Commands that name a program without starting it.</summary>
    private static readonly string[] OtherCommands = { "rem", "::", "taskkill", "tasklist", "echo", "title" };

    /// <summary>Why a file cannot start a game, empty when it can.</summary>
    public static string Problem(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return "No start file chosen";
        if (!IsStartType(path))
            return "A start file ends with .bat, .cmd or .exe";
        if (!Path.IsPathFullyQualified(path))
            return "The start file needs its whole path";
        return File.Exists(path) ? "" : "The start file is not there";
    }

    /// <summary>
    /// Files that may start the game, from the folder nearest to it that has any. The game itself is only offered when
    /// there is no batch file: without its loader it would not run.
    /// </summary>
    /// <param name="gamePath">Whole path of the game's program.</param>
    public static IReadOnlyList<string> Find(string gamePath)
    {
        if (string.IsNullOrEmpty(gamePath) || !Path.IsPathFullyQualified(gamePath) || !File.Exists(gamePath))
            return Array.Empty<string>();
        string name = Path.GetFileNameWithoutExtension(gamePath);
        var folder = new DirectoryInfo(Path.GetDirectoryName(gamePath)!);
        for (int up = 0; folder != null && up <= MaxLevelsUp; up++, folder = folder.Parent)
        {
            // Folders near the root of a drive hold other games as well.
            if (up > 0 && folder.Parent?.Parent == null)
                break;
            var found = BatchFiles(folder, folderBelow: up > 0).Where(file => Starts(file, name)).ToList();
            if (found.Count > 0)
                return found.OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList();
        }
        return new[] { gamePath };
    }

    /// <summary>How Windows starts the file. Its console stays in the taskbar, so that it is not in front of the game.</summary>
    public static ProcessStartInfo Prepare(string path) => new(path)
    {
        UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(path) ?? "",
        WindowStyle = IsBatch(path) ? ProcessWindowStyle.Minimized : ProcessWindowStyle.Normal,
    };

    private static bool IsBatch(string path) => BatchTypes.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    internal static bool IsStartType(string path) => IsBatch(path) || Path.GetExtension(path).Equals(".exe", StringComparison.OrdinalIgnoreCase);

    private static IEnumerable<string> BatchFiles(DirectoryInfo folder, bool folderBelow)
    {
        var options = new EnumerationOptions { RecurseSubdirectories = folderBelow, MaxRecursionDepth = 1, IgnoreInaccessible = true };
        return folder.EnumerateFiles("*", options).Where(f => IsBatch(f.Name) && f.Length <= MaxBytes).Select(f => f.FullName);
    }

    /// <summary>Whether a line of the batch file runs the program.</summary>
    private static bool Starts(string batchFile, string program)
    {
        try { return File.ReadLines(batchFile).Any(line => Runs(line, program)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    internal static bool Runs(string line, string program)
    {
        string command = line.TrimStart(' ', '\t', '@');
        if (OtherCommands.Any(c => command.StartsWith(c, StringComparison.OrdinalIgnoreCase)
            && (command.Length == c.Length || c == "::" || !char.IsLetterOrDigit(command[c.Length]))))
            return false;
        for (int at = line.IndexOf(program, StringComparison.OrdinalIgnoreCase); at >= 0; at = line.IndexOf(program, at + 1, StringComparison.OrdinalIgnoreCase))
        {
            string rest = line[(at + program.Length)..];
            if (rest.StartsWith(".exe", StringComparison.OrdinalIgnoreCase))
                rest = rest[4..];
            if ((at == 0 || " \t\"\\/=&|(".Contains(line[at - 1])) && (rest.Length == 0 || " \t\"&|)<>".Contains(rest[0])))
                return true;
        }
        return false;
    }
}
