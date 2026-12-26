namespace Xrcade.GameState;

/// <summary>What a hand has to do for a note.</summary>
public enum NoteKind
{
    Tap,
    Hold,
    /// <summary>Move over it.</summary>
    Swipe,
    /// <summary>Be there when it comes, however it got there.</summary>
    Trace,
}

/// <summary>A note the game waits for right now.</summary>
/// <param name="Id">The same for as long as the note is there.</param>
/// <param name="Player">1 or 2.</param>
/// <param name="Area">Part of the cabinet as the game's profile names it, "" when there is only one.</param>
/// <param name="Place">Number of the button, cell or lane in that part, from 0.</param>
/// <param name="Width">How many places it covers.</param>
/// <param name="Type">Name of its type, such as "star". Players choose a vibration strength for each.</param>
public readonly record struct LiveNote(long Id, int Player, NoteKind Kind, string Area, int Place, int Width, string Type);
