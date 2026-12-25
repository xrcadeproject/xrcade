using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading;
using Xrcade.Play;

int failed = 0;
void Check(bool ok, string what)
{
    if (ok)
        return;
    failed++;
    Console.WriteLine("FAIL  " + what);
}

// ---- pictures over the internet -----------------------------------------
{
    var flow = new PictureFlow();
    Check(flow.WantsKey && !flow.Next(false, out _), "somebody new waits for a picture that starts anew");
    Check(flow.Next(true, out uint number) && number == 1, "and gets it");
    int sent = 1;
    while (sent < 1000 && flow.Next(false, out number))
        sent++;
    Check(sent is > 30 and < 60 && flow.Pauses == 1, $"without an answer it pauses, after {sent}");
    Check(!flow.WantsKey && !flow.Next(true, out _), "no new start while old pictures are on the way");
    flow.Seen(5000);
    Check(flow.OnTheWay == sent, "an answer to a picture that was never sent does not count");
    flow.Seen(number: (uint)sent);
    Check(flow.WantsKey && flow.Next(true, out number) && number == sent + 1, "it goes on when the player has caught up");
    for (int i = 0; i < 500; i++)
    {
        Check(flow.Next(false, out number), "a delay of 12 pictures does not pause");
        flow.Seen(number - 12);
    }
}

// ---- input ---------------------------------------------------------------
{
    // Fast tapping through a network that loses 30 % and swaps packets: every tap has to arrive, in order.
    var random = new Random(7);
    var sender = new InputSender();
    var receiver = new InputReceiver();
    var sent = new List<CabinetInput>();
    var got = new List<CabinetInput>();
    var held = new List<byte[]>();
    CabinetInput now = default, seen = default;
    int packets = 0;
    for (int frame = 0; frame < 20000; frame++)
    {
        if (frame % 7 == 0 && frame < 19900)
        {
            now = new CabinetInput((ulong)random.NextInt64(1L << 52), 0, (ulong)(frame / 7 % 2));
            sent.Add(now);
        }
        if (sender.Update(now, 1 / 90.0))
        {
            packets++;
            using var stream = new MemoryStream();
            sender.Write(new BinaryWriter(stream));
            if (random.NextDouble() > 0.3)
                held.Add(stream.ToArray());
        }
        if (held.Count > random.Next(2))
        {
            int i = random.Next(held.Count);
            receiver.Read(new BinaryReader(new MemoryStream(held[i])));
            held.RemoveAt(i);
        }
        var next = receiver.Next(1 / 90.0);
        if (next != seen)
            got.Add(seen = next);
    }
    int missing = sent.Count(s => !got.Contains(s));
    Check(missing <= sent.Count / 1000, $"{missing} of {sent.Count} changes got lost");
    Check(got.SequenceEqual(sent.Where(got.Contains)), "changes keep their order");
    Check(seen == now, "the last state arrives");
    Check(packets < 20000, "not every frame needs a packet");
    for (int i = 0; i < 100; i++)
        now = receiver.Next(1 / 90.0);
    Check(now == default, "a silent player lets go of everything");
}

// ---- bandwidth -------------------------------------------------------------
{
    var play = PicturePlan.For(2160, 1920, true, 0.4375, true, 0b10, 200);
    var menu = PicturePlan.For(2160, 1920, true, 0.4375, false, 0b10, 200);
    Check(play[1] is { Fps: 0, FullColour: true, Width: 1080, Height: 1080, X: 0.5 }, "the own field is sharp: " + play[1]);
    Check(play[1].Value.Megabits >= 175 && menu[1].Value.Megabits is < 175 and > 100, "it gets nearly everything during a song");
    Check(play[0].Value.Fps < menu[0].Value.Fps && play[0].Value.Width < menu[0].Value.Width, "the other field is better between songs");
    Check(play[2].Value.Fps < menu[2].Value.Fps && play[2].Value.Width < menu[2].Value.Width, "the upper screens too");
    foreach (var plan in new[] { play, menu, PicturePlan.For(1080, 1920, false, 0.4375, true, 2, 200), PicturePlan.For(2160, 1920, true, 0.4375, true, 3, 200) })
    {
        Check(Math.Abs(plan.Sum(p => p?.Megabits ?? 0) - 200) < 1, "the parts add up");
        Check(plan.All(p => p is not { } part || (part.Width % 2 == 0 && part.Height % 2 == 0)), "even sizes");
        double area = plan.Sum(p => p is { } part ? part.W * part.H : 0);
        Check(Math.Abs(area - 1) < 1e-9, "the parts cover the picture once");
    }
    Check(PicturePlan.For(1080, 1920, false, 0.4375, true, 2, 200)[1] == null, "one player has one field");
    Check(PicturePlan.For(0, 0, false, 0.4, true, 1, 200).All(p => p == null), "no picture, no parts");

    var control = new BandwidthControl();
    control.Update(1000, 500, 1);
    Check(control.Scale == 1, "losses before the first look do not count");
    control.Update(2000, 600, 1);
    Check(control.Scale == 0.75, "losses lower it");
    for (int i = 0; i < 60; i++)
        control.Update(3000 + i * 1000, 600, 1);
    Check(control.Scale == 1, "it recovers");
}

// ---- finding rooms -------------------------------------------------------------
{
    var room = new FoundRoom(Guid.NewGuid(), IPAddress.Any, 47631, 3, "Ä player");
    Check(RoomFinder.Read(RoomFinder.Write(room), IPAddress.Loopback) == room with { Address = IPAddress.Loopback }, "an announcement survives the way");
    byte[] broken = RoomFinder.Write(room);
    for (int length = 0; length < broken.Length; length++)
        Check(RoomFinder.Read(broken[..length], IPAddress.Any) == null, $"cut off after {length} bytes");
    Check(RoomFinder.Read(new byte[200], IPAddress.Any) == null, "something else on the port");

    using RoomFinder one = new(), two = new();
    one.Announce(room);
    Check(SpinWait.SpinUntil(() => two.Rooms.Any(r => r.Id == room.Id && r.Host == room.Host), 4000), "found on this network");
    Check(one.Rooms.All(r => r.Id != room.Id), "the own room is not listed");
    one.StopAnnouncing();
    Check(SpinWait.SpinUntil(() => two.Rooms.All(r => r.Id != room.Id), 6000), "forgotten when it is gone");
}

// ---- noise suppression ---------------------------------------------------
{
    // Three seconds of hiss at -26 dB. The library needs a moment to know it as noise.
    using var filter = new NoiseFilter();
    var random = new Random(3);
    var piece = new float[960];
    double before = 0, after = 0;
    for (int i = 0; i < 150; i++)
    {
        for (int s = 0; s < piece.Length; s++)
            piece[s] = (random.NextSingle() - 0.5f) * 0.17f;
        double level = piece.Sum(v => (double)v * v);
        filter.Clean(piece);
        if (i >= 50)
            (before, after) = (before + level, after + piece.Sum(v => (double)v * v));
    }
    double less = 10 * Math.Log10(before / Math.Max(after, 1e-12));
    Console.WriteLine($"      noise suppression: {less:0} dB less hiss");
    Check(less > 15, $"hiss is taken out, {less:0} dB");
}

PictureLineTests.Run(Check);
if (!args.Contains("--quick"))
    InternetTests.Run(Check);
Console.WriteLine(failed == 0 ? "PASS" : $"FAILED: {failed}");
return failed;
