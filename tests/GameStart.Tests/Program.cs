using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Xrcade.Cabinets;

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
}
finally
{
    foreach (string root in roots)
        if (Directory.Exists(root))
            Directory.Delete(root, true);
}

Console.WriteLine(failed == 0 ? "PASS  all game start checks" : $"FAIL  {failed}");
return failed == 0 ? 0 : 1;
