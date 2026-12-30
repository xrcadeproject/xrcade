using System;
using System.Collections.Generic;
using Xrcade.GameState;

namespace Xrcade.Cabinets;

public enum PauseReason
{
    None,
    WalkedAway,
    PlayerBack,
    SettingOff,
    CabinetRemoved,
    RoomChanged,
    ProgramChanged,
    StartMenuOpen,
    XRCadeClosing,
    StoppingGame,
    GameEnded,
    OtherPlayer,
    OtherPlayerNear,
    Linked,
    Claimed,
    SoundShared,
    StartScreen,
    PlayLocked,
    JustStarted,
    Starting,
    Spectator,
    StateUnknown,
    NotAllowed,
}

public sealed record PauseCabinet
{
    public string Cabinet { get; init; } = "";
    public int ProcessId { get; init; }
    public string Program { get; init; } = "";
    public bool CanPause { get; init; } = true;
    public double? Distance { get; init; }
    public bool? Audible { get; init; }
    public double ProcessAgeSeconds { get; init; } = -1;
    public GamePhase Phase { get; init; } = GamePhase.Unknown;
    public bool AnotherPlayerUsesWatchesOrSees { get; init; }
    public bool AnotherPlayerAtCabinet { get; init; }
    public bool Linked { get; init; }
    public bool Claimed { get; init; }
    public bool SoundShared { get; init; }
    public bool SpectatorShows { get; init; }
    public bool StartMenuOpen { get; init; }
}

public sealed record PauseWorld
{
    public bool Enabled { get; init; }
    public double PauseAfterSeconds { get; init; } = 20;
    public double HearingDistance { get; init; } = 6;
    public bool InRoom { get; init; } = true;
    public bool PlayLocked { get; init; }
    public bool Closing { get; init; }
    public long RoomGeneration { get; init; }
}

public sealed record PauseStep(string Cabinet, int ProcessId, bool Pause, PauseReason Reason);

/// <summary>
/// Godot-free decision core for automatic pause: when a cabinet's game is paused and continued,
/// with timers driven only by the clock passed to <see cref="Update"/>.
/// </summary>
public sealed class PausePlan
{
    public const double CooldownSeconds = 10;
    public const double HysteresisMeters = 1;
    public const double StartGraceSeconds = 60;
    /// <summary>How long the process layer may take before a pause counts as failed.</summary>
    public const double ConfirmSeconds = 5;

    private sealed class CabinetState
    {
        public string Cabinet = "";
        public bool Paused;
        public int ProcessId;
        public string Program = "";
        public double NotAudibleSeconds;
        public bool TimerRunning;
        public double LastPauseAt = double.NegativeInfinity;
        public double RetryAfter = double.NegativeInfinity;
    }

    private readonly Dictionary<string, CabinetState> _states = new(StringComparer.OrdinalIgnoreCase);
    private double _lastNow;
    private bool _started;
    private long _roomGeneration;

    public bool IsPaused(string cabinet) =>
        cabinet != null && _states.TryGetValue(cabinet, out CabinetState state) && state.Paused;

    public bool AnyPaused
    {
        get
        {
            foreach (CabinetState state in _states.Values)
                if (state.Paused)
                    return true;
            return false;
        }
    }

    public IReadOnlyList<PauseStep> Update(double now, PauseWorld world, IEnumerable<PauseCabinet> cabinets)
    {
        world ??= new PauseWorld();
        var steps = new List<PauseStep>();
        double delta = _started ? Math.Max(0, now - _lastNow) : 0;
        bool roomChanged = _started && world.RoomGeneration != _roomGeneration;
        _roomGeneration = world.RoomGeneration;

        var seen = new Dictionary<string, PauseCabinet>(StringComparer.OrdinalIgnoreCase);
        if (cabinets != null)
        {
            foreach (PauseCabinet cabinet in cabinets)
            {
                if (cabinet != null && !string.IsNullOrWhiteSpace(cabinet.Cabinet))
                    seen[cabinet.Cabinet] = cabinet;
            }
        }

        // Conditions that apply to every paused game at once.
        foreach (CabinetState state in _states.Values)
        {
            if (!state.Paused)
                continue;
            PauseReason reason = world.Closing ? PauseReason.XRCadeClosing
                : !world.Enabled ? PauseReason.SettingOff
                : roomChanged ? PauseReason.RoomChanged
                : PauseReason.None;
            if (reason != PauseReason.None)
                steps.Add(Continue(state, reason));
        }
        if (roomChanged)
        {
            foreach (CabinetState state in _states.Values)
            {
                state.NotAudibleSeconds = 0;
                state.TimerRunning = false;
            }
        }

        // A cabinet that left the room cannot stay paused.
        foreach (string key in new List<string>(_states.Keys))
        {
            if (seen.ContainsKey(key))
                continue;
            CabinetState state = _states[key];
            if (state.Paused)
                steps.Add(Continue(state, PauseReason.CabinetRemoved));
            _states.Remove(key);
        }

        foreach (PauseCabinet cabinet in seen.Values)
        {
            if (!_states.TryGetValue(cabinet.Cabinet, out CabinetState state))
                _states[cabinet.Cabinet] = state = new CabinetState { Cabinet = cabinet.Cabinet };

            UpdateTimer(state, cabinet, world, delta);

            if (state.Paused)
            {
                PauseReason reason = ContinueReason(cabinet, world, state);
                if (reason != PauseReason.None)
                    steps.Add(Continue(state, reason));
                continue;
            }

            if (state.RetryAfter > now)
                continue;
            if (PauseReasonFor(cabinet, world) != PauseReason.None)
                continue;
            if (cabinet.ProcessId <= 0 || cabinet.Audible != false || cabinet.Distance is not double distance)
                continue;
            // Hysteresis: this is also the resume band, so the edge never toggles.
            if (distance < world.HearingDistance + HysteresisMeters)
                continue;
            if (!state.TimerRunning || state.NotAudibleSeconds < Math.Max(0, world.PauseAfterSeconds))
                continue;
            if (now - state.LastPauseAt < CooldownSeconds)
                continue;

            state.Paused = true;
            state.ProcessId = cabinet.ProcessId;
            state.Program = cabinet.Program ?? "";
            state.LastPauseAt = now;
            state.NotAudibleSeconds = 0;
            state.TimerRunning = false;
            steps.Add(new PauseStep(cabinet.Cabinet, cabinet.ProcessId, true, PauseReason.WalkedAway));
        }

        _lastNow = now;
        _started = true;
        return steps;
    }

    /// <summary>Continues a paused cabinet before the menu stops it. Null when it was not paused.</summary>
    public PauseStep ForceContinue(string cabinet, double now, PauseReason reason)
    {
        if (cabinet == null || !_states.TryGetValue(cabinet, out CabinetState state) || !state.Paused)
            return null;
        state.Paused = false;
        state.NotAudibleSeconds = 0;
        state.TimerRunning = false;
        return new PauseStep(cabinet, state.ProcessId, false, reason);
    }

    /// <summary>
    /// The process layer says this game is not paused. True when that means the pause failed or ended
    /// without this plan; it is tried again after the cooldown.
    /// </summary>
    public bool ReportNotPaused(string cabinet, double now)
    {
        if (cabinet == null || !_states.TryGetValue(cabinet, out CabinetState state) || !state.Paused
            || now - state.LastPauseAt < ConfirmSeconds)
            return false;
        AcknowledgeFailedPause(cabinet, now);
        return true;
    }

    /// <summary>The pause request was refused by the process layer; do not retry immediately.</summary>
    public void AcknowledgeFailedPause(string cabinet, double now)
    {
        if (cabinet == null || !_states.TryGetValue(cabinet, out CabinetState state))
            return;
        state.Paused = false;
        state.NotAudibleSeconds = 0;
        state.TimerRunning = false;
        state.RetryAfter = now + CooldownSeconds;
    }

    public IReadOnlyList<PauseStep> Close(double now)
    {
        var steps = new List<PauseStep>();
        foreach (CabinetState state in _states.Values)
        {
            if (state.Paused)
                steps.Add(Continue(state, PauseReason.XRCadeClosing));
        }
        return steps;
    }

    public static string Describe(PauseReason reason) => reason switch
    {
        PauseReason.WalkedAway => "the player walked away",
        PauseReason.PlayerBack => "the player came back",
        PauseReason.SettingOff => "the setting is off",
        PauseReason.CabinetRemoved => "the cabinet was removed",
        PauseReason.RoomChanged => "the room changed",
        PauseReason.ProgramChanged => "the game program changed",
        PauseReason.StartMenuOpen => "the game menu is open",
        PauseReason.XRCadeClosing => "XRCade is closing",
        PauseReason.StoppingGame => "the game is stopping",
        PauseReason.GameEnded => "the game ended",
        PauseReason.OtherPlayer => "another player is using or watching the game",
        PauseReason.OtherPlayerNear => "another player is at the cabinet",
        PauseReason.Linked => "the game is linked with other machines",
        PauseReason.Claimed => "the cross connect add-on claims the cabinet",
        PauseReason.SoundShared => "XRCade shares the game's sound",
        PauseReason.StartScreen => "the start screen is showing",
        PauseReason.PlayLocked => "play lock is on",
        PauseReason.JustStarted => "the game just started",
        PauseReason.Starting => "the game is starting",
        PauseReason.Spectator => "the spectator camera shows the cabinet",
        PauseReason.StateUnknown => "the game state is unknown",
        PauseReason.NotAllowed => "automatic pause is not allowed for this cabinet",
        _ => "",
    };

    private static void UpdateTimer(CabinetState state, PauseCabinet cabinet, PauseWorld world, double delta)
    {
        if (!world.InRoom || !world.Enabled || world.PlayLocked || cabinet.StartMenuOpen || cabinet.ProcessId <= 0)
        {
            state.NotAudibleSeconds = 0;
            state.TimerRunning = false;
            return;
        }
        if (cabinet.Audible == false && cabinet.Distance is not null)
        {
            if (state.TimerRunning)
                state.NotAudibleSeconds += delta;
            state.TimerRunning = true;
            return;
        }
        state.NotAudibleSeconds = 0;
        state.TimerRunning = false;
    }

    private static PauseReason ContinueReason(PauseCabinet cabinet, PauseWorld world, CabinetState state)
    {
        if (world.Closing)
            return PauseReason.XRCadeClosing;
        if (!world.Enabled)
            return PauseReason.SettingOff;
        if (!world.InRoom)
            return PauseReason.StartScreen;
        if (cabinet.StartMenuOpen)
            return PauseReason.StartMenuOpen;
        if (cabinet.ProcessId != state.ProcessId)
            return cabinet.ProcessId == 0 ? PauseReason.GameEnded : PauseReason.ProgramChanged;
        if (!string.Equals(cabinet.Program ?? "", state.Program ?? "", StringComparison.OrdinalIgnoreCase))
            return PauseReason.ProgramChanged;
        if (!cabinet.CanPause)
            return PauseReason.NotAllowed;
        PauseReason blocked = PauseReasonFor(cabinet, world);
        if (blocked != PauseReason.None)
            return blocked;
        if (cabinet.Distance is not double distance || cabinet.Audible is null)
            return PauseReason.StateUnknown;
        if (distance < world.HearingDistance + HysteresisMeters || cabinet.Audible == true)
            return PauseReason.PlayerBack;
        return PauseReason.None;
    }

    private static PauseReason PauseReasonFor(PauseCabinet cabinet, PauseWorld world)
    {
        if (world.Closing)
            return PauseReason.XRCadeClosing;
        if (!world.Enabled)
            return PauseReason.SettingOff;
        if (!world.InRoom)
            return PauseReason.StartScreen;
        if (world.PlayLocked)
            return PauseReason.PlayLocked;
        if (cabinet.AnotherPlayerUsesWatchesOrSees)
            return PauseReason.OtherPlayer;
        if (cabinet.AnotherPlayerAtCabinet)
            return PauseReason.OtherPlayerNear;
        if (cabinet.Linked)
            return PauseReason.Linked;
        if (cabinet.Claimed)
            return PauseReason.Claimed;
        if (cabinet.SoundShared)
            return PauseReason.SoundShared;
        if (cabinet.SpectatorShows)
            return PauseReason.Spectator;
        if (!cabinet.CanPause)
            return PauseReason.NotAllowed;
        if (cabinet.ProcessId <= 0)
            return PauseReason.GameEnded;
        if (cabinet.ProcessAgeSeconds < 0)
            return PauseReason.StateUnknown;
        if (cabinet.ProcessAgeSeconds < StartGraceSeconds)
            return PauseReason.JustStarted;
        if (cabinet.Phase == GamePhase.Starting)
            return PauseReason.Starting;
        if (cabinet.Distance is null || cabinet.Audible is null)
            return PauseReason.StateUnknown;
        if (cabinet.StartMenuOpen)
            return PauseReason.StartMenuOpen;
        return PauseReason.None;
    }

    private static PauseStep Continue(CabinetState state, PauseReason reason)
    {
        state.Paused = false;
        state.NotAudibleSeconds = 0;
        state.TimerRunning = false;
        return new PauseStep(state.Cabinet, state.ProcessId, false, reason);
    }
}
