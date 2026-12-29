using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Threading;
using Xrcade.Depth;

int failures = 0;
void Check(bool ok, string what)
{
    Console.WriteLine($"{(ok ? "ok  " : "FAIL")}  {what}");
    if (!ok) failures++;
}

// ---- Where the glass is ----
// Backdrop at 1/81, notes on the line that was measured in a game: 0.0102 in the middle, 0.0577 at the rim.
const int Side = 128;
float[] Tunnel(params (float From, float To, float Start, float End)[] notes)
{
    var picture = new float[Side * Side];
    for (int i = 0; i < picture.Length; i++)
    {
        float x = (i % Side + 0.5f) / (Side / 2f) - 1f, y = (i / Side + 0.5f) / (Side / 2f) - 1f;
        float r = MathF.Sqrt(x * x + y * y), angle = MathF.Atan2(y, x);
        picture[i] = 1f / 81f;
        foreach (var n in notes)
            if (r >= n.From && r < n.To && angle >= n.Start && angle < n.End)
                picture[i] = 0.0102f + 0.0475f * r;
    }
    return picture;
}
bool Near(float found, float wanted) => MathF.Abs(found - wanted) < wanted * 0.04f;
Check(Near(RimFit.Find(Tunnel((0.3f, 0.9f, 0f, 0.6f)), Side), 0.0577f), "a slide gives the glass");
Check(Near(RimFit.Find(Tunnel((0.3f, 0.4f, 0f, 1f), (0.55f, 0.62f, -2f, -1f), (0.85f, 0.95f, 2f, 3f)), Side), 0.0577f), "notes in three places give the glass");
Check(RimFit.Find(Tunnel(), Side) == 0f, "a backdrop alone tells nothing");
Check(RimFit.Find(Tunnel((0.5f, 0.55f, 0f, 1f)), Side) == 0f, "one note tells nothing");
Check(RimFit.Find(new float[Side * Side], Side) == 0f, "an empty picture tells nothing");
var sparks = Tunnel((0.3f, 0.9f, 0f, 0.6f));
for (int i = 0; i < 60; i++)
    sparks[(i * 7919 + 1500) % sparks.Length] = 0.9f;
Check(Near(RimFit.Find(sparks, Side), 0.0577f), "sparks do not move the glass");

// ---- The block, written here at the offsets of depth_block.h ----
const int CandidateSize = 32, CandidatesAt = 160, RulesAt = 688, RuleSize = 44,
    Size = RulesAt + 16 * RuleSize;
Check(DepthBlock.Size == Size && Size == 1392 && DepthBlock.MaxCandidates == 16 && DepthBlock.MaxLayers == 16
    && DepthBlock.MaxRules == 16,
    "the block has the size and the limits of the header");

int self = Environment.ProcessId;
string mapName = $@"Local\xrcade-depth-{self}";
Check(DepthBlock.MapName(self) == mapName, "the map has the name of the header");
Check(DepthBlock.Open(self) == null, "no block while the DLL has not made it");

using (var map = MemoryMappedFile.CreateNew(mapName, Size))
using (var view = map.CreateViewAccessor())
using (var block = DepthBlock.Open(self))
{
    Check(block != null, "the block of the test process opens");
    if (block == null)
        return 1;
    Check(!block.Answers && !block.Fits && !block.HookReady, "an empty block neither answers nor fits nor has a hook");

    view.Write(0, DepthBlock.Magic);
    view.Write(4, (uint)DepthBlock.Version);
    view.Write(40, 2u);            // Sending
    view.Write(44, 1u);            // hook_ready
    view.Write(48, 1280u);         // width
    view.Write(52, 720u);          // height
    view.Write(56, 87u);           // source_format, not part of DepthInfo
    view.Write(60, 1u);            // reversed
    view.Write(64, 123456789L);    // frames
    view.Write(72, 2u);            // candidate_count
    view.Write(CandidatesAt + 0, 1920u);
    view.Write(CandidatesAt + 4, 1080u);
    view.Write(CandidatesAt + 8, 40u);
    view.Write(CandidatesAt + 12, 2u);
    view.Write(CandidatesAt + 16, 3.5f);
    view.Write(CandidatesAt + 20, 1.0f);
    view.Write(CandidatesAt + 24, 0u);
    view.Write(CandidatesAt + CandidateSize + 0, 640u);
    view.Write(CandidatesAt + CandidateSize + 4, 480u);
    view.Write(CandidatesAt + CandidateSize + 8, 24u);
    view.Write(CandidatesAt + CandidateSize + 12, 1u);
    view.Write(CandidatesAt + CandidateSize + 16, 0.25f);
    view.Write(CandidatesAt + CandidateSize + 20, -1.0f);
    view.Write(CandidatesAt + CandidateSize + 24, 1u);

    Check(block.Answers && block.Fits && block.HookReady, "magic, version and hook_ready");
    var info = block.Read();
    Check(info.Status == DepthStatus.Sending && info.Width == 1280 && info.Height == 720 && info.Reversed
        && info.Frames == 123456789L, "status, size, reversed and frames");
    Check(info.Candidates.Count == 2, "two candidates");
    Check(info.Candidates[0].Width == 1920 && info.Candidates[0].Height == 1080 && info.Candidates[0].Format == 40
        && info.Candidates[0].Samples == 2 && info.Candidates[0].DrawsPerFrame == 3.5f
        && info.Candidates[0].ClearDepth == 1.0f && info.Candidates[0].Chosen == 0, "all fields of the first candidate");
    Check(info.Candidates[1].Width == 640 && info.Candidates[1].Height == 480 && info.Candidates[1].Format == 24
        && info.Candidates[1].Samples == 1 && info.Candidates[1].DrawsPerFrame == 0.25f
        && info.Candidates[1].ClearDepth == -1.0f && info.Candidates[1].Chosen == 1, "all fields of the second candidate");

    block.Beat(42424242);
    Check(view.ReadInt64(8) == 42424242, "Beat writes the heartbeat at 8");
    block.Sleep();
    Check(view.ReadInt64(8) == 0, "Sleep writes 0");

    block.Configure(DepthRequest.Layers, 0.25f, 0.5f, 0.5f, 0.25f, 7);
    Check(view.ReadUInt32(16) == (uint)DepthRequest.Layers && view.ReadSingle(20) == 0.25f && view.ReadSingle(24) == 0.5f
        && view.ReadSingle(28) == 0.5f && view.ReadSingle(32) == 0.25f && view.ReadUInt32(36) == 7u,
        "Configure writes request, area and layer limit");
    block.Configure(DepthRequest.Layers, 0f, 0f, 1f, 1f, 1);
    Check(view.ReadUInt32(36) == 2u, "a layer limit below 2 is raised to 2");
    block.Configure(DepthRequest.Depth, 0f, 0f, 1f, 1f, 40);
    Check(view.ReadUInt32(16) == 0u && view.ReadUInt32(36) == 16u, "a layer limit above 16 is lowered to 16");

    view.Write(4, 1u);
    Check(block.Answers && !block.Fits, "another version answers but does not fit");
    view.Write(4, (uint)DepthBlock.Version);
    Check(block.Fits, "the same version fits again");

    view.Write(80, 4u);            // layer_count
    view.Write(84, 2u);            // layer_columns
    view.Write(88, 64u);           // tile_width
    view.Write(92, 32u);           // tile_height
    for (int i = 0; i < DepthBlock.MaxLayers; i++)
        view.Write(96 + i * 4, i / (float)(DepthBlock.MaxLayers - 1));
    info = block.Read();
    Check(info.LayerCount == 4 && info.LayerColumns == 2 && info.TileWidth == 64 && info.TileHeight == 32
        && info.LayerDepths.Count == DepthBlock.MaxLayers && info.LayerDepths[0] == 0f
        && info.LayerDepths[15] == 1f, "layer count, columns, tile size and depths");

    view.Write(672, 2u);          // rule_count
    view.Write(676, 1u);          // sent_kind, layers
    view.Write(680, 7u);          // plan_id
    view.Write(684, 1u);          // rules_active
    info = block.Read();
    Check(info.SentKind == 1 && info.PlanId == 7 && info.RulesActive,
        "sent kind, plan id and rules active at 676, 680 and 684");

    var rules = new[]
    {
        new DepthRule(3, 900, 1200, 900, 1200, 100, 0, 0f, 1, 1, 1),
        new DepthRule(1, 0, 0, 0, 0, 0, 0, 0f, 2, -1, 0),
    };
    block.Configure(DepthRequest.Layers, 0.25f, 0.5f, 0.5f, 0.25f, 5, rules);
    Check(view.ReadUInt32(672) == 2u, "Configure writes the rule count at 672");
    Check(view.ReadUInt32(RulesAt + 0) == 3u && view.ReadUInt32(RulesAt + 4) == 900u
        && view.ReadUInt32(RulesAt + 8) == 1200u && view.ReadUInt32(RulesAt + 12) == 900u
        && view.ReadUInt32(RulesAt + 16) == 1200u && view.ReadUInt32(RulesAt + 20) == 100u
        && view.ReadUInt32(RulesAt + 24) == 0u && view.ReadSingle(RulesAt + 28) == 0f
        && view.ReadUInt32(RulesAt + 32) == 1u && view.ReadInt32(RulesAt + 36) == 1
        && view.ReadUInt32(RulesAt + 40) == 1u, "the first rule at 688");
    Check(view.ReadUInt32(RulesAt + RuleSize + 0) == 1u
        && view.ReadUInt32(RulesAt + RuleSize + 32) == 2u
        && view.ReadInt32(RulesAt + RuleSize + 36) == -1
        && view.ReadUInt32(RulesAt + RuleSize + 40) == 0u, "the second rule at 688 + 44");

    view.Write(72, 99u);
    long last = CandidatesAt + 15 * CandidateSize;
    view.Write(last + 0, 320u);
    view.Write(last + 4, 240u);
    view.Write(last + 8, 9u);
    view.Write(last + 12, 8u);
    view.Write(last + 16, 0.5f);
    view.Write(last + 20, -1.0f);
    view.Write(last + 24, 1u);
    info = block.Read();
    Check(info.Candidates.Count == 16, "a candidate count of 99 is read as 16");
    Check(info.Candidates[15].Width == 320 && info.Candidates[15].Height == 240 && info.Candidates[15].Format == 9
        && info.Candidates[15].Samples == 8 && info.Candidates[15].DrawsPerFrame == 0.5f
        && info.Candidates[15].ClearDepth == -1.0f && info.Candidates[15].Chosen == 1, "the sixteenth candidate at 160 + 15 * 32");

    view.Write(80, 99u);
    Check(block.Read().LayerCount == 16, "a layer count of 99 is read as 16");

    view.Write(72, 0u);
    Check(block.Read().Candidates.Count == 0, "no candidates when the count is 0");
}

// ---- The link: an empty name ----
var empty = new DepthLink("   ", "xrcade_depth_hook.dll");
Check(empty.Pid == 0 && empty.Sender == "" && empty.Problem == "" && empty.Info.Status == DepthStatus.Sleeping
    && empty.Info.Candidates.Count == 0,
    "an empty program name does nothing");
var clock = Stopwatch.StartNew();
empty.Dispose();
Check(clock.Elapsed < TimeSpan.FromSeconds(1), "Dispose of an empty link returns at once");

// ---- The link: a game whose DLL is missing, then ends ----
string folder = Path.Combine(Path.GetTempPath(), "xrcade-depth-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(folder);
string exe = Path.Combine(folder, "xrcade-depth-test-game.exe");
File.Copy(Path.Combine(Environment.SystemDirectory, "ping.exe"), exe);
var warnings = new List<string>();
Process game = null;
DepthLink link = null;
var wait = Stopwatch.StartNew();
try
{
    DepthLink.Log = (message, warning) =>
    {
        if (warning)
            lock (warnings) warnings.Add(message);
    };
    game = StartGame(exe);
    link = new DepthLink("xrcade-depth-test-game.exe", Path.Combine(folder, "xrcade_depth_hook.dll"));
    while (link.Problem.Length == 0 && wait.Elapsed < TimeSpan.FromSeconds(12))
        Thread.Sleep(100);

    Check(link.Pid == game.Id, "the link follows the newest process of that name");
    Check(link.Problem.Contains("xrcade_depth_hook.dll"), "a missing DLL is a problem");
    Check(link.Sender == "", "no sender while the hook does not answer");
    lock (warnings)
        Check(warnings.Count == 1 && warnings[0].Contains("xrcade_depth_hook.dll"), "a missing DLL warns once");

    if (!game.HasExited)
        game.Kill();
    game.WaitForExit(5000);
    wait.Restart();
    while (link.Pid != 0 && wait.Elapsed < TimeSpan.FromSeconds(3))
        Thread.Sleep(100);
    Check(link.Pid == 0 && link.Sender == "", "a game that ended leaves Pid and Sender empty");

    clock.Restart();
    link.Dispose();
    Check(clock.Elapsed < TimeSpan.FromSeconds(1), "Dispose ends the link within a second");
    game.Dispose();
    game = null;

    // ---- A game whose hook answers at once, without an injection ----
    DepthLink.Log = (_, _) => { };
    game = StartGame(exe);
    using (var map = MemoryMappedFile.CreateNew($@"Local\xrcade-depth-{game.Id}", Size))
    using (var view = map.CreateViewAccessor())
    {
        view.Write(0, DepthBlock.Magic);
        view.Write(4, (uint)DepthBlock.Version);
        view.Write(40, 2u);
        view.Write(44, 1u);
        view.Write(48, 1024u);
        view.Write(52, 768u);
        view.Write(60, 1u);
        view.Write(64, 7L);
        view.Write(72, 1u);
        view.Write(CandidatesAt + 0, 1024u);
        view.Write(CandidatesAt + 4, 768u);

        link = new DepthLink("xrcade-depth-test-game.exe", Path.Combine(folder, "xrcade_depth_hook.dll"));
        wait.Restart();
        while (link.Sender.Length == 0 && wait.Elapsed < TimeSpan.FromSeconds(3))
            Thread.Sleep(100);

        Check(link.Pid == game.Id, "a game with a hook is followed before it is five seconds old");
        Check(link.Sender == "XrcadeDepth_" + game.Id, "the sender names the hook of the game");
        var live = link.Info;
        Check(live.Status == DepthStatus.Sending && live.Width == 1024 && live.Height == 768 && live.Reversed && live.Frames == 7
            && live.Candidates.Count == 1 && live.Candidates[0].Width == 1024, "the link reports what the hook says");
        Check(view.ReadInt64(8) != 0, "the link beats");

        link.Configure(DepthRequest.Layers, 0.1f, 0.2f, 0.3f, 0.4f, 5);
        wait.Restart();
        while (view.ReadUInt32(16) != (uint)DepthRequest.Layers && wait.Elapsed < TimeSpan.FromSeconds(3))
            Thread.Sleep(50);
        Check(view.ReadUInt32(16) == (uint)DepthRequest.Layers && view.ReadSingle(20) == 0.1f
            && view.ReadSingle(24) == 0.2f && view.ReadSingle(28) == 0.3f && view.ReadSingle(32) == 0.4f
            && view.ReadUInt32(36) == 5u, "the link writes request, area and limit with a heartbeat");

        link.Dispose();
        Check(view.ReadInt64(8) == 0, "Dispose lets the hook sleep");
    }
}
catch (Exception e)
{
    Check(false, $"the link test ran: {e.Message}");
}
finally
{
    DepthLink.Log = (_, _) => { };
    if (game != null && !game.HasExited)
    {
        game.Kill();
        game.WaitForExit(5000);
    }
    game?.Dispose();
    if (Directory.Exists(folder))
        Directory.Delete(folder, true);
}

static Process StartGame(string path) => Process.Start(new ProcessStartInfo(path, "-n 60 127.0.0.1")
{
    CreateNoWindow = true,
    UseShellExecute = false,
    RedirectStandardOutput = true,
});

Console.WriteLine(failures == 0 ? "PASS  all depth checks" : $"FAIL  {failures}");
return failures == 0 ? 0 : 1;
