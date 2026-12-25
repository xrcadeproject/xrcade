using System;

namespace Xrcade.Serial;

/// <summary>
/// Log of the serial transport, with local human-readable timestamps. Inside Godot it goes to the
/// Godot output (SerialLog.Godot.cs); elsewhere (test harness) to the console, or to the sinks.
/// </summary>
public static partial class SerialLog
{
    /// <summary>Replaces the default output when set (used by the test harness).</summary>
    public static Action<string> InfoSink, WarningSink;

    public static void Info(string message) => Write(message, false);

    public static void Warning(string message) => Write(message, true);

    private static void Write(string message, bool warning)
    {
        var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [Serial] {message}";
        var sink = warning ? WarningSink : InfoSink;
        if (sink != null)
        {
            sink(line);
            return;
        }
        bool handled = false;
        WriteDefault(line, warning, ref handled);
        if (!handled) Console.WriteLine(line);
    }

    static partial void WriteDefault(string line, bool warning, ref bool handled);
}
