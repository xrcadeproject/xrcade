using System.IO;
using Godot;

namespace Xrcade.Serial;

public static partial class SerialHookService
{
    private const string ProjectDll = "res://native/serial_hook/bin/" + DllFileName;

    static partial void FindDefaultDll(ref string path)
    {
        // Exported game: the DLL ships next to the executable (the game process loads it from disk,
        // so it cannot live inside the .pck).
        var nextToExe = Path.Combine(Path.GetDirectoryName(OS.GetExecutablePath()) ?? "", DllFileName);
        if (File.Exists(nextToExe))
        {
            path = nextToExe;
            return;
        }
        // Editor / running from the project folder.
        var inProject = ProjectSettings.GlobalizePath(ProjectDll);
        path = File.Exists(inProject) ? inProject : nextToExe;
    }
}
