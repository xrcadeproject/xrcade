using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace SoundHookTests;

internal readonly record struct LineRecord(string Text, long Qpc);

internal sealed record DeviceInfo(int Index, bool Virtual, bool Default, string Name);

/// <summary>Runs sound_test_app.exe and reads its stdout lines with their arrival time.</summary>
internal sealed class TestApp : IDisposable
{
    public const string ExeName = "sound_test_app.exe";

    private readonly string _exe;
    private readonly Process _process;
    private readonly BlockingCollection<LineRecord> _lines = new();
    private readonly object _historyGate = new();
    private readonly List<LineRecord> _history = new();
    private readonly StringBuilder _errors = new();
    private readonly Thread _outThread;
    private readonly Thread _errThread;
    private bool _disposed;

    public int Pid => _process.Id;
    public string Tag { get; }
    public bool HasExited
    {
        get
        {
            try { return _process.HasExited; }
            catch (InvalidOperationException) { return true; }
        }
    }
    public int ExitCode => _process.HasExited ? _process.ExitCode : int.MinValue;
    public string Errors { get { lock (_historyGate) return _errors.ToString(); } }
    public string History
    {
        get
        {
            lock (_historyGate)
            {
                var text = new StringBuilder();
                foreach (var line in _history) text.AppendLine(line.Text);
                return text.ToString();
            }
        }
    }

    public TestApp(string exe, string tag, params string[] args)
    {
        _exe = exe;
        Tag = tag;
        var info = new ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        foreach (string arg in args) info.ArgumentList.Add(arg);
        _process = Process.Start(info) ?? throw new InvalidOperationException($"Could not start {exe}");
        _process.StandardInput.AutoFlush = true;
        _outThread = new Thread(ReadOutput) { IsBackground = true, Name = $"stdout {tag}" };
        _errThread = new Thread(ReadError) { IsBackground = true, Name = $"stderr {tag}" };
        _outThread.Start();
        _errThread.Start();
    }

    private void ReadOutput()
    {
        try
        {
            string line;
            while ((line = _process.StandardOutput.ReadLine()) != null)
            {
                long qpc = Stopwatch.GetTimestamp();
                _lines.Add(new LineRecord(line, qpc));
            }
        }
        catch (Exception) { }
        finally
        {
            try { _lines.CompleteAdding(); } catch (ObjectDisposedException) { }
        }
    }

    private void ReadError()
    {
        try
        {
            string line;
            while ((line = _process.StandardError.ReadLine()) != null)
            {
                lock (_historyGate) _errors.AppendLine(line);
            }
        }
        catch (Exception) { }
    }

    public void Send(string line)
    {
        if (_disposed || HasExited) return;
        try
        {
            _process.StandardInput.WriteLine(line);
            _process.StandardInput.Flush();
        }
        catch (Exception) { }
    }

    public bool TryTakeLine(out LineRecord record, int timeoutMs)
    {
        if (_lines.TryTake(out record, timeoutMs)) return true;
        record = default;
        return false;
    }

    public bool WaitFor(Func<string, bool> match, int timeoutMs, out LineRecord record)
    {
        var clock = Stopwatch.StartNew();
        while (true)
        {
            int remaining = timeoutMs - (int)clock.ElapsedMilliseconds;
            if (remaining <= 0) break;
            if (_lines.TryTake(out record, remaining))
            {
                if (match == null || match(record.Text))
                {
                    lock (_historyGate) _history.Add(record);
                    return true;
                }
                lock (_historyGate) _history.Add(record);
                continue;
            }
            if (_lines.IsCompleted) break;
        }
        record = default;
        return false;
    }

    public bool WaitForPrefix(string prefix, int timeoutMs, out LineRecord record) =>
        WaitFor(line => line.StartsWith(prefix, StringComparison.Ordinal), timeoutMs, out record);

    public bool WaitForPrefix(string prefix, int timeoutMs) => WaitForPrefix(prefix, timeoutMs, out _);

    public bool WaitExit(int timeoutMs)
    {
        try { return _process.WaitForExit(timeoutMs); }
        catch (Exception) { return false; }
    }

    public void Quit(int waitMs = 1500)
    {
        Send("q");
        try { _process.WaitForExit(waitMs); } catch (Exception) { }
        if (!HasExited)
        {
            try { _process.Kill(entireProcessTree: true); } catch (Exception) { }
            try { _process.WaitForExit(1000); } catch (Exception) { }
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        Quit();
        _disposed = true;
        try { _process.Dispose(); } catch (Exception) { }
    }

    public static List<DeviceInfo> ListDevices(string exe)
    {
        var result = new List<DeviceInfo>();
        var info = new ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        info.ArgumentList.Add("devices");
        using var process = Process.Start(info);
        if (process == null) return result;
        string line;
        while ((line = process.StandardOutput.ReadLine()) != null)
        {
            if (!line.StartsWith("device ", StringComparison.Ordinal)) continue;
            string[] parts = line.Split(' ', 5);
            if (parts.Length < 5) continue;
            if (!int.TryParse(parts[1], out int index)) continue;
            bool virt = parts[2] == "virtual=1";
            bool isDefault = parts[3] == "default=1";
            const string namePrefix = "name=";
            string name = parts[4].StartsWith(namePrefix, StringComparison.Ordinal)
                ? parts[4][namePrefix.Length..]
                : parts[4];
            result.Add(new DeviceInfo(index, virt, isDefault, name));
        }
        process.WaitForExit(5000);
        return result;
    }
}

internal sealed class CaptureStats
{
    public int Frames;
    public double Peak;
    public double Rms;
    public double MaxDelta;
    public short[] Samples = Array.Empty<short>();
}

internal static class Capture
{
    public static CaptureStats Run(string exe, int pid, int durationMs, string tempDirectory,
        Action ready = null)
    {
        string file = Path.Combine(tempDirectory, $"capture-{Guid.NewGuid():N}.raw");
        var info = new ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        foreach (string arg in new[] { "capture", "--pid", pid.ToString(CultureInfo.InvariantCulture),
                     "--duration-ms", durationMs.ToString(CultureInfo.InvariantCulture), "--out", file })
            info.ArgumentList.Add(arg);
        var outputBuilder = new StringBuilder();
        bool fired = false;
        using (var process = Process.Start(info))
        {
            if (process == null) throw new InvalidOperationException("could not start capture");
            string line;
            while ((line = process.StandardOutput.ReadLine()) != null)
            {
                outputBuilder.AppendLine(line);
                if (!fired && line == "capture_ready")
                {
                    fired = true;
                    ready?.Invoke();
                }
            }
            process.WaitForExit(15000);
        }
        string output = outputBuilder.ToString();
        var stats = new CaptureStats();
        if (File.Exists(file))
        {
            byte[] bytes = File.ReadAllBytes(file);
            File.Delete(file);
            int count = bytes.Length / 2;
            stats.Samples = new short[count];
            Buffer.BlockCopy(bytes, 0, stats.Samples, 0, count * 2);
            stats.Frames = count / 2;
        }
        foreach (string token in output.Split(new[] { ' ', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
        {
            if (token.StartsWith("frames=", StringComparison.Ordinal)
                    && int.TryParse(token[7..], NumberStyles.Integer, CultureInfo.InvariantCulture, out int frames))
                stats.Frames = frames;
            else if (token.StartsWith("peak=", StringComparison.Ordinal)
                    && double.TryParse(token[5..], NumberStyles.Float, CultureInfo.InvariantCulture, out double peak))
                stats.Peak = peak;
            else if (token.StartsWith("rms=", StringComparison.Ordinal)
                    && double.TryParse(token[4..], NumberStyles.Float, CultureInfo.InvariantCulture, out double rms))
                stats.Rms = rms;
            else if (token.StartsWith("maxdelta=", StringComparison.Ordinal)
                    && double.TryParse(token[9..], NumberStyles.Float, CultureInfo.InvariantCulture, out double md))
                stats.MaxDelta = md;
        }
        if (stats.Peak == 0 && stats.Samples.Length > 0)
        {
            double peak = 0, sum = 0, maxDelta = 0;
            short previous = 0;
            foreach (short sample in stats.Samples)
            {
                double value = sample / 32768.0;
                if (Math.Abs(value) > peak) peak = Math.Abs(value);
                sum += value * value;
                double delta = Math.Abs((double)sample - previous) / 32768.0;
                if (delta > maxDelta) maxDelta = delta;
                previous = sample;
            }
            stats.Peak = peak;
            stats.Rms = stats.Samples.Length > 0 ? Math.Sqrt(sum / stats.Samples.Length) : 0;
            stats.MaxDelta = maxDelta;
        }
        return stats;
    }
}

internal static class ProcessControl
{
    private const uint ProcessSuspendResume = 0x0800;

    public static bool Suspend(int pid)
    {
        IntPtr process = OpenProcess(ProcessSuspendResume, false, pid);
        if (process == IntPtr.Zero) return false;
        try { return NtSuspendProcess(process) >= 0; }
        finally { CloseHandle(process); }
    }

    public static bool Resume(int pid)
    {
        IntPtr process = OpenProcess(ProcessSuspendResume, false, pid);
        if (process == IntPtr.Zero) return false;
        try { return NtResumeProcess(process) >= 0; }
        finally { CloseHandle(process); }
    }

    [DllImport("ntdll.dll")]
    private static extern int NtSuspendProcess(IntPtr process);

    [DllImport("ntdll.dll")]
    private static extern int NtResumeProcess(IntPtr process);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inheritHandle, int processId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);
}
