namespace Xrcade.Touch;

/// <summary>How a game gets the touches of a <see cref="GameTouch"/>.</summary>
public enum TouchMode
{
    /// <summary>What the game asked Windows for: WM_TOUCH when it registered its window, else WM_POINTER.</summary>
    Automatic = 0,
    TouchMessages = 1,
    PointerMessages = 2,
    /// <summary>One finger as the left mouse button, for games without touch.</summary>
    Mouse = 3,
    /// <summary>Real Windows touches. Only while nothing covers the game, and they move the mouse pointer and the focus.</summary>
    System = 4,
}
