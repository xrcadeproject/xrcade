using System;

namespace Xrcade.Play;

/// <summary>
/// Decides whether a coded picture goes to one player over the internet. Every picture builds on the one
/// before, so none may be left out: a player whose connection is too slow is paused until it has caught
/// up, and then needs a picture that starts anew.
/// </summary>
public sealed class PictureFlow
{
    /// <summary>Pictures on the way at which a player is paused: 0.8 s at 60 fps, enough for the other side of the world.</summary>
    private const int MostOnTheWay = 48, CaughtUp = 2;

    private uint _sent, _seen;
    private bool _waitsForKey = true;

    /// <summary>The player needs a picture that starts anew and can take one.</summary>
    public bool WantsKey => _waitsForKey && OnTheWay <= CaughtUp;
    public int OnTheWay => (int)(_sent - _seen);
    /// <summary>How often the player was paused.</summary>
    public int Pauses { get; private set; }

    /// <summary>True: send this picture, with <paramref name="number"/> in front.</summary>
    public bool Next(bool key, out uint number)
    {
        number = 0;
        if (_waitsForKey && !(key && OnTheWay <= CaughtUp))
            return false;
        if (OnTheWay >= MostOnTheWay)
        {
            _waitsForKey = true;
            Pauses++;
            return false;
        }
        _waitsForKey = false;
        number = ++_sent;
        return true;
    }

    /// <summary>The player has got everything up to this number.</summary>
    public void Seen(uint number)
    {
        if ((int)(number - _seen) > 0 && (int)(_sent - number) >= 0)
            _seen = number;
    }

    /// <summary>A picture could not be sent.</summary>
    public void Lost() => _waitsForKey = true;
}
