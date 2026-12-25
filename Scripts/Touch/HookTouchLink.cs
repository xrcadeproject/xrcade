using System;
using System.IO;
using System.Threading;
using Xrcade.Serial;

namespace Xrcade.Touch;

/// <summary>Loads the touch hook DLL into the game and keeps its contact table (<see cref="TouchBlock"/>) up to date.</summary>
internal sealed class HookTouchLink : TouchLink
{
    public const string DllFileName = "xrcade_touch_hook.dll";

    private const int BeatIntervalMs = 200, MaxAttempts = 20;
    // Games ask for a touch screen right after they start.
    private const int EarlySearchIntervalMs = 50;

    private readonly uint[] _downsBefore = new uint[TouchBlock.Slots];
    private TouchBlock _block;
    private EventWaitHandle _touchScreen;
    private int _attempts;
    private bool _failed;
    private TouchMode _way;

    public HookTouchLink(string exe, Setup setup) : base(exe, setup) { }

    /// <summary>The table in the game, for tests.</summary>
    internal TouchBlock Block => _block;

    public override void Flush()
    {
        lock (Gate)
        {
            if (_block == null)
                return;
            _block.BeginWrite();
            for (int i = 0; i < Contacts.Length; i++)
            {
                ref readonly var c = ref Contacts[i];
                _block.Write(i, _downsBefore[i] + c.Downs, c.Down, c.X, c.Y, c.Size, c.Mode);
            }
            _block.EndWrite();
        }
    }

    protected override void Leave()
    {
        _block?.Leave();
        _touchScreen?.Dispose();
        _touchScreen = null;
    }

    protected override void ShowTouchScreen()
    {
        lock (Gate)
            _touchScreen ??= new EventWaitHandle(false, EventResetMode.ManualReset, $@"Local\xrcade-touch-screen-{Exe}");
        Wake.Set();
    }

    protected override void Run()
    {
        long nextSearch = 0;
        while (!Stopping)
        {
            try
            {
                if (Environment.TickCount64 >= nextSearch)
                {
                    nextSearch = Environment.TickCount64 + (_block == null && _touchScreen != null ? EarlySearchIntervalMs : SearchIntervalMs);
                    if (FindGame())
                        Detach();
                    if (Game.Pid != 0 && _block == null && !_failed)
                        LoadHook();
                }
                Beat();
            }
            catch (Exception e) { Warn(e.Message); }
            int wait = _block != null ? BeatIntervalMs : (int)Math.Clamp(nextSearch - Environment.TickCount64, 1, SearchIntervalMs);
            Wake.WaitOne(wait);
        }
        Detach();
    }

    private void Detach()
    {
        lock (Gate)
        {
            _block?.Leave();
            _block?.Dispose();
            _block = null;
        }
        Connected = false;
        _attempts = 0;
        _failed = false;
        _way = TouchMode.Automatic;
    }

    private void Beat()
    {
        lock (Gate)
        {
            if (_block == null || Stopping)
                return;
            _block.Beat();
        }
        Connected = _block.HasWindow;
        if (_block.Errors > 0)
            Warn("Windows refused some touch messages");
        if (_block.Way == _way)
            return;
        _way = _block.Way;
        Info($"touches are sent as {_way switch { TouchMode.TouchMessages => "WM_TOUCH", TouchMode.PointerMessages => "WM_POINTER", _ => "mouse messages" }}");
    }

    private void LoadHook()
    {
        if (!File.Exists(DllPath))
        {
            Fail($"{DllFileName} not found at {DllPath}. Build it with native/touch_hook/build.ps1 or put it next to the XRCade executable");
            return;
        }
        var outcome = SerialHookInjector.Inject(Game.Pid, DllPath, out string message);
        if (outcome is SerialHookInjector.Outcome.Injected or SerialHookInjector.Outcome.AlreadyLoaded)
        {
            message = "the hook gives no answer";
            var block = TouchBlock.Open(Game.Pid);
            if (block is { Hooked: 0 })
            {
                block.Dispose();
                Fail("the hook could not follow the game's touch functions");
                return;
            }
            if (block != null)
            {
                // An earlier XRCade counted here too: go on from there, or the game would see its presses again.
                lock (Gate)
                {
                    for (int i = 0; i < TouchBlock.Slots; i++)
                        _downsBefore[i] = block.DownsOf(i) - Contacts[i].Downs;
                    if (Stopping)
                    {
                        block.Dispose();
                        return;
                    }
                    _block = block;
                    Flush();
                }
                Info(FormattableString.Invariant($"touch hook {(outcome == SerialHookInjector.Outcome.Injected ? "loaded" : "was already loaded")} (pid {Game.Pid}), {SerialHookInjector.AgeSeconds(Game.CreationTime):0.0} s after the game started"));
                return;
            }
        }
        if (outcome == SerialHookInjector.Outcome.Unsupported)
            Fail("it is a 32-bit program; the touch hook is 64-bit only");
        else if (++_attempts >= MaxAttempts)
            Fail(message);
    }

    private void Fail(string reason)
    {
        _failed = true;
        Warn($"{reason}. It gets no touches");
    }
}
