namespace Xrcade.GameState;

/// <summary>A note the game waits for right now.</summary>
/// <param name="Id">The same for as long as the note is there.</param>
/// <param name="Player">1 or 2.</param>
/// <param name="Hold">It has to be held, not only hit.</param>
/// <param name="Area">Part of the cabinet as the game's profile names it, "" when there is only one.</param>
/// <param name="Place">Number of the button, cell or lane in that part, from 0.</param>
/// <param name="Width">How many places it covers.</param>
public readonly record struct LiveNote(long Id, int Player, bool Hold, string Area, int Place, int Width);
