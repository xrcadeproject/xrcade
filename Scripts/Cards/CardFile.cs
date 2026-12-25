using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace Xrcade.Cards;

/// <summary>
/// The text file an emulated card reader takes its card number from: 20 digits and nothing else.
/// It is recognised by that content, so no name of a loader or a game is needed.
/// </summary>
public static class CardFile
{
    private const long MaxBytes = 128;

    public enum State { Missing, Card, Empty, Other }

    /// <summary>What the file holds, and the number when it is a card.</summary>
    public static (State State, string Number) Read(string path)
    {
        var file = new FileInfo(path);
        if (!file.Exists)
            return (State.Missing, "");
        if (file.Length > MaxBytes)
            return (State.Other, "");
        string text = string.Concat(File.ReadAllText(path).Where(c => !char.IsWhiteSpace(c)));
        if (text.Length == 0)
            return (State.Empty, "");
        return CardNumber.IsValid(text) ? (State.Card, text) : (State.Other, "");
    }

    /// <summary>Puts a card number into the file. Never overwrites a file that holds something else.</summary>
    public static void Write(string path, string number)
    {
        if (!CardNumber.IsValid(number))
            throw new ArgumentException("not a card number", nameof(number));
        if (Read(path).State == State.Other)
            throw new InvalidDataException("the file does not hold a card number");
        File.WriteAllText(path, number, Encoding.ASCII);
        if (Read(path).Number != number)
            throw new IOException("the file did not keep the card number");
    }

    /// <summary>
    /// Card files in the first of these folders that has any, or in a folder directly below it.
    /// More than one means that only the player can tell which one the game reads.
    /// </summary>
    public static IReadOnlyList<string> Find(IEnumerable<string> folders)
    {
        foreach (string folder in folders.Where(f => !string.IsNullOrEmpty(f)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var found = In(folder).ToList();
            if (found.Count > 0)
                return found;
        }
        return Array.Empty<string>();
    }

    private static IEnumerable<string> In(string folder)
    {
        var options = new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 1, IgnoreInaccessible = true };
        if (!Directory.Exists(folder))
            yield break;
        foreach (var file in new DirectoryInfo(folder).EnumerateFiles("*.txt", options))
        {
            if (file.Length is >= CardNumber.Digits and <= MaxBytes && IsCard(file.FullName))
                yield return file.FullName;
        }
    }

    private static bool IsCard(string path)
    {
        try { return Read(path).State == State.Card; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }
}
