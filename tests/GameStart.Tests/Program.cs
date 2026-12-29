using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using Xrcade.Cabinets;

[assembly: SupportedOSPlatform("windows")]

int failed = 0;
void Check(bool ok, string what)
{
    Console.WriteLine($"{(ok ? "ok  " : "FAIL")}  {what}");
    if (!ok)
        failed++;
}

// A line of a batch file runs the program only when it names it as a command.
Check(GameStartFile.Runs("game.exe", "game")
    && GameStartFile.Runs("inject -k a.dll game -x 1", "game")
    && GameStartFile.Runs("start \"\" \"..\\bin\\Game.exe\" -y", "game")
    && GameStartFile.Runs("@start /min inject GAME.EXE", "game"), "lines that run the program");
Check(GameStartFile.Runs("remote game.exe", "game"), "a program name after another word");
Check(!GameStartFile.Runs("rem game.exe", "game")
    && !GameStartFile.Runs(":: game.exe", "game")
    && !GameStartFile.Runs("taskkill /f /im game.exe > nul", "game")
    && !GameStartFile.Runs("@echo game.exe", "game"), "lines that only name the program");
Check(!GameStartFile.Runs("mygame.exe", "game")
    && !GameStartFile.Runs("game2.exe", "game")
    && !GameStartFile.Runs("gamedata.dll", "game")
    && !GameStartFile.Runs("", "game"), "another program");

Check(GameStartFile.Problem("") != "" && GameStartFile.Problem("bin\\game.bat") != "", "empty and relative paths are problems");

var roots = new List<string>();
var deniedFolders = new List<(DirectoryInfo Folder, FileSystemAccessRule Rule)>();
string NewRoot()
{
    string root = Path.Combine(Path.GetTempPath(), "xrcade-gamestart-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(root);
    roots.Add(root);
    return root;
}
string At(string root, string relative, string text)
{
    string path = Path.GetFullPath(Path.Combine(root, relative));
    Directory.CreateDirectory(Path.GetDirectoryName(path));
    File.WriteAllText(path, text);
    return path;
}

string Dir(string root, string relative)
{
    string path = Path.GetFullPath(Path.Combine(root, relative));
    Directory.CreateDirectory(path);
    return path;
}

try
{
    string root = NewRoot();
    string bat = At(root, "bin/run.bat", "rem\n"), cmd = At(root, "bin/run.cmd", "rem\n"), exe = At(root, "bin/game.exe", "");
    Check(GameStartFile.Problem(bat) == "" && GameStartFile.Problem(cmd) == "" && GameStartFile.Problem(exe) == "", "whole paths to existing start files");
    Check(GameStartFile.Problem(Path.Combine(root, "missing.bat")) != "" && GameStartFile.Problem(Path.ChangeExtension(exe, ".txt")) != "",
        "missing files and other types are problems");

    root = NewRoot();
    string game = At(root, "a/b/game.exe", "");
    string first = At(root, "a/b/a.bat", "game.exe\n"), second = At(root, "a/b/z.bat", "inject game -x 1\n");
    At(root, "a/b/other.bat", "echo hello\n");
    Check(GameStartFile.Find(game).SequenceEqual(new[] { first, second }), "batch files in the game's folder that name it, in order");

    root = NewRoot();
    string down = At(root, "b/win/bin64/game.exe", "");
    string higher = At(root, "b/bin/start.bat", "game.exe\n");
    Check(GameStartFile.Find(down).SequenceEqual(new[] { higher }), "a batch file two folders up is found");

    root = NewRoot();
    string buried = At(root, "b/win/bin64/game.exe", "");
    At(root, "b/bin/backup/start.bat", "game.exe\n");
    Check(!GameStartFile.Find(buried).Contains(Path.Combine(root, "b/bin/backup/start.bat"))
        && GameStartFile.Find(buried).SequenceEqual(new[] { buried }), "a batch file two levels below is ignored");

    root = NewRoot();
    string deep = At(root, "b/win/bin64/game.exe", "");
    string nearby = At(root, "b/win/bin64/own.bat", "game.exe\n");
    At(root, "b/bin/start.bat", "game.exe\n");
    Check(GameStartFile.Find(deep).SequenceEqual(new[] { nearby }), "the folder nearest the game wins");

    root = NewRoot();
    string lonely = At(root, "game.exe", "");
    Check(GameStartFile.Find(lonely).SequenceEqual(new[] { lonely }), "without a batch file the game itself is offered");
    Check(GameStartFile.Find(Path.Combine(root, "nowhere.exe")).Count == 0, "a missing game has no start file");

    root = NewRoot();
    string big = At(root, "game.exe", "");
    At(root, "big.bat", "rem " + new string('x', 70000) + "\ngame.exe\n");
    Check(GameStartFile.Find(big).SequenceEqual(new[] { big }), "a batch file over 64 KiB is ignored");

    root = NewRoot();
    string playBat = At(root, "play.bat", ""), playExe = At(root, "play.exe", "");
    ProcessStartInfo info = GameStartFile.Prepare(playBat);
    Check(info.UseShellExecute && info.WorkingDirectory == Path.GetDirectoryName(playBat)
        && info.WindowStyle == ProcessWindowStyle.Minimized, "a batch file starts minimized in its folder");
    info = GameStartFile.Prepare(playExe);
    Check(info.UseShellExecute && info.WorkingDirectory == Path.GetDirectoryName(playExe)
        && info.WindowStyle == ProcessWindowStyle.Normal, "a program starts normally in its folder");

    var places = StartFileBrowser.Open("");
    var placesNull = StartFileBrowser.Open(null);
    Check(places.Folder == "" && places.Parent == null && places.Left == 0 && places.Problem == ""
        && places.Entries.Count > 0 && places.Entries.All(e => e.IsFolder) && places == placesNull,
        "empty folder shows the places");

    string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
    if (desktop.Length == 0 && profile.Length > 0)
        desktop = Path.Combine(profile, "Desktop");
    string downloads = profile.Length > 0 ? Path.Combine(profile, "Downloads") : "";
    int placeIndex = 0;
    if (desktop.Length > 0 && Directory.Exists(desktop))
    {
        var entry = places.Entries[placeIndex++];
        Check(entry.Name == "Desktop" && entry.Path == desktop && entry.Detail == desktop && entry.IsFolder,
            "places lists the desktop");
    }
    if (downloads.Length > 0 && Directory.Exists(downloads))
    {
        var entry = places.Entries[placeIndex++];
        Check(entry.Name == "Downloads" && entry.Path == downloads && entry.Detail == downloads && entry.IsFolder,
            "places lists downloads under the user profile");
    }
    var expectedDrives = new List<(string Name, string Path, string Label)>();
    foreach (DriveInfo drive in DriveInfo.GetDrives())
    {
        try
        {
            if (!drive.IsReady)
                continue;
            string path = drive.RootDirectory.FullName;
            if (!Path.EndsInDirectorySeparator(path))
                path += "\\";
            expectedDrives.Add((path.TrimEnd('\\', '/'), path, drive.VolumeLabel ?? ""));
        }
        catch (Exception)
        {
        }
    }
    Check(places.Entries.Skip(placeIndex).Select(e => (e.Name, e.Path, e.Detail)).SequenceEqual(expectedDrives)
        && places.Entries.Skip(placeIndex).All(e => e.IsFolder), "places ends with the ready drives and labels");

    string games = Dir(NewRoot(), "Games");
    string hugeLow = "game1" + new string('0', 38), hugeHigh = "game1" + new string('0', 37) + "1";
    string[] folderNames = { "game10", "game2", "game0003", "Alpha", "beta", hugeLow, hugeHigh };
    foreach (string name in folderNames)
        Directory.CreateDirectory(Path.Combine(games, name));
    Dir(games, "hidden-folder");
    File.SetAttributes(Path.Combine(games, "hidden-folder"), FileAttributes.Hidden);
    Dir(games, "system-folder");
    File.SetAttributes(Path.Combine(games, "system-folder"), FileAttributes.System);

    string alphaCmd = At(games, "Alpha.cmd", "");
    File.SetLastWriteTime(alphaCmd, new DateTime(2025, 1, 2, 3, 4, 0, DateTimeKind.Local));
    At(games, "beta.BAT", "");
    string game2Exe = At(games, "game2.exe", "");
    File.SetLastWriteTime(game2Exe, new DateTime(2024, 5, 6, 7, 8, 0, DateTimeKind.Local));
    At(games, "game10.exe", "");
    At(games, hugeLow + ".bat", "");
    At(games, hugeHigh + ".exe", "");
    At(games, "notes.txt", "");
    At(games, "tool.dll", "");
    At(games, "noext", "");
    At(games, "play.bat.bak", "");
    string hiddenBat = At(games, "hidden.bat", "");
    File.SetAttributes(hiddenBat, FileAttributes.Hidden);
    string systemCmd = At(games, "system.cmd", "");
    File.SetAttributes(systemCmd, FileAttributes.System);

    string[] expectedFolders = { "Alpha", "beta", "game2", "game0003", "game10", hugeLow, hugeHigh };
    string[] expectedFiles = { "Alpha.cmd", "beta.BAT", "game2.exe", "game10.exe", hugeLow + ".bat", hugeHigh + ".exe" };
    var found = StartFileBrowser.Open(games);
    Check(found.Folder == games && found.Parent == Path.GetDirectoryName(games) && found.Problem == "" && found.Left == 0
        && found.Entries.Count == expectedFolders.Length + expectedFiles.Length
        && found.Entries.Take(expectedFolders.Length).All(e => e.IsFolder && e.Detail == "")
        && found.Entries.Skip(expectedFolders.Length).All(e => !e.IsFolder),
        "folders first and start files only");
    Check(found.Entries.Select(e => e.Name).SequenceEqual(expectedFolders.Concat(expectedFiles)),
        "natural case-insensitive order with long numbers");
    Check(found.Entries[expectedFolders.Length].Detail == "2025-01-02 03:04"
        && found.Entries[expectedFolders.Length + 2].Name == "game2.exe"
        && found.Entries[expectedFolders.Length + 2].Detail == "2024-05-06 07:08",
        "file change times are local to the minute");
    Check(found.Entries.All(e => e.Path == Path.Combine(games, e.Name)), "entries carry their whole paths");
    Check(found == StartFileBrowser.Open(games + Path.DirectorySeparatorChar),
        "a trailing separator gives the same listing");
    var inside = StartFileBrowser.Open(Path.Combine(games, "Alpha"));
    Check(inside.Folder == Path.Combine(games, "Alpha") && inside.Parent == games
        && inside.Entries.Count == 0 && inside.Problem == "", "a child folder points at its parent");
    string driveRoot = Path.GetPathRoot(games);
    var rootListing = StartFileBrowser.Open(driveRoot);
    Check(rootListing.Folder == driveRoot && rootListing.Parent == "" && rootListing.Problem == "",
        "a drive root has no parent");

    string missing = Path.Combine(games, "missing");
    var notThere = StartFileBrowser.Open(missing);
    Check(notThere.Folder == missing && notThere.Parent == games && notThere.Entries.Count == 0
        && notThere.Left == 0 && notThere.Problem == "The folder is not there",
        "a missing folder keeps its place to go up");
    var relative = StartFileBrowser.Open("relative\\folder");
    var invalid = StartFileBrowser.Open(games + "\\bad|name");
    var nul = StartFileBrowser.Open(games + "\\bad\0name");
    Check(relative.Parent == "" && relative.Entries.Count == 0 && relative.Left == 0
        && relative.Problem == "The folder needs its whole path"
        && invalid.Parent == "" && invalid.Entries.Count == 0 && invalid.Left == 0
        && invalid.Problem == "The folder needs its whole path"
        && nul.Parent == "" && nul.Entries.Count == 0 && nul.Left == 0
        && nul.Problem == "The folder needs its whole path",
        "relative and invalid folders need their whole path");

    string ioMessage = "";
    try
    {
        foreach (string _ in Directory.EnumerateFileSystemEntries(game2Exe)) { }
    }
    catch (IOException e)
    {
        ioMessage = e.Message;
    }
    var ioListing = StartFileBrowser.Open(game2Exe);
    Check(ioMessage.Length > 0 && ioListing.Problem == ioMessage && ioListing.Entries.Count == 0
        && ioListing.Folder == game2Exe && ioListing.Parent == games,
        "other IO errors report their message");

    string deniedPath = Dir(NewRoot(), "no-access");
    var deniedInfo = new DirectoryInfo(deniedPath);
    var denyRule = new FileSystemAccessRule(WindowsIdentity.GetCurrent().User, FileSystemRights.ListDirectory, AccessControlType.Deny);
    var deniedSecurity = deniedInfo.GetAccessControl();
    deniedSecurity.AddAccessRule(denyRule);
    deniedInfo.SetAccessControl(deniedSecurity);
    deniedFolders.Add((deniedInfo, denyRule));
    var denied = StartFileBrowser.Open(deniedPath);
    Check(denied.Folder == deniedPath && denied.Parent == Path.GetDirectoryName(deniedPath)
        && denied.Entries.Count == 0 && denied.Left == 0
        && denied.Problem == "Windows does not let XRCade open this folder",
        "a folder without permission keeps the way up");

    string capRoot = Dir(NewRoot(), "cap");
    for (int n = 0; n < 305; n++)
        Directory.CreateDirectory(Path.Combine(capRoot, $"folder{n:D3}"));
    for (int n = 0; n < 5; n++)
        At(capRoot, $"start{n}.bat", "");
    var capped = StartFileBrowser.Open(capRoot);
    Check(capped.Entries.Count == StartFileBrowser.MaxEntries && capped.Left == 10
        && capped.Entries.Take(295).All(e => e.IsFolder)
        && capped.Entries.Skip(295).Select(e => e.Name).SequenceEqual(new[] { "start0.bat", "start1.bat", "start2.bat", "start3.bat", "start4.bat" })
        && capped.Entries[0].Name == "folder000" && capped.Entries[294].Name == "folder294",
        "the limit keeps start files and drops later folders");

    string manyFiles = Dir(NewRoot(), "files");
    for (int n = 0; n < 305; n++)
        File.WriteAllText(Path.Combine(manyFiles, $"game{n:D3}.bat"), "");
    var cappedFiles = StartFileBrowser.Open(manyFiles);
    Check(cappedFiles.Entries.Count == StartFileBrowser.MaxEntries && cappedFiles.Left == 5
        && cappedFiles.Entries.All(e => !e.IsFolder)
        && cappedFiles.Entries[0].Name == "game000.bat" && cappedFiles.Entries[299].Name == "game299.bat",
        "the limit keeps the first 300 sorted start files");

    string readRoot = Dir(NewRoot(), "space folder");
    string runBat = At(readRoot, "run.bat", ""), runCmd = At(readRoot, "run.cmd", ""), runExe = At(readRoot, "run.exe", "");
    string readTxt = At(readRoot, "readme.txt", "");
    string readFolder = Dir(NewRoot(), "Game Folder");
    Check(StartFileBrowser.Read(readFolder) == (readFolder, "", ""), "read returns an existing folder");
    Check(StartFileBrowser.Read("\r\n  \"" + readFolder + "\"  \r\nignored") == (readFolder, "", ""),
        "read trims whitespace and quotes and takes the first non-empty line");
    Check(StartFileBrowser.Read(runBat) == (readRoot, runBat, "")
        && StartFileBrowser.Read(runCmd) == (readRoot, runCmd, "")
        && StartFileBrowser.Read(runExe) == (readRoot, runExe, "")
        && StartFileBrowser.Read("  \"" + runBat + "\"  ") == (readRoot, runBat, ""),
        "read returns an existing start file");
    var otherFile = StartFileBrowser.Read(readTxt);
    Check(otherFile == (readRoot, "", GameStartFile.Problem(readTxt))
        && otherFile.Problem == "A start file ends with .bat, .cmd or .exe",
        "read explains another file type");
    Check(StartFileBrowser.Read(null) == ("", "", "There is no path on the clipboard")
        && StartFileBrowser.Read("") == ("", "", "There is no path on the clipboard")
        && StartFileBrowser.Read(" \t\r\n ") == ("", "", "There is no path on the clipboard")
        && StartFileBrowser.Read("\"\"\r\n") == ("", "", "There is no path on the clipboard"),
        "read says when the clipboard has no path");
    Check(StartFileBrowser.Read("no path") == ("", "", "This path is not there")
        && StartFileBrowser.Read("Game\\run.bat") == ("", "", "This path is not there")
        && StartFileBrowser.Read(Path.Combine(readRoot, "missing.bat")) == ("", "", "This path is not there")
        && StartFileBrowser.Read("https://example.com/run.bat") == ("", "", "This path is not there"),
        "read rejects anything that is not an existing whole path");
    string fileUri = "file:///" + runBat.Replace('\\', '/').Replace(" ", "%20");
    Check(StartFileBrowser.Read(fileUri) == (readRoot, runBat, ""),
        "read decodes a file URI with escaped spaces");
    string folderUri = "file:///" + readFolder.Replace('\\', '/').Replace(" ", "%20");
    Check(StartFileBrowser.Read(folderUri) == (readFolder, "", ""), "read decodes a folder file URI");
}
finally
{
    foreach (var (folder, rule) in deniedFolders)
    {
        try
        {
            if (folder.Exists)
            {
                var security = folder.GetAccessControl();
                security.RemoveAccessRuleSpecific(rule);
                folder.SetAccessControl(security);
            }
        }
        catch (Exception)
        {
        }
    }
    foreach (string root in roots)
        if (Directory.Exists(root))
            Directory.Delete(root, true);
}

Console.WriteLine(failed == 0 ? "PASS  all game start checks" : $"FAIL  {failed}");
return failed == 0 ? 0 : 1;
