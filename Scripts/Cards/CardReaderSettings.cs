using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Xrcade.IoBoard;
using Xrcade.Serial;
using Xrcade.Settings;

namespace Xrcade.Cards;

/// <summary>How a cabinet's card reader reaches the game: the file with the card number and the key that shows the card.</summary>
public sealed class CardReaderSettings
{
    private readonly string _section;
    private readonly TextSetting _file;
    private readonly KeySetting _key;

    /// <param name="section">Settings section of the cabinet, e.g. "ring".</param>
    public CardReaderSettings(string section)
    {
        _section = section;
        _file = new TextSetting
        {
            Path = section + ".card_file", Label = "Card file", Placeholder = "Automatic",
            Hint = "The text file the game's card reader takes the card number from. Automatic looks for it beside the running game.",
            Suggestions = () => FilesOfRunningGame().Select(f => (f, "")).ToList(),
            SuggestionsTitle = "Choose card file", NoSuggestions = "No card file found. Start the game first.",
        };
        _key = new KeySetting { Path = section + ".card_key", Label = "Card key", Default = VirtualKeyCode.RETURN };
    }

    public string File => _file.Value.Trim().Trim('"');
    public VirtualKeyCode Key => _key.Value;

    public IEnumerable<SettingDef> Rows() => new SettingDef[] { new HeaderSetting("Card reader"), _file, _key };

    private IReadOnlyList<string> FilesOfRunningGame()
    {
        try { return Look(Cabinets.GameProgram.Of(_section)).Files; }
        catch (Exception) { return Array.Empty<string>(); }
    }

    /// <summary>
    /// Whether the game runs, and its card files. Often a helper of the game reads the cards, so its folder counts too.
    /// Takes some milliseconds: call it from another thread.
    /// </summary>
    public static (bool Running, IReadOnlyList<string> Files) Look(string program)
    {
        string exe = SerialHookNames.NormalizeExe(program);
        if (exe.Length == 0)
            return (false, Array.Empty<string>());
        var processes = IoBoardProcesses.Find(exe, "");
        return (processes.Count > 0, processes.Count == 0 ? Array.Empty<string>()
            : CardFile.Find(processes.Select(p => IoBoardProcesses.FolderOf(p.Pid))));
    }
}
