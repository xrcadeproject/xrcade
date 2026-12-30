using System;
using System.IO;
using System.Threading.Tasks;
using Godot;
using Xrcade.Loading;

namespace Xrcade.Avatars;

/// <summary>
/// Loads an avatar file in the background as a <see cref="LoadingQueue"/> job: the file is read on
/// a worker thread, the model is built on the main thread, added hidden and warmed over a few
/// frames, then handed over. The old model stays until <paramref name="ready"/> is called.
/// A newer job in the same group replaces this one and its result is freed.
/// </summary>
public sealed class AvatarLoadJob
{
    private readonly string _path;
    private readonly AvatarView _view;
    private readonly Node3D _parent;
    private readonly LoadingSign _sign;
    private readonly Action<AvatarModel> _ready;
    private readonly Action<string> _failed;
    private readonly Action _cancelled;
    private readonly LoadingJob _job = new();
    private Task<Node> _task;
    private Node _root;
    private AvatarModel _model;
    private NodeWarmup _warm;
    private int _phase;
    private bool _finished;

    private AvatarLoadJob(string group, string path, AvatarView view, Node3D parent, LoadingSign sign,
        Action<AvatarModel> ready, Action<string> failed, Action cancelled)
    {
        _path = path;
        _view = view;
        _parent = parent;
        _sign = sign;
        _ready = ready;
        _failed = failed;
        _cancelled = cancelled;
        _job.Group = group;
        _job.Label = Path.GetFileName(path);
        _job.OnActivated = OnActivated;
        _job.Tick = Tick;
        _job.OnDone = _ => OnDone();
        _job.Failed = OnFailed;
        _job.Cancelled = OnCancelled;
    }

    public static AvatarLoadJob Start(string group, string path, AvatarView view, Node3D parent, LoadingSign sign,
        Action<AvatarModel> ready, Action<string> failed = null, Action cancelled = null)
    {
        var load = new AvatarLoadJob(group, path, view, parent, sign, ready, failed, cancelled);
        LoadingQueue.Submit(load._job);
        return load;
    }

    private void OnActivated(LoadingJob job)
    {
        _sign?.Begin();
        if (AvatarLoader.FormatsReady)
        {
            _task = AvatarLoader.ReadSerialized(_path, _view);
            _phase = 0;
        }
        else
        {
            AvatarLoader.RequestFormats();
            _phase = -1;
        }
    }

    private bool Tick(LoadingJob job)
    {
        if (!GodotObject.IsInstanceValid(_parent) || !_parent.IsInsideTree())
        {
            job.FailMessage = "The scene is gone";
            return true;
        }
        if (_phase < 0)
        {
            if (!AvatarLoader.FormatsReady)
            {
                if (!AvatarLoader.ThreadedFormatsReady(out bool failed))
                    return false;
                if (failed)
                {
                    job.FailMessage = "The avatar formats could not be loaded";
                    return true;
                }
                if (!AvatarLoader.RegisterNextFormat())
                    return false;
            }
            _task = AvatarLoader.ReadSerialized(_path, _view);
            _phase = 0;
            return false;
        }
        switch (_phase)
        {
            case 0:
            {
                if (_task == null || !_task.IsCompleted)
                    return false;
                Node root;
                try
                {
                    root = _task.GetAwaiter().GetResult();
                }
                catch (Exception e)
                {
                    _task = null;
                    job.FailMessage = $"{Path.GetFileName(_path)} cannot be loaded: {(e.InnerException ?? e).Message}";
                    return true;
                }
                _task = null;
                if (root == null)
                {
                    job.FailMessage = $"{Path.GetFileName(_path)} has no usable body";
                    return true;
                }
                _root = root;
                _phase = 1;
                return false;
            }
            case 1:
            {
                _model = AvatarModel.From(_root, _view);
                _root = null;
                if (_model == null)
                {
                    job.FailMessage = $"{Path.GetFileName(_path)} has no usable body";
                    return true;
                }
                _model.Visible = false;
                _model.ProcessMode = Node.ProcessModeEnum.Disabled;
                _phase = 2;
                return false;
            }
            case 2:
            {
                _parent.AddChild(_model);
                _warm = new NodeWarmup(_model, 5);
                _phase = 3;
                return false;
            }
            case 3:
            {
                _model.Visible = true;
                bool done = _warm.Step(_parent.GetTree());
                if (done)
                {
                    _model.Visible = false;
                    _phase = 4;
                }
                return false;
            }
            default:
                return true;
        }
    }

    private void OnDone()
    {
        if (_finished)
            return;
        _finished = true;
        _sign?.End();
        AvatarModel model = _model;
        _model = null;
        if (model != null && GodotObject.IsInstanceValid(model))
        {
            model.ProcessMode = _parent.ProcessMode == Node.ProcessModeEnum.Disabled
                ? Node.ProcessModeEnum.Disabled : Node.ProcessModeEnum.Inherit;
            _ready?.Invoke(model);
        }
    }

    private void OnFailed(string message)
    {
        if (_finished)
            return;
        _finished = true;
        CleanPending();
        _sign?.HideNow();
        AvatarStore.Log(message, true);
        _failed?.Invoke(message);
    }

    private void OnCancelled()
    {
        if (_finished)
            return;
        _finished = true;
        if (_task != null)
        {
            var task = _task;
            _task = null;
            task.ContinueWith(done =>
            {
                if (!done.IsCompletedSuccessfully)
                {
                    _ = done.Exception;
                    return;
                }
                if (done.Result == null)
                    return;
                Node root = done.Result;
                Callable.From(() =>
                {
                    if (GodotObject.IsInstanceValid(root))
                        root.Free();
                }).CallDeferred();
            });
        }
        CleanPending();
        _sign?.HideNow();
        _cancelled?.Invoke();
    }

    private void CleanPending()
    {
        if (_root != null && GodotObject.IsInstanceValid(_root))
            _root.Free();
        _root = null;
        if (_model != null && GodotObject.IsInstanceValid(_model))
        {
            Node parent = _model.GetParent();
            if (parent != null)
                parent.RemoveChild(_model);
            _model.QueueFree();
        }
        _model = null;
    }
}
