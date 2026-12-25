using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Xrcade.Play;

/// <summary>The picture line over a simulated way with loss, delay and a limit, in simulated time.</summary>
static class PictureLineTests
{
    private sealed class Way
    {
        public double Loss, Megabits = 1000, DelayMs = 40, BufferMs = 200;
        private readonly Random _random = new(5);
        private readonly Queue<(double Due, byte[] Data)> _flying = new();
        private double _free;
        private int _burst;

        public void Send(byte[] data, double now)
        {
            // Half of the loss comes in rows of four.
            if (_burst > 0 || _random.NextDouble() < Loss / 2)
            {
                _burst = Math.Max(0, _burst - 1);
                return;
            }
            if (_random.NextDouble() < Loss / 8)
                _burst = 3;
            double start = Math.Max(now, _free);
            if ((start - now) * 1000 > BufferMs)
                return;
            _free = start + data.Length * 8 / (Megabits * 1e6);
            _flying.Enqueue((_free + DelayMs / 1000, data));
        }

        public IEnumerable<byte[]> Arrive(double now)
        {
            while (_flying.TryPeek(out var first) && first.Due <= now)
                yield return _flying.Dequeue().Data;
        }
    }

    private static byte[] Bytes(Action<BinaryWriter> write)
    {
        using var stream = new MemoryStream();
        write(new BinaryWriter(stream));
        return stream.ToArray();
    }

    private static (double Shown, double LateMs, double Scale, double Loss, bool Right, int Skipped) Run(Way there, Way back, double megabits, double seconds)
    {
        PictureWriter writer = new();
        PictureReader reader = new();
        const double step = 1 / 90.0;
        var random = new Random(3);
        var late = new List<double>();
        double next = 0, sinceKey = 9;
        int made = 0, shown = 0;
        bool right = true;
        for (double now = 5; now < 5 + seconds; now += step)
        {
            next += step;
            sinceKey += step;
            if (next >= 1 / 60.0)
            {
                next -= 1 / 60.0;
                bool key = writer.WantsKey && sinceKey > 0.5;
                sinceKey = key ? 0 : sinceKey;
                int length = (int)(megabits * writer.Scale * 1e6 / 8 / 60 * (key ? 5 : 0.7 + 0.6 * random.NextDouble()));
                var picture = new byte[length];
                random.NextBytes(picture);
                BitConverter.TryWriteBytes(picture, now);
                picture[8] = (byte)picture.Skip(9).Sum(b => b);
                writer.Add(picture, key);
                made++;
            }
            writer.Update(now, step, megabits, write => there.Send(Bytes(write), now));
            foreach (byte[] packet in there.Arrive(now))
                reader.Take(new BinaryReader(new MemoryStream(packet)), now);
            while (reader.Next(now) is { } picture)
            {
                shown++;
                late.Add((now - BitConverter.ToDouble(picture)) * 1000);
                right &= picture[8] == (byte)picture.Skip(9).Sum(b => b);
            }
            if (reader.Update(now, step, out var report))
                back.Send(Bytes(report), now);
            foreach (byte[] packet in back.Arrive(now))
                writer.Read(new BinaryReader(new MemoryStream(packet)), now);
        }
        late.Sort();
        return (shown / (double)made, late.Count == 0 ? 9999 : late[(int)(late.Count * 0.95)], writer.Scale, writer.Loss, right, reader.Skipped);
    }

    public static void Run(Action<bool, string> check)
    {
        var random = new Random(4);
        for (int round = 0; round < 300; round++)
        {
            int count = random.Next(1, 101), repairs = random.Next(1, 51);
            var pieces = Enumerable.Range(0, count).Select(_ => { var p = new byte[40]; random.NextBytes(p); return p; }).ToArray();
            var made = Enumerable.Range(0, repairs).Select(r => RepairCode.Repair(pieces, r)).ToArray();
            var holed = (byte[][])pieces.Clone();
            int lost = Math.Min(count, random.Next(1, repairs + 1));
            foreach (int i in Enumerable.Range(0, count).OrderBy(_ => random.Next()).Take(lost))
                holed[i] = null;
            foreach (int i in Enumerable.Range(0, repairs).OrderBy(_ => random.Next()).Take(repairs - lost))
                made[i] = null;
            check(RepairCode.Fill(holed, made) && holed.Zip(pieces).All(p => p.First.SequenceEqual(p.Second)), $"{lost} of {count} pieces can be repaired");
        }

        void Case(string name, Way there, double megabits, double leastShown, double mostLateMs, double leastScale, double mostScale = 1)
        {
            var got = Run(there, new Way { DelayMs = there.DelayMs, Loss = there.Loss }, megabits, 30);
            Console.WriteLine($"      {name,-44} shown {got.Shown:0.0%}, 95 % within {got.LateMs:0} ms, rate {got.Scale:0.00}, loss {got.Loss:0.0%}, skipped {got.Skipped}");
            check(got.Right, name + ": the pictures are whole");
            check(got.Shown >= leastShown && got.LateMs <= mostLateMs && got.Scale >= leastScale && got.Scale <= mostScale, name);
        }
        Case("good line, 10 Mbit/s", new Way(), 10, 0.98, 60, 1);
        Case("1 % loss, 80 ms there and back, 20 Mbit/s", new Way { Loss = 0.01 }, 20, 0.97, 160, 0.9);
        Case("5 % loss, 80 ms there and back, 10 Mbit/s", new Way { Loss = 0.05 }, 10, 0.95, 220, 0.5);
        Case("other side of the world, 1 % loss", new Way { Loss = 0.01, DelayMs = 120 }, 10, 0.95, 400, 0.9);
        Case("line of 6 Mbit/s, 20 wanted", new Way { Megabits = 6 }, 20, 0.85, 300, 0.1, 0.35);
    }
}
