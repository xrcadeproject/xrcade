using System;
using Xrcade.Spectator;

int failed = 0;

void Check(bool ok, string what)
{
    if (ok)
        return;
    failed++;
    Console.WriteLine($"FAIL  {what}");
}

void Near(float got, float expected, string what, float tolerance = 1e-5f)
{
    Check(MathF.Abs(got - expected) <= tolerance, $"{what}: {got}, expected {expected}");
}

bool Same(CameraPose a, CameraPose b, float tolerance = 1e-5f) =>
    MathF.Abs(a.X - b.X) <= tolerance && MathF.Abs(a.Y - b.Y) <= tolerance && MathF.Abs(a.Z - b.Z) <= tolerance
    && MathF.Abs(a.Qx - b.Qx) <= tolerance && MathF.Abs(a.Qy - b.Qy) <= tolerance
    && MathF.Abs(a.Qz - b.Qz) <= tolerance && MathF.Abs(a.Qw - b.Qw) <= tolerance;

(float, float, float) Rotate(CameraPose pose, float x, float y, float z)
{
    float qx = pose.Qx, qy = pose.Qy, qz = pose.Qz, qw = pose.Qw;
    // v' = q * v * q^-1
    float tx = 2 * (qy * z - qz * y), ty = 2 * (qz * x - qx * z), tz = 2 * (qx * y - qy * x);
    return (x + qw * tx + qy * tz - qz * ty, y + qw * ty + qz * tx - qx * tz, z + qw * tz + qx * ty - qy * tx);
}

// ---- defaults ----
CameraList def = CameraList.Default();
Check(def.Count == 1 && def.Selected == 0, "default: one camera, selected");
Check(Same(def[0], CameraPose.Default), "default: the old third-person pose");
Near(def[0].X, 0.9f, "default x");
Near(def[0].Y, 1.75f, "default y");
Near(def[0].Z, 0.9f, "default z");
Near(CameraPose.Default.QuaternionLength, 1f, "default rotation is a unit quaternion");
Near(CameraPose.Default.Qx, -0.103796f, "default quaternion x", 1e-4f);
Near(CameraPose.Default.Qy, 0.177429f, "default quaternion y", 1e-4f);
Near(CameraPose.Default.Qz, 0.018822f, "default quaternion z", 1e-4f);
Near(CameraPose.Default.Qw, 0.978464f, "default quaternion w", 1e-4f);
var look = Rotate(CameraPose.Default, 0, 0, -1);
float dx = 0f - 0.9f, dy = 1.2f - 1.75f, dz = -1.5f - 0.9f;
float dl = MathF.Sqrt(dx * dx + dy * dy + dz * dz);
Near(look.Item1, dx / dl, "default looks at the cabinet x");
Near(look.Item2, dy / dl, "default looks at the cabinet y");
Near(look.Item3, dz / dl, "default looks at the cabinet z");
Check(CameraList.LabelOf(0) == "Camera 1" && CameraList.LabelOf(3) == "Camera 4", "camera names");

// ---- migration ----
var legacy = new CameraPose(1.1f, 1.6f, 0.4f, 0.1f, 0.2f, 0.3f, 0.92736185f).Normalized();
CameraList migrated = CameraList.FromSaved(null, 2, legacy, true, out bool broken);
Check(!broken && migrated.Count == 1 && migrated.Selected == 0, "migration: one camera");
Check(Same(migrated[0], legacy), "migration: keeps the old pose and roll");
CameraList noLegacy = CameraList.FromSaved(null, 0, legacy, false, out broken);
Check(!broken && Same(noLegacy[0], CameraPose.Default), "nothing saved: the default pose");
CameraList badLegacy = CameraList.FromSaved(null, 0, new CameraPose(float.NaN, 0, 0, 0, 0, 0, 1), true, out broken);
Check(!broken && Same(badLegacy[0], CameraPose.Default), "broken legacy pose: the default pose");

// ---- broken text ----
var brokenTexts = new[]
{
    "", "   ", "garbage", "1,2,3", "1,2,3,0,0,0,1,9",
    "NaN,0,0,0,0,0,1", "0,Infinity,0,0,0,0,1", "0,0,-Infinity,0,0,0,1",
    "0,0,0,0,0,0,0", "0,0,0,0,0,0,1;garbage", "0,0,0,0,0,0,1;",
};
foreach (string badText in brokenTexts)
{
    CameraList fallback = CameraList.FromSaved(badText, 3, legacy, true, out broken);
    Check(broken, $"broken text is reported: '{badText}'");
    Check(fallback.Count == 1 && fallback.Selected == 0, $"broken text uses one camera: '{badText}'");
    Check(Same(fallback[0], CameraPose.Default), $"broken text uses the default camera: '{badText}'");
}

// ---- limits and selection ----
CameraList cams = CameraList.Default();
var p2 = new CameraPose(1, 2, 3, 0, 0, 0, 1);
var p3 = new CameraPose(4, 5, 6, 0, 0, 0, 1);
var p4 = new CameraPose(7, 8, 9, 0, 0, 0, 1);
var p5 = new CameraPose(10, 11, 12, 0, 0, 0, 1);
Check(cams.Add(p2) && cams.Count == 2 && cams.Selected == 1, "add: second camera selected");
Check(cams.Add(p3) && cams.Add(p4) && cams.Count == 4 && cams.Selected == 3, "add: up to four");
Check(!cams.Add(p5) && cams.Count == 4, "add: stopped at four");
Check(cams.RemoveSelected() && cams.Count == 3 && cams.Selected == 2, "remove: selection stays at the same place");
Check(cams.RemoveSelected() && cams.RemoveSelected() && cams.Count == 1 && cams.Selected == 0, "remove: down to one");
Check(!cams.RemoveSelected() && cams.Count == 1, "remove: stopped at one");

CameraList removed = new(new[] { new CameraPose(1, 0, 0, 0, 0, 0, 1), new CameraPose(2, 0, 0, 0, 0, 0, 1), new CameraPose(3, 0, 0, 0, 0, 0, 1), new CameraPose(4, 0, 0, 0, 0, 0, 1) }, 0);
removed.Select(1);
removed.RemoveSelected();
Check(removed.Count == 3 && removed.Selected == 1 && Same(removed[1], new CameraPose(3, 0, 0, 0, 0, 0, 1)), "remove middle keeps the next one selected");
removed.Select(2);
removed.RemoveSelected();
Check(removed.Count == 2 && removed.Selected == 1, "remove last selects the new last");

// ---- round trip ----
var rolled = new CameraPose(1.25f, -0.5f, 3.75f, 0.18257419f, 0.36514837f, 0.54772256f, 0.73029674f).Normalized();
CameraList saved = new(new[] { CameraPose.Default, rolled }, 1);
string savedText = saved.Write();
CameraList back = CameraList.FromSaved(savedText, 1, legacy, true, out broken);
Check(!broken, "round trip: saved text parses");
Check(back.Count == 2 && back.Selected == 1, "round trip: count and selection");
Check(Same(back[0], CameraPose.Default) && Same(back[1], rolled), "round trip: poses and roll");

Console.WriteLine(failed == 0 ? "spectator cameras: all checks passed" : $"spectator cameras: {failed} checks FAILED");
return failed;
