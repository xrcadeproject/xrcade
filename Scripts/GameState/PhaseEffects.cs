using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using Xrcade.Api;
using Xrcade.Settings;

namespace Xrcade.GameState;

/// <summary>
/// Changes lights, neon and animations with the phase of a game. Add it to a room or cabinet scene and
/// fill it in in the inspector; no script is needed. Phases without a <see cref="PhaseLook"/> show the
/// scene as it was built.
/// </summary>
[GlobalClass]
public partial class PhaseEffects : Node
{
    public enum FollowMode
    {
        /// <summary>The cabinet nearest to the player.</summary>
        NearestCabinet,
        /// <summary>Always the cabinet with <see cref="CabinetId"/>.</summary>
        OneCabinet,
        /// <summary>The cabinet that stands in <see cref="Spot"/>, whichever the player put there.</summary>
        OneSpot,
    }

    /// <summary>No fade is shorter, so quick phase changes never flash.</summary>
    public const float ShortestFade = 0.3f;

    /// <summary>"Room reacts to the game" on the World settings tab.</summary>
    public static readonly BoolSetting RoomReacts = new()
    {
        Path = "world.reacts_to_game", Label = "Room reacts to the game", Default = true,
        Hint = "Dims the room while you play and brightens the neon.",
    };

    [Export] public FollowMode Follow { get; set; } = FollowMode.NearestCabinet;
    /// <summary>Only for <see cref="FollowMode.OneCabinet"/>, e.g. "ring".</summary>
    [Export] public string CabinetId { get; set; } = "";
    /// <summary>Only for <see cref="FollowMode.OneSpot"/>.</summary>
    [Export] public CabinetSpot Spot { get; set; }
    /// <summary>Off for effects that belong to a cabinet and not to the room.</summary>
    [Export] public bool ObeyRoomSetting { get; set; } = true;

    [ExportGroup("What changes")]
    [Export] public Light3D[] Lights { get; set; } = Array.Empty<Light3D>();
    /// <summary>Materials of lamps: they dim with the lights.</summary>
    [Export] public BaseMaterial3D[] LampMaterials { get; set; } = Array.Empty<BaseMaterial3D>();
    /// <summary>Glowing materials. Their emission changes, or the colour when they have no emission. A colour that is already near white only loses its hue when made brighter: change the glow around a tube, not the tube.</summary>
    [Export] public BaseMaterial3D[] NeonMaterials { get; set; } = Array.Empty<BaseMaterial3D>();
    [Export] public WorldEnvironment Environment { get; set; }
    [Export] public AnimationPlayer Animations { get; set; }

    [ExportGroup("How")]
    /// <summary>At most one per phase.</summary>
    [Export] public PhaseLook[] Looks { get; set; } = Array.Empty<PhaseLook>();
    /// <summary>Seconds to fade back to the scene's own look.</summary>
    [Export(PropertyHint.Range, "0.3,10,0.1,suffix:s")] public float NormalFadeSeconds { get; set; } = 1.5f;

    /// <summary>The cabinet being followed; empty when there is none.</summary>
    public string FollowedCabinet { get; private set; } = "";

    private const double SearchSeconds = 0.25;

    private readonly record struct State(float Light, Color Tint, float TintAmount, float Ambient, float Neon)
    {
        public static readonly State Normal = new(1, Colors.White, 0, 1, 1);

        public static State Of(PhaseLook look) =>
            look == null ? Normal : new(look.LightEnergy, look.LightColor, look.LightColorAmount, look.Ambient, look.Neon);

        public State To(State end, float t) => new(
            Mathf.Lerp(Light, end.Light, t),
            // An unused tint must not colour the fade.
            TintAmount == 0 ? end.Tint : end.TintAmount == 0 ? Tint : Tint.Lerp(end.Tint, t),
            Mathf.Lerp(TintAmount, end.TintAmount, t), Mathf.Lerp(Ambient, end.Ambient, t), Mathf.Lerp(Neon, end.Neon, t));
    }

    private readonly List<Channel> _channels = new();
    private State _from = State.Normal, _to = State.Normal, _now = State.Normal;
    private float _fade = 1f, _fadeSeconds = 1f;
    private PhaseLook _look;
    private GamePhase _phase = GamePhase.NotRunning;
    private double _untilSearch;
    private XRCamera3D _head;

    public override void _Ready()
    {
        foreach (var light in Lights.Where(l => l != null))
        {
            _channels.Add(new Number(() => light.LightEnergy, v => light.LightEnergy = v, s => s.Light));
            _channels.Add(new Hue(() => light.LightColor, c => light.LightColor = c, (c, s) => c.Lerp(s.Tint, s.TintAmount)));
        }
        foreach (var lamp in LampMaterials.Where(m => m != null))
            _channels.Add(Glow(lamp, s => s.Light));
        foreach (var neon in NeonMaterials.Where(m => m != null))
            _channels.Add(Glow(neon, s => s.Neon));
        if (Environment != null)
        {
            // Looked up every time: the world loader swaps in its own copy of the environment.
            _channels.Add(new Number(() => Environment.Environment?.AmbientLightEnergy ?? 0,
                v => { if (Environment.Environment is { } e) e.AmbientLightEnergy = v; }, s => s.Ambient));
        }
        foreach (var twice in Looks.Where(l => l != null).GroupBy(l => l.Phase).Where(g => g.Count() > 1))
            GD.PushWarning($"{GetPath()}: more than one look for {twice.Key}, the first is used");
    }

    // The materials are shared with the next instance of the scene: hand them back unchanged.
    public override void _ExitTree()
    {
        foreach (var channel in _channels)
            channel.Restore();
        _from = _to = _now = State.Normal;
        _look = null;
        _fade = 1f;
        _phase = GamePhase.NotRunning;
    }

    public override void _Process(double delta)
    {
        _untilSearch -= delta;
        if (_untilSearch <= 0)
        {
            _untilSearch = SearchSeconds;
            FollowedCabinet = Follow switch
            {
                FollowMode.OneCabinet => CabinetId,
                FollowMode.OneSpot => IsInstanceValid(Spot) ? Spot.CabinetId : "",
                _ => FindNearest(),
            };
        }
        UpdateLook();
        if (_fade < 1f)
        {
            _fade = Mathf.Min(1f, _fade + (float)delta / _fadeSeconds);
            _now = _from.To(_to, Mathf.SmoothStep(0f, 1f, _fade));
        }
        foreach (var channel in _channels)
            channel.Apply(_now);
    }

    private string FindNearest()
    {
        var states = GameStates.Instance;
        if (states == null)
            return "";
        if (_head == null || !IsInstanceValid(_head) || !_head.IsInsideTree())
            _head = NodeFinder.FindFirst<XRCamera3D>(GetTree().CurrentScene ?? GetTree().Root);
        var player = (Node3D)_head ?? GetViewport().GetCamera3D();
        return player == null ? "" : states.GetNearestCabinetId(player.GlobalPosition, FollowedCabinet);
    }

    private void UpdateLook()
    {
        bool on = !ObeyRoomSetting || RoomReacts.Value;
        var source = on ? GameStates.Instance?.GetSource(FollowedCabinet) : null;
        var phase = source?.Phase ?? GamePhase.NotRunning;
        double seconds = source?.PhaseSeconds ?? 0;
        var look = Array.Find(Looks, l => l != null && l.Phase == phase);
        bool began = phase != _phase;
        _phase = phase;
        if (look is { HoldSeconds: > 0 } && seconds >= look.HoldSeconds)
            look = null;
        if (look == _look)
            return;
        _look = look;
        _from = _now;
        _to = State.Of(look);
        _fade = 0f;
        _fadeSeconds = Mathf.Max(ShortestFade, look?.FadeSeconds ?? NormalFadeSeconds);
        // Not for a phase that has been going on, e.g. when the player walks to another cabinet.
        if (began && seconds < 1 && look is { Animation.Length: > 0 } && Animations != null)
        {
            if (Animations.HasAnimation(look.Animation))
                Animations.Play(look.Animation);
            else
                GD.PushWarning($"{GetPath()}: no animation '{look.Animation}'");
        }
    }

    private static Channel Glow(BaseMaterial3D material, Func<State, float> factor) => material.EmissionEnabled
        ? new Number(() => material.EmissionEnergyMultiplier, v => material.EmissionEnergyMultiplier = v, factor)
        : new Hue(() => material.AlbedoColor, c => material.AlbedoColor = c, (c, s) =>
        {
            float f = factor(s);
            return new Color(c.R * f, c.G * f, c.B * f, c.A);
        });

    // ---- one changed property ------------------------------------------

    private abstract class Channel
    {
        public abstract void Apply(State state);
        public abstract void Restore();
    }

    /// <summary>
    /// Remembers the scene's value. When something else writes the property meanwhile (the room
    /// brightness, a cabinet's light setting), that becomes the new value to start from.
    /// </summary>
    private abstract class Channel<T> : Channel where T : struct, IEquatable<T>
    {
        private readonly Func<T> _get;
        private readonly Action<T> _set;
        private T _scene;
        private T? _written;

        protected Channel(Func<T> get, Action<T> set) => (_get, _set) = (get, set);

        protected abstract T Change(T scene, State state);

        public override void Apply(State state)
        {
            T current = _get();
            if (_written is not { } written || !current.Equals(written))
                _scene = current;
            T value = Change(_scene, state);
            if (!current.Equals(value))
                _set(value);
            // Read back: the engine may store it rounded.
            _written = _get();
        }

        public override void Restore()
        {
            if (_written is { } written && _get().Equals(written))
                _set(_scene);
            _written = null;
        }
    }

    private sealed class Number : Channel<float>
    {
        private readonly Func<State, float> _factor;
        public Number(Func<float> get, Action<float> set, Func<State, float> factor) : base(get, set) => _factor = factor;
        protected override float Change(float scene, State state) => scene * _factor(state);
    }

    private sealed class Hue : Channel<Color>
    {
        private readonly Func<Color, State, Color> _change;
        public Hue(Func<Color> get, Action<Color> set, Func<Color, State, Color> change) : base(get, set) => _change = change;
        protected override Color Change(Color scene, State state) => _change(scene, state);
    }
}
