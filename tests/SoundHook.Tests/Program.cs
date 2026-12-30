using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Xrcade.Sound;

namespace SoundHookTests;

internal static class Program
{
    internal static string AppExe = "";
    internal static string HookDll = "";
    internal static string TempDir = "";
    internal static DeviceInfo Primary;
    internal static DeviceInfo Secondary;

    private static int _checks;
    private static int _failures;
    private static readonly object ConsoleGate = new();

    public static int Main(string[] args)
    {
        if (args.Length >= 3 && args[0] == "--host")
            return HostMode(args[1], args[2]);

        string repo = FindRepoRoot();
        AppExe = args.Length >= 1 && args[0].Length > 0 && args[0] != "-"
            ? Path.GetFullPath(args[0])
            : Path.Combine(repo, "native", "sound_hook", "build", "Release", TestApp.ExeName);
        HookDll = args.Length >= 2 && args[1].Length > 0 && args[1] != "-"
            ? Path.GetFullPath(args[1])
            : Path.Combine(repo, "native", "sound_hook", "bin", SoundHookService.DllFileName);
        if (!File.Exists(AppExe))
        {
            Console.WriteLine($"FAIL  sound_test_app.exe not found at {AppExe}");
            return 2;
        }
        if (!File.Exists(HookDll))
        {
            Console.WriteLine($"FAIL  xrcade_sound_hook.dll not found at {HookDll}");
            return 2;
        }

        TempDir = Path.Combine(Path.GetTempPath(), $"xrcade-sound-test-{Environment.ProcessId}");
        Directory.CreateDirectory(TempDir);
        var clock = Stopwatch.StartNew();
        try
        {
            var devices = TestApp.ListDevices(AppExe);
            Primary = PickVirtual(devices, null, "16ch");
            Secondary = PickVirtual(devices, Primary?.Index, "16ch");
            Console.WriteLine($"INFO  render devices {devices.Count}; primary virtual "
                + (Primary == null ? "none" : $"{Primary.Index} ({Primary.Name})")
                + "; secondary virtual "
                + (Secondary == null ? "none" : $"{Secondary.Index} ({Secondary.Name})"));

            Cases.BlockLayout();
            if (Primary == null)
            {
                Skip("audio cases: no virtual, non-default render device exists");
            }
            else
            {
                var phaseOne = Cases.PhaseOne();
                var tasks = phaseOne.Select(item => Task.Run(() => RunCase(item.Name, item.Action))).ToArray();
                Task.WaitAll(tasks);
                RunCase("exclusive_primary", () => Cases.ExclusiveSweep(Primary));
            }
        }
        catch (Exception e)
        {
            Check(false, $"harness: {e.GetType().Name}: {e.Message}");
        }
        finally
        {
            try { Directory.Delete(TempDir, true); } catch (Exception) { }
        }
        Console.WriteLine($"TOTAL {_checks - _failures}/{_checks} checks passed in {clock.Elapsed.TotalSeconds:0.0} s");
        return _failures == 0 ? 0 : 1;
    }

    private static void RunCase(string name, Action action)
    {
        try
        {
            action();
        }
        catch (Exception e)
        {
            Check(false, $"{name}: threw {e.GetType().Name}: {e.Message}");
        }
    }

    private static DeviceInfo PickVirtual(List<DeviceInfo> devices, int? exclude, string excludeNamePart)
    {
        var candidates = devices
            .Where(d => d.Virtual && !d.Default && d.Index != exclude)
            .Where(d => excludeNamePart == null || !d.Name.Contains(excludeNamePart, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(d => d.Name.Contains("CABLE Input", StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(d => d.Name.Contains("Oculus", StringComparison.OrdinalIgnoreCase))
            .ToList();
        return candidates.FirstOrDefault();
    }

    private static string FindRepoRoot()
    {
        foreach (string start in new[] { AppContext.BaseDirectory, Environment.CurrentDirectory })
        {
            var directory = new DirectoryInfo(start);
            for (int level = 0; level < 8 && directory != null; level++, directory = directory.Parent)
            {
                if (Directory.Exists(Path.Combine(directory.FullName, "native", "sound_hook"))
                        && Directory.Exists(Path.Combine(directory.FullName, "Scripts")))
                    return directory.FullName;
            }
        }
        return Environment.CurrentDirectory;
    }

    private static int HostMode(string pidText, string dll)
    {
        if (!int.TryParse(pidText, out int pid)) return 2;
        using var service = new SoundHookService(dll);
        if (!service.Attach(pid))
        {
            Console.WriteLine($"host error {service.Problem}");
            Console.Out.Flush();
            return 3;
        }
        SoundBlock block = null;
        var clock = Stopwatch.StartNew();
        while (clock.ElapsedMilliseconds < 5000)
        {
            block ??= SoundBlock.Open(pid);
            if (block != null && block.Valid) break;
            Thread.Sleep(10);
        }
        if (block == null || !block.Valid)
        {
            Console.WriteLine("host error no block");
            Console.Out.Flush();
            return 4;
        }
        service.Silence(pid, true);
        Console.WriteLine("host attached");
        Console.Out.Flush();
        Thread.Sleep(60000);
        return 0;
    }

    internal static void Check(bool ok, string what)
    {
        lock (ConsoleGate)
        {
            _checks++;
            if (!ok) _failures++;
            Console.WriteLine($"{(ok ? "PASS" : "FAIL")}  {what}");
        }
    }

    internal static void Skip(string what)
    {
        lock (ConsoleGate)
        {
            Console.WriteLine($"SKIP  {what}");
        }
    }

    internal static void Info(string what)
    {
        lock (ConsoleGate)
        {
            Console.WriteLine($"INFO  {what}");
        }
    }
}
