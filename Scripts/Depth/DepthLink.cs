using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Xrcade.Serial;

namespace Xrcade.Depth;

/// <summary>
/// Follows one game program, loads the depth hook DLL into it and keeps it awake.
/// Any thread may read its properties.
/// </summary>
internal sealed class DepthLink : IDisposable
{
    public const string DllFileName = "xrcade_depth_hook.dll";
    private const int PollMs = 250, MaxAttempts = 20, AnswerWaits = 20, RetryMs = 5000;
    /// <summary>Games choose their depth buffer while they start; a hook sooner would miss it.</summary>
    private const int YoungMs = 5000, AnswerMs = 5000;

    /// <summary>Called on the link thread; true: a warning.</summary>
    public static Action<string, bool> Log { get; set; } = (_, _) => { };

    private static readonly IReadOnlyList<DepthCandidate> NoCandidates = Array.Empty<DepthCandidate>();
    private static readonly DepthInfo Empty = new(DepthStatus.Sleeping, 0, 0, false, 0, NoCandidates, 0, 0, 1, 0, 0, Array.Empty<float>());

    private readonly string _exe, _dllPath;
    private readonly Thread _thread;
    private readonly ManualResetEvent _stop = new(false);
    private readonly object _gate = new(); // _block and _info
    private DepthBlock _block;            // guarded by _gate
    private DepthInfo _info = Empty;      // guarded by _gate
    private DepthRequest _request = DepthRequest.Depth; // guarded by _gate
    private float _areaX, _areaY = 0f, _areaWidth = 1f, _areaHeight = 1f; // guarded by _gate
    private int _layerLimit = 10;         // guarded by _gate
    private DepthRule[] _rules = Array.Empty<DepthRule>(); // guarded by _gate
    private volatile int _pid;
    private volatile string _sender = "", _problem = "";

    // The rest belongs to the link thread.
    private SerialHookInjector.GameProcess _game;
    private bool _injected, _failed;
    private int _attempts;
    private long _nextSearch, _nextInject, _blockAt, _firstSeen;

    public DepthLink(string program, string dllPath)
    {
        _dllPath = dllPath ?? "";
        _exe = SerialHookNames.NormalizeExe(program);
        if (_exe.Length == 0)
            return;
        _thread = new Thread(Run) { IsBackground = true, Name = "XRCade depth hook" };
        _thread.Start();
    }

    /// <summary>The game process, 0 while there is none.</summary>
    public int Pid => _pid;

    /// <summary>The GPU Capture sender name, "" until the hook answers.</summary>
    public string Sender => _sender;

    public DepthInfo Info { get { lock (_gate) return _info; } }

    /// <summary>What keeps the depth back, one sentence; "" while all is well.</summary>
    public string Problem => _problem;

    /// <summary>What the hook should send; written with the next heartbeat.</summary>
    public void Configure(DepthRequest request, float x, float y, float width, float height, int layerLimit)
        => Configure(request, x, y, width, height, layerLimit, Array.Empty<DepthRule>());

    /// <summary>What the hook should send and which rules give the draws their layers; written with the next heartbeat.</summary>
    public void Configure(DepthRequest request, float x, float y, float width, float height, int layerLimit,
        DepthRule[] rules)
    {
        lock (_gate)
        {
            _request = request;
            _areaX = x;
            _areaY = y;
            _areaWidth = width;
            _areaHeight = height;
            _layerLimit = layerLimit;
            _rules = rules ?? Array.Empty<DepthRule>();
        }
    }

    private void Run()
    {
        try
        {
            while (!_stop.WaitOne(PollMs))
                Step();
        }
        catch (Exception e)
        {
            Fail(e.Message);
        }
        finally { Detach(); }
    }

    private void Step()
    {
        long now = Environment.TickCount64;
        Follow(now);
        if (_game.Pid == 0 || _failed)
            return;

        DepthBlock block;
        lock (_gate)
        {
            if (_stop.WaitOne(0))
                return;
            if (_block == null)
            {
                _block = DepthBlock.Open(_game.Pid);
                _blockAt = _block == null ? 0 : now;
            }
            block = _block;
        }

        if (block == null)
        {
            if (AgeMs(now) >= YoungMs && now >= _nextInject)
                Inject(now);
            return;
        }
        if (!block.Fits)
        {
            if (block.Answers)
                Fail("the depth hook in the game is from another XRCade version. Restart the game");
            else if (now - _blockAt >= AnswerMs)
                Wait("the depth hook gives no answer yet");
            return;
        }
        lock (_gate)
        {
            if (_stop.WaitOne(0))
                return;
            block.Configure(_request, _areaX, _areaY, _areaWidth, _areaHeight, _layerLimit, _rules);
            block.Beat(now);
            _info = block.Read();
        }
        _problem = _info.Status switch
        {
            DepthStatus.Failed => @"the depth hook failed, see %TEMP%\xrcade_depth_hook.log",
            DepthStatus.Unsupported => "the hook cannot read this game's depth",
            _ => "",
        };
        _sender = "XrcadeDepth_" + _game.Pid;
    }

    private void Follow(long now)
    {
        if (now < _nextSearch)
            return;
        _nextSearch = now + PollMs;
        // A loader may start the game through a short-lived process of the same name: follow the newest.
        var game = SerialHookInjector.Find(new[] { _exe }).OrderByDescending(g => g.CreationTime).FirstOrDefault();
        if (game.Pid == _game.Pid && game.CreationTime == _game.CreationTime)
            return;
        Detach();
        _game = game;
        _injected = _failed = false;
        _attempts = 0;
        _blockAt = 0;
        _nextInject = 0;
        _firstSeen = now;
        _pid = game.Pid;
        _sender = "";
        _problem = "";
        lock (_gate)
            _info = Empty;
    }

    private void Inject(long now)
    {
        if (_injected)
        {
            if (++_attempts >= AnswerWaits)
                Wait("the depth hook gives no answer yet");
            return;
        }
        if (!File.Exists(_dllPath))
        {
            Fail($"{DllFileName} not found at {_dllPath}");
            return;
        }
        var outcome = SerialHookInjector.Inject(_game.Pid, _dllPath, out string message);
        switch (outcome)
        {
            case SerialHookInjector.Outcome.Injected or SerialHookInjector.Outcome.AlreadyLoaded:
                _injected = true;
                _attempts = 0;
                break;
            case SerialHookInjector.Outcome.Unsupported:
                Fail("the game is a 32-bit program; the depth hook is 64-bit only");
                break;
            default:
                if (++_attempts >= MaxAttempts)
                {
                    Wait(message.Length > 0 ? message : "the depth hook could not be loaded");
                    _nextInject = now + RetryMs;
                }
                break;
        }
    }

    private long AgeMs(long now)
    {
        double seconds = SerialHookInjector.AgeSeconds(_game.CreationTime);
        return seconds >= 0 ? (long)(seconds * 1000) : now - _firstSeen;
    }

    // A game that is loading can take long to let the hook in: say so, and go on looking.
    private void Wait(string reason)
    {
        if (_problem == reason)
            return;
        _problem = reason;
        Log($"{_exe}: no depth: {reason}", true);
    }

    private void Fail(string reason)
    {
        if (_failed)
            return;
        _failed = true;
        _problem = reason;
        Log($"{_exe}: no depth: {reason}", true);
    }

    private void Detach()
    {
        DepthBlock block;
        lock (_gate)
        {
            block = _block;
            _block = null;
        }
        if (block == null)
            return;
        block.Sleep();
        block.Dispose();
    }

    public void Dispose()
    {
        _stop.Set();
        // Not waited for: the caller is the main thread, and the link thread may be loading the DLL.
        lock (_gate)
        {
            _block?.Sleep();
            _info = Empty;
        }
        _pid = 0;
        _sender = "";
    }
}
