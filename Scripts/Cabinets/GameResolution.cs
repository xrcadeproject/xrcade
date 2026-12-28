using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Godot;
using Xrcade.Serial;
using Xrcade.Settings;

namespace Xrcade.Cabinets;

/// <summary>
/// Size of the game's picture for one cabinet. While the switch is on, the window of the running game is asked
/// twice a second to take the chosen size; see <see cref="GameWindow"/>.
/// </summary>
internal sealed class GameResolution
{
    private const double LookSeconds = 0.5;
    private const double SettleSeconds = 0.7;
    // Half a minute: a game that loads takes no new size for many seconds.
    private const int MaxAsked = 60, MaxDenied = 3;

    private readonly string _section;
    private readonly Vector2I _size;
    private readonly BoolSetting _switch;
    private readonly FloatSetting _scale;

    private double _sinceLook = LookSeconds;
    private double _settled = SettleSeconds;
    private bool _looking;
    private int _asked, _denied;
    private int _lastPid, _loggedPid;
    private Vector2I _pending, _loggedSize;
    private bool _lastOn, _stopped, _wasAsked;

    /// <param name="section">Settings section of the cabinet, e.g. "ring".</param>
    /// <param name="size">Size of the picture the game itself counts, zero for no rows and nothing done.</param>
    /// <param name="minScale">Smallest factor the game can still draw its whole picture at.</param>
    public GameResolution(string section, Vector2I size, float minScale)
    {
        _section = section;
        _size = size;
        _switch = new BoolSetting
        {
            Path = section + ".custom_resolution", Label = "Custom resolution",
            Hint = "Sets the size of the game's picture. When off, the game uses its own size from its next start on.",
        };
        _scale = new FloatSetting
        {
            Path = section + ".resolution_scale", Label = "Resolution",
            Min = minScale, Max = 4f, Step = 0.05f, Default = 1f, Percent = true,
            Hint = "Over 100% is sharper and needs a strong graphics card. Under 100% helps a slow one.",
            Detail = scale =>
            {
                Vector2I wanted = SizeAt(size, scale);
                return $"{wanted.X} \u00d7 {wanted.Y}";
            },
            Enabled = () => _switch.Value,
        };
    }

    /// <summary>The rows for the "Setup" tab, none for a size of zero.</summary>
    public IEnumerable<SettingDef> Rows =>
        _size.X <= 0 || _size.Y <= 0 ? Array.Empty<SettingDef>() : new SettingDef[] { _switch, _scale };

    /// <summary>Call every frame with the pid of the running game, 0 when it does not run.</summary>
    public void Tick(double delta, int pid)
    {
        if (_size.X <= 0 || _size.Y <= 0)
            return;
        bool on = _switch.Value;
        Vector2I target = SizeAt(_size, _scale.Value);
        bool newGame = pid != _lastPid || on != _lastOn, newTarget = target != _pending;
        if (newGame || newTarget)
        {
            _lastPid = pid;
            _lastOn = on;
            _asked = _denied = 0;
            _stopped = _wasAsked = false;
        }
        _settled = newGame ? SettleSeconds : newTarget ? 0 : _settled + delta;
        _pending = target;
        _sinceLook += delta;
        if (!on || pid <= 0 || _stopped || _looking || _settled < SettleSeconds || _sinceLook < LookSeconds)
            return;
        _sinceLook = 0;
        _looking = true;
        Look(pid, target);
    }

    /// <summary>The picture size at a scale, each side rounded to a whole even number of pixels.</summary>
    internal static Vector2I SizeAt(Vector2I size, float scale) =>
        new(Even(size.X * scale), Even(size.Y * scale));

    private static int Even(float pixels) => (int)Math.Round(pixels / 2.0, MidpointRounding.AwayFromZero) * 2;

    private async void Look(int pid, Vector2I size)
    {
        FitResult result;
        try { result = await Task.Run(() => GameWindow.Fit(pid, size.X, size.Y)); }
        catch (Exception e)
        {
            SerialLog.Warning($"{Program}: cannot set the picture size: {e.Message}");
            return;
        }
        finally { _looking = false; }
        if (!_switch.Value || size != SizeAt(_size, _scale.Value))
            return;
        switch (result)
        {
            case FitResult.Right:
                _asked = _denied = 0;
                if (_wasAsked && (pid != _loggedPid || size != _loggedSize))
                {
                    SerialLog.Info($"{Program}: picture is {size.X} x {size.Y}");
                    _loggedPid = pid;
                    _loggedSize = size;
                }
                _wasAsked = false;
                break;
            case FitResult.Asked:
                _wasAsked = true;
                _denied = 0;
                if (++_asked >= MaxAsked)
                    GiveUp(false);
                break;
            case FitResult.Denied:
                _asked = 0;
                if (++_denied >= MaxDenied)
                    GiveUp(true);
                break;
        }
    }

    private void GiveUp(bool denied)
    {
        _stopped = true;
        _wasAsked = false;
        string reason = denied ? "it may run as administrator" : "it did not take the chosen one";
        SerialLog.Warning($"{Program}: the game keeps its own size, {reason}");
    }

    private string Program => SerialHookNames.NormalizeExe(GameProgram.Of(_section));
}
