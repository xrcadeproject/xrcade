using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using Xrcade.Avatars;
using Xrcade.Play;
using Xrcade.Settings;

/// <summary>
/// Tests avatars in the engine. Without a role: import, body and changing. With --role=host and --role=guest, started
/// at the same time with a different APPDATA each: two players see each other's avatars. See run.sh.
/// With --internet=<file> as well they meet through a room service, and the host puts the code into that file.
/// AVATARS: real VRM files to test as well, separated by ";". SHOT_OUT: folder for pictures, needs a window.
/// </summary>
public partial class AvatarTest : Node3D
{
    private const float EyeHeight = 1.6f;

    private static readonly (string Name, AvatarMotion Motion)[] Poses =
    {
        ("standing", Pose(EyeHeight, 0, 0)),
        ("playing", Pose(EyeHeight, 0, -0.35f, Hand(-0.2f, 1.25f, -0.42f), Hand(0.25f, 1.1f, -0.4f, grip: 1))),
        ("hands up", Pose(EyeHeight, 0.3f, 0.2f, Hand(-0.35f, 1.85f, -0.15f, up: 1.4f), Hand(0.35f, 1.8f, -0.2f, up: 1.4f, grip: 1))),
        ("crouching", Pose(1.0f, 0, -0.2f, Hand(-0.25f, 0.6f, -0.35f), Hand(0.25f, 0.6f, -0.35f))),
        ("looking aside", Pose(EyeHeight, 0.9f, 0, Hand(-0.25f, 1.0f, -0.3f), default)),
    };

    private int _failed;
    private Camera3D _camera;

    private static string Argument(string name) =>
        OS.GetCmdlineUserArgs().FirstOrDefault(a => a.StartsWith($"--{name}=", StringComparison.Ordinal))?[(name.Length + 3)..] ?? "";

    private static AvatarMotion Pose(float eyes, float aside, float up, HandMotion left = default, HandMotion right = default) => new()
    {
        Eyes = new Transform3D(new Basis(Vector3.Up, aside) * new Basis(Vector3.Right, up), new Vector3(0, eyes, 0)),
        EyeHeight = EyeHeight, Left = left, Right = right,
    };

    private static HandMotion Hand(float x, float y, float z, float up = 0, float grip = 0) => new()
    {
        Tracked = true, Palm = new Transform3D(new Basis(Vector3.Right, up), new Vector3(x, y, z)), Grip = grip, Trigger = grip / 2,
    };

    private void Check(bool ok, string what)
    {
        GD.Print(ok ? "ok   " : "FAIL ", what);
        _failed += ok ? 0 : 1;
    }

    private async Task Frame() => await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);

    private async Task<bool> Until(Func<bool> condition, double seconds = 20)
    {
        for (var clock = Stopwatch.StartNew(); clock.Elapsed.TotalSeconds < seconds; await Frame())
        {
            if (condition())
                return true;
        }
        return false;
    }

    public override async void _Ready()
    {
        GetTree().CreateTimer(55).Timeout += () => { GD.Print("FAIL timed out"); GetTree().Quit(1); };
        DisplayServer.WindowSetVsyncMode(DisplayServer.VSyncMode.Disabled);
        Engine.MaxFps = 120;
        AddChild(new DirectionalLight3D { RotationDegrees = new Vector3(-50, 150, 0), ShadowEnabled = true, LightEnergy = 0.6f });
        AddChild(new WorldEnvironment
        {
            Environment = new Godot.Environment
            {
                BackgroundMode = Godot.Environment.BGMode.Color, BackgroundColor = new Color(0.32f, 0.33f, 0.35f),
                AmbientLightSource = Godot.Environment.AmbientSource.Color, AmbientLightColor = Colors.White, AmbientLightEnergy = 0.35f,
            },
        });
        AddChild(new MeshInstance3D { Mesh = new PlaneMesh { Size = new Vector2(6, 6) }, MaterialOverride = new StandardMaterial3D { AlbedoColor = new Color(0.45f, 0.45f, 0.47f) } });
        AddChild(_camera = new Camera3D { Fov = 40, Current = true });
        try
        {
            string role = Argument("role");
            if (role.Length > 0)
                await Together(role == "host");
            else
                await Alone();
        }
        catch (Exception e)
        {
            Check(false, e.ToString());
        }
        GD.Print(_failed == 0 ? "PASS" : $"FAILED: {_failed}");
        GetTree().Quit(_failed);
    }

    private static string Write(string name, byte[] bytes)
    {
        string path = Path.Combine(ProjectSettings.GlobalizePath("user://"), name);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    // ---- alone ------------------------------------------------------------------------

    private async Task Alone()
    {
        var files = new List<string> { Write("old.vrm", TestAvatar.Make(true, "Old")), Write("new.vrm", TestAvatar.Make(false, "New")) };
        files.Add(Write("old_bare.vrm", TestAvatar.Make(true, "Old bare", change: TestAvatar.LeaveOut)));
        files.Add(Write("new_bare.vrm", TestAvatar.Make(false, "New bare", change: TestAvatar.LeaveOut)));
        files.AddRange((OS.GetEnvironment("AVATARS") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries));
        var own = new List<AvatarInfo>();
        foreach (string file in files)
            own.Add(await AvatarStore.Import(file));
        Check(AvatarStore.Own.Count == files.Count, $"{files.Count} avatars imported");
        Check(AvatarStore.PictureOf(own[0].Hash) != null, "with a picture");
        try
        {
            await AvatarStore.Import(Write("bad.vrm", new byte[100]));
            Check(false, "a bad file is refused");
        }
        catch (AvatarFileException e)
        {
            Check(true, "a bad file is refused: " + e.Message);
        }

        var rows = new List<Image>();
        foreach (var info in own)
            await Body(info, rows);
        Save(rows, "poses.png", vertical: true);
        await Walking(own[1]);
        if (OS.GetEnvironment("SHOT_OUT").Length > 0)
            await Looking(own[^1], own.Count > 6 ? own[6] : own[0]);
        await Trackers(own[1]);
        await Changing(own);
    }

    /// <summary>Pictures of what the player sees of their own body, and of the menu.</summary>
    private async Task Looking(AvatarInfo info, AvatarInfo other)
    {
        string folder = OS.GetEnvironment("SHOT_OUT");
        var pictures = new List<Image>();
        uint mask = _camera.CullMask;
        foreach (var worn in new[] { info, other })
        {
            var model = await AvatarLoader.Load(AvatarStore.PathOf(worn.Hash), AvatarView.Own);
            AddChild(model);
            var motion = Pose(EyeHeight, 0, -0.9f, Hand(-0.2f, 1.2f, -0.4f), Hand(0.25f, 1.15f, -0.4f, grip: 1));
            model.Follow(motion, 0, true);
            _camera.CullMask = mask & ~GameCamera.CameraOnlyLayer | AvatarModel.OwnEyesLayer;
            _camera.Near = 0.05f;
            _camera.Fov = 80;
            _camera.GlobalTransform = motion.Eyes;
            pictures.Add(await Picture());
            _camera.Fov = 40;
            pictures.Add(await Shot(new Vector3(1.5f, 1.4f, -3.2f)));
            model.Free();
        }
        _camera.CullMask = mask;
        Save(pictures, "own_eyes.png", vertical: false);

        var player = new PlayerAvatar();
        AddChild(player);
        AvatarSettings.Selected = info.Hash;
        var layer = new CanvasLayer();
        AddChild(layer);
        var panel = new SettingsPanel();
        layer.AddChild(panel);
        panel.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        for (int i = 0; i < 10; i++)
            await Frame();
        panel.SelectTab(Array.FindIndex(panel.TabTitles, t => t.EndsWith("/ Avatar", StringComparison.Ordinal)));
        await ToSignal(GetTree().CreateTimer(0.5), SceneTreeTimer.SignalName.Timeout);
        await ToSignal(RenderingServer.Singleton, RenderingServerInstance.SignalName.FramePostDraw);
        GetViewport().GetTexture().GetImage().SavePng(folder.PathJoin("page.png"));
        var scroll = panel.FindChildren("*", nameof(ScrollContainer), true, false).OfType<ScrollContainer>().Where(s => s.IsVisibleInTree()).MaxBy(s => s.Size.X);
        scroll.ScrollVertical = 100_000;
        await ToSignal(GetTree().CreateTimer(0.3), SceneTreeTimer.SignalName.Timeout);
        await ToSignal(RenderingServer.Singleton, RenderingServerInstance.SignalName.FramePostDraw);
        GetViewport().GetTexture().GetImage().SavePng(folder.PathJoin("page_end.png"));
        AvatarSettings.Selected = "";
        layer.Free();
        player.Free();
    }

    private async Task Body(AvatarInfo info, List<Image> rows)
    {
        double longest = 0;
        var loading = AvatarLoader.Load(AvatarStore.PathOf(info.Hash), AvatarView.Other);
        var total = Stopwatch.StartNew();
        for (var clock = Stopwatch.StartNew(); !loading.IsCompleted; clock.Restart())
        {
            await Frame();
            longest = Math.Max(longest, clock.Elapsed.TotalMilliseconds);
        }
        var model = await loading;
        Check(model != null, $"{info.Name} is loaded in {total.ElapsedMilliseconds} ms, longest frame {longest:0} ms");
        if (model == null)
            return;
        AddChild(model);
        var pictures = new List<Image>();
        var skeleton = model.FindChildren("*", nameof(Skeleton3D), true, false).OfType<Skeleton3D>().First(s => s.FindBone("Hips") >= 0);
        Vector3 Rest(string bone) => skeleton.GetBoneGlobalRest(skeleton.FindBone(bone)).Origin;
        bool hasEyes = skeleton.FindBone("LeftEye") >= 0 && skeleton.FindBone("RightEye") >= 0;
        string tooShort = "";
        float worstHead = 0, worstHand = 0, lowest = 0, highest = 0;
        foreach (var (name, motion) in Poses)
        {
            model.Follow(motion, 0, true);
            for (int i = 0; i < 3; i++)
            {
                await Frame();
                model.Follow(motion, 1 / 90.0, false);
            }
            if (hasEyes)
                worstHead = Math.Max(worstHead, ((model.BoneInWorld("LeftEye").Origin + model.BoneInWorld("RightEye").Origin) / 2).DistanceTo(motion.Eyes.Origin));
            foreach (var (side, hand) in new[] { ("Left", motion.Left), ("Right", motion.Right) })
            {
                if (hand.Tracked)
                {
                    Vector3 wrist = model.BoneInWorld(side + "Hand").Origin;
                    float off = Math.Abs(wrist.DistanceTo(hand.Palm.Origin) - model.PalmLength);
                    float arm = Rest(side + "UpperArm").DistanceTo(Rest(side + "LowerArm")) + Rest(side + "LowerArm").DistanceTo(Rest(side + "Hand"));
                    bool stretched = wrist.DistanceTo(model.BoneInWorld(side + "UpperArm").Origin) > 1.29f * arm * model.Scale.Y;
                    if (stretched)
                        tooShort += $" {name} {off * 100:0} cm";
                    else
                        worstHand = Math.Max(worstHand, off);
                }
                float foot = model.BoneInWorld(side + "Foot").Origin.Y;
                (lowest, highest) = (Math.Min(lowest, foot), Math.Max(highest, foot));
            }
            if (OS.GetEnvironment("SHOT_OUT").Length > 0)
            {
                pictures.Add(await Shot(new Vector3(1.5f, 1.4f, -3.2f)));
                if (name is "playing" or "crouching")
                    pictures.Add(await Shot(new Vector3(3.4f, 1.1f, 0)));
            }
        }
        if (hasEyes)
            Check(worstHead < 0.01f, $"  the eyes are at the headset, off by {worstHead * 1000:0} mm");
        Check(worstHand < 0.01f, $"  the hands are at the controllers, off by {worstHand * 1000:0} mm{(tooShort == "" ? "" : ", arms too short:" + tooShort)}");
        Check(lowest > -0.01f && highest < 0.35f, $"  the ankles are above the floor: {lowest:0.00} to {highest:0.00} m");
        if (pictures.Count > 0)
        {
            // Hair has come to rest after a while.
            model.Follow(Poses[1].Motion, 0, true);
            for (int i = 0; i < 180; i++)
                await Frame();
            pictures.Add(await Shot(new Vector3(1.5f, 1.4f, -3.2f)));
        }
        if (pictures.Count > 0)
            rows.Add(Join(pictures, false));
        model.Free();
    }

    /// <summary>Feet stay on their place until they step, and never end up behind.</summary>
    private async Task Walking(AvatarInfo info)
    {
        var model = await AvatarLoader.Load(AvatarStore.PathOf(info.Hash), AvatarView.Other);
        AddChild(model);
        var motion = Poses[0].Motion;
        model.Follow(motion, 0, true);
        const float Step = 1 / 90f;
        int planted = 0, frames = 0;
        float farthest = 0, slide = 0;
        Vector3 before = model.BoneInWorld("LeftFoot").Origin;
        for (float walked = 0; walked < 3; walked += Step)
        {
            motion.Eyes.Origin.Z = -walked;
            model.Follow(motion, Step, false);
            Vector3 left = model.BoneInWorld("LeftFoot").Origin, right = model.BoneInWorld("RightFoot").Origin;
            float moved = left.DistanceTo(before);
            frames++;
            if (moved < 0.002f)
                planted++;
            slide = Math.Max(slide, moved);
            farthest = Math.Max(farthest, Math.Min(Math.Abs(left.Z + walked), Math.Abs(right.Z + walked)));
            before = left;
        }
        Check(planted > frames / 4, $"walking at 1 m/s, a foot stands still {100 * planted / frames} % of the time");
        Check(farthest < 0.35f && slide < 0.1f, $"one foot is always near the body, {farthest:0.00} m at most, longest move in a frame {slide * 100:0.0} cm");
        for (int i = 0; i < 150; i++)
            model.Follow(motion, Step, false);
        float apart = Math.Abs(model.BoneInWorld("LeftFoot").Origin.Z - model.BoneInWorld("RightFoot").Origin.Z);
        Check(apart < 0.1f, $"standing again, the feet are side by side, {apart * 100:0} cm");
        model.Free();
    }

    /// <summary>Trackers that sit crooked on the body, on a player who stands somewhere in the room and then kneels.</summary>
    private async Task Trackers(AvatarInfo info)
    {
        var model = await AvatarLoader.Load(AvatarStore.PathOf(info.Hash), AvatarView.Other);
        AddChild(model);
        var trackers = new BodyTrackers();
        Check(trackers.Found == 0 && !trackers.Calibrate(Transform3D.Identity, Poses[0].Motion.Eyes, 0), "without body trackers there is nothing to calibrate");
        // The room is moved and turned in the world, and the player looks to the side in it.
        var origin = new Transform3D(new Basis(Vector3.Up, 0.7f), new Vector3(2, 0.5f, -1));
        var upright = new Transform3D(new Basis(Vector3.Up, -0.4f), new Vector3(0.3f, EyeHeight, 0.2f));
        var parts = Enum.GetValues<BodyPart>();
        var seen = new XRPositionalTracker[parts.Length];
        var sits = new Transform3D[parts.Length];
        for (int i = 0; i < parts.Length; i++)
        {
            seen[i] = new XRPositionalTracker { Type = XRServer.TrackerType.Controller, Name = BodyTrackers.NameOf(parts[i]) };
            XRServer.AddTracker(seen[i]);
            sits[i] = new Transform3D(new Basis(new Vector3(1, i, 0.5f).Normalized(), 0.6f + i), new Vector3(0.03f, 0.02f * i, 0.05f));
        }
        // Joints in the room, T-pose axes. The tracker of a joint sits on it as "sits" says.
        void Hold(BodyPart part, Transform3D joint) => seen[(int)part].SetPose("default_pose", joint * sits[(int)part], Vector3.Zero, Vector3.Zero, XRPose.TrackingConfidenceEnum.High);
        var joints = parts.Select(p => model.Upright(p, upright, 0, EyeHeight, default)).ToArray();
        for (int i = 2; i < parts.Length; i++)
        {
            // Limbs are measured where they are, so the test puts them where the avatar has them.
            var rest = model.Upright(parts[i], upright, 0, EyeHeight, default);
            float side = i % 2 == 0 ? 0.1f : -0.1f;
            joints[i].Origin = (upright.Origin with { Y = i >= 6 ? 1.1f : rest.Origin.Y }) + rest.Basis * new Vector3(i >= 6 ? 3 * side : side, 0, -0.05f);
            sits[i].Origin = Vector3.Zero;
        }
        foreach (var part in parts)
            Hold(part, joints[(int)part]);
        Check(trackers.Found == parts.Length, $"{trackers.Found} body trackers are found");
        Check(trackers.Calibrate(origin, origin * upright, origin.Origin.Y), "they are calibrated");
        AvatarMotion Motion(Transform3D eyes) => new() { Eyes = origin * eyes, Floor = origin.Origin.Y, EyeHeight = EyeHeight, Body = trackers.Read(origin, model, EyeHeight) };
        float Off(string bone, BodyPart part) => model.BoneInWorld(bone).Origin.DistanceTo((origin * joints[(int)part]).Origin);
        float Turned(string bone, Basis rest, BodyPart part) => (model.BoneInWorld(bone).Basis.GetRotationQuaternion() * rest.GetRotationQuaternion().Inverse()).AngleTo((origin * joints[(int)part]).Basis.GetRotationQuaternion());
        var skeleton = model.FindChildren("*", nameof(Skeleton3D), true, false).OfType<Skeleton3D>().First(s => s.FindBone("Hips") >= 0);
        Basis RestOf(string bone) => skeleton.GetBoneGlobalRest(skeleton.FindBone(bone)).Basis;

        model.Follow(Motion(upright), 0, true);
        Check(Off("Hips", BodyPart.Hips) < 0.01f && Off("LeftFoot", BodyPart.LeftFoot) < 0.01f && Off("RightFoot", BodyPart.RightFoot) < 0.01f,
            $"upright: hips off by {Off("Hips", BodyPart.Hips) * 1000:0} mm, feet by {Off("LeftFoot", BodyPart.LeftFoot) * 1000:0} and {Off("RightFoot", BodyPart.RightFoot) * 1000:0} mm");
        var pictures = new List<Image>();
        async Task Look()
        {
            if (OS.GetEnvironment("SHOT_OUT").Length == 0)
                return;
            Vector3 middle = origin * (upright.Origin with { Y = 0.95f });
            foreach (var from in new[] { new Vector3(0.8f, 0.4f, -3), new Vector3(3, 0.2f, 0.2f) })
                pictures.Add(await Shot(middle + (origin * upright).Basis * from, middle));
        }
        await Look();

        // Left foot raised to the front and turned, hips lower and turned, head stays above.
        var eyes = upright.Translated(new Vector3(0, -0.12f, 0));
        joints[(int)BodyPart.Hips] = joints[(int)BodyPart.Hips].Translated(new Vector3(0.04f, -0.14f, 0)).RotatedLocal(Vector3.Up, 0.5f);
        joints[(int)BodyPart.Chest] = joints[(int)BodyPart.Chest].Translated(new Vector3(0, -0.12f, 0)).RotatedLocal(Vector3.Up, 0.2f);
        joints[(int)BodyPart.LeftFoot] = joints[(int)BodyPart.LeftFoot].TranslatedLocal(new Vector3(0.05f, 0.35f, 0.35f)).RotatedLocal(Vector3.Right, 0.4f);
        joints[(int)BodyPart.LeftKnee] = joints[(int)BodyPart.LeftKnee].TranslatedLocal(new Vector3(0.1f, 0.25f, 0.4f));
        foreach (var part in parts)
            Hold(part, joints[(int)part]);
        model.Follow(Motion(eyes), 1 / 90.0, false);
        foreach (var (bone, part) in new[] { ("Hips", BodyPart.Hips), ("LeftFoot", BodyPart.LeftFoot), ("RightFoot", BodyPart.RightFoot) })
            Check(Off(bone, part) < 0.01f && Turned(bone, RestOf(bone), part) < 0.02f, $"moved: {bone} off by {Off(bone, part) * 1000:0} mm and {Mathf.RadToDeg(Turned(bone, RestOf(bone), part)):0.0} degrees");
        Check(((model.BoneInWorld("LeftEye").Origin + model.BoneInWorld("RightEye").Origin) / 2).DistanceTo((origin * eyes).Origin) < 0.01f, "the eyes stay at the headset");
        Vector3 knee = model.BoneInWorld("LeftLowerLeg").Origin - model.BoneInWorld("LeftUpperLeg").Origin;
        Check(knee.Normalized().Dot((origin * upright).Basis * Vector3.Forward) > 0.5f, "the knee points to the front");
        await Look();
        Save(pictures, "trackers.png", vertical: false);
        foreach (var tracker in seen)
            XRServer.RemoveTracker(tracker);
        model.Free();
    }

    /// <summary>The way the menu does it: the setting changes, the body follows.</summary>
    private async Task Changing(List<AvatarInfo> own)
    {
        var player = new PlayerAvatar();
        AddChild(player);
        Check(player.Model == null, "without a choice there is the plain body");
        AvatarSettings.Selected = own[0].Hash;
        Check(await Until(() => player.Model != null), "an avatar is put on");
        var first = player.Model;
        AvatarSettings.Selected = own[1].Hash;
        Check(player.Model == first, "it stays while the next one is loaded");
        Check(await Until(() => player.Model != first && !player.IsLoading), "then the next one is there");
        // Faster than they can be loaded: only the last one counts.
        for (int i = 0; i < 6; i++)
            AvatarSettings.Selected = own[i % 2].Hash;
        AvatarSettings.Selected = own[0].Hash;
        await Until(() => !player.IsLoading && player.Model != null);
        await ToSignal(GetTree().CreateTimer(0.5), SceneTreeTimer.SignalName.Timeout);
        Check(player.GetChildren().OfType<AvatarModel>().Count() == 1, "after quick changes there is one body");
        var meshes = player.Model.FindChildren("*", nameof(MeshInstance3D), true, false).OfType<MeshInstance3D>().ToList();
        Check(meshes.Any(m => m.Layers == GameCamera.CameraOnlyLayer) && meshes.Any(m => m.Layers == AvatarModel.OwnEyesLayer), "the player sees a body without a head, cameras the whole one");
        Check((_camera.CullMask & AvatarModel.OwnEyesLayer) != 0, "the player's camera looks at it");
        AvatarSettings.OwnBody.Value = false;
        Check(meshes.All(m => (m.Layers & AvatarModel.OwnEyesLayer) == 0), "it can be hidden");
        AvatarStore.Remove(own[0].Hash);
        Check(await Until(() => player.Model == null), "a removed avatar is taken off");
        Config.Set(AvatarSettings.SelectedPath, "../../settings.json");
        Check(AvatarSettings.Selected == "", "a path is no choice");
        AvatarSettings.Selected = "";
        player.QueueFree();
    }

    // ---- two players --------------------------------------------------------------------

    private async Task Together(bool host)
    {
        bool internet = Argument("internet").Length > 0;
        // The host wears an old avatar, the guest a new one. A second one is so large that it never arrives in time.
        int size = host ? internet ? 600_000 : 6_000_000 : 0;
        string me = host ? "Host" : "Guest";
        var mine = await AvatarStore.Import(Write("mine.vrm", TestAvatar.Make(host, me, size)));
        var second = await AvatarStore.Import(Write("second.vrm", TestAvatar.Make(!host, me + " 2")));
        var slow = await AvatarStore.Import(Write("slow.vrm", TestAvatar.Make(host, me + " 3", 40_000_000)));
        AvatarSettings.Selected = mine.Hash;
        AvatarSettings.Height.Value = host ? 180 : 150;
        _camera.Position = new Vector3(host ? -0.6f : 0.6f, host ? 1.68f : 1.4f, 1.2f);
        _camera.LookAt(new Vector3(0, 1.2f, -1));
        var others = new RemotePlayers();
        AddChild(others);
        var room = PlayRoom.Instance;
        var share = AvatarShare.Instance;
        int step = 0, theirs = 0;
        room.AddOnReceived += (_, addOn, from) => theirs = addOn == "avatar_test" ? from.ReadInt32() : theirs;
        if (internet)
        {
            string code = Argument("internet");
            await ToSignal(GetTree().CreateTimer(1), SceneTreeTimer.SignalName.Timeout);
            if (host)
            {
                room.OpenForFriends();
                Check(await Until(() => room.Internet.Code.Length > 0), "the room has a code");
                File.WriteAllText(code + ".new", room.SharedCode);
                File.Move(code + ".new", code);
            }
            else
            {
                Check(await Until(() => File.Exists(code)), "the code is passed on");
                Check(RoomAddress.ReadShared(File.ReadAllText(code), out string digits, out string password, out _) && password.Length == 6, "code and password arrive");
                room.JoinCodeAt(digits, password, null);
            }
        }
        Check(await Until(() => room.IsShared), "the two find each other");
        Check(room.IsLocal != internet, internet ? "over the internet" : "over the local network");
        int id = room.Players.First().Id;
        AvatarModel Model() => others.Find(id)?.Model;

        // Each waits until the other one has seen the same.
        async Task Both()
        {
            step++;
            room.SendAddOn("avatar_test", 0, true, w => w.Write(step));
            if (!await Until(() => theirs >= step))
                throw new TimeoutException($"the other one does not come to step {step}");
        }

        Check(await Until(() => others.Find(id) != null), "the other one is shown at once, with the plain body");
        var clock = Stopwatch.StartNew();
        Check(await Until(() => Model() != null), $"then the avatar is there after {clock.Elapsed.TotalSeconds:0.0} s, {share.ReceivedBytes / 1e6:0.00} MB received");
        Check(Math.Abs(share.EyeHeightOf(id) - (host ? 1.404f : 1.685f)) < 0.01f, "with the height of its player");
        await ToSignal(GetTree().CreateTimer(0.6), SceneTreeTimer.SignalName.Timeout);
        Vector3 expected = new(host ? 0.6f : -0.6f, host ? 1.4f : 1.68f, 1.2f);
        Vector3 eyes = (Model().BoneInWorld("LeftEye").Origin + Model().BoneInWorld("RightEye").Origin) / 2;
        Check(eyes.DistanceTo(expected) < 0.01f, $"its eyes are where the player's are: {eyes}");
        if (OS.GetEnvironment("SHOT_OUT").Length > 0)
            (await Shot(new Vector3(0, 1.3f, -2.2f), expected with { Y = 0.95f })).SavePng(OS.GetEnvironment("SHOT_OUT").PathJoin(host ? "host_sees.png" : "guest_sees.png"));
        string first = share.ReadyFor(id);
        var worn = Model();
        await Both();

        AvatarSettings.Selected = second.Hash;
        Check(await Until(() => share.ReadyFor(id) is { Length: > 0 } hash && hash != first), "a change during the game arrives");
        // The file is here before the body is.
        await Until(() => Model() != null && Model() != worn);
        worn = Model();
        await Both();

        long received = share.ReceivedBytes;
        AvatarSettings.Selected = mine.Hash;
        Check(await Until(() => share.ReadyFor(id) == first), "and back to the first one");
        Check(share.ReceivedBytes == received, "which is not sent a second time");
        Check(await Until(() => Model() != null && Model() != worn), "and the body changes");
        await Both();

        var before = Model();
        AvatarSettings.Selected = slow.Hash;
        Check(await Until(() => share.ReceivedBytes > received + 100_000), "a large one is on its way");
        Check(Model() == before, "the old one stays until then");
        await Both();
        AvatarSettings.Selected = second.Hash;
        Check(await Until(() => share.ReadyFor(id) is { Length: > 0 } hash && hash != first), "a change before it has arrived");
        await Both();
        received = share.ReceivedBytes;
        await ToSignal(GetTree().CreateTimer(0.5), SceneTreeTimer.SignalName.Timeout);
        Check(share.ReceivedBytes == received, "ends the sending of the large one");

        AvatarSettings.Others.Value = false;
        Check(await Until(() => Model() == null, 3), "avatars of others can be switched off");
        AvatarSettings.Others.Value = true;
        Check(await Until(() => Model() != null, 3), "and on");
        await Both();
        AvatarSettings.Selected = "";
        Check(await Until(() => Model() == null), "the plain body comes back");
        await Both();
        await ToSignal(GetTree().CreateTimer(0.5), SceneTreeTimer.SignalName.Timeout);
    }

    // ---- pictures ---------------------------------------------------------------------------

    private async Task<Image> Shot(Vector3 from, Vector3? at = null)
    {
        var place = _camera.GlobalTransform;
        _camera.LookAtFromPosition(from, at ?? new Vector3(0, 0.95f, 0));
        var image = await Picture();
        _camera.GlobalTransform = place;
        return image;
    }

    private async Task<Image> Picture()
    {
        await ToSignal(RenderingServer.Singleton, RenderingServerInstance.SignalName.FramePostDraw);
        await ToSignal(RenderingServer.Singleton, RenderingServerInstance.SignalName.FramePostDraw);
        var image = GetViewport().GetTexture().GetImage();
        int width = image.GetHeight() * 3 / 5;
        image = image.GetRegion(new Rect2I((image.GetWidth() - width) / 2, 0, width, image.GetHeight()));
        image.Resize(180, 300, Image.Interpolation.Lanczos);
        image.Convert(Image.Format.Rgb8);
        return image;
    }

    private static Image Join(List<Image> parts, bool vertical)
    {
        int width = vertical ? parts.Max(p => p.GetWidth()) : parts.Sum(p => p.GetWidth()), height = vertical ? parts.Sum(p => p.GetHeight()) : parts.Max(p => p.GetHeight());
        var sheet = Image.CreateEmpty(width, height, false, Image.Format.Rgb8);
        var at = Vector2I.Zero;
        foreach (var part in parts)
        {
            sheet.BlitRect(part, new Rect2I(Vector2I.Zero, part.GetSize()), at);
            at += vertical ? new Vector2I(0, part.GetHeight()) : new Vector2I(part.GetWidth(), 0);
        }
        return sheet;
    }

    private static void Save(List<Image> parts, string name, bool vertical)
    {
        if (parts.Count > 0)
            Join(parts, vertical).SavePng(OS.GetEnvironment("SHOT_OUT").PathJoin(name));
    }
}
