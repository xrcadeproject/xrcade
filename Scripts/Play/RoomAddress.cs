using System;
using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;

namespace Xrcade.Play;

/// <summary>
/// The address of a room service as players type it, and the text that brings a friend into a room: the code, the
/// password, and the address when it is not the usual one.
/// </summary>
public static partial class RoomAddress
{
    private const int Longest = 200;

    /// <summary>The address in its full form, null when it is none. <paramref name="problem"/> says why.</summary>
    public static string Read(string text, out string problem)
    {
        text = (text ?? "").Trim();
        problem = "This is not a web address";
        if (text.Length is 0 or > Longest)
            return null;
        if (!text.Contains("://"))
            text = "https://" + text;
        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri) || uri.Scheme is not ("https" or "http") || uri.Host.Length == 0
            || uri.UserInfo.Length > 0 || uri.Query.Length > 0 || uri.Fragment.Length > 0)
            return null;
        if (uri.Scheme == "http" && !IsNear(uri))
        {
            // Whoever changes the offers on the way could sit between the two players.
            problem = "Use https://. Only a service in your own network can do without";
            return null;
        }
        problem = "";
        return uri.GetLeftPart(UriPartial.Path).TrimEnd('/');
    }

    /// <summary>How an address is written in the menu.</summary>
    public static string Short(string address) => address.StartsWith("https://", StringComparison.Ordinal) ? address["https://".Length..] : address;

    /// <summary>What a friend needs to join: "1234 5678 password 482913 https://rooms.example.com", without what the room does not have.</summary>
    public static string Share(string code, string password, string address) =>
        InternetRooms.Pretty(code) + (password.Length > 0 ? " password " + password : "") + (address == null ? "" : " " + address);

    /// <summary>Finds a code in a copied text. The password is "" and the address null when the text has none.</summary>
    public static bool ReadShared(string text, out string code, out string password, out string address)
    {
        code = address = null;
        password = "";
        if (text is not { Length: > 0 and < 2000 } || SharedCode().Match(text) is not { Success: true } found)
            return false;
        code = found.Groups[1].Value + found.Groups[2].Value;
        password = found.Groups[3].Value;
        return found.Groups[4].Value is not { Length: > 0 } link || (address = Read(link, out _)) != null;
    }

    /// <summary>In the own network, or in a private one between PCs: nobody else is on the way.</summary>
    private static bool IsNear(Uri uri)
    {
        if (uri.IsLoopback)
            return true;
        if (!IPAddress.TryParse(uri.DnsSafeHost, out var ip))
            return !uri.Host.Contains('.') || uri.Host.EndsWith(".local", StringComparison.Ordinal);
        if (ip.AddressFamily == AddressFamily.InterNetworkV6)
            return ip.IsIPv6LinkLocal || ip.IsIPv6UniqueLocal;
        var b = ip.GetAddressBytes();
        return b[0] == 10 || b[0] == 192 && b[1] == 168 || b[0] == 172 && b[1] is >= 16 and < 32
            || b[0] == 169 && b[1] == 254 || b[0] == 100 && b[1] is >= 64 and < 128;
    }

    [GeneratedRegex(@"(?<![\w.:/-])(\d{4}) ?(\d{4})(?![\w.:/-])(?:\s+password\s+(\S{4,32})(?!\S))?(?:\s+(https?://\S+))?")]
    private static partial Regex SharedCode();
}
