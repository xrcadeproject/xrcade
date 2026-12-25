using System;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace Xrcade.Play;

/// <summary>
/// The password of a room. It never leaves the PC on its own: a guest proves to know it by signing the
/// connection offer with it, and the host compares.
/// </summary>
public static class RoomPassword
{
    public const int RandomDigits = 6, Shortest = 4, Longest = 32;
    /// <summary>What a host answers instead of a connection.</summary>
    public const string Refusal = "XRCADE-PASSWORD";
    private const string Mark = "XRCADE-PROOF ";
    // Slow on purpose: whoever sees an offer on the way must not be able to try passwords quickly.
    private const int Rounds = 100_000;

    public static string Random() => RandomNumberGenerator.GetInt32((int)Math.Pow(10, RandomDigits)).ToString($"D{RandomDigits}");

    /// <summary>Without spaces, which nobody hears when a password is said.</summary>
    public static string Clean(string typed) => new((typed ?? "").Where(c => !char.IsWhiteSpace(c) && !char.IsControl(c)).ToArray());

    /// <summary>Why a cleaned password cannot be used, "" when it can.</summary>
    public static string ProblemOf(string password) => password.Length < Shortest ? $"At least {Shortest} characters" : password.Length > Longest ? $"At most {Longest} characters" : "";

    /// <summary>"482 913" for six digits, anything else as it is.</summary>
    public static string Pretty(string password) => password.Length == RandomDigits && password.All(char.IsAsciiDigit) ? $"{password[..3]} {password[3..]}" : password;

    /// <summary>Takes a few hundredths of a second, so not on the main thread.</summary>
    public static byte[] KeyOf(string password, string code) => password.Length == 0 ? null
        : Rfc2898DeriveBytes.Pbkdf2(password, Encoding.UTF8.GetBytes("XRCade room " + code), Rounds, HashAlgorithmName.SHA256, 32);

    /// <summary>The offer with the proof in front of it, or just the offer without a key.</summary>
    public static string Sign(string offer, byte[] key) => key == null ? offer : $"{Mark}{Proof(offer, key)}\n{offer}";

    /// <summary>The offer in a guest's text. False when the room has a key and the guest did not use it.</summary>
    public static bool Read(string text, byte[] key, out string offer)
    {
        offer = text;
        string proof = "";
        if (text.StartsWith(Mark, StringComparison.Ordinal) && text.IndexOf('\n') is > 0 and var end)
            (proof, offer) = (text[Mark.Length..end], text[(end + 1)..]);
        return key == null || CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(proof), Encoding.UTF8.GetBytes(Proof(offer, key)));
    }

    private static string Proof(string offer, byte[] key) => Convert.ToHexString(HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(offer)));
}
