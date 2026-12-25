namespace Xrcade.GameState;

/// <summary>What the game of a cabinet is doing. GDScript uses the same values from game_phase.gd.</summary>
public enum GamePhase
{
    /// <summary>The game's program is not running, or none is chosen.</summary>
    NotRunning = 0,
    /// <summary>The program runs but has not reached its title yet.</summary>
    Starting = 1,
    /// <summary>Title, demo or advertisement: nobody plays.</summary>
    Attract = 2,
    /// <summary>A player is signed in or choosing something other than a song.</summary>
    Menu = 3,
    SongSelect = 4,
    Playing = 5,
    Result = 6,
    /// <summary>The program runs, but XRCade cannot tell what it is doing (no profile, or nothing matched).</summary>
    Unknown = 7,
}
