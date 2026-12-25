using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using Xrcade.InStore;
using Xrcade.Serial;

const int DelayMs = 30, Port = 45877;
string root = AppContext.BaseDirectory;
while (!File.Exists(Path.Combine(root, "project.godot")))
    root = Path.GetDirectoryName(root) ?? throw new DirectoryNotFoundException("run it inside the repository");
string app = Path.Combine(root, "native/relay_hook/build/Release/relay_test_app.exe"), dll = Path.GetFullPath(Path.Combine(root, "native/relay_hook/bin/xrcade_relay_hook.dll"));

int failed = 0;
void Check(bool ok, string what)
{
    Console.WriteLine((ok ? "ok    " : "FAIL  ") + what);
    failed += ok ? 0 : 1;
}

using (var bare = Process.Start(new ProcessStartInfo(app.Replace("relay_test_app", "relay_bare_app")) { UseShellExecute = false }))
{
    using var block = new RelayBlock(bare.Id, 0x0404, true);
    Thread.Sleep(300);
    SerialHookInjector.Inject(bare.Id, dll, out string message);
    Check(block.Ready, "a program that has not asked for its address yet takes the hook " + message);
    bare.Kill();
}

using (var single = Process.Start(new ProcessStartInfo(app, new[] { (Port + 10).ToString(), "3", "Single" }) { UseShellExecute = false, RedirectStandardOutput = true }))
{
    using var block = new RelayBlock(single.Id, 0x0505, false);
    Thread.Sleep(300);
    SerialHookInjector.Inject(single.Id, dll, out string message);
    string said = single.StandardOutput.ReadToEnd();
    Check(block.Ready && said.Contains("own 10.77.5.5") && said.Contains("own tcp port reached") && said.Contains("own udp port reached") && !said.Contains("failed"),
        "one game on this PC reaches its own ports at 127.0.0.1 " + message);
}

var way = new List<(long Due, int From, int To, byte[] Data)>();
var machines = new List<Machine>();
long clock() => Environment.TickCount64;

foreach (ushort number in new ushort[] { 0x0101, 0x0202, 0x0383 })
{
    int player = machines.Count + 1;
    var start = new ProcessStartInfo(app) { RedirectStandardOutput = true, UseShellExecute = false };
    foreach (string argument in new[] { Port.ToString(), "9", "Machine" + player })
        start.ArgumentList.Add(argument);
    var process = Process.Start(start);
    var block = new RelayBlock(process.Id, number, true);
    var outcome = SerialHookInjector.Inject(process.Id, dll, out string message);
    for (int i = 0; i < 100 && outcome == SerialHookInjector.Outcome.NotReady; i++)
    {
        Thread.Sleep(5);
        outcome = SerialHookInjector.Inject(process.Id, dll, out message);
    }
    Check(outcome == SerialHookInjector.Outcome.Injected && block.Ready, $"machine {player} takes the hook {message}");
    var machine = new Machine(process, block);
    machine.Relay = new GameRelay(number, (to, reliable, write) =>
    {
        using var stream = new MemoryStream();
        write(new BinaryWriter(stream));
        foreach (int other in Enumerable.Range(1, 3).Where(p => p != player && (to == 0 || p == to)))
            way.Add((clock() + DelayMs, player, other, stream.ToArray()));
    }, text => Console.WriteLine($"      {player}: {text}"));
    process.OutputDataReceived += (_, line) =>
    {
        if (line.Data != null)
            lock (machine.Lines) machine.Lines.Add(line.Data);
    };
    process.BeginOutputReadLine();
    machines.Add(machine);
}

var ports = new HashSet<GamePort>();
var time = Stopwatch.StartNew();
double worst = 0;
while (machines.Any(m => !m.Process.HasExited) && time.Elapsed.TotalSeconds < 20)
{
    double before = time.Elapsed.TotalMilliseconds;
    foreach (var machine in machines)
    {
        machine.Block.Beat();
        if (machine.Block.TryReadPorts(ports))
            machine.Relay.SetPorts(ports);
        machine.Relay.Update();
    }
    while (way.Count > 0 && way[0].Due <= clock())
    {
        var (_, from, to, data) = way[0];
        way.RemoveAt(0);
        machines[to - 1].Relay.Take(from, new BinaryReader(new MemoryStream(data)));
    }
    if (time.Elapsed.TotalSeconds > 4)
        worst = Math.Max(worst, time.Elapsed.TotalMilliseconds - before);
    Thread.Sleep(5);
}

for (int i = 0; i < 3; i++)
{
    machines[i].Process.WaitForExit(5000);
    string[] lines;
    lock (machines[i].Lines) lines = machines[i].Lines.ToArray();
    string own = new[] { "10.77.1.1", "10.77.2.2", "10.77.3.131" }[i];
    Check(lines.FirstOrDefault() == "own " + own, $"machine {i + 1} believes to be {own}");
    Check(lines.Contains("own tcp port reached") && lines.Contains("own udp port reached"), "it reaches its own ports at 127.0.0.1");
    Check(lines.Count(l => l.StartsWith("found")) == 2 - i, $"it finds {2 - i} machines with a higher address");
    Check(lines.Count(l => l.StartsWith("joined by")) == i, $"it is joined by {i}, from their addresses");
    Check(lines.Count(l => l.StartsWith("ended") && l.EndsWith("after 200 lines")) == 2, "both connections carry everything and end in order");
    Check(lines.Count(l => l.StartsWith("answered")) == 2 - i, "answers find their way back");
    int still = lines.Count(l => l.StartsWith("still answered"));
    Check(still == (i == 0 ? 2 : 0), i == 0 ? "it is answered without a port that others can reach" : "it keeps its ports");
    string[] odd = lines.Where(l => l.Contains("failed") || l.Contains("differs") || l.Contains("myself") || l.Contains("wrong") || l.Contains("broken")).ToArray();
    Check(odd.Length == 0 && lines.LastOrDefault() == "done", "nothing went wrong " + string.Join("; ", odd.Take(4)));
}
Console.WriteLine($"      the relay needed at most {worst:0.0} ms at once for three machines");
foreach (var machine in machines)
    machine.Relay.Dispose();
Console.WriteLine(failed == 0 ? "PASS" : $"FAILED: {failed}");
return failed;

sealed record Machine(Process Process, RelayBlock Block)
{
    public GameRelay Relay;
    public readonly List<string> Lines = new();
}
