using System;
using System.Diagnostics;
using System.Globalization;
using System.Threading;
using Xrcade.Cabinets;

if (args.Length > 0 && args[0].Equals("session", StringComparison.OrdinalIgnoreCase))
    return Session();
if (args.Length == 0)
{
    Usage();
    return 2;
}
return Execute(args);

static int Execute(string[] words)
{
    string command = words[0].ToLowerInvariant();
    int pid = words.Length > 1 && int.TryParse(words[1], NumberStyles.None, CultureInfo.InvariantCulture, out int parsed)
        ? parsed
        : 0;
    int timeout = words.Length > 2 && int.TryParse(words[2], NumberStyles.None, CultureInfo.InvariantCulture, out int ms)
        ? ms
        : 5000;

    switch (command)
    {
        case "pause":
            return Report(GamePause.Pause(pid));
        case "continue":
            return Report(GamePause.Continue(pid));
        case "continueall":
            return Report(GamePause.ContinueAll());
        case "status":
            Console.WriteLine(GamePause.IsPaused(pid) ? "paused" : "running");
            return 0;
        case "wait":
        {
            bool wantPause = words.Length > 2 && words[2].Equals("paused", StringComparison.OrdinalIgnoreCase);
            int limit = words.Length > 3 && int.TryParse(words[3], out int limitMs) ? limitMs : 5000;
            bool reached = WaitState(pid, wantPause, limit, out long elapsed);
            Console.WriteLine($"{(GamePause.IsPaused(pid) ? "paused" : "running")} after {elapsed} ms");
            return reached ? 0 : 1;
        }
        case "pause-wait":
        {
            string result = GamePause.Pause(pid);
            if (result.Length > 0)
                return Report(result);
            bool reached = WaitState(pid, true, timeout, out long elapsed);
            Console.WriteLine(reached ? $"paused after {elapsed} ms" : $"not paused after {timeout} ms");
            return reached ? 0 : 1;
        }
        case "continue-wait":
        {
            string result = GamePause.Continue(pid);
            if (result.Length > 0)
                return Report(result);
            bool reached = WaitState(pid, false, timeout, out long elapsed);
            Console.WriteLine(reached ? $"running after {elapsed} ms" : $"still paused after {timeout} ms");
            return reached ? 0 : 1;
        }
        default:
            Usage();
            return 2;
    }
}

static int Session()
{
    Console.WriteLine("ready");
    Console.Out.Flush();
    string line;
    while ((line = Console.ReadLine()) != null)
    {
        string trimmed = line.Trim();
        if (trimmed.Length == 0)
            continue;
        string[] words = trimmed.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words[0].Equals("quit", StringComparison.OrdinalIgnoreCase))
            break;
        Execute(words);
        Console.Out.Flush();
    }
    GamePause.ContinueAll();
    return 0;
}

static void Usage()
{
    Console.Error.WriteLine("usage: session | pause <pid> | continue <pid> | continueall | status <pid> | " +
        "wait <pid> paused|running [ms] | pause-wait <pid> [ms] | continue-wait <pid> [ms]");
}

static int Report(string result)
{
    Console.WriteLine(result.Length == 0 ? "ok" : result);
    return result.Length == 0 ? 0 : 1;
}

static bool WaitState(int id, bool paused, int milliseconds, out long elapsed)
{
    var watch = Stopwatch.StartNew();
    while (watch.ElapsedMilliseconds < milliseconds)
    {
        if (GamePause.IsPaused(id) == paused)
        {
            elapsed = watch.ElapsedMilliseconds;
            return true;
        }
        Thread.Sleep(2);
    }
    elapsed = watch.ElapsedMilliseconds;
    return GamePause.IsPaused(id) == paused;
}
