using System;
using System.Linq;

namespace Xrcade.Cards;

/// <summary>The number of a player card: 20 decimal digits.</summary>
public static class CardNumber
{
    public const int Digits = 20;
    private const int GroupSize = 4;

    public static string Clean(string text) => new((text ?? "").Where(char.IsAsciiDigit).ToArray());

    public static bool IsValid(string number) => number is { Length: Digits } && number.All(char.IsAsciiDigit);

    /// <summary>"1234 5678 ...", as printed on a card.</summary>
    public static string Grouped(string number) =>
        string.Join(' ', (number ?? "").Chunk(GroupSize).Select(group => new string(group)));

    /// <summary>The end of the number, enough to tell cards apart. The whole number opens the account.</summary>
    public static string Short(string number) => "\u2022\u2022\u2022\u2022 " + (IsValid(number) ? number[^GroupSize..] : "????");

    /// <summary>A number for a new card. Those that start with 3 are taken for another kind of card by some readers.</summary>
    public static string Random()
    {
        const string first = "012456789";
        return first[System.Random.Shared.Next(first.Length)]
            + string.Concat(Enumerable.Range(1, Digits - 1).Select(_ => (char)('0' + System.Random.Shared.Next(10))));
    }
}
