using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using Godot.Collections;

namespace Xrcade.GameState;

/// <summary>
/// Autoload "GameStates": what every cabinet's game is doing, by cabinet id. Rooms and effects use
/// this and need no C#; see docs/game-state.md.
///
/// For one test run a phase can be forced with the user argument <c>--game-phase=ring:Playing</c>
/// (after <c>--</c>, several separated by commas), or any time with <see cref="ForcePhase"/>.
/// </summary>
public partial class GameStates : Node
{
    private const string ArgPrefix = "--game-phase=";

    /// <summary>A cabinet's phase changed. Phases are <see cref="GamePhase"/> values.</summary>
    [Signal] public delegate void phase_changedEventHandler(string cabinet_id, GamePhase old, GamePhase @new);

    /// <summary>A cabinet's detail changed, with or without a new phase.</summary>
    [Signal] public delegate void detail_changedEventHandler(string cabinet_id, Dictionary detail);

    /// <summary>A cabinet was placed in the room.</summary>
    [Signal] public delegate void source_addedEventHandler(string cabinet_id);

    /// <summary>A cabinet was removed from the room.</summary>
    [Signal] public delegate void source_removedEventHandler(string cabinet_id);

    /// <summary>The autoload, or null in the editor and in tools that run without it.</summary>
    public static GameStates Instance { get; private set; }

    private sealed class Entry
    {
        public GameStateSource Source;
        public GameStateSource.phase_changedEventHandler OnPhase;
        public GameStateSource.detail_changedEventHandler OnDetail;
    }

    private readonly System.Collections.Generic.Dictionary<string, Entry> _entries = new(StringComparer.OrdinalIgnoreCase);
    private readonly System.Collections.Generic.Dictionary<string, GamePhase> _forced = new(StringComparer.OrdinalIgnoreCase);

    public override void _EnterTree()
    {
        Instance = this;
        foreach (var arg in OS.GetCmdlineUserArgs())
        {
            if (!arg.StartsWith(ArgPrefix, StringComparison.Ordinal))
                continue;
            foreach (var part in arg[ArgPrefix.Length..].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                int colon = part.IndexOf(':');
                if (colon <= 0 || !TryParsePhase(part[(colon + 1)..], out var phase))
                    GD.PushWarning($"'{part}' is not <cabinet>:<phase>. Phases: {string.Join(", ", Enum.GetNames<GamePhase>())}");
                else
                    _forced[part[..colon].Trim()] = phase;
            }
        }
    }

    public override void _ExitTree()
    {
        if (Instance == this)
            Instance = null;
    }

    // ---- reading -------------------------------------------------------

    /// <summary>Ids of the cabinets in the room.</summary>
    public string[] GetCabinetIds() => _entries.Keys.OrderBy(id => id, StringComparer.Ordinal).ToArray();

    /// <summary>The cabinet's source, or null when it is not in the room.</summary>
    public GameStateSource GetSource(string cabinetId) =>
        _entries.TryGetValue(cabinetId ?? "", out var entry) ? entry.Source : null;

    /// <summary>The cabinet's phase; NotRunning when the cabinet is not in the room.</summary>
    public GamePhase GetPhase(string cabinetId) => GetSource(cabinetId)?.Phase ?? GamePhase.NotRunning;

    /// <summary>Seconds in the current phase; 0 when the cabinet is not in the room.</summary>
    public double GetPhaseSeconds(string cabinetId) => GetSource(cabinetId)?.PhaseSeconds ?? 0;

    /// <summary>The cabinet's detail; empty when the cabinet is not in the room.</summary>
    public Dictionary GetDetail(string cabinetId) => GetSource(cabinetId)?.Detail ?? new Dictionary();

    /// <summary>"Playing" for GamePhase.Playing.</summary>
    public string GetPhaseName(GamePhase phase) => phase.ToString();

    /// <summary>
    /// The cabinet nearest to a point on the floor plan, "" when the room has none.
    /// <paramref name="current"/> stays the answer until another one is clearly nearer, so standing
    /// between two cabinets does not switch back and forth.
    /// </summary>
    public string GetNearestCabinetId(Vector3 position, string current)
    {
        const float Clearly = 0.3f;
        string best = "";
        float bestDistance = float.MaxValue;
        foreach (var (id, entry) in _entries)
        {
            if (entry.Source.GetParent() is not Node3D cabinet)
                continue;
            Vector3 way = cabinet.GlobalPosition - position;
            float distance = new Vector2(way.X, way.Z).Length();
            if (string.Equals(id, current, StringComparison.OrdinalIgnoreCase))
                distance -= Clearly;
            if (distance < bestDistance)
                (best, bestDistance) = (id, distance);
        }
        return best;
    }

    // ---- testing -------------------------------------------------------

    /// <summary>
    /// Forces a phase by name, e.g. <c>GameStates.ForcePhase("ring", "Playing")</c>. Also applies to a
    /// cabinet placed later. False when the name is not a phase.
    /// </summary>
    public bool ForcePhase(string cabinetId, string phaseName)
    {
        if (string.IsNullOrWhiteSpace(cabinetId) || !TryParsePhase(phaseName, out var phase))
            return false;
        _forced[cabinetId] = phase;
        GetSource(cabinetId)?.ForcePhase(phase);
        return true;
    }

    /// <summary>Ends <see cref="ForcePhase"/> and the command line override for this cabinet.</summary>
    public void ClearForcedPhase(string cabinetId)
    {
        _forced.Remove(cabinetId ?? "");
        GetSource(cabinetId)?.ClearForcedPhase();
    }

    // ---- sources -------------------------------------------------------

    internal void Register(GameStateSource source)
    {
        string id = source.CabinetId;
        if (string.IsNullOrWhiteSpace(id))
        {
            GD.PushWarning($"{source.GetPath()} has no CabinetId, so rooms cannot see its game state");
            return;
        }
        if (_entries.TryGetValue(id, out var existing))
        {
            GD.PushWarning($"Two cabinets use the id '{id}'; the game state follows the newer one");
            Remove(id, existing);
        }
        var entry = new Entry
        {
            Source = source,
            OnPhase = (old, phase) => EmitSignal(SignalName.phase_changed, id, (int)old, (int)phase),
            OnDetail = detail => EmitSignal(SignalName.detail_changed, id, detail),
        };
        source.phase_changed += entry.OnPhase;
        source.detail_changed += entry.OnDetail;
        _entries[id] = entry;
        EmitSignal(SignalName.source_added, id);
        if (_forced.TryGetValue(id, out var forced))
            source.ForcePhase(forced);
    }

    internal void Unregister(GameStateSource source)
    {
        foreach (var (id, entry) in _entries)
        {
            if (entry.Source != source)
                continue;
            Remove(id, entry);
            return;
        }
    }

    private void Remove(string id, Entry entry)
    {
        entry.Source.phase_changed -= entry.OnPhase;
        entry.Source.detail_changed -= entry.OnDetail;
        _entries.Remove(id);
        EmitSignal(SignalName.source_removed, id);
    }

    // Enum.TryParse alone also accepts numbers outside the enum.
    private static bool TryParsePhase(string name, out GamePhase phase) =>
        Enum.TryParse(name?.Trim(), true, out phase) && Enum.IsDefined(phase);
}
