using System;
using System.Linq;
using Godot;

namespace Xrcade.Loading;

/// <summary>
/// Shows a small loading ring in the lower right corner of the PC window when a loading sign in
/// the room is not near the camera that draws the window. The headset sees the signs in the room.
/// </summary>
public partial class LoadingOverlay : Node
{
    public const float NearDistance = 4.5f;
    public const float CornerSize = 44f;

    private CanvasLayer _layer;
    private LoadingSign2D _corner;
    private bool _showing;

    /// <summary>The corner ring is visible now.</summary>
    public bool Showing => _showing;
    public LoadingSign2D Corner => _corner;

    public override void _Ready()
    {
        ProcessPriority = -50;
        _layer = new CanvasLayer { Name = "LoadingCornerLayer", Layer = 96 };
        AddChild(_layer);
        _corner = new LoadingSign2D { Name = "LoadingCorner" };
        _corner.AnchorLeft = 1f;
        _corner.AnchorRight = 1f;
        _corner.AnchorTop = 1f;
        _corner.AnchorBottom = 1f;
        _corner.OffsetLeft = -24f - CornerSize;
        _corner.OffsetRight = -24f;
        _corner.OffsetTop = -24f - CornerSize;
        _corner.OffsetBottom = -24f;
        _corner.CustomMinimumSize = new Vector2(CornerSize, CornerSize);
        _layer.AddChild(_corner);
    }

    /// <summary>True when a loading ring is drawn where this camera can see it.</summary>
    public static bool IsNear(Camera3D camera, LoadingSign sign)
    {
        if (camera == null || sign == null || !IsInstanceValid(sign) || !sign.Showing)
            return false;
        Vector3 to = sign.GlobalPosition - camera.GlobalPosition;
        float distance = to.Length();
        if (distance > NearDistance)
            return false;
        if (distance < 0.01f)
            return true;
        return (-camera.GlobalBasis.Z).Dot(to / distance) > 0.1f;
    }

    /// <summary>Whether the corner sign has to stand in for the 3D signs of this camera.</summary>
    public static bool ShouldShowCorner(Camera3D camera)
    {
        bool any = false;
        foreach (LoadingSign sign in LoadingSign.All)
        {
            if (!IsInstanceValid(sign) || !sign.Showing)
                continue;
            any = true;
            if (IsNear(camera, sign))
                return false;
        }
        return any;
    }

    public override void _Process(double delta)
    {
        if (_corner == null || !IsInstanceValid(_corner))
            return;
        bool any = LoadingSign.All.Any(s => IsInstanceValid(s) && s.Showing);
        bool show = any && ShouldShowCorner(GetViewport().GetCamera3D());
        if (show == _showing)
            return;
        _showing = show;
        _corner.Follow(show);
    }
}
