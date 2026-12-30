using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using Xrcade.Api;
using Xrcade.GameState;
using Xrcade.Loading;
using Xrcade.Packages;

namespace Xrcade.Cabinets;

/// <summary>
/// One change of the cabinets in the room, as a job of the <see cref="LoadingQueue"/>:
/// the scenes load on worker threads and are instanced one per frame while the old cabinets stay.
/// Then the old ones leave and close their ports, and the new ones are added, drawn tiny over a few
/// frames and shown at their places. A newer change replaces this job at any step.
/// </summary>
internal sealed class CabinetChangeJob
{
    private const int WarmFrames = 5;

    private sealed class Pending
    {
        public CabinetInfo Info;
        public CabinetSpot Spot;
        public Transform3D Place;
        public Node3D Node;
        public NodeWarmup Warm;
        public Node.ProcessModeEnum OriginalMode;
        public readonly List<GameStateSource> Sources = new();
    }

    private readonly CabinetLoader _loader;
    private readonly Func<IEnumerable<string>> _ids;
    private readonly HashSet<string> _skip = new(StringComparer.OrdinalIgnoreCase);
    private string _note = "";
    private readonly LoadingJob _job = new() { Group = "cabinets" };
    private List<CabinetLoader.Placement> _plan = new();
    private List<CabinetLoader.Placement> _needed = new();
    private List<(CabinetInfo Info, Node3D Node, Transform3D Place)> _gone = new();
    private List<(CabinetInfo Info, Node3D Node, Transform3D Place)> _before = new();
    private readonly List<Pending> _pending = new();
    private readonly List<LoadingSign> _jobSigns = new();
    private readonly List<LoadingSign> _disposalSigns = new();
    private enum Phase { Instance, Leave, Wait, Add, Warm }
    private Phase _phase;
    private int _index;
    private int _waitFrames;
    private string _failure = "";
    private CabinetInfo _failedInfo;
    private bool _finished;

    private CabinetChangeJob(CabinetLoader loader, Func<IEnumerable<string>> ids)
    {
        _loader = loader;
        _ids = () => ids().Where(id => !_skip.Contains(id));
    }

    public static void Start(CabinetLoader loader, Func<IEnumerable<string>> ids) => Run(new CabinetChangeJob(loader, ids));

    private static void Run(CabinetChangeJob change)
    {
        // Nothing to load or remove: move the cabinets in the frame of the call, as before.
        if (change.TrySyncMove())
            return;
        change._job.Label = "Cabinets";
        change._job.OnActivated = change.OnActivated;
        change._job.Tick = change.Step;
        change._job.OnDone = _ => change.FinishSuccess();
        change._job.Failed = change.FinishFailure;
        change._job.Cancelled = change.OnCancelled;
        LoadingQueue.Submit(change._job);
    }

    private bool TrySyncMove()
    {
        if (!_loader.IsInsideTree() || LoadingQueue.HasJob("cabinets"))
            return false;
        _before = _loader._loaded.ToList();
        _loader._anchors?.ApplyBeforeSpots();
        _loader._spots = CabinetSpot.In(_loader.GetTree());
        _plan = _loader.Plan(_ids());
        _needed = _plan.Where(p => !_loader._loaded.Any(l => l.Info == p.Info)).ToList();
        _gone = _loader._loaded.Where(c => !_plan.Any(p => p.Info == c.Info)).ToList();
        if (_needed.Count > 0 || _gone.Count > 0)
            return false;
        Commit();
        _finished = true;
        _loader.EndChange(_note);
        return true;
    }

    private void OnActivated(LoadingJob job)
    {
        if (!_loader.IsInsideTree())
            return;
        _before = _loader._loaded.ToList();
        _loader._anchors?.ApplyBeforeSpots();
        _loader._spots = CabinetSpot.In(_loader.GetTree());
        _plan = _loader.Plan(_ids());
        _needed = _plan.Where(p => !_loader._loaded.Any(l => l.Info == p.Info)).ToList();
        _gone = _loader._loaded.Where(c => !_plan.Any(p => p.Info == c.Info)).ToList();
        _phase = Phase.Instance;
        _index = 0;
        _waitFrames = 0;
        _failure = "";
        _failedInfo = null;

        var placedAt = new List<Vector3>();
        foreach (var placement in _needed)
        {
            Vector3 at = LoadingSign.AtCabinetPlace(placement.Place);
            LoadingSign sign = _loader.AcquireSign(at);
            sign.GlobalPosition = at;
            sign.SetWidth(LoadingSign.CabinetWidth);
            sign.Begin();
            if (!_jobSigns.Contains(sign))
                _jobSigns.Add(sign);
            placedAt.Add(at);
        }
        foreach (var old in _gone)
        {
            Vector3 at = old.Place.Origin + Vector3.Up * LoadingSign.CabinetHeight;
            if (placedAt.Any(p => p.DistanceSquaredTo(at) < 0.09f))
                continue;
            LoadingSign sign = _loader.AcquireSign(at);
            sign.GlobalPosition = at;
            sign.SetWidth(LoadingSign.CabinetWidth);
            sign.Begin();
            if (!_disposalSigns.Contains(sign))
                _disposalSigns.Add(sign);
            placedAt.Add(at);
        }

        var missing = _needed.FirstOrDefault(p => !ResourceLoader.Exists(p.Info.ScenePath));
        if (missing != null)
        {
            _failedInfo = missing.Info;
            job.FailMessage = $"Cabinet '{missing.Info.DisplayName}' could not be loaded from {missing.Info.ScenePath}";
            return;
        }
        job.Paths = _needed.Select(p => p.Info.ScenePath).ToArray();
    }

    private bool Step(LoadingJob job)
    {
        if (!_loader.IsInsideTree())
            return true;
        switch (_phase)
        {
            case Phase.Instance:
                if (_index < _needed.Count)
                    return !Instance(job);
                _phase = Phase.Leave;
                return false;
            case Phase.Leave:
                RemoveGone();
                _index = 0;
                _phase = Phase.Wait;
                return false;
            case Phase.Wait:
                if (--_waitFrames > 0)
                    return false;
                _phase = Phase.Add;
                return false;
            case Phase.Add:
                if (_index < _pending.Count)
                {
                    Add(_pending[_index++]);
                    return false;
                }
                _phase = Phase.Warm;
                return false;
            default:
                if (!Warm())
                    return false;
                Commit();
                return true;
        }
    }

    /// <summary>Makes the next cabinet, outside the tree. False: it cannot be made.</summary>
    private bool Instance(LoadingJob job)
    {
        var placement = _needed[_index];
        Node made = null;
        try { made = (job.Scene(_index) as PackedScene)?.Instantiate(); }
        catch (Exception e) { _failure = $"Cabinet '{placement.Info.DisplayName}' could not be loaded: {e.Message}"; }
        if (made is not Node3D instance)
        {
            made?.Free();
            _failedInfo = placement.Info;
            job.FailMessage = _failure.Length > 0 ? _failure
                : $"Cabinet '{placement.Info.DisplayName}' could not be loaded from {placement.Info.ScenePath}";
            return false;
        }
        _index++;
        CabinetContext.Mark(instance, placement.Info.Id);
        if (placement.Info.FromPackage)
            CabinetLoader.AddMissingParts(instance, placement.Info.Id);
        var pending = new Pending { Info = placement.Info, Spot = placement.Spot, Place = placement.Place, Node = instance };
        foreach (GameStateSource source in SourcesOf(instance))
        {
            source.DeferRegistration = true;
            pending.Sources.Add(source);
        }
        _pending.Add(pending);
        return true;
    }

    private void Add(Pending pending)
    {
        pending.OriginalMode = pending.Node.ProcessMode;
        pending.Node.ProcessMode = Node.ProcessModeEnum.Disabled;
        var world = pending.Place * new Transform3D(Basis.Identity, pending.Info.SpawnOffset);
        pending.Node.Transform = _loader.GlobalTransform.AffineInverse() * world;
        _loader.AddChild(pending.Node);
        pending.Warm = new NodeWarmup(pending.Node, WarmFrames);
    }

    private bool Warm()
    {
        bool all = true;
        foreach (Pending pending in _pending)
        {
            if (GodotObject.IsInstanceValid(pending.Node) && !pending.Warm.Step(_loader.GetTree()))
                all = false;
        }
        return all;
    }

    /// <summary>Two cabinets can use the same port of the same game: the old one closes it before the new one opens it.</summary>
    private void RemoveGone()
    {
        foreach (var old in _gone)
        {
            _loader._loaded.Remove(old);
            XRCadeApi.Instance?.CabinetLeft(old.Info.Id);
            GD.Print($"[{DateTime.Now:HH:mm:ss}] Cabinet '{old.Info.DisplayName}' removed");
            Vector3 at = old.Place.Origin + Vector3.Up * LoadingSign.CabinetHeight;
            LoadingSign sign = _disposalSigns.FirstOrDefault(s => GodotObject.IsInstanceValid(s) && s.GlobalPosition.DistanceSquaredTo(at) < 0.09f);
            if (sign != null)
                _disposalSigns.Remove(sign);
            if (GodotObject.IsInstanceValid(old.Node))
                _loader.DisposeLater(old.Node, sign);
        }
        _waitFrames = _gone.Count > 0 ? 2 : 0;
        _gone.Clear();
    }

    private void Commit()
    {
        var placed = new List<(CabinetInfo Info, Node3D Node, Transform3D Place)>();
        var added = new List<string>();
        var committed = new List<Pending>();
        foreach (var (info, spot, place) in _plan)
        {
            var transform = place * new Transform3D(Basis.Identity, info.SpawnOffset);
            var staying = _loader._loaded.Find(c => c.Info == info);
            if (staying.Node != null)
            {
                if (!staying.Node.GlobalTransform.IsEqualApprox(transform))
                    staying.Node.GlobalTransform = transform;
                placed.Add((info, staying.Node, place));
                continue;
            }
            Pending pending = _pending.Find(p => p.Info == info);
            if (pending == null || pending.Node == null || !GodotObject.IsInstanceValid(pending.Node))
                continue;
            pending.Node.ProcessMode = pending.OriginalMode;
            pending.Node.Transform = _loader.GlobalTransform.AffineInverse() * transform;
            placed.Add((info, pending.Node, place));
            committed.Add(pending);
            added.Add(info.Id);
            string where = spot == null ? $"at {place.Origin}" : $"in spot '{spot.GetId()}'";
            GD.Print($"[{DateTime.Now:HH:mm:ss}] Cabinet '{info.DisplayName}' placed {where}");
        }
        _loader._loaded.Clear();
        _loader._loaded.AddRange(placed);
        foreach (Pending pending in committed)
        {
            foreach (GameStateSource source in pending.Sources)
            {
                if (GodotObject.IsInstanceValid(source))
                    source.RegisterDeferred();
            }
        }
        foreach (string id in added)
            XRCadeApi.Instance?.CabinetEntered(id, _loader._loaded.Find(c => c.Info.Id == id).Node);
        foreach (var spot in _loader._spots)
        {
            var info = _plan.FirstOrDefault(p => p.Spot == spot)?.Info;
            var node = info == null ? null : _loader._loaded.Find(c => c.Info == info).Node;
            spot.SetCabinet(node == null ? "" : info.Id, node);
        }
        _loader._anchors?.AfterArrange(_loader._spots);
        if (_loader._arranged)
            _loader.CarryPlayer(_before, _loader._roomChanged);
        _loader._arranged = true;
        _loader._roomChanged = false;
        _loader.PlaceSidePanel();
        _loader.EmitSignal("CabinetsLoaded");
    }

    private void FinishSuccess()
    {
        if (_finished)
            return;
        _finished = true;
        foreach (LoadingSign sign in _jobSigns)
        {
            if (GodotObject.IsInstanceValid(sign))
                sign.End();
        }
        foreach (LoadingSign sign in _disposalSigns)
        {
            if (GodotObject.IsInstanceValid(sign))
                sign.End();
        }
        _disposalSigns.Clear();
        _jobSigns.Clear();
        _loader.EndChange(_note);
    }

    private void FinishFailure(string failure)
    {
        if (_finished)
            return;
        _finished = true;
        CleanPending();
        foreach (LoadingSign sign in _jobSigns)
        {
            if (GodotObject.IsInstanceValid(sign))
                sign.HideNow();
        }
        foreach (LoadingSign sign in _disposalSigns)
        {
            if (GodotObject.IsInstanceValid(sign))
                sign.HideNow();
        }
        _disposalSigns.Clear();
        _jobSigns.Clear();
        _failedInfo ??= _needed.FirstOrDefault(p => p.Info.ScenePath == _job.FailedPath)?.Info;
        if (_failedInfo is { FromPackage: true } info)
            PackageStore.ReportFailure(info.Id, "The scene cannot be loaded");
        GD.PushWarning($"[{DateTime.Now:HH:mm:ss}] {failure}");
        // A player who enters a room gets the cabinets that do load; a changed choice is left as it was.
        if (_failedInfo != null && (_loader._roomChanged || _loader._loaded.Count == 0) && _loader.IsInsideTree())
        {
            var rest = new CabinetChangeJob(_loader, _ids) { _note = failure };
            rest._skip.Add(_failedInfo.Id);
            Run(rest);
            return;
        }
        _loader.EndChange(failure);
    }

    private void OnCancelled()
    {
        if (_finished)
            return;
        _finished = true;
        CleanPending();
        foreach (LoadingSign sign in _jobSigns)
        {
            if (GodotObject.IsInstanceValid(sign))
                sign.HideNow();
        }
        foreach (LoadingSign sign in _disposalSigns)
        {
            if (GodotObject.IsInstanceValid(sign))
                sign.HideNow();
        }
        _disposalSigns.Clear();
        _jobSigns.Clear();
        _loader._busy = LoadingQueue.HasJob("cabinets");
    }

    private void CleanPending()
    {
        foreach (Pending pending in _pending)
        {
            if (GodotObject.IsInstanceValid(pending.Node))
                _loader.DisposeLater(pending.Node);
        }
        _pending.Clear();
    }

    private static IEnumerable<GameStateSource> SourcesOf(Node node)
    {
        foreach (Node child in node.GetChildren())
        {
            if (child is GameStateSource source)
                yield return source;
            foreach (GameStateSource nested in SourcesOf(child))
                yield return nested;
        }
    }
}
