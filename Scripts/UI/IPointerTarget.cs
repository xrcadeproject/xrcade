using Godot;

namespace Xrcade.UI;

/// <summary>
/// Something a <see cref="UiPointer"/> laser can point at and click. Implemented by the Node3D that
/// owns a physics body on <see cref="UiPointer.PointableLayer"/> (the body may be any descendant).
/// All points are in world space.
/// </summary>
public interface IPointerTarget
{
    /// <summary>The laser is on the target, or was pressed on it and is still held.</summary>
    void PointerMove(UiPointer pointer, Vector3 point);
    void PointerPress(UiPointer pointer, Vector3 point);
    void PointerRelease(UiPointer pointer, Vector3 point);
    /// <summary>The laser left the target.</summary>
    void PointerExit(UiPointer pointer);
    /// <summary>The hand is touching or about to touch the target, so the laser should step back.</summary>
    bool IsHandNear(XRController3D controller);
    /// <summary>Whether the thumbstick should go to this target (scrolling) instead of moving the player.</summary>
    bool WantsStick(UiPointer pointer);
    /// <summary>Thumbstick deflection while <see cref="WantsStick"/> is true.</summary>
    void PointerStick(UiPointer pointer, Vector2 stick, float delta);
}
