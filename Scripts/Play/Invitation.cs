using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;

namespace Xrcade.Play;

public enum InvitationKind : byte { Invitation = 1, Reply = 2 }

/// <summary>
/// A text that a player sends to a friend, and the friend's reply. Both together make a connection without any
/// server: they hold the addresses of the PC, so they are for that friend only.
/// </summary>
public sealed record Invitation(InvitationKind Kind, int Version, Guid Id, string Name, string Description)
{
    private const string Start = "XRCADE.";
    private const int LongestText = 6_000, LongestContent = 12_000;

    public string ToText()
    {
        using var content = new MemoryStream();
        using (var packed = new BrotliStream(content, CompressionLevel.SmallestSize, true))
        using (var writer = new BinaryWriter(packed, Encoding.UTF8))
        {
            writer.Write((byte)Kind);
            writer.Write(Version);
            writer.Write(Id.ToByteArray());
            writer.Write(Name);
            writer.Write(Description);
        }
        return Start + Convert.ToBase64String(content.ToArray()).TrimEnd('=').Replace('+', '-').Replace('/', '_') + ".";
    }

    /// <summary>Finds an invitation in a text, which may have been wrapped or quoted by a chat program. Null when there is none.</summary>
    public static Invitation Read(string text)
    {
        if (text == null || text.Length > LongestText)
            return null;
        text = string.Concat(text.Where(c => !char.IsWhiteSpace(c)));
        int from = text.IndexOf(Start, StringComparison.Ordinal);
        int to = from < 0 ? -1 : text.IndexOf('.', from + Start.Length);
        if (to < 0)
            return null;
        string code = text[(from + Start.Length)..to].Replace('-', '+').Replace('_', '/');
        try
        {
            using var packed = new BrotliStream(new MemoryStream(Convert.FromBase64String(code.PadRight((code.Length + 3) / 4 * 4, '='))), CompressionMode.Decompress);
            var content = new byte[LongestContent];
            int length = packed.ReadAtLeast(content, content.Length, false);
            if (length == content.Length)
                return null;
            using var reader = new BinaryReader(new MemoryStream(content, 0, length), Encoding.UTF8);
            var kind = (InvitationKind)reader.ReadByte();
            var found = new Invitation(kind, reader.ReadInt32(), new Guid(reader.ReadBytes(16)), Clean(reader.ReadString()), reader.ReadString());
            return kind is InvitationKind.Invitation or InvitationKind.Reply ? found : null;
        }
        catch (Exception e) when (e is FormatException or IOException or InvalidDataException or ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }

    private static string Clean(string name)
    {
        name = string.Concat(name.Where(c => !char.IsControl(c))).Trim();
        return name.Length == 0 ? "Player" : name[..Math.Min(name.Length, 24)];
    }
}
