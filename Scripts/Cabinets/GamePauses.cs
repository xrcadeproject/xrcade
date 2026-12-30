using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using Xrcade.Api;
using Xrcade.GameState;
using Xrcade.InStore;
using Xrcade.Play;
using Xrcade.Serial;
using Xrcade.Settings;
using Xrcade.Sound;
using Xrcade.UI;
using Xrcade.Worlds;

namespace Xrcade.Cabinets;

/// <summary>
/// Main-scene node that feeds the current room into <see cref="PausePlan"/> and applies pause/continue
/// decisions through <see cref="GamePause"/>.
/// </summary>
[GlobalClass]
public partial class GamePauses : Node
{
    private const double LookSeconds = 0.1;
    private const string PauseGlyph = "\U000F03E4"; // material-design-icons "pause"

    private readonly PausePlan _plan = new();
    private readonly Dictionary<string, PauseView> _views = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _warned = new();
    private GameSounds _sounds;
    private CabinetLoader _loader;
    private WorldLoader _world;
    private long _roomGeneration;
    private string _roomId = "";
    private double _sinceLook;

    public static GamePauses Instance { get; private set; }

    public override void _EnterTree() => Instance = this;

    public override void _Ready()
    {
        ProcessPriority = 60;
        _sounds = NodeFinder.FindFirst<GameSounds>(GetTree().Root);
        _loader = NodeFinder.FindFirst<CabinetLoader>(GetTree().Root);
        _world = NodeFinder.FindFirst<WorldLoader>(GetTree().Root);
        _roomId = _world?.Current?.Id ?? "";
    }

    public override void _ExitTree()
    {
        double now = NowSeconds();
        foreach (PauseStep step in _plan.Close(now))
        {
            if (step.ProcessId > 0)
                GamePause.Continue(step.ProcessId);
            Log(step.Cabinet, $"continued: {PausePlan.Describe(step.Reason)}");
            RemoveView(step.Cabinet);
        }
        foreach (PauseView view in _views.Values)
            view.Release();
        _views.Clear();
        GamePause.ContinueAll();
        if (Instance == this)
            Instance = null;
    }

    /// <summary>The menu is about to stop this game: continue it first, then let the stop run.</summary>
    public void ContinueBeforeStop(string cabinet, int processId)
    {
        PauseStep step = _plan.ForceContinue(cabinet, NowSeconds(), PauseReason.StoppingGame);
        if (step != null)
        {
            Log(cabinet, $"continued: {PausePlan.Describe(step.Reason)}");
            RemoveView(cabinet);
            processId = step.ProcessId;
        }
        if (processId <= 0)
            return;
        GamePause.Continue(processId);
        var wait = System.Diagnostics.Stopwatch.StartNew();
        while (GamePause.IsPaused(processId) && wait.ElapsedMilliseconds < 2000)
            System.Threading.Thread.Sleep(5);
    }

    public override void _Process(double delta)
    {
        _sinceLook += delta;
        if (_sinceLook < LookSeconds)
            return;
        _sinceLook = 0;
        if (_sounds == null || !IsInstanceValid(_sounds))
            _sounds = NodeFinder.FindFirst<GameSounds>(GetTree().Root);
        if (_loader == null || !IsInstanceValid(_loader))
            _loader = NodeFinder.FindFirst<CabinetLoader>(GetTree().Root);
        if (_world == null || !IsInstanceValid(_world))
            _world = NodeFinder.FindFirst<WorldLoader>(GetTree().Root);

        string room = _world?.Current?.Id ?? "";
        if (room != _roomId)
        {
            _roomId = room;
            _roomGeneration++;
        }
        double now = NowSeconds();
        bool inRoom = !StartScreenPresent();
        var world = new PauseWorld
        {
            Enabled = SoundSettings.PauseGamesOn,
            PauseAfterSeconds = SoundSettings.PauseAfterSeconds,
            HearingDistance = SoundSettings.ReachMeters,
            InRoom = inRoom,
            PlayLocked = PlayerSettings.Locked.Value,
            Closing = false,
            RoomGeneration = _roomGeneration,
        };
        if (!world.Enabled && !_plan.AnyPaused)
        {
            _plan.Update(now, world, Array.Empty<PauseCabinet>());
            return;
        }

        var cabinets = new List<PauseCabinet>();
        var nodes = new Dictionary<string, Node3D>(StringComparer.OrdinalIgnoreCase);
        if (_loader != null && IsInstanceValid(_loader))
        {
            var ids = _loader.LoadedIds;
            var loaded = _loader.Cabinets;
            for (int i = 0; i < ids.Count && i < loaded.Count; i++)
            {
                Node3D node = loaded[i];
                if (node == null || !IsInstanceValid(node))
                    continue;
                string id = ids[i];
                nodes[id] = node;
                cabinets.Add(Observe(id, node, world));
            }
        }

        foreach (PauseCabinet cabinet in cabinets)
        {
            if (!GamePause.IsPaused(cabinet.ProcessId) && _plan.ReportNotPaused(cabinet.Cabinet, now))
            {
                Log(cabinet.Cabinet, "the pause did not take effect");
                RemoveView(cabinet.Cabinet);
            }
        }

        foreach (PauseStep step in _plan.Update(now, world, cabinets))
        {
            nodes.TryGetValue(step.Cabinet, out Node3D node);
            if (step.Pause)
            {
                string problem = GamePause.Pause(step.ProcessId);
                if (problem.Length > 0)
                {
                    WarnOnce($"pause:{step.Cabinet}:{step.ProcessId}:{problem}", step.Cabinet, $"cannot pause: {problem}");
                    _plan.AcknowledgeFailedPause(step.Cabinet, now);
                    continue;
                }
                Log(step.Cabinet, $"paused: {PausePlan.Describe(step.Reason)}");
                ShowPaused(step.Cabinet, node, step.ProcessId);
            }
            else
            {
                if (step.ProcessId > 0)
                    GamePause.Continue(step.ProcessId);
                Log(step.Cabinet, $"continued: {PausePlan.Describe(step.Reason)}");
                RemoveView(step.Cabinet);
            }
        }
    }

    private PauseCabinet Observe(string id, Node3D cabinet, PauseWorld world)
    {
        Node capture = CabinetModel.FindCapture(cabinet);
        int pid = capture != null ? capture.Get("pid").AsInt32() : 0;
        long creation = pid > 0 ? SerialHookInjector.CreationTime(pid) : 0;
        double age = creation == 0 ? -1 : SerialHookInjector.AgeSeconds(creation);
        float distance = _sounds != null && IsInstanceValid(_sounds) ? _sounds.DistanceOf(id) : float.NaN;
        bool? audible = _sounds != null && IsInstanceValid(_sounds) ? _sounds.IsAudible(id) : null;
        GamePhase phase = GameStates.Instance?.GetPhase(id) ?? GamePhase.NotRunning;

        bool otherPlayer = false, soundShared = false;
        foreach (SharedGame shared in cabinet.FindChildren("*", nameof(SharedGame), true, false).OfType<SharedGame>())
        {
            if (shared.GuestCount > 0)
                otherPlayer = true;
            if (shared.Sound is { IsSharing: true })
                soundShared = true;
        }
        if (GameViews.Instance?.IsSeenByOthers(id) == true)
            otherPlayer = true;

        bool otherNear = false;
        float width = CabinetRegistry.Find(id)?.Width ?? 1f;
        Transform3D pose = cabinet.GlobalTransform.Orthonormalized();
        foreach (RemotePlayer player in GetTree().Root.FindChildren("*", nameof(RemotePlayer), true, false).OfType<RemotePlayer>())
        {
            if (!IsInstanceValid(player) || player.IsQueuedForDeletion())
                continue;
            if (!player.Visible)
            {
                otherNear = true;
                continue;
            }
            if (GameSounds.DistanceToCabinet(player.EyesPosition, pose, width) < world.HearingDistance)
                otherNear = true;
        }

        var inStore = InStoreConnect.Instance;
        return new PauseCabinet
        {
            Cabinet = id,
            ProcessId = pid,
            Program = GameProgram.Of(id),
            CanPause = CabinetRegistry.Find(id)?.CanPause ?? true,
            Distance = float.IsFinite(distance) ? distance : null,
            Audible = audible,
            ProcessAgeSeconds = age,
            Phase = phase,
            AnotherPlayerUsesWatchesOrSees = otherPlayer,
            AnotherPlayerAtCabinet = otherNear,
            Linked = inStore != null && inStore.LinkedCount(id) > 0,
            Claimed = inStore != null && inStore.IsClaimed(id),
            SoundShared = soundShared,
            SpectatorShows = SpectatorShows(cabinet),
            StartMenuOpen = StartMenuOpen(id),
        };
    }

    private bool StartMenuOpen(string id)
    {
        SettingsPanel3D menu = NodeFinder.FindFirst<SettingsPanel3D>(GetTree().Root);
        if (menu == null || !IsInstanceValid(menu) || (!menu.IsOpen && !menu.IsOnScreen))
            return false;
        SettingsPanel panel = menu.Panel;
        return panel != null
            && string.Equals(panel.CurrentSection, id, StringComparison.OrdinalIgnoreCase)
            && panel.CurrentTabTitle == "Play";
    }

    private static bool SpectatorShows(Node3D cabinet)
    {
        SpectatorCamera spectator = SpectatorCamera.Instance;
        if (spectator == null || !IsInstanceValid(spectator) || SpectatorCamera.Mode.Value == 0
            || spectator.Camera == null || !IsInstanceValid(spectator.Camera))
            return false;
        Vector3 front = cabinet.GlobalBasis.Z.Normalized();
        Vector3 center = cabinet.GlobalPosition + Vector3.Up * 1.2f + front * 0.4f;
        return spectator.Camera.IsPositionInFrustum(center)
            || spectator.Camera.IsPositionInFrustum(cabinet.GlobalPosition + Vector3.Up * 1.2f);
    }

    private bool StartScreenPresent()
    {
        foreach (Node child in GetTree().Root.GetChildren())
        {
            if (child is StartScreen screen && IsInstanceValid(screen) && !screen.IsQueuedForDeletion())
                return true;
        }
        return false;
    }

    private void ShowPaused(string id, Node3D cabinet, int processId)
    {
        RemoveView(id);
        if (cabinet == null || !IsInstanceValid(cabinet))
            return;
        _views[id] = new PauseView(cabinet, processId);
    }

    private void RemoveView(string id)
    {
        if (id != null && _views.Remove(id, out PauseView view))
            view.Release();
    }

    private void WarnOnce(string key, string cabinet, string message)
    {
        if (!_warned.Add(key))
            return;
        GD.PushWarning($"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [GamePause] {cabinet}: {message}");
    }

    private static void Log(string cabinet, string message) =>
        GD.Print($"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [GamePause] {cabinet}: {message}");

    private static double NowSeconds() => Time.GetTicksMsec() / 1000.0;

    /// <summary>Shared dim layer, idle hold and pause glyph for any cabinet with a captured picture.</summary>
    private sealed class PauseView
    {
        private static readonly StandardMaterial3D Dim = new()
        {
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
            AlbedoColor = new Color(0, 0, 0, 0.5f),
            CullMode = BaseMaterial3D.CullModeEnum.Disabled,
            RenderPriority = 1,
        };

        private readonly List<MeshInstance3D> _covers = new();
        private readonly List<(Node Node, double Value)> _idle = new();
        private readonly List<Label3D> _signs = new();

        public PauseView(Node3D cabinet, int processId)
        {
            Node capture = CabinetModel.FindCapture(cabinet);
            Texture2D picture = capture != null ? capture.Get("texture").As<Texture2D>() : null;
            Material applied = capture != null ? capture.Get("apply_to_material").As<Material>() : null;
            var screens = new List<MeshInstance3D>();
            foreach (Node node in Descendants(cabinet))
            {
                if (node is not MeshInstance3D mesh || mesh.Mesh == null || mesh.HasMeta("xrcade_pause_cover"))
                    continue;
                if (Shows(mesh, picture, applied))
                    screens.Add(mesh);
                if (HasProperty(node, "idle_timeout"))
                {
                    Variant old = node.Get("idle_timeout");
                    if (old.VariantType is Variant.Type.Float or Variant.Type.Int)
                    {
                        _idle.Add((node, old.AsDouble()));
                        node.Set("idle_timeout", 0.0);
                    }
                }
            }

            Transform3D pose = cabinet.GlobalTransform.Orthonormalized();
            var large = new List<(Vector3 Center, float Side, float Area)>();
            foreach (MeshInstance3D mesh in screens)
            {
                AddCover(mesh, cabinet);
                Aabb box = pose.AffineInverse() * mesh.GlobalTransform * mesh.GetAabb();
                large.Add((OpeningAt(cabinet, pose, box) ?? box.GetCenter(), Math.Min(box.Size.X, box.Size.Y), box.Size.X * box.Size.Y));
            }
            if (large.Count == 0)
                large.Add((new Vector3(0, 1.2f, 0.62f), 0.42f, 1f));

            // One sign on each main screen, none on the small ones above them.
            float largest = large.Max(screen => screen.Area);
            foreach (var (center, side, area) in large)
            {
                if (area >= largest * 0.5f)
                    AddSign(cabinet, pose * new Transform3D(Basis.Identity, center + new Vector3(0, 0, 0.04f)), side);
            }
        }

        /// <summary>Middle of the round opening in front of a screen: the mesh behind it is often taller than what is seen of it.</summary>
        private static Vector3? OpeningAt(Node3D cabinet, Transform3D pose, Aabb screen)
        {
            foreach (Marker3D marker in Descendants(cabinet).OfType<Marker3D>())
            {
                if (!marker.Name.ToString().StartsWith("Opening", StringComparison.Ordinal))
                    continue;
                Vector3 at = pose.AffineInverse() * marker.GlobalPosition;
                if (at.X > screen.Position.X && at.X < screen.End.X && at.Y > screen.Position.Y && at.Y < screen.End.Y)
                    return at;
            }
            return null;
        }

        private void AddSign(Node3D cabinet, Transform3D place, float screenSide)
        {
            float iconHeight = Mathf.Clamp(screenSide * 0.14f, 0.025f, 0.11f);
            var sign = new Label3D
            {
                Name = "PauseSign",
                Text = PauseGlyph,
                Font = VrTheme.IconFont,
                FontSize = 128,
                PixelSize = iconHeight / 96f,
                Modulate = new Color(0.95f, 0.95f, 0.93f, 1f),
                Shaded = false,
                DoubleSided = true,
                OutlineSize = 0,
                RenderPriority = 2,
            };
            cabinet.AddChild(sign, true);
            sign.GlobalTransform = place;
            _signs.Add(sign);
        }

        public void Release()
        {
            foreach (MeshInstance3D cover in _covers)
            {
                if (cover != null && IsInstanceValid(cover))
                    cover.QueueFree();
            }
            _covers.Clear();
            foreach ((Node node, double value) in _idle)
            {
                if (node != null && IsInstanceValid(node))
                    node.Set("idle_timeout", value);
            }
            _idle.Clear();
            foreach (Label3D sign in _signs)
            {
                if (IsInstanceValid(sign))
                    sign.QueueFree();
            }
            _signs.Clear();
        }

        private static bool Shows(MeshInstance3D mesh, Texture2D picture, Material applied)
        {
            int surfaces = mesh.Mesh.GetSurfaceCount();
            for (int i = 0; i < surfaces; i++)
            {
                Material material = mesh.GetActiveMaterial(i);
                if (material == null)
                    continue;
                if (applied != null && material == applied)
                    return true;
                if (material is BaseMaterial3D plain && picture != null
                    && (plain.EmissionTexture == picture || plain.AlbedoTexture == picture))
                    return true;
                if (material is ShaderMaterial shader && picture != null
                    && shader.GetShaderParameter("capture_texture").As<Texture2D>() == picture)
                    return true;
            }
            return false;
        }

        private void AddCover(MeshInstance3D mesh, Node3D cabinet)
        {
            if (mesh.GetParent() is not Node parent)
                return;
            var cover = new MeshInstance3D
            {
                Name = "PauseDim",
                Mesh = mesh.Mesh,
                MaterialOverride = Dim,
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
                Layers = mesh.Layers,
            };
            cover.SetMeta("xrcade_pause_cover", true);
            parent.AddChild(cover);
            float side = mesh.GlobalBasis.Z.Dot(cabinet.GlobalBasis.Z) >= 0 ? 1f : -1f;
            cover.GlobalTransform = mesh.GlobalTransform * new Transform3D(Basis.Identity, new Vector3(0, 0, side * 0.004f));
            _covers.Add(cover);
        }

        private static IEnumerable<Node> Descendants(Node root)
        {
            var stack = new Stack<Node>();
            stack.Push(root);
            while (stack.Count > 0)
            {
                Node node = stack.Pop();
                yield return node;
                foreach (Node child in node.GetChildren())
                    stack.Push(child);
            }
        }

        private static bool HasProperty(Node node, string name)
        {
            foreach (Godot.Collections.Dictionary property in node.GetPropertyList())
            {
                if (property["name"].AsString() == name)
                    return true;
            }
            return false;
        }
    }
}
