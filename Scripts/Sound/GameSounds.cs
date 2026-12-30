using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using Godot;
using Xrcade.Api;
using Xrcade.Cabinets;
using Xrcade.Settings;

namespace Xrcade.Sound;

/// <summary>
/// Main-scene node that computes each running game's distance level and applies it through the selected output.
/// </summary>
[GlobalClass]
public partial class GameSounds : Node
{
    private const float FrontPlane = 0.55f;
    private const float SubtractDistance = 0.5f;
    private const float SilentThreshold = 0.001f;
    private const double SilentSeconds = 1.0;

    private sealed class CabinetState
    {
        public string Id;
        public float Distance = float.NaN;
        public float Level;
        public bool Audible;
        public double BelowSeconds;
        public int ProcessId;
        public bool OutputActive;
        public bool GuestListening;
    }

    private static readonly Dictionary<GameSoundMode, IGameSoundOutput> RegisteredOutputs = new();
    private static readonly object OutputGate = new();
    public static event Action OutputsChanged;

    public static GameSounds Instance { get; private set; }

    private readonly Dictionary<string, CabinetState> _states = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentQueue<string> _warnings = new();
    private CabinetLoader _loader;
    private XRCamera3D _head;
    private XROrigin3D _origin;
    private GameVolume _volume;
    private SimpleGameSoundOutput _simple;
    private RoomGameSoundOutput _room;
    private IGameSoundOutput _activeOutput;
    private GameSoundMode _requestedMode = GameSoundMode.Off;
    private string[] _roomFallbackLines = Array.Empty<string>();
    private long _roomNoticeVersion = -1;

    public bool RoomOutputAvailable => IsOutputRegistered(GameSoundMode.Room)
        && RoomUnavailableReason.Length == 0;
    public static string RoomUnavailableReason => RoomGameSoundOutput.AvailabilityReason();
    public IReadOnlyList<string> RoomFallbackLines => _roomFallbackLines;
    public GameSoundMode Mode => _requestedMode;
    public GameVolume SessionVolume => _volume;

    public static bool IsOutputRegistered(GameSoundMode mode)
    {
        if (mode == GameSoundMode.Simple)
            return true;
        lock (OutputGate)
            return RegisteredOutputs.ContainsKey(mode);
    }

    /// <summary>Registers the output of a mode (currently used for the later Room output).</summary>
    public static void RegisterOutput(GameSoundMode mode, IGameSoundOutput output)
    {
        if (mode == GameSoundMode.Simple)
            return;
        lock (OutputGate)
        {
            if (output == null)
                RegisteredOutputs.Remove(mode);
            else
                RegisteredOutputs[mode] = output;
        }
        OutputsChanged?.Invoke();
        SettingsPanel.RequestRebuild();
    }

    public static void UnregisterOutput(GameSoundMode mode)
    {
        if (mode != GameSoundMode.Simple)
            RegisterOutput(mode, null);
    }

    private static IGameSoundOutput OutputFor(GameSoundMode mode)
    {
        lock (OutputGate)
            return RegisteredOutputs.TryGetValue(mode, out var output) ? output : null;
    }

    public override void _EnterTree()
    {
        Instance = this;
        _requestedMode = SoundSettings.ModeValue;
    }

    public override void _Ready()
    {
        ProcessPriority = 40;
        _loader = NodeFinder.FindFirst<CabinetLoader>(GetTree().Root);
        _origin = NodeFinder.FindFirst<XROrigin3D>(GetTree().Root);
        _head = NodeFinder.FindFirst<XRCamera3D>(_origin);
        string journal = ProjectSettings.GlobalizePath("user://game_sound_journal.json");
        _volume = new GameVolume(journal, message => _warnings.Enqueue(message));
        _simple = new SimpleGameSoundOutput(_volume);
        _room = new RoomGameSoundOutput(_volume);
        RegisterOutput(GameSoundMode.Room, _room);
        _volume.SetMode(_requestedMode);
        Config.Changed += OnConfigChanged;
    }

    public override void _ExitTree()
    {
        Config.Changed -= OnConfigChanged;
        foreach (var state in _states.Values.ToArray())
        {
            if (state.OutputActive && _activeOutput != null)
                _activeOutput.Release(state.Id);
        }
        _states.Clear();
        if (_room != null)
        {
            UnregisterOutput(GameSoundMode.Room);
            _room.Dispose();
            _room = null;
        }
        if (_volume != null)
        {
            _volume.Dispose();
            _volume = null;
        }
        _simple = null;
        _activeOutput = null;
        if (Instance == this)
            Instance = null;
    }

    private void OnConfigChanged(string path)
    {
        if (path is "sound.mode" or "sound")
        {
            _requestedMode = SoundSettings.ModeValue;
            _volume?.SetMode(_requestedMode);
        }
    }

    /// <summary>The unhysteretic distance level of a cabinet, 0 when its game is not running.</summary>
    public float LevelOf(string cabinet)
    {
        return _states.TryGetValue(cabinet ?? "", out var state) ? state.Level : 0f;
    }

    /// <summary>Distance to the cabinet's front in metres, NaN when its game is not running or the cabinet left.</summary>
    public float DistanceOf(string cabinet)
    {
        return _states.TryGetValue(cabinet ?? "", out var state) ? state.Distance : float.NaN;
    }

    public bool IsAudible(string cabinet)
    {
        return _states.TryGetValue(cabinet ?? "", out var state) && state.Audible;
    }

    public float AppliedVolumeOf(int processId) => _volume?.AppliedVolumeOf(processId) ?? 1f;

    public bool RoomShareSource(string cabinet, out int processId)
    {
        processId = 0;
        if (_requestedMode != GameSoundMode.Room || _room == null
                || !ReferenceEquals(_activeOutput, _room) || _volume?.Mode != GameSoundMode.Room)
            return false;
        return _room.TryGetShareSource(cabinet, out processId);
    }

    public override void _Process(double delta)
    {
        while (_warnings.TryDequeue(out string warning))
            GD.PushWarning(warning);
        if (_volume == null)
            return;
        if (_head == null || !IsInstanceValid(_head))
        {
            if (_origin == null || !IsInstanceValid(_origin))
                _origin = NodeFinder.FindFirst<XROrigin3D>(GetTree().Root);
            _head = NodeFinder.FindFirst<XRCamera3D>(_origin);
        }

        GameSoundMode workerMode = _volume.Mode;
        IGameSoundOutput output = null;
        if (workerMode == _requestedMode)
        {
            output = _requestedMode switch
            {
                GameSoundMode.Simple => _simple,
                GameSoundMode.Room => OutputFor(GameSoundMode.Room),
                _ => null,
            };
        }
        if (!ReferenceEquals(output, _activeOutput))
        {
            if (_activeOutput != null)
            {
                foreach (var state in _states.Values)
                {
                    if (state.OutputActive)
                        _activeOutput.Release(state.Id);
                    state.OutputActive = false;
                }
            }
            _activeOutput = output;
        }

        Vector3 head = _head?.GlobalPosition ?? Vector3.Zero;
        Transform3D headPose = _head != null && IsInstanceValid(_head)
            ? _head.GlobalTransform.Orthonormalized()
            : new Transform3D(Basis.Identity, head);
        var own = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var all = new List<(string Id, Node3D Node)>();
        if (_loader != null && IsInstanceValid(_loader))
        {
            var ids = _loader.LoadedIds;
            var nodes = _loader.Cabinets;
            for (int i = 0; i < ids.Count && i < nodes.Count; i++)
            {
                Node3D node = nodes[i];
                if (node == null || !IsInstanceValid(node))
                    continue;
                all.Add((ids[i], node));
                Node capture = CabinetModel.FindCapture(node);
                int pid = capture != null ? capture.Get("pid").AsInt32() : 0;
                if (pid > 0)
                    own[ids[i]] = pid;
            }
        }

        // Cabinets that left the room, or whose game stopped, lose their attenuation immediately.
        foreach (var state in _states.Values.ToArray())
        {
            if (own.ContainsKey(state.Id))
                continue;
            if (state.Level != 0f || state.Audible)
            {
                state.Distance = float.NaN;
                state.Level = 0f;
                if (state.Audible)
                    EmitAudible(state, false);
                state.BelowSeconds = 0;
            }
            else if (float.IsFinite(state.Distance))
            {
                state.Distance = float.NaN;
            }
            if (state.OutputActive)
            {
                _activeOutput?.Release(state.Id);
                state.OutputActive = false;
            }
            if (state.GuestListening)
            {
                _volume.SetGuestListening(state.Id, false);
                state.GuestListening = false;
            }
            state.ProcessId = 0;
        }

        foreach (var (id, node) in all)
        {
            float width = CabinetRegistry.Find(id)?.Width ?? 1f;
            Transform3D pose = node.GlobalTransform.Orthonormalized();
            float distance = DistanceToCabinet(head, pose, width);
            float level = SoundReach.Level(distance, SoundSettings.ReachMeters);

            // Any game sound played here, also another player's game through GameSoundShare, follows the distance.
            bool anyoneListening = UpdateSharedGames(node, level);
            if (!own.TryGetValue(id, out int pid))
                continue;

            if (!_states.TryGetValue(id, out var state))
                _states[id] = state = new CabinetState { Id = id };
            state.Level = level;
            state.Distance = distance;
            state.ProcessId = pid;

            if (level < SilentThreshold)
            {
                state.BelowSeconds += delta;
                if (state.Audible && state.BelowSeconds >= SilentSeconds)
                    EmitAudible(state, false);
            }
            else
            {
                state.BelowSeconds = 0;
                if (!state.Audible)
                    EmitAudible(state, true);
            }

            if (anyoneListening != state.GuestListening)
            {
                _volume.SetGuestListening(id, anyoneListening);
                state.GuestListening = anyoneListening;
            }
            if (output != null)
            {
                float appliedLevel = level * SoundSettings.OutputScale;
                if (output is RoomGameSoundOutput room)
                    room.Update(id, pid, appliedLevel, head, pose, headPose, width);
                else
                    output.Update(id, pid, appliedLevel, head, pose);
                state.OutputActive = true;
            }
        }
        SyncRoomNotices();
    }

    private void SyncRoomNotices()
    {
        if (_room == null || _room.NoticeVersion == _roomNoticeVersion)
            return;
        _roomNoticeVersion = _room.NoticeVersion;
        IReadOnlyList<RoomFallback> notices = _room.Notices;
        if (notices.Count == 0)
        {
            if (_roomFallbackLines.Length == 0)
                return;
            _roomFallbackLines = Array.Empty<string>();
        }
        else
        {
            var lines = new string[notices.Count];
            for (int i = 0; i < notices.Count; i++)
            {
                string id = notices[i].Cabinet;
                string name = CabinetRegistry.Find(id)?.DisplayName ?? id;
                lines[i] = name + ": " + notices[i].Reason;
            }
            _roomFallbackLines = lines;
        }
        OutputsChanged?.Invoke();
        SettingsPanel.RequestRebuild();
    }

    private static bool UpdateSharedGames(Node3D node, float level)
    {
        bool anyoneListening = false;
        foreach (var shared in node.FindChildren("*", nameof(SharedGame), true, false).OfType<SharedGame>())
        {
            if (shared.Sound == null)
                continue;
            shared.Sound.SetDistanceLevel(level);
            if (shared.GuestCount > 0)
                anyoneListening = true;
        }
        return anyoneListening;
    }

    private void EmitAudible(CabinetState state, bool audible)
    {
        state.Audible = audible;
        EmitSignal(SignalName.AudibleChanged, state.Id, audible);
    }

    /// <summary>Distance from the head to the nearest point on the cabinet's front, minus 0.5 m, on the floor.</summary>
    public static float DistanceToCabinet(Vector3 head, Transform3D cabinetPose, float width)
    {
        Vector3 local = cabinetPose.AffineInverse() * head;
        float half = Mathf.Max(0.05f, width * 0.5f);
        Vector3 nearest = cabinetPose * new Vector3(Mathf.Clamp(local.X, -half, half), 0f, FrontPlane);
        float flat = new Vector2(head.X - nearest.X, head.Z - nearest.Z).Length();
        return Mathf.Max(0f, flat - SubtractDistance);
    }

    [Signal] public delegate void AudibleChangedEventHandler(string cabinet, bool audible);
}
