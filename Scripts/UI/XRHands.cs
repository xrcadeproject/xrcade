using Godot;

namespace Xrcade.UI;

/// <summary>Helpers to get from a hand's collision area to its controller.</summary>
public static class XRHands
{
    /// <summary>The controller a hand area (LArea3D / RArea3D) belongs to, or null for anything else.</summary>
    public static XRController3D ControllerOf(Node node)
    {
        while (node != null && node is not XRController3D)
            node = node.GetParent();
        return node as XRController3D;
    }

    public static bool IsLeft(XRController3D controller) => controller.Tracker == "left_hand";

    /// <summary>A squeeze above this takes hold of something, one below <see cref="DropLevel"/> lets it go.</summary>
    public const float GrabLevel = 0.6f, DropLevel = 0.4f;

    /// <summary>How far grip or trigger is pulled, 0 to 1.</summary>
    public static float Squeeze(XRController3D controller) =>
        Mathf.Max(controller.IsButtonPressed("grip_click") ? 1f : controller.GetFloat("grip"), controller.GetFloat("trigger"));

    /// <summary>Short vibration on one controller; respects the vibration settings.</summary>
    public static void Pulse(XRController3D controller, XRHaptic.HapticType type)
    {
        if (controller == null || XRHaptic.instance == null || !GodotObject.IsInstanceValid(XRHaptic.instance))
            return;
        XRHaptic.instance.SendHapticPulse(IsLeft(controller) ? XRHaptic.Hand.Left : XRHaptic.Hand.Right, type);
    }
}
