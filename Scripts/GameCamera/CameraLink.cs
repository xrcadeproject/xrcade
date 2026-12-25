using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Xrcade.Serial;

namespace Xrcade.GameCameras;

/// <summary>One camera that XRCade serves to a game. Any thread may use it.</summary>
internal sealed class CameraPort : IDisposable
{
    private readonly CameraLink _link;
    internal readonly int Index;
    internal CameraOffer Offer;
    internal readonly object FrameLock = new();
    internal CameraBlock Block; // guarded by FrameLock

    internal CameraPort(CameraLink link, int index, CameraOffer offer)
    {
        _link = link;
        Index = index;
        Offer = offer;
    }

    private volatile int _open, _width, _height;
    private volatile float _interval;
    private volatile bool _connected, _listed;

    /// <summary>The hook works in the running game.</summary>
    public bool Connected => _connected;
    /// <summary>The game asked for cameras and was told about this one.</summary>
    public bool Listed => _listed;
    /// <summary>The game takes pictures from it now, in the size and at the rate below.</summary>
    public bool Open => _open > 0;
    public int Width => _width;
    public int Height => _height;
    public double IntervalSeconds => _interval;

    internal void Update(bool connected, CameraUse use)
    {
        _width = use.Width;
        _height = use.Height;
        _interval = (float)use.IntervalSeconds;
        _listed = connected && use.Listed > 0;
        _connected = connected;
        _open = connected ? use.Open : 0;
    }

    /// <summary>Gives the game a picture of 4 bytes per pixel; <paramref name="flags"/> as in <see cref="CameraBlock"/>.</summary>
    public void Write(IntPtr pixels, int width, int height, int flags)
    {
        lock (FrameLock)
            Block?.Write(Index, pixels, width, height, flags);
    }

    /// <summary>The game keeps the camera in its list and shows a neutral picture until it is served again.</summary>
    public void Dispose() => _link.Remove(this, false);

    /// <summary>Like <see cref="Dispose"/>, but the camera also disappears from the game's list.</summary>
    public void Withdraw() => _link.Remove(this, true);
}

/// <summary>
/// Waits for one game program, loads the camera hook DLL into it and keeps the cameras of this program
/// connected. Its thread lives as long as a camera needs it.
/// </summary>
internal sealed class CameraLink
{
    public const string DllFileName = "xrcade_camera_hook.dll";
    private const int SearchIntervalMs = 100, UseIntervalMs = 15, AliveCheckMs = 500, BeatIntervalMs = 250, MaxAttempts = 50;
    /// <summary>A game older than this has probably looked for cameras already.</summary>
    private const double LateSeconds = 5;

    /// <summary>Called on a background thread; true: a warning.</summary>
    public static Action<string, bool> Log { get; set; } = (_, _) => { };

    private static readonly object Lock = new(); // also guards the ports of every link
    private static readonly Dictionary<string, CameraLink> Links = new();

    private readonly string _exe, _dllPath;
    private readonly CameraPort[] _ports = new CameraPort[CameraBlock.MaxCameras];
    private readonly AutoResetEvent _wake = new(false);
    private bool _changed = true; // guarded by Lock
    private int _toWithdraw; // bits of slots, guarded by Lock

    private CameraLink(string exe, string dllPath)
    {
        _exe = exe;
        _dllPath = dllPath;
    }

    /// <summary>Serves a camera to <paramref name="program"/>; null when that has all the cameras it can take.</summary>
    public static CameraPort Add(string program, string dllPath, CameraOffer offer)
    {
        string exe = SerialHookNames.NormalizeExe(program);
        lock (Lock)
        {
            if (!Links.TryGetValue(exe, out var link))
            {
                link = Links[exe] = new CameraLink(exe, dllPath);
                new Thread(link.Run) { IsBackground = true, Name = "XRCade game camera" }.Start();
            }
            int index = Array.IndexOf(link._ports, null);
            if (index < 0)
            {
                Log($"{exe}: only {CameraBlock.MaxCameras} cameras per game, {offer.Name} is left out", true);
                return null;
            }
            var port = link._ports[index] = new CameraPort(link, index, offer);
            link._toWithdraw &= ~(1 << index);
            link._changed = true;
            link._wake.Set();
            return port;
        }
    }

    internal void Remove(CameraPort port, bool withdraw)
    {
        lock (Lock)
        {
            if (_ports[port.Index] != port)
                return;
            _ports[port.Index] = null;
            if (withdraw)
                _toWithdraw |= 1 << port.Index;
            _changed = true;
            _wake.Set();
        }
        lock (port.FrameLock)
            port.Block = null;
        port.Update(false, default);
    }

    // ---- link thread -------------------------------------------------------

    private SerialHookInjector.GameProcess _game;
    private CameraBlock _block;
    private bool _connected, _failed;
    private int _attempts;
    private long _nextCheck, _nextBeat;
    private string _lastError = "";
    private readonly bool[] _toldListed = new bool[CameraBlock.MaxCameras];

    private void Run()
    {
        try
        {
            while (Step())
                _wake.WaitOne(_connected ? UseIntervalMs : SearchIntervalMs);
        }
        finally { Detach(); }
    }

    // False: nobody needs this link any more.
    private bool Step()
    {
        CameraPort[] ports;
        bool changed;
        int withdraw;
        lock (Lock)
        {
            ports = (CameraPort[])(_changed || _current == null ? _ports.Clone() : _current);
            changed = _changed;
            withdraw = _toWithdraw;
            _changed = false;
            _toWithdraw = 0;
        }
        _current = ports;
        try
        {
            if (Environment.TickCount64 >= _nextCheck)
            {
                _nextCheck = Environment.TickCount64 + (_connected ? AliveCheckMs : 0);
                changed |= FollowGame();
            }
            if (_block != null && changed)
                Offer(ports, withdraw);
            if (_block != null && !_connected && !_failed)
                LoadHook();
            if (_connected)
                Serve(ports);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            if (e.Message != _lastError)
                Log($"{_exe}: no camera: {e.Message}", true);
            _lastError = e.Message;
        }
        lock (Lock)
        {
            if (_changed || Array.Exists(_ports, p => p != null))
                return true;
            Links.Remove(_exe);
            return false;
        }
    }

    private CameraPort[] _current;

    private bool FollowGame()
    {
        // A loader may start the game through a short-lived process of the same name: follow the newest.
        var game = SerialHookInjector.Find(new[] { _exe }).OrderByDescending(g => g.CreationTime).FirstOrDefault();
        if (game == _game)
            return false;
        Detach();
        _game = game;
        if (game.Pid != 0)
            _block = new CameraBlock(game.Pid);
        return true;
    }

    private void Detach()
    {
        foreach (var port in _current ?? Array.Empty<CameraPort>())
        {
            if (port == null)
                continue;
            lock (port.FrameLock)
                port.Block = null;
            port.Update(false, default);
        }
        _block?.Dispose();
        _block = null;
        _game = default;
        _connected = _failed = false;
        _attempts = 0;
        Array.Clear(_toldListed);
    }

    private void Offer(CameraPort[] ports, int withdraw)
    {
        for (int i = 0; i < ports.Length; i++)
        {
            if (ports[i] != null)
            {
                _block.Offer(i, ports[i].Offer);
                lock (Lock)
                    lock (ports[i].FrameLock)
                        ports[i].Block = _ports[i] == ports[i] ? _block : null;
            }
            else if ((withdraw & 1 << i) != 0)
            {
                _block.Withdraw(i);
            }
        }
    }

    private void LoadHook()
    {
        if (!File.Exists(_dllPath))
        {
            Fail($"{DllFileName} not found at {_dllPath}. Build it with native/camera_hook/build.ps1 or put it next to the XRCade executable");
            return;
        }
        var outcome = SerialHookInjector.Inject(_game.Pid, _dllPath, out string message);
        double age = SerialHookInjector.AgeSeconds(_game.CreationTime);
        switch (outcome)
        {
            case SerialHookInjector.Outcome.Injected or SerialHookInjector.Outcome.AlreadyLoaded when _block.HookAnswers:
                if (!_block.HookFits)
                    Fail("the hook in the game is from another XRCade version. Restart the game");
                else if (!_block.Hooked)
                    Fail("the hook could not extend the game's camera list");
                else
                    Connect(outcome == SerialHookInjector.Outcome.Injected, age);
                break;
            case SerialHookInjector.Outcome.Unsupported:
                Fail("it is a 32-bit program; the camera hook is 64-bit only");
                break;
            default:
                if (++_attempts >= MaxAttempts)
                    Fail(message.Length > 0 ? message : "the hook gives no answer");
                break;
        }
    }

    private void Connect(bool loadedNow, double age)
    {
        _connected = true;
        _nextBeat = 0;
        Log(FormattableString.Invariant($"camera hook {(loadedNow ? "loaded into" : "was already in")} {_exe} (pid {_game.Pid}), {age:0.0} s after it started"), false);
        if (loadedNow && (_block.CameLate || age > LateSeconds))
            Log($"{_exe} was running before the camera was there. Restart the game if it does not find the camera", true);
    }

    private void Fail(string reason)
    {
        _failed = true;
        Log($"{_exe}: no camera: {reason}", true);
    }

    private void Serve(CameraPort[] ports)
    {
        bool beat = Environment.TickCount64 >= _nextBeat;
        if (beat)
            _nextBeat = Environment.TickCount64 + BeatIntervalMs;
        for (int i = 0; i < ports.Length; i++)
        {
            if (ports[i] == null)
                continue;
            if (beat)
                _block.Beat(i);
            var use = _block.Use(i);
            lock (Lock)
            {
                if (_ports[i] == ports[i])
                    ports[i].Update(true, use);
            }
            if (use.Listed > 0 && !_toldListed[i])
            {
                _toldListed[i] = true;
                Log($"{_exe} sees the camera {ports[i].Offer.Name}", false);
            }
        }
    }
}
