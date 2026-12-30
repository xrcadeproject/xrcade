using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security;
using System.Threading.Tasks;

namespace Xrcade.Cabinets;

/// <summary>
/// The folders and start files a player can choose from, without Godot types. See tests/GameStart.Tests.
/// </summary>
public static class StartFileBrowser
{
    public const int MaxEntries = 300;

    private const string NeedsWholePath = "The folder needs its whole path";
    private const string FolderMissing = "The folder is not there";
    private const string NoPermission = "Windows does not let XRCade open this folder";
    private const string NoClipboardPath = "There is no path on the clipboard";
    private const string PathMissing = "This path is not there";

    private static readonly char[] InvalidSegmentChars =
        Array.FindAll(Path.GetInvalidFileNameChars(), c => c != '\\' && c != '/' && c != ':');

    public readonly record struct Entry(string Name, string Path, string Detail, bool IsFolder);

    public sealed record Listing(string Folder, string Parent, IReadOnlyList<Entry> Entries, int Left, string Problem)
    {
        public bool Equals(Listing other) =>
            other is not null
            && Folder == other.Folder
            && Parent == other.Parent
            && Left == other.Left
            && Problem == other.Problem
            && (Entries ?? Array.Empty<Entry>()).SequenceEqual(other.Entries ?? Array.Empty<Entry>());

        public override int GetHashCode() => HashCode.Combine(Folder, Parent, Left, Problem, Entries?.Count ?? 0);
    }

    public static Listing Open(string folder)
    {
        if (string.IsNullOrEmpty(folder))
            return Places();

        string full = folder;
        string parent = "";
        try
        {
            if (!IsWholePath(folder))
                return Failed(folder, "", NeedsWholePath);
            full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
            parent = ParentOf(full);
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException)
        {
            return Failed(folder, "", NeedsWholePath);
        }
        catch (UnauthorizedAccessException)
        {
            return Failed(folder, ParentOf(folder), NoPermission);
        }
        catch (SecurityException)
        {
            return Failed(folder, ParentOf(folder), NoPermission);
        }
        catch (Exception e)
        {
            return Failed(folder, ParentOf(folder), e.Message);
        }

        try
        {
            var folders = new List<Entry>();
            var files = new List<Entry>();
            // Attributes and times come with the listing: no further question to the drive, and no file that spoils it.
            foreach (var item in new DirectoryInfo(full).EnumerateFileSystemInfos())
            {
                if ((item.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0)
                    continue;
                if (item is DirectoryInfo)
                    folders.Add(new Entry(item.Name, item.FullName, "", true));
                else if (GameStartFile.IsStartType(item.Name))
                    files.Add(new Entry(item.Name, item.FullName, item.LastWriteTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture), false));
            }
            folders.Sort((left, right) => CompareNames(left.Name, right.Name));
            files.Sort((left, right) => CompareNames(left.Name, right.Name));
            return Paginate(full, parent, folders, files);
        }
        catch (DirectoryNotFoundException)
        {
            return Failed(full, parent, FolderMissing);
        }
        catch (UnauthorizedAccessException)
        {
            return Failed(full, parent, NoPermission);
        }
        catch (SecurityException)
        {
            return Failed(full, parent, NoPermission);
        }
        catch (Exception e)
        {
            return Failed(full, parent, e.Message);
        }
    }

    public static (string Folder, string File, string Problem) Read(string pasted)
    {
        string candidate = FirstPathLine(pasted);
        if (candidate.Length == 0)
            return ("", "", NoClipboardPath);
        try
        {
            if (candidate.StartsWith("file:", StringComparison.OrdinalIgnoreCase)
                && Uri.TryCreate(candidate, UriKind.Absolute, out Uri uri) && uri.IsFile)
                candidate = uri.LocalPath;
            if (!Path.IsPathFullyQualified(candidate))
                return ("", "", PathMissing);
            string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(candidate));
            if (Directory.Exists(full))
                return (full, "", "");
            if (!File.Exists(full))
                return ("", "", PathMissing);
            string folder = Path.GetDirectoryName(full) ?? "";
            string problem = GameStartFile.Problem(full);
            return problem.Length == 0 ? (folder, full, "") : (folder, "", problem);
        }
        catch (Exception)
        {
            return ("", "", PathMissing);
        }
    }

    private static Listing Places()
    {
        var entries = new List<Entry>();
        string profile = "";
        try
        {
            profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            if (desktop.Length == 0 && profile.Length > 0)
                desktop = Path.Combine(profile, "Desktop");
            AddPlace(entries, "Desktop", desktop);
            if (profile.Length > 0)
                AddPlace(entries, "Downloads", Path.Combine(profile, "Downloads"));
        }
        catch (Exception)
        {
        }
        try
        {
            foreach (DriveInfo drive in DriveInfo.GetDrives())
            {
                try
                {
                    if (!Ready(drive))
                        continue;
                    string path = drive.RootDirectory.FullName;
                    if (!Path.EndsInDirectorySeparator(path))
                        path += "\\";
                    entries.Add(new Entry(path.TrimEnd('\\', '/'), path, drive.VolumeLabel ?? "", true));
                }
                catch (Exception)
                {
                }
            }
        }
        catch (Exception)
        {
        }
        return new Listing("", null, entries, 0, "");
    }

    /// <summary>A disconnected network drive can take seconds to report that it is not ready.</summary>
    private static bool Ready(DriveInfo drive)
    {
        if (drive.DriveType != DriveType.Network)
            return drive.IsReady;
        try
        {
            Task<bool> check = Task.Run(() => drive.IsReady);
            return check.Wait(250) && check.Result;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static void AddPlace(List<Entry> entries, string name, string path)
    {
        if (string.IsNullOrEmpty(path))
            return;
        try
        {
            if (Directory.Exists(path))
                entries.Add(new Entry(name, path, path, true));
        }
        catch (Exception)
        {
        }
    }

    private static Listing Paginate(string folder, string parent, List<Entry> folders, List<Entry> files)
    {
        int filesKept = Math.Min(files.Count, MaxEntries);
        int foldersKept = Math.Min(folders.Count, MaxEntries - filesKept);
        var entries = new List<Entry>(foldersKept + filesKept);
        for (int i = 0; i < foldersKept; i++)
            entries.Add(folders[i]);
        for (int i = 0; i < filesKept; i++)
            entries.Add(files[i]);
        return new Listing(folder, parent, entries, folders.Count + files.Count - entries.Count, "");
    }

    private static string ParentOf(string path)
    {
        try
        {
            return Path.GetDirectoryName(path) ?? "";
        }
        catch (Exception)
        {
            return "";
        }
    }

    private static Listing Failed(string folder, string parent, string problem) =>
        new(folder ?? "", parent ?? "", Array.Empty<Entry>(), 0, problem ?? "");

    private static bool IsWholePath(string path)
    {
        try
        {
            return Path.IsPathFullyQualified(path) && !HasInvalidChars(path);
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static bool HasInvalidChars(string path)
    {
        string check = path;
        if (check.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase))
            check = @"\\" + check[8..];
        else if (check.StartsWith(@"\\?\", StringComparison.Ordinal) || check.StartsWith(@"\\.\", StringComparison.Ordinal))
            check = check[4..];
        for (int i = 0; i < check.Length; i++)
        {
            char c = check[i];
            if (c is '\\' or '/')
                continue;
            if (c == ':')
            {
                if (i == 1 && char.IsAsciiLetter(check[0]))
                    continue;
                return true;
            }
            if (Array.IndexOf(InvalidSegmentChars, c) >= 0)
                return true;
        }
        return false;
    }

    private static int CompareNames(string left, string right)
    {
        int i = 0, j = 0;
        while (i < left.Length && j < right.Length)
        {
            if (char.IsAsciiDigit(left[i]) && char.IsAsciiDigit(right[j]))
            {
                int leftStart = i, rightStart = j;
                while (i < left.Length && char.IsAsciiDigit(left[i]))
                    i++;
                while (j < right.Length && char.IsAsciiDigit(right[j]))
                    j++;
                int leftNumber = leftStart;
                while (leftNumber < i - 1 && left[leftNumber] == '0')
                    leftNumber++;
                int rightNumber = rightStart;
                while (rightNumber < j - 1 && right[rightNumber] == '0')
                    rightNumber++;
                int leftLength = i - leftNumber, rightLength = j - rightNumber;
                if (leftLength != rightLength)
                    return leftLength.CompareTo(rightLength);
                for (int k = 0; k < leftLength; k++)
                {
                    int digit = left[leftNumber + k].CompareTo(right[rightNumber + k]);
                    if (digit != 0)
                        return digit;
                }
                continue;
            }
            int diff = char.ToUpperInvariant(left[i]).CompareTo(char.ToUpperInvariant(right[j]));
            if (diff != 0)
                return diff;
            i++;
            j++;
        }
        int remaining = (left.Length - i).CompareTo(right.Length - j);
        if (remaining != 0)
            return remaining;
        int fallback = StringComparer.OrdinalIgnoreCase.Compare(left, right);
        return fallback != 0 ? fallback : StringComparer.Ordinal.Compare(left, right);
    }

    private static string FirstPathLine(string text)
    {
        if (text == null)
            return "";
        foreach (string line in text.Split('\n', '\r'))
        {
            string candidate = line.Trim().Trim('"').Trim();
            if (candidate.Length > 0)
                return candidate;
        }
        return "";
    }
}
