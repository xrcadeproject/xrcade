using System;
using System.Collections.Generic;
using System.Linq;
using Godot;

namespace Xrcade.Loading;

/// <summary>One load or change that runs on the main thread, a frame at a time.</summary>
public sealed class LoadingJob
{
    /// <summary>Jobs with the same group replace each other: the newest one wins.</summary>
    public string Group = "";
    public string Label = "";
    /// <summary>Filled by <see cref="OnActivated"/> when the job reaches the front of the queue.</summary>
    public string[] Paths = Array.Empty<string>();
    /// <summary>Runs on the main thread when the job becomes active. May set <see cref="FailMessage"/> or <see cref="Paths"/>.</summary>
    public Action<LoadingJob> OnActivated;
    /// <summary>Runs on the main thread once all <see cref="Paths"/> are loaded. True: the job is finished.</summary>
    public Func<LoadingJob, bool> Tick;
    public Action<LoadingJob> OnDone;
    public Action<string> Failed;
    public Action Cancelled;
    public string FailMessage;
    /// <summary>The path that could not be loaded, if that is why the job failed.</summary>
    public string FailedPath { get; internal set; }
    public bool IsCancelled { get; internal set; }
    public bool ResourcesReady { get; internal set; }
    internal bool Requested;
    internal bool Started;
    internal Resource[] Scenes;
    internal Godot.Collections.Array[] Progress;
    internal double StartedUs;
    public float Progress01 { get; internal set; }
    public double ElapsedMs => (Time.GetTicksUsec() - StartedUs) / 1000.0;
    public Resource Scene(int index) => Scenes != null && index >= 0 && index < Scenes.Length ? Scenes[index] : null;
}

/// <summary>
/// Runs loading jobs one at a time on the main thread. Scenes are requested with
/// <see cref="ResourceLoader.LoadThreadedRequest"/>, which loads a scene and its dependencies on
/// worker threads; the results are picked up on the main thread. A job is ticked once per frame
/// while it may split its work into pieces that fit <see cref="BudgetMilliseconds"/>.
/// </summary>
public partial class LoadingQueue : Node
{
    public const double BudgetMilliseconds = 4.0;
    private static LoadingQueue _instance;
    private readonly List<LoadingJob> _pending = new();
    private readonly List<string> _dropped = new();
    private LoadingJob _active;
    private double _frameStartUs;

    public static LoadingQueue Instance => _instance;
    public static LoadingJob Active => _instance?._active;
    public static string ActiveGroup => _instance?._active?.Group ?? "";
    public static bool IsBusy => _instance != null && (_instance._active != null || _instance._pending.Count > 0);

    /// <summary>Milliseconds since the start of this frame's queue step, for splitting work.</summary>
    public static double UsedMilliseconds =>
        _instance == null ? 0 : (Time.GetTicksUsec() - _instance._frameStartUs) / 1000.0;

    public static bool WithinBudget(double budgetMs = BudgetMilliseconds) => UsedMilliseconds < budgetMs;

    public static void Ensure()
    {
        if (_instance != null && IsInstanceValid(_instance) && _instance.IsInsideTree())
            return;
        if (Engine.GetMainLoop() is not SceneTree tree)
            return;
        Node parent = LoadingFx.Parent(tree);
        _instance = parent.GetNodeOrNull<LoadingQueue>("LoadingQueue");
        if (_instance == null)
        {
            _instance = new LoadingQueue { Name = "LoadingQueue", ProcessPriority = -1000 };
            parent.AddChild(_instance);
        }
    }

    public static LoadingJob Submit(LoadingJob job)
    {
        Ensure();
        if (_instance == null)
        {
            job.Failed?.Invoke("Loading is not available");
            return job;
        }
        _instance.SubmitJob(job);
        return job;
    }

    public static void CancelGroup(string group)
    {
        if (_instance == null)
            return;
        _instance.CancelGroupNow(group);
    }

    public static bool HasJob(string group) =>
        _instance != null && ((_instance._active != null && _instance._active.Group == group)
            || _instance._pending.Any(j => j.Group == group));

    /// <summary>XRCade closes: the engine must not take .NET down while its threads still load, or while .NET holds resources.</summary>
    public override void _ExitTree()
    {
        var unfinished = _active is { Requested: true, ResourcesReady: false } job ? _dropped.Concat(job.Paths) : _dropped;
        foreach (string path in unfinished.ToList())
        {
            if (ResourceLoader.LoadThreadedGetStatus(path) is ResourceLoader.ThreadLoadStatus.InProgress or ResourceLoader.ThreadLoadStatus.Loaded)
                KeptScenes.Keep(ResourceLoader.LoadThreadedGet(path));
        }
        _dropped.Clear();
        KeptScenes.Release();
    }

    private void SubmitJob(LoadingJob job)
    {
        // Newest wins: drop older waiting jobs of the same group without running them.
        for (int i = _pending.Count - 1; i >= 0; i--)
        {
            if (_pending[i].Group != job.Group)
                continue;
            var old = _pending[i];
            _pending.RemoveAt(i);
            old.IsCancelled = true;
            old.Cancelled?.Invoke();
        }
        _pending.Add(job);
        if (_active != null && _active.Group == job.Group)
        {
            var old = _active;
            _active = null;
            old.IsCancelled = true;
            Drop(old);
            old.Cancelled?.Invoke();
        }
        if (_active == null)
            ActivateNext();
    }

    private void CancelGroupNow(string group)
    {
        for (int i = _pending.Count - 1; i >= 0; i--)
        {
            if (_pending[i].Group != group)
                continue;
            var old = _pending[i];
            _pending.RemoveAt(i);
            old.IsCancelled = true;
            old.Cancelled?.Invoke();
        }
        if (_active != null && _active.Group == group)
        {
            var old = _active;
            _active = null;
            old.IsCancelled = true;
            Drop(old);
            old.Cancelled?.Invoke();
        }
    }

    /// <summary>The engine keeps what a request loaded until somebody fetches it.</summary>
    private void Drop(LoadingJob job)
    {
        if (job.Requested && !job.ResourcesReady)
            _dropped.AddRange(job.Paths);
        job.Scenes = null;
    }

    private void FetchDropped()
    {
        for (int i = _dropped.Count - 1; i >= 0; i--)
        {
            if (_active is { Requested: true, ResourcesReady: false } && _active.Paths.Contains(_dropped[i]))
                continue;
            var status = ResourceLoader.LoadThreadedGetStatus(_dropped[i]);
            if (status == ResourceLoader.ThreadLoadStatus.InProgress)
                continue;
            if (status == ResourceLoader.ThreadLoadStatus.Loaded)
                KeptScenes.Keep(ResourceLoader.LoadThreadedGet(_dropped[i]));
            _dropped.RemoveAt(i);
        }
    }

    private void ActivateNext()
    {
        while (_active == null && _pending.Count > 0)
        {
            var job = _pending[0];
            _pending.RemoveAt(0);
            if (job.IsCancelled)
                continue;
            _active = job;
            job.Started = true;
            job.StartedUs = Time.GetTicksUsec();
            try
            {
                job.OnActivated?.Invoke(job);
            }
            catch (Exception e)
            {
                Fail(job, e.Message);
                return;
            }
            if (job.IsCancelled)
                continue;
            if (!string.IsNullOrEmpty(job.FailMessage))
            {
                Fail(job, job.FailMessage);
                continue;
            }
            string[] paths = (job.Paths ?? Array.Empty<string>()).Where(p => !string.IsNullOrEmpty(p)).ToArray();
            job.Paths = paths;
            job.Progress = new Godot.Collections.Array[paths.Length];
            if (paths.Length == 0)
            {
                job.ResourcesReady = true;
                return;
            }
            for (int i = 0; i < paths.Length; i++)
            {
                Error error = ResourceLoader.LoadThreadedRequest(paths[i], "", false, ResourceLoader.CacheMode.Reuse);
                if (error != Error.Ok)
                {
                    job.FailedPath = paths[i];
                    Fail(job, $"Could not load {paths[i]} ({error})");
                    return;
                }
                job.Progress[i] = new Godot.Collections.Array { 0.0f };
            }
            job.Requested = true;
        }
    }

    private void Fail(LoadingJob job, string message)
    {
        if (_active == job)
            _active = null;
        job.IsCancelled = true;
        Drop(job);
        try { job.Failed?.Invoke(message); }
        catch (Exception e) { GD.PushWarning($"Loading failure handler: {e.Message}"); }
        if (_active == null && _pending.Count > 0)
            ActivateNext();
    }

    private void Finish(LoadingJob job)
    {
        if (_active == job)
            _active = null;
        if (!string.IsNullOrEmpty(job.FailMessage))
        {
            Fail(job, job.FailMessage);
            return;
        }
        try { job.OnDone?.Invoke(job); }
        catch (Exception e) { GD.PushWarning($"Loading done handler: {e.Message}"); }
        if (_active == null && _pending.Count > 0)
            ActivateNext();
    }

    public override void _Process(double delta)
    {
        _frameStartUs = Time.GetTicksUsec();
        FetchDropped();
        if (_active == null)
            ActivateNext();
        var job = _active;
        if (job == null || job.IsCancelled)
            return;
        if (!job.ResourcesReady)
        {
            if (!job.Requested)
            {
                ActivateNext();
                return;
            }
            float total = 0f;
            for (int i = 0; i < job.Paths.Length; i++)
            {
                var status = ResourceLoader.LoadThreadedGetStatus(job.Paths[i], job.Progress[i]);
                if (status == ResourceLoader.ThreadLoadStatus.InProgress)
                {
                    if (job.Progress[i].Count > 0)
                        total += job.Progress[i][0].AsSingle();
                    continue;
                }
                if (status != ResourceLoader.ThreadLoadStatus.Loaded)
                {
                    job.FailedPath = job.Paths[i];
                    Fail(job, $"Could not load {job.Paths[i]} ({status})");
                    return;
                }
                total += 1f;
            }
            job.Progress01 = total / Math.Max(1, job.Paths.Length);
            for (int i = 0; i < job.Paths.Length; i++)
            {
                if (ResourceLoader.LoadThreadedGetStatus(job.Paths[i]) != ResourceLoader.ThreadLoadStatus.Loaded)
                    return;
            }
            job.Scenes ??= new Resource[job.Paths.Length];
            for (int i = 0; i < job.Paths.Length; i++)
                job.Scenes[i] = KeptScenes.Keep(ResourceLoader.LoadThreadedGet(job.Paths[i]));
            job.ResourcesReady = true;
            job.Progress01 = 1f;
        }
        bool done;
        try
        {
            done = job.Tick == null || job.Tick(job);
        }
        catch (Exception e)
        {
            Fail(job, e.Message);
            return;
        }
        if (job.IsCancelled)
            return;
        if (done)
            Finish(job);
    }
}
