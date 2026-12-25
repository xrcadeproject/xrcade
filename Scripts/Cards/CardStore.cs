using System;
using System.Collections.Generic;
using System.Linq;
using Xrcade.Settings;

namespace Xrcade.Cards;

/// <summary>A player card as the player set it up.</summary>
public sealed record PlayerCard(string Id, string Name, string Number, int Colour);

/// <summary>The player's cards, saved below "cards." in the settings file.</summary>
public static class CardStore
{
    /// <summary>What fits on the rack. A card taken over from a game is kept even beyond that.</summary>
    public const int Max = 18;
    private const string OrderPath = "cards.order";
    private const string ItemsPath = "cards.items";

    public static bool IsFull => All.Count >= Max;

    public static IReadOnlyList<PlayerCard> All =>
        (Config.GetStrings(OrderPath) ?? Array.Empty<string>()).Select(Find).Where(c => c != null).ToList();

    public static PlayerCard Find(string id) => Config.Has($"{ItemsPath}.{id}")
        ? new PlayerCard(id, Config.GetString(NamePath(id), ""), Config.GetString(NumberPath(id), ""), Config.GetInt(ColourPath(id), 0))
        : null;

    /// <summary>True for changes of <see cref="Config"/> that concern cards.</summary>
    public static bool Concerns(string path) => path == "cards" || path.StartsWith("cards.", StringComparison.Ordinal);

    public static string NamePath(string id) => $"{ItemsPath}.{id}.name";
    public static string NumberPath(string id) => $"{ItemsPath}.{id}.number";
    public static string ColourPath(string id) => $"{ItemsPath}.{id}.colour";

    public static PlayerCard Add(string name, string number)
    {
        var cards = All;
        int next = 1;
        while (Config.Has($"{ItemsPath}.card{next}"))
            next++;
        string id = "card" + next;
        Config.Set(NamePath(id), name.Length > 0 ? name : $"Card {next}");
        Config.Set(NumberPath(id), number);
        Config.Set(ColourPath(id), (next - 1) % CardLook.Colours.Length);
        // Last, so that everybody who hears of the card finds it complete.
        Config.Set(OrderPath, cards.Select(c => c.Id).Append(id).ToArray());
        return Find(id);
    }

    public static void Remove(string id)
    {
        Config.Set(OrderPath, All.Select(c => c.Id).Where(other => other != id).ToArray());
        Config.Remove($"{ItemsPath}.{id}");
    }

    /// <summary>Saves a number that is about to be replaced in a game, unless there is a card with it already.</summary>
    public static PlayerCard Keep(string number, string name) =>
        !CardNumber.IsValid(number) || All.Any(c => c.Number == number) ? null : Add(name, number);
}
