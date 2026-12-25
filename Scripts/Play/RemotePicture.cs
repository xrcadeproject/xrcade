using System;
using System.IO;
using Godot;
using Xrcade.Play;

/// <summary>
/// The picture of a game that runs on another PC. It has the members of the capture add-on's
/// ProcessCapture that the screens use, so they show either one.
/// </summary>
public partial class RemotePicture : Node
{
    [Signal] public delegate void frame_receivedEventHandler();
    [Signal] public delegate void frame_size_changedEventHandler(Vector2I size);

    private readonly RefCounted _receiver;
    private Vector2I _size;
    private double _sinceFrame;
    private string _toldProblem = "";

    public Texture2D texture { get; }
    /// <summary>Seconds since the last picture.</summary>
    public double Silent => _sinceFrame;
    public Godot.Collections.Dictionary Stats => _receiver.Call("get_stats").AsGodotDictionary();

    private readonly PictureReader _pieces = new();
    /// <summary>Takes the reports for the sender of a picture over the internet.</summary>
    public Action<Action<BinaryWriter>> Report;

    public RemotePicture() : this(true) { }

    /// <param name="local">From this network with PyroWave, else coded pictures through the room.</param>
    public RemotePicture(bool local)
    {
        _receiver = ClassDB.Instantiate(local ? "StreamReceiver" : "VideoReceiver").As<RefCounted>();
        texture = _receiver?.Call("get_texture").As<Texture2D>();
        ProcessPriority = -100;
    }

    /// <summary>Empty on success, else what is wrong.</summary>
    public string Open(string address, int port, long token) =>
        _receiver?.Call("open", address, port, token).AsString() ?? "the stream module is missing";

    public string OpenInternet() => _receiver?.Call("open").AsString() ?? "the stream module is missing";

    /// <summary>A packet of a picture over the internet.</summary>
    public void Take(BinaryReader packet)
    {
        _pieces.Take(packet, InternetPicture.Now);
        ShowPictures();
    }

    private void ShowPictures()
    {
        while (_pieces.Next(InternetPicture.Now) is { } picture)
            _receiver.Call("push", picture);
    }

    public Vector2I get_frame_size() => _size;

    public override void _Process(double delta)
    {
        _sinceFrame += delta;
        if (Report != null)
        {
            ShowPictures();
            if (_pieces.Update(InternetPicture.Now, delta, out var report))
                Report(report);
        }
        if (!_receiver.Call("update").AsBool())
            return;
        _sinceFrame = 0;
        var size = _receiver.Call("get_frame_size").AsVector2I();
        if (size != _size)
        {
            _size = size;
            EmitSignal(SignalName.frame_size_changed, size);
        }
        EmitSignal(SignalName.frame_received);
    }

    /// <summary>A problem that was not returned before, or "".</summary>
    public string NewProblem()
    {
        string problem = Stats["problem"].AsString();
        if (problem == _toldProblem)
            return "";
        return _toldProblem = problem;
    }

    public override void _ExitTree() => _receiver?.Call("close");
}
