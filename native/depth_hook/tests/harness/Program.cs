// usage: harness <depth_test_app.exe> <xrcade_depth_hook.dll>
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using Xrcade.Serial;

string app = Path.GetFullPath(args[0]), dll = Path.GetFullPath(args[1]);
int failures = 0;
IntPtr block = IntPtr.Zero;
int pid = 0;
long beatValue = 0;

// The test windows must never take the focus; unrelated windows may come and go.
var gamePids = new HashSet<int>();
object focusLock = new object();
bool tookFocus = false;
using var focusStop = new CancellationTokenSource();
var focusThread = new Thread(() =>
{
    while (!focusStop.IsCancellationRequested)
    {
        Native.GetWindowThreadProcessId(Native.GetForegroundWindow(), out uint owner);
        lock (focusLock)
            if (gamePids.Contains((int)owner)) tookFocus = true;
        Thread.Sleep(5);
    }
}) { IsBackground = true };
focusThread.Start();

void Check(bool ok, string what)
{
    Console.WriteLine($"{(ok ? "PASS" : "FAIL")}  {what}");
    if (!ok) failures++;
}

bool Until(Func<bool> done, int ms = 6000)
{
    for (var clock = Stopwatch.StartNew(); clock.ElapsedMilliseconds < ms; Thread.Sleep(10))
        if (done()) return true;
    return false;
}
bool UntilBeat(Func<bool> done, int ms = 6000)
{
    for (var clock = Stopwatch.StartNew(); clock.ElapsedMilliseconds < ms; Thread.Sleep(10))
    {
        if (block != IntPtr.Zero) Beat();
        if (done()) return true;
    }
    return false;
}

void Beat()
{
    beatValue = Environment.TickCount64;
    if (block != IntPtr.Zero) Marshal.WriteInt64(block, 8, beatValue);
}

void SleepHook()
{
    if (block != IntPtr.Zero) Marshal.WriteInt64(block, 8, 0);
}

void SetRequest(uint request)
{
    if (block != IntPtr.Zero) Marshal.WriteInt32(block, 16, (int)request);
}

void SetArea(float x, float y, float width, float height)
{
    if (block == IntPtr.Zero) return;
    Marshal.WriteInt32(block, 20, BitConverter.SingleToInt32Bits(x));
    Marshal.WriteInt32(block, 24, BitConverter.SingleToInt32Bits(y));
    Marshal.WriteInt32(block, 28, BitConverter.SingleToInt32Bits(width));
    Marshal.WriteInt32(block, 32, BitConverter.SingleToInt32Bits(height));
}

void SetLayerLimit(int limit)
{
    if (block != IntPtr.Zero) Marshal.WriteInt32(block, 36, limit);
}

const int RuleCountAt = 672, RulesAt = 688, RuleSize = 44;

void SetRules(params RuleState[] rules)
{
    if (block == IntPtr.Zero) return;
    for (int i = 0; i < rules.Length && i < 16; i++)
    {
        int at = RulesAt + i * RuleSize;
        Marshal.WriteInt32(block, at + 0, (int)rules[i].blend);
        Marshal.WriteInt32(block, at + 4, (int)rules[i].min_width);
        Marshal.WriteInt32(block, at + 8, (int)rules[i].max_width);
        Marshal.WriteInt32(block, at + 12, (int)rules[i].min_height);
        Marshal.WriteInt32(block, at + 16, (int)rules[i].max_height);
        Marshal.WriteInt32(block, at + 20, (int)rules[i].min_count);
        Marshal.WriteInt32(block, at + 24, (int)rules[i].max_count);
        Marshal.WriteInt32(block, at + 28, BitConverter.SingleToInt32Bits(rules[i].min_ratio));
        Marshal.WriteInt32(block, at + 32, (int)rules[i].when);
        Marshal.WriteInt32(block, at + 36, rules[i].layer);
        Marshal.WriteInt32(block, at + 40, (int)rules[i].starts);
    }
    // Last, so the DLL never reads a rule that is only half written.
    Marshal.WriteInt32(block, RuleCountAt, Math.Min(rules.Length, 16));
}

DepthBlockState Read()
{
    var state = Marshal.PtrToStructure<DepthBlockState>(block);
    if (state.candidates == null) state.candidates = Array.Empty<DepthCandidateState>();
    if (state.layer_depth == null) state.layer_depth = Array.Empty<float>();
    if (state.rules == null) state.rules = Array.Empty<RuleState>();
    return state;
}

Process Start()
{
    var p = Process.Start(new ProcessStartInfo(app) { RedirectStandardInput = true, RedirectStandardOutput = true, UseShellExecute = false });
    lock (focusLock) gamePids.Add(p.Id);
    p.StandardOutput.ReadLine();
    return p;
}

string Ask(Process p, string command)
{
    p.StandardInput.WriteLine(command);
    return p.StandardOutput.ReadLine();
}

void Quit(Process p)
{
    try { p.StandardInput.WriteLine("quit"); } catch { }
    if (!p.WaitForExit(3000)) p.Kill();
}

IntPtr OpenBlock(int processId)
{
    for (int i = 0; i < 300; i++)
    {
        IntPtr mapping = Native.OpenFileMappingW(Native.FILE_MAP_ALL_ACCESS, false, $"Local\\xrcade-depth-{processId}");
        if (mapping != IntPtr.Zero)
        {
            IntPtr view = Native.MapViewOfFile(mapping, Native.FILE_MAP_ALL_ACCESS, 0, 0, (UIntPtr)Marshal.SizeOf<DepthBlockState>());
            Native.CloseHandle(mapping);
            if (view != IntPtr.Zero) return view;
        }
        Thread.Sleep(10);
    }
    return IntPtr.Zero;
}

DepthCandidateState? Candidate(uint width)
{
    var state = Read();
    foreach (var c in state.candidates.Take((int)state.candidate_count))
        if (c.width == width) return c;
    return null;
}

// ---- shared texture receiver -----------------------------------------------------------------

unsafe IntPtr Vtable(IntPtr obj) => *(IntPtr*)obj;
unsafe int Release(IntPtr obj)
{
    if (obj == IntPtr.Zero) return 0;
    var fn = (delegate* unmanaged[Stdcall]<IntPtr, uint>)(*(IntPtr*)(Vtable(obj) + 2 * 8));
    return (int)fn(obj);
}

unsafe int QueryInterface(IntPtr obj, Guid iid, out IntPtr result)
{
    var fn = (delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)(*(IntPtr*)(Vtable(obj) + 0));
    IntPtr value;
    int hr = fn(obj, &iid, &value);
    result = value;
    return hr;
}

unsafe int CreateTexture2D(IntPtr device, ref TextureDesc desc, out IntPtr texture)
{
    var fn = (delegate* unmanaged[Stdcall]<IntPtr, TextureDesc*, IntPtr, IntPtr*, int>)(*(IntPtr*)(Vtable(device) + 5 * 8));
    fixed (TextureDesc* p = &desc)
    {
        IntPtr value;
        int hr = fn(device, p, IntPtr.Zero, &value);
        texture = value;
        return hr;
    }
}

unsafe int OpenSharedResource1(IntPtr device1, IntPtr handle, out IntPtr texture)
{
    var iid = new Guid("6f15aaf2-d208-4e89-9ab4-489535d34f9c");
    var fn = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, Guid*, IntPtr*, int>)(*(IntPtr*)(Vtable(device1) + 48 * 8));
    IntPtr value;
    int hr = fn(device1, handle, &iid, &value);
    texture = value;
    return hr;
}

unsafe void CopyResource(IntPtr context, IntPtr destination, IntPtr source)
{
    var fn = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, void>)(*(IntPtr*)(Vtable(context) + 47 * 8));
    fn(context, destination, source);
}

unsafe int Map(IntPtr context, IntPtr resource, uint subresource, out MappedSubresource mapped)
{
    var fn = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, uint, uint, MappedSubresource*, int>)(*(IntPtr*)(Vtable(context) + 14 * 8));
    MappedSubresource value;
    int hr = fn(context, resource, subresource, 1, 0, &value);
    mapped = value;
    return hr;
}

unsafe void Unmap(IntPtr context, IntPtr resource, uint subresource)
{
    var fn = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, void>)(*(IntPtr*)(Vtable(context) + 15 * 8));
    fn(context, resource, subresource);
}

IntPtr receiverDevice = IntPtr.Zero, receiverDevice1 = IntPtr.Zero, receiverContext = IntPtr.Zero;

void OpenReceiver()
{
    if (receiverDevice != IntPtr.Zero) return;
    int hr = Native.D3D11CreateDevice(IntPtr.Zero, 1, IntPtr.Zero, 0, IntPtr.Zero, 0, 7,
        out receiverDevice, out _, out receiverContext);
    if (hr < 0 || receiverDevice == IntPtr.Zero) throw new Exception($"D3D11CreateDevice failed 0x{hr:x8}");
    hr = QueryInterface(receiverDevice, new Guid("a04bfb29-08ef-43d6-a49c-a9bdbdcbe686"), out receiverDevice1);
    if (hr < 0) throw new Exception($"ID3D11Device1 missing 0x{hr:x8}");
}

Header ReadHeader(int processId)
{
    IntPtr mapping = Native.OpenFileMappingW(Native.FILE_MAP_READ, false, $"Local\\GpuCapture1_XrcadeDepth_{processId}");
    if (mapping == IntPtr.Zero) throw new Exception("sender header not open");
    try
    {
        IntPtr view = Native.MapViewOfFile(mapping, Native.FILE_MAP_READ, 0, 0, (UIntPtr)Marshal.SizeOf<Header>());
        if (view == IntPtr.Zero) throw new Exception("sender header view failed");
        try { return Marshal.PtrToStructure<Header>(view); }
        finally { Native.UnmapViewOfFile(view); }
    }
    finally { Native.CloseHandle(mapping); }
}

bool WaitHeader(out Header header, int ms = 6000)
{
    header = default;
    for (var clock = Stopwatch.StartNew(); clock.ElapsedMilliseconds < ms; Thread.Sleep(10))
    {
        Beat();
        try
        {
            var current = ReadHeader(pid);
            if (current.magic == 0x50435047 && current.generation > 0 && current.complete_slot >= 0
                && current.width > 0 && current.height > 0)
            {
                header = current;
                return true;
            }
        }
        catch { }
    }
    return false;
}

unsafe bool TryReadPixels(Header header, (int X, int Y)[] points, out byte[][] pixels)
{
    pixels = Array.Empty<byte[]>();
    OpenReceiver();
    IntPtr process = Native.OpenProcess(0x40, false, (int)header.sender_pid);
    if (process == IntPtr.Zero) return false;
    IntPtr localHandle = IntPtr.Zero, texture = IntPtr.Zero;
    try
    {
        int slot = header.complete_slot;
        if (slot < 0 || slot >= 6) return false;
        if (!Native.DuplicateHandle(process, (IntPtr)(long)header.slot_handle[slot], Native.GetCurrentProcess(),
                out localHandle, 0, false, 0x2))
            return false;
        int openHr = OpenSharedResource1(receiverDevice1, localHandle, out texture);
        if (openHr < 0) return false;
        var staging = new TextureDesc
        {
            Width = header.width, Height = header.height, MipLevels = 1, ArraySize = 1, Format = 28,
            SampleCount = 1, SampleQuality = 0, Usage = 3, BindFlags = 0, CPUAccessFlags = 0x20000, MiscFlags = 0
        };
        int createHr = CreateTexture2D(receiverDevice, ref staging, out IntPtr copy);
        if (createHr < 0) return false;
        try
        {
            CopyResource(receiverContext, copy, texture);
            int mapHr = Map(receiverContext, copy, 0, out var mapped);
            if (mapHr < 0) return false;
            try
            {
                var result = new List<byte[]>();
                foreach (var (x, y) in points)
                {
                    byte* p = (byte*)mapped.pData + y * mapped.RowPitch + x * 4;
                    result.Add(new[] { p[0], p[1], p[2], p[3] });
                }
                pixels = result.ToArray();
                return true;
            }
            finally { Unmap(receiverContext, copy, 0); }
        }
        finally { Release(copy); }
    }
    finally
    {
        if (localHandle != IntPtr.Zero) Native.CloseHandle(localHandle);
        Release(texture);
        Native.CloseHandle(process);
    }
}

bool CheckPlane(int width, int height, string what)
{
    if (!WaitHeader(out var header)) { Check(false, $"{what}: shared picture"); return false; }
    var xs = new[] { 10, width / 2, width - 10 };
    var points = xs.Select(x => (x, height / 2)).ToArray();
    if (!TryReadPixels(header, points, out var pixels)) { Check(false, $"{what}: shared picture opens"); return false; }
    bool ok = true;
    string detail = "";
    for (int i = 0; i < xs.Length; i++)
    {
        // The nearest of the pixel and its neighbours counts: here the one to the left.
        double nearness = 0.8 - 0.6 * (xs[i] - 0.5) / width;
        int expected = (int)Math.Round(nearness * 16777215.0);
        int actual = (pixels[i][0] << 16) | (pixels[i][1] << 8) | pixels[i][2];
        bool one = pixels[i][3] == 255 && Math.Abs(actual - expected) < 2500;
        ok &= one;
        detail += $" x{xs[i]} {actual}~{expected}";
    }
    Check(ok, $"{what}: nearness follows the slanted plane ({detail.Trim()})");
    return ok;
}

int widthNow = 0, heightNow = 0;
bool DepthFrame(bool reversed, string what)
{
    if (!UntilBeat(() => Read().status == (uint)DepthStatus.Sending && Read().width > 0 && Read().frames > 0, 8000))
    {
        Check(false, $"{what}: depth hook is sending");
        return false;
    }
    widthNow = (int)Read().width;
    heightNow = (int)Read().height;
    Check(Read().reversed == (reversed ? 1u : 0u), $"{what}: block says reversed={Read().reversed}");
    return CheckPlane(widthNow, heightNow, what);
}

// ---- main ------------------------------------------------------------------------------------

var game = Start();
var outcome = SerialHookInjector.Inject(game.Id, dll, out string message);
pid = game.Id;
Check(outcome is SerialHookInjector.Outcome.Injected or SerialHookInjector.Outcome.AlreadyLoaded,
    $"injected ({outcome}: {message})");

block = OpenBlock(pid);
Check(block != IntPtr.Zero, "block exists");
if (block == IntPtr.Zero) { Quit(game); return 1; }

Check(Until(() => Read().magic == 0x50454458 && Read().hook_ready == 1, 5000), "block magic and hooks ready");
Check(Read().version == 3, $"block version {Read().version} (want 3)");
Check(Read().status == (uint)DepthStatus.Sleeping, "heartbeat 0: Sleeping");

Beat();
Check(UntilBeat(() => Read().status == (uint)DepthStatus.Sending, 8000), "wake: Sending");
Check(UntilBeat(() => Read().candidate_count >= 2, 5000), "two depth buffers in candidates");
for (int i = 0; i < 70; i++) { Beat(); Thread.Sleep(10); }
var large = Candidate((uint)(widthNow != 0 ? widthNow : 600));
var small = Candidate(128);
Check(large.HasValue && small.HasValue, "large and small depth buffers are listed");
if (large.HasValue && small.HasValue)
{
    Check(large.Value.chosen == 1 && small.Value.chosen == 0,
        $"the large buffer is chosen although the small one has more draws ({small.Value.draws_per_frame:0.0} vs {large.Value.draws_per_frame:0.0})");
    Check(small.Value.draws_per_frame > large.Value.draws_per_frame * 1.5f, "the small buffer really has more draws");
}

int expectedLargeWidth = 600, expectedLargeHeight = 450;
Check(Read().width == expectedLargeWidth && Read().height == expectedLargeHeight,
    $"picture is the whole depth buffer ({Read().width}x{Read().height})");
DepthFrame(false, "normal depth");
Check(Read().source_format == 45, "D24S8 source format");
Check(Ask(game, "color") == "200 60 30 255", "the program still draws the right colour");

Check(Ask(game, "depth reversed") == "ok", "switch to reversed depth");
Check(UntilBeat(() => Read().reversed == 1 && Read().frames > 0, 5000), "reversed flag");
DepthFrame(true, "reversed depth");
Check(Ask(game, "color") == "200 60 30 255", "colour survives the reversed path");

Check(Ask(game, "format d32") == "ok", "switch to D32S8");
Check(UntilBeat(() => Read().source_format == 20 && Read().frames > 0, 5000), "D32S8 source format");
DepthFrame(true, "D32S8");
Check(Ask(game, "color") == "200 60 30 255", "colour survives the format switch");

Check(Ask(game, "format d24") == "ok", "back to D24S8");
Check(Ask(game, "depth normal") == "ok", "back to normal depth");
Check(UntilBeat(() => Read().source_format == 45 && Read().reversed == 0, 5000), "normal D24S8 again");

Check(Ask(game, "resize 1200 800") == "ok", "resize command");
Check(UntilBeat(() => Read().width == 900 && Read().height == 600, 8000), $"resized picture ({Read().width}x{Read().height})");
DepthFrame(false, "resized");
Check(Ask(game, "color") == "200 60 30 255", "colour survives the resize");

Check(Ask(game, "vtable on") == "ok", "another tool patches Present");
long otherBefore = long.Parse(Ask(game, "other"));
Thread.Sleep(300);
long otherAfter = long.Parse(Ask(game, "other"));
Check(otherAfter > otherBefore && Read().frames > 0, $"the other Present hook still sees calls ({otherBefore}->{otherAfter})");
Check(Ask(game, "vtable off") == "ok", "other Present hook removed");

// Engines draw the 3D view into equal buffers in turn, and the HUD into one that is never cleared.
Check(Ask(game, "engine on") == "ok", "three buffers in turn beside a busier HUD buffer");
SleepHook();
Check(Until(() => Read().status == (uint)DepthStatus.Sleeping, 3000), "asleep before the engine test");
Beat();
Check(UntilBeat(() => Candidate(1200) is { draws_per_frame: > 2.95f }, 5000), "the HUD buffer is seen with more draws");
var view3D = Candidate(900);
Check(view3D is { chosen: 1, draws_per_frame: > 0.9f and < 1.2f } && Candidate(1200)?.chosen == 0,
    $"the 3D buffers count as one and are chosen ({view3D?.draws_per_frame:0.0} draws)");
long engineStart = Read().frames;
var engineClock = Stopwatch.StartNew();
bool stayed = true;
while (engineClock.ElapsedMilliseconds < 1000)
{
    Beat();
    stayed &= Read().width == 900 && Read().status == (uint)DepthStatus.Sending;
    Thread.Sleep(5);
}
Check(stayed && Read().frames - engineStart > 40, $"every frame gives a picture of the 3D view ({Read().frames - engineStart} in a second)");
DepthFrame(false, "buffers in turn");
Check(Ask(game, "engine off") == "ok", "one buffer again");
Check(UntilBeat(() => Read().width == 900 && Read().status == (uint)DepthStatus.Sending, 3000), "still sending");

SleepHook();
Check(Until(() => Read().status == (uint)DepthStatus.Sleeping, 3000), "heartbeat stopped: Sleeping");
long framesAsleep = Read().frames;
Check(Until(() =>
{
    try { return ReadHeader(pid).generation == 0; } catch { return true; }
}, 3000), "sleep releases the shared textures");
Thread.Sleep(300);
Check(Read().frames == framesAsleep, "sleep stops sending pictures");

Beat();
Check(UntilBeat(() => Read().status == (uint)DepthStatus.Sending && Read().frames > framesAsleep, 8000), "wake again: Sending");
Check(Read().width == 900 && Read().height == 600, "wake keeps the resized picture");
DepthFrame(false, "after waking");
Quit(game);
Native.UnmapViewOfFile(block);
block = IntPtr.Zero;

// The other order: a Present vtable patch already in place before the DLL loads.
game = Start();
pid = game.Id;
Check(Ask(game, "vtable on") == "ok", "second run: Present patched first");
outcome = SerialHookInjector.Inject(game.Id, dll, out message);
Check(outcome is SerialHookInjector.Outcome.Injected or SerialHookInjector.Outcome.AlreadyLoaded,
    $"second run injected ({outcome})");
block = OpenBlock(pid);
Check(block != IntPtr.Zero && UntilBeat(() => Read().hook_ready == 1, 5000), "second run hooks ready");
Beat();
Check(UntilBeat(() => Read().status == (uint)DepthStatus.Sending, 8000), "second run sends");
Check(long.Parse(Ask(game, "other")) > 0, "second run: the vtable hook still sees Present");
Check(UntilBeat(() => Read().candidate_count >= 1, 3000), "second run finds a depth buffer");
Check(Ask(game, "color") == "200 60 30 255", "second run still draws the right colour");
Quit(game);
Native.UnmapViewOfFile(block);
block = IntPtr.Zero;

// ---- layers ----------------------------------------------------------------------------------

bool Near(byte[] pixel, int r, int g, int b, int tolerance)
{
    return Math.Abs(pixel[0] - r) <= tolerance && Math.Abs(pixel[1] - g) <= tolerance
        && Math.Abs(pixel[2] - b) <= tolerance;
}

int[] WindowPixel(string text) => text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(int.Parse).ToArray();

game = Start();
pid = game.Id;
outcome = SerialHookInjector.Inject(game.Id, dll, out message);
Check(outcome is SerialHookInjector.Outcome.Injected or SerialHookInjector.Outcome.AlreadyLoaded,
    $"layers run injected ({outcome})");
block = OpenBlock(pid);
Check(block != IntPtr.Zero && UntilBeat(() => Read().hook_ready == 1, 5000), "layers run hooks ready");
Beat();
Check(Ask(game, "scene layers") == "ok", "layer scene");

string[] windowBefore = { Ask(game, "pixel 400 300"), Ask(game, "pixel 540 320"), Ask(game, "pixel 310 210"),
    Ask(game, "pixel 210 160"), Ask(game, "pixel 50 50") };

SetArea(0.25f, 0.25f, 0.5f, 0.5f);
SetLayerLimit(8);
SetRequest(1);
bool layersSending = UntilBeat(() =>
{
    var state = Read();
    return state.status == (uint)DepthStatus.Sending && state.layer_count == 5
        && state.tile_width == 400 && state.tile_height == 300;
}, 12000);
var layerState = Read();
Check(layersSending, $"layers: five tiles of the area ({layerState.layer_count} layers, {layerState.tile_width}x{layerState.tile_height})");

if (layersSending)
{
    Thread.Sleep(200);
    Beat();
    var state = Read();
    int n = (int)state.layer_count, columns = (int)state.layer_columns;
    int tileWidth = (int)state.tile_width, tileHeight = (int)state.tile_height;
    var depths = state.layer_depth.Take(n).ToArray();
    bool ordered = n > 1 && depths[0] > 0.99f && depths[n - 1] < 0.01f;
    for (int k = 0; k + 1 < n; k++) ordered &= depths[k] >= depths[k + 1];
    Check(ordered, $"layers: depth runs from 1 at the back to 0 at the glass ({string.Join(",", depths.Select(d => d.ToString("0.00")))})");
    Check(columns == 2 && tileWidth == 400 && tileHeight == 300, $"layers: atlas geometry ({columns} columns, {tileWidth}x{tileHeight})");

    var local = new[] { (X: 200, Y: 150), (X: 340, Y: 170), (X: 110, Y: 60), (X: 10, Y: 10) };
    var points = new List<(int X, int Y)>();
    foreach (var point in local)
        for (int k = 0; k < n; k++)
            points.Add(((k % columns) * tileWidth + point.X, (k / columns) * tileHeight + point.Y));
    if (WaitHeader(out var layerHeader) && TryReadPixels(layerHeader, points.ToArray(), out var atlas))
    {
        byte[] At(int point, int layer) => atlas[point * n + layer];

        var background = At(0, 0);
        Check(background[3] > 250 && Near(background, 40, 92, 158, 2),
            $"layers: background tile shows the backdrop behind a sprite ({background[0]} {background[1]} {background[2]})");

        var veil = At(0, 1);
        Check(veil[0] <= 2 && veil[1] <= 2 && veil[2] <= 2 && veil[3] >= 125 && veil[3] <= 130,
            $"layers: veil tile is half-transparent black ({veil[3]}/255, colour {veil[0]} {veil[1]} {veil[2]})");

        var first = At(0, 2);
        var firstOutside = At(3, 2);
        Check(first[3] > 250 && Near(first, 230, 40, 40, 3), $"layers: first sprite is opaque in its tile ({first[3]}/255)");
        Check(firstOutside[3] <= 1, $"layers: first sprite tile is empty outside it (alpha {firstOutside[3]}/255)");

        var second = At(1, 3);
        Check(second[3] > 250 && Near(second, 40, 80, 220, 3), $"layers: second sprite is opaque in its tile ({second[3]}/255)");

        string[] windowAfter = { Ask(game, "pixel 400 300"), Ask(game, "pixel 540 320"), Ask(game, "pixel 310 210"),
            Ask(game, "pixel 210 160"), Ask(game, "pixel 50 50") };
        bool unchanged = windowBefore.SequenceEqual(windowAfter);
        Check(unchanged, "layers: the game's own picture is unchanged");

        var windows = new[] { windowAfter[0], windowAfter[1], windowAfter[2], windowAfter[3] };
        bool composite = true;
        string detail = "";
        for (int point = 0; point < windows.Length; point++)
        {
            double r = 0, g = 0, b = 0;
            for (int k = 0; k < n; k++)
            {
                var tile = At(point, k);
                double alpha = tile[3] / 255.0;
                r = tile[0] / 255.0 + r * (1 - alpha);
                g = tile[1] / 255.0 + g * (1 - alpha);
                b = tile[2] / 255.0 + b * (1 - alpha);
            }
            var expected = WindowPixel(windows[point]);
            bool one = Math.Abs(r * 255 - expected[0]) <= 3 && Math.Abs(g * 255 - expected[1]) <= 3
                && Math.Abs(b * 255 - expected[2]) <= 3;
            composite &= one;
            detail += $" {Math.Round(r * 255)}/{expected[0]},{Math.Round(g * 255)}/{expected[1]},{Math.Round(b * 255)}/{expected[2]}";
        }
        Check(composite, $"layers: tiles composited back to front give the window ({detail.Trim()})");
    }
    else
    {
        Check(false, "layers: atlas pixels open");
    }
}

Check(Ask(game, "second on") == "ok", "a second window presents too");
long framesBefore = Read().frames;
bool layersLost = UntilBeat(() => Read().layer_count != 5 || Read().status != (uint)DepthStatus.Sending, 1500);
long framesSent = Read().frames - framesBefore;
Check(!layersLost && framesSent > 45, $"layers: a second window does not disturb them ({framesSent} pictures in 1.5 s)");
Check(Ask(game, "second off") == "ok", "the second window stops");

Check(Ask(game, "scene halves") == "ok", "two-player halves scene");
SetRules();
SetLayerLimit(8);
SetRequest(2);
bool halvesSending = UntilBeat(() =>
{
    var state = Read();
    return state.status == (uint)DepthStatus.Sending && state.sent_kind == 1 && state.rules_active == 0
        && state.layer_count == 4 && state.tile_width == 400 && state.tile_height == 300;
}, 12000);
Check(halvesSending,
    $"halves: four layers, each half its own stack ({Read().layer_count} layers, active {Read().rules_active})");

if (halvesSending)
{
    Thread.Sleep(200);
    Beat();
    var state = Read();
    int n = (int)state.layer_count, columns = (int)state.layer_columns;
    int tileWidth = (int)state.tile_width, tileHeight = (int)state.tile_height;
    var leftBg = (X: 10, Y: 10);
    var rightBg = (X: 390, Y: 10);
    var leftA = (X: 64, Y: 60);
    var rightA = (X: 264, Y: 60);
    var leftB = (X: 152, Y: 108);
    var rightB = (X: 352, Y: 108);
    var leftBar = (X: 100, Y: 204);
    var rightBar = (X: 300, Y: 204);
    var local = new[] { leftBg, rightBg, leftA, rightA, leftB, rightB, leftBar, rightBar };
    var points = new List<(int X, int Y)>();
    foreach (var point in local)
        for (int k = 0; k < n; k++)
            points.Add(((k % columns) * tileWidth + point.X, (k / columns) * tileHeight + point.Y));
    if (WaitHeader(out var halvesHeader) && TryReadPixels(halvesHeader, points.ToArray(), out var halvesAtlas))
    {
        byte[] At(int point, int layer) => halvesAtlas[point * n + layer];

        var depths = state.layer_depth.Take(n).ToArray();
        Check(depths[0] > 0.99f && Math.Abs(depths[1] - 0.4f) < 0.001f
            && Math.Abs(depths[2] - 0.2f) < 0.001f && depths[3] < 0.001f,
            $"halves: depth runs from 1 at the back to 0 at the glass ({string.Join(",", depths.Select(d => d.ToString("0.00")))})");

        Check(At(0, 0)[3] > 250 && Near(At(0, 0), 40, 92, 158, 2)
            && At(1, 0)[3] > 250 && Near(At(1, 0), 40, 92, 158, 2),
            "halves: both halves put the backdrop in layer 0");
        Check(At(2, 1)[3] > 250 && Near(At(2, 1), 230, 40, 40, 3)
            && At(3, 1)[3] > 250 && Near(At(3, 1), 230, 40, 40, 3),
            "halves: both halves put the first sprite in layer 1");
        Check(At(4, 2)[3] > 250 && Near(At(4, 2), 40, 80, 220, 3)
            && At(5, 2)[3] > 250 && Near(At(5, 2), 40, 80, 220, 3),
            "halves: both halves put the second sprite in layer 2");
        Check(At(6, 3)[3] > 250 && Near(At(6, 3), 66, 156, 173, 4)
            && At(7, 3)[3] > 250 && Near(At(7, 3), 66, 156, 173, 4),
            "halves: a draw over both halves is layer 3 on both");
        bool noStray = true;
        for (int point = 2; point < local.Length; point++)
        {
            int expectedLayer = 1 + (point - 2) / 2;
            for (int k = 1; k < n; k++)
                if (k != expectedLayer && At(point, k)[3] > 1) noStray = false;
        }
        Check(noStray, "halves: each part appears on the same single layer on both sides");
        Check(At(0, 1)[3] <= 1 && At(0, 2)[3] <= 1 && At(0, 3)[3] <= 1
            && At(1, 1)[3] <= 1 && At(1, 2)[3] <= 1 && At(1, 3)[3] <= 1,
            "halves: the sprites do not leak into the empty part of the tiles");

        bool composite = true;
        string detail = "";
        for (int point = 0; point < local.Length; point++)
        {
            double r = 0, g = 0, b = 0;
            for (int k = 0; k < n; k++)
            {
                var tile = At(point, k);
                double alpha = tile[3] / 255.0;
                r = tile[0] / 255.0 + r * (1 - alpha);
                g = tile[1] / 255.0 + g * (1 - alpha);
                b = tile[2] / 255.0 + b * (1 - alpha);
            }
            var expected = WindowPixel(Ask(game, $"pixel {local[point].X + 200} {local[point].Y + 150}"));
            bool one = Math.Abs(r * 255 - expected[0]) <= 3 && Math.Abs(g * 255 - expected[1]) <= 3
                && Math.Abs(b * 255 - expected[2]) <= 3;
            composite &= one;
            detail += $" {Math.Round(r * 255)}/{expected[0]},{Math.Round(g * 255)}/{expected[1]},{Math.Round(b * 255)}/{expected[2]}";
        }
        Check(composite, $"halves: layers composited back to front give the flat picture ({detail.Trim()})");
    }
    else
    {
        Check(false, "halves: atlas pixels open");
    }
}

Check(Ask(game, "scene overlap") == "ok", "overlap scene");
SetRules();
SetLayerLimit(8);
SetRequest(1);
bool overlapSending = UntilBeat(() =>
{
    var state = Read();
    return state.status == (uint)DepthStatus.Sending && state.sent_kind == 1 && state.rules_active == 0
        && state.layer_count == 3 && state.tile_width == 400 && state.tile_height == 300;
}, 12000);
Check(overlapSending,
    $"overlap: three learned layers without rules ({Read().layer_count} layers, active {Read().rules_active})");

if (overlapSending)
{
    Thread.Sleep(200);
    Beat();
    var state = Read();
    int n = (int)state.layer_count, columns = (int)state.layer_columns;
    int tileWidth = (int)state.tile_width, tileHeight = (int)state.tile_height;
    var local = new[] { (X: 24, Y: 210), (X: 24, Y: 30), (X: 120, Y: 210), (X: 200, Y: 150) };
    var points = new List<(int X, int Y)>();
    foreach (var point in local)
        for (int k = 0; k < n; k++)
            points.Add(((k % columns) * tileWidth + point.X, (k / columns) * tileHeight + point.Y));
    if (WaitHeader(out var overlapHeader) && TryReadPixels(overlapHeader, points.ToArray(), out var overlapAtlas))
    {
        byte[] At(int point, int layer) => overlapAtlas[point * n + layer];

        var backgroundPixel = At(0, 0);
        Check(backgroundPixel[3] > 250 && Near(backgroundPixel, 40, 92, 158, 2),
            "overlap: the backdrop is layer 0");

        var below = At(1, 1);
        Check(below[3] > 250 && Near(below, 20, 199, 61, 3),
            "overlap: the shared signature is layer 1 before the panel");

        var panel = At(2, 2);
        Check(panel[3] > 250 && Near(panel, 230, 40, 40, 3), "overlap: the panel is layer 2");

        var onTop = At(3, 2);
        Check(onTop[3] > 250 && Near(onTop, 20, 199, 61, 3),
            $"overlap: the shared signature over the panel is in layer 2 ({onTop[0]} {onTop[1]} {onTop[2]})");
        Check(At(3, 1)[3] <= 1, "overlap: it is not left behind in layer 1");

        var windowPixels = local.Select(p => WindowPixel(Ask(game, $"pixel {p.X + 200} {p.Y + 150}"))).ToArray();
        bool composite = true;
        string detail = "";
        for (int point = 0; point < local.Length; point++)
        {
            double r = 0, g = 0, b = 0;
            for (int k = 0; k < n; k++)
            {
                var tile = At(point, k);
                double alpha = tile[3] / 255.0;
                r = tile[0] / 255.0 + r * (1 - alpha);
                g = tile[1] / 255.0 + g * (1 - alpha);
                b = tile[2] / 255.0 + b * (1 - alpha);
            }
            var expected = windowPixels[point];
            bool one = Math.Abs(r * 255 - expected[0]) <= 2 && Math.Abs(g * 255 - expected[1]) <= 2
                && Math.Abs(b * 255 - expected[2]) <= 2;
            composite &= one;
            detail += $" {Math.Round(r * 255)}/{expected[0]},{Math.Round(g * 255)}/{expected[1]},{Math.Round(b * 255)}/{expected[2]}";
        }
        Check(composite, $"overlap: the layers composited back to front give the flat picture ({detail.Trim()})");
    }
    else
    {
        Check(false, "overlap: atlas pixels open");
    }
}

Check(Ask(game, "scene late") == "ok", "late scene");
Check(Ask(game, "late off") == "ok", "the late quad starts outside the area");
SetLayerLimit(8);
SetRequest(1);
Thread.Sleep(2500);
Check(Ask(game, "late split") == "ok", "the late scene gets a new background");
bool lateSplit = UntilBeat(() =>
{
    var state = Read();
    return state.status == (uint)DepthStatus.Sending && state.sent_kind == 1 && state.rules_active == 0
        && state.layer_count == 2 && state.tile_width == 400 && state.tile_height == 300;
}, 12000);
Check(lateSplit,
    $"late: the split leaves out the draw that measured nothing ({Read().layer_count} layers)");

if (lateSplit)
{
    Check(Ask(game, "late on") == "ok", "the late quad moves into the area");
    Thread.Sleep(300);
    Beat();
    var state = Read();
    int n = (int)state.layer_count, columns = (int)state.layer_columns;
    int tileWidth = (int)state.tile_width, tileHeight = (int)state.tile_height;
    var local = new[] { (X: 10, Y: 10), (X: 60, Y: 110), (X: 140, Y: 110) };
    var points = new List<(int X, int Y)>();
    foreach (var point in local)
        for (int k = 0; k < n; k++)
            points.Add(((k % columns) * tileWidth + point.X, (k / columns) * tileHeight + point.Y));
    if (WaitHeader(out var lateHeader) && TryReadPixels(lateHeader, points.ToArray(), out var lateAtlas))
    {
        byte[] At(int point, int layer) => lateAtlas[point * n + layer];

        var backgroundPixel = At(0, 0);
        Check(backgroundPixel[3] > 250 && Near(backgroundPixel, 40, 92, 158, 2),
            "late: the backdrop is layer 0");

        var panel = At(1, n - 1);
        Check(panel[3] > 180 && !Near(panel, 40, 92, 158, 3),
            $"late: the sprite holds the top layer ({panel[0]} {panel[1]} {panel[2]} {panel[3]})");

        var onTop = At(2, n - 1);
        Check(onTop[3] > 1 && onTop[2] > onTop[0],
            $"late: the blue quad is in the top layer ({onTop[0]} {onTop[1]} {onTop[2]} {onTop[3]})");
        var belowTile = At(2, 0);
        Check(belowTile[3] <= 1 || Near(belowTile, 40, 92, 158, 3),
            $"late: the quad is not left in layer 0 ({belowTile[0]} {belowTile[1]} {belowTile[2]})");

        var windowPixels = local.Select(p => WindowPixel(Ask(game, $"pixel {p.X + 200} {p.Y + 150}"))).ToArray();
        bool composite = true;
        string detail = "";
        for (int point = 0; point < local.Length; point++)
        {
            double r = 0, g = 0, b = 0;
            for (int k = 0; k < n; k++)
            {
                var tile = At(point, k);
                double alpha = tile[3] / 255.0;
                r = tile[0] / 255.0 + r * (1 - alpha);
                g = tile[1] / 255.0 + g * (1 - alpha);
                b = tile[2] / 255.0 + b * (1 - alpha);
            }
            var expected = windowPixels[point];
            bool one = Math.Abs(r * 255 - expected[0]) <= 2 && Math.Abs(g * 255 - expected[1]) <= 2
                && Math.Abs(b * 255 - expected[2]) <= 2;
            composite &= one;
            detail += $" {Math.Round(r * 255)}/{expected[0]},{Math.Round(g * 255)}/{expected[1]},{Math.Round(b * 255)}/{expected[2]}";
        }
        Check(composite, $"late: the layers composited back to front give the flat picture ({detail.Trim()})");
    }
    else
    {
        Check(false, "late: atlas pixels open");
    }
}

Check(Ask(game, "scene rules") == "ok", "rule scene");
SetRules(
    new RuleState { blend = 3, min_width = 64, max_width = 64, min_height = 64, max_height = 64, layer = 1, starts = 1 },
    new RuleState { blend = 1, when = 2, layer = -1 },
    new RuleState { blend = 2, when = 2, layer = 4 },
    new RuleState { blend = 0, min_width = 64, max_width = 64, min_height = 64, max_height = 64, when = 2, layer = 2 });
SetLayerLimit(5);
SetRequest(1);
bool rulesSending = UntilBeat(() =>
{
    var state = Read();
    return state.status == (uint)DepthStatus.Sending && state.layer_count == 5 && state.rules_active == 1
        && state.plan_id > 0 && state.tile_width == 400 && state.tile_height == 300;
}, 12000);
Check(rulesSending, $"rules: five tiles once the start is seen ({Read().layer_count} layers, active {Read().rules_active})");

if (rulesSending)
{
    Thread.Sleep(150);
    Beat();
    var state = Read();
    var depths = state.layer_depth.Take(5).ToArray();
    Check(depths[0] > 0.99f && Math.Abs(depths[1] - 0.15f) < 0.001f && Math.Abs(depths[2] - 0.10f) < 0.001f
        && Math.Abs(depths[3] - 0.05f) < 0.001f && depths[4] < 0.001f,
        $"rules: depths are 1, 0.15, 0.10, 0.05 and 0 ({string.Join(",", depths.Select(d => d.ToString("0.00")))})");
    Check(state.layer_columns == 2 && state.sent_kind == 1,
        $"rules: atlas geometry and kind ({state.layer_columns} columns, kind {state.sent_kind})");

    var local = new[] { (X: 10, Y: 10), (X: 200, Y: 150), (X: 80, Y: 60), (X: 80, Y: 240), (X: 320, Y: 240) };
    var points = new List<(int X, int Y)>();
    foreach (var point in local)
        for (int k = 0; k < 5; k++)
            points.Add(((k % 2) * 400 + point.X, (k / 2) * 300 + point.Y));
    if (WaitHeader(out var ruleHeader) && TryReadPixels(ruleHeader, points.ToArray(), out var ruleAtlas))
    {
        byte[] At(int point, int layer) => ruleAtlas[point * 5 + layer];

        var background = At(0, 0);
        Check(background[3] > 250 && Near(background, 40, 92, 158, 2), "rules: the backdrop is layer 0");

        var ring = At(1, 1);
        Check(ring[3] > 250 && Near(ring, 230, 40, 40, 3), "rules: the start is layer 1");
        Check(At(0, 1)[3] <= 1, "rules: the start tile is empty beside the sprite");

        var addition = At(2, 2);
        Check(addition[3] > 250 && Near(addition, 45, 110, 94, 6), "rules: the additive draw is layer 2");
        Check(At(0, 2)[3] <= 1, "rules: the additive tile is empty beside the quad");

        var smallPremult = At(3, 3);
        Check(smallPremult[3] > 250 && Near(smallPremult, 40, 80, 220, 3),
            $"rules: an unmatched premultiplied draw is layer 3 ({smallPremult[0]} {smallPremult[1]} {smallPremult[2]} {smallPremult[3]})");

        var sprite = At(4, 4);
        Check(sprite[3] > 250 && Near(sprite, 230, 40, 40, 3), "rules: an opaque draw after the start stays");
        var veil = At(0, 4);
        Check(veil[3] > 250 && Near(veil, 20, 46, 79, 6), "rules: the veil and its backdrop are layer 4");
    }
    else
    {
        Check(false, "rules: atlas pixels open");
    }
}

Check(Ask(game, "scene depth") == "ok", "back to the depth scene");
SetRequest(0);
Check(UntilBeat(() => Read().status == (uint)DepthStatus.Sending && Read().width == 600 && Read().height == 450, 10000),
    $"depth again after layers ({Read().width}x{Read().height})");
DepthFrame(false, "depth after layers");
Check(Ask(game, "color") == "200 60 30 255", "depth scene colour after layers");
Quit(game);

focusStop.Cancel();
focusThread.Join(500);
bool stolen = false;
lock (focusLock) stolen = tookFocus;
Check(!stolen, "the test windows did not take the focus");
Console.WriteLine(failures == 0 ? "All checks passed" : $"{failures} checks FAILED");
return failures == 0 ? 0 : 1;

// ---- layouts ---------------------------------------------------------------------------------

enum DepthStatus : uint { Sleeping = 0, Looking = 1, Sending = 2, NotFound = 3, Unsupported = 4, Failed = 5 }

[StructLayout(LayoutKind.Sequential)]
struct DepthCandidateState
{
    public uint width, height, format, samples;
    public float draws_per_frame, clear_depth;
    public uint chosen, reserved;
}

[StructLayout(LayoutKind.Sequential)]
struct DepthBlockState
{
    public uint magic, version;
    public long heartbeat_ms;
    public uint request;
    public float area_x, area_y, area_width, area_height;
    public uint layer_limit;
    public uint status, hook_ready, width, height, source_format, reversed;
    public long frames;
    public uint candidate_count, cost_ns;
    public uint layer_count, layer_columns, tile_width, tile_height;
    [MarshalAs(UnmanagedType.ByValArray, SizeConst = 16)] public float[] layer_depth;
    [MarshalAs(UnmanagedType.ByValArray, SizeConst = 16)] public DepthCandidateState[] candidates;
    public uint rule_count;
    public uint sent_kind, plan_id, rules_active;
    [MarshalAs(UnmanagedType.ByValArray, SizeConst = 16)] public RuleState[] rules;
}

[StructLayout(LayoutKind.Sequential)]
struct RuleState
{
    public uint blend, min_width, max_width, min_height, max_height, min_count, max_count;
    public float min_ratio;
    public uint when;
    public int layer;
    public uint starts;
}

[StructLayout(LayoutKind.Sequential)]
struct Luid { public uint LowPart; public int HighPart; }

[StructLayout(LayoutKind.Sequential)]
struct Header
{
    public uint magic, version;
    public int generation;
    public uint width, height, dxgi_format, slot_count;
    public Luid adapter_luid;
    public uint sender_pid;
    [MarshalAs(UnmanagedType.ByValArray, SizeConst = 6)] public ulong[] slot_handle;
    public ulong write_fence_handle, read_fence_handle;
    [MarshalAs(UnmanagedType.ByValArray, SizeConst = 6)] public long[] slot_write_value;
    [MarshalAs(UnmanagedType.ByValArray, SizeConst = 6)] public long[] slot_read_value;
    public long read_fence_next;
    public int latest_slot, complete_slot, reader_mask;
    public long frame, publish_qpc, sender_hook_ns_avg, skipped_frames;
    public int reader_cpu_sync;
}

[StructLayout(LayoutKind.Sequential)]
struct TextureDesc
{
    public uint Width, Height, MipLevels, ArraySize, Format, SampleCount, SampleQuality;
    public uint Usage, BindFlags, CPUAccessFlags, MiscFlags;
}

[StructLayout(LayoutKind.Sequential)]
struct MappedSubresource
{
    public IntPtr pData;
    public uint RowPitch, DepthPitch;
}

static class Native
{
    public const uint FILE_MAP_ALL_ACCESS = 0xF001F, FILE_MAP_READ = 4;

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    public static extern IntPtr OpenFileMappingW(uint access, bool inherit, string name);
    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern IntPtr MapViewOfFile(IntPtr mapping, uint access, uint offsetHigh, uint offsetLow, UIntPtr size);
    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern bool UnmapViewOfFile(IntPtr view);
    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern bool CloseHandle(IntPtr handle);
    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern bool DuplicateHandle(IntPtr source, IntPtr handle, IntPtr target, out IntPtr duplicate,
        uint access, bool inherit, uint options);
    [DllImport("kernel32.dll")] public static extern IntPtr GetCurrentProcess();
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);

    [DllImport("d3d11.dll")]
    public static extern int D3D11CreateDevice(IntPtr adapter, uint driverType, IntPtr software, uint flags,
        IntPtr levels, uint levelCount, uint sdk, out IntPtr device, out uint featureLevel, out IntPtr context);
}
