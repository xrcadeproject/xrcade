using Godot;

namespace Xrcade.Serial;

public static partial class SerialLog
{
    static partial void WriteDefault(string line, bool warning, ref bool handled)
    {
        if (warning) GD.PushWarning(line);
        else GD.Print(line);
        handled = true;
    }
}
