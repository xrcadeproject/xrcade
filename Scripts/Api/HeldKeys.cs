using System.Collections.Generic;
using System.Linq;
using Godot;

namespace Xrcade.Api;

/// <summary>
/// The keys one node holds down in its cabinet's game. Every key goes up in the game it went down in,
/// also when the player chose another one meanwhile.
/// </summary>
internal sealed class HeldKeys
{
    private readonly Node _owner;
    private readonly Dictionary<VirtualKeyCode, string> _down = new();
    private bool _warned;

    public HeldKeys(Node owner) => _owner = owner;

    public bool Any => _down.Count > 0;

    public bool IsDown(VirtualKeyCode key) => _down.ContainsKey(key);

    /// <summary>False when no game is chosen: the key would go to whatever window is in front.</summary>
    public bool Press(VirtualKeyCode key, string game)
    {
        if (key == VirtualKeyCode.NULL)
            return false;
        if (_down.ContainsKey(key))
            return true;
        if (game.Length == 0)
        {
            if (!_warned)
                XRCadeApi.Write(_owner, $"{_owner.Name}: no game is chosen, keys are not sent", true);
            _warned = true;
            return false;
        }
        _down[key] = game;
        EmulateKeyboard.PressKey(key, game);
        return true;
    }

    public void Release(VirtualKeyCode key)
    {
        if (_down.Remove(key, out string game))
            EmulateKeyboard.ReleaseKey(key, game);
    }

    public void ReleaseAll()
    {
        foreach (var key in _down.Keys.ToArray())
            Release(key);
    }
}
