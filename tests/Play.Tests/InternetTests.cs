using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Xrcade.Play;

/// <summary>Rooms over the internet with the real connection library and the real service code, all on this PC.</summary>
static class InternetTests
{
    private const int Version = 2;

    /// <summary>Sleeping takes up to 16 ms longer otherwise, which the routers would add to the way.</summary>
    [DllImport("winmm.dll")]
    private static extern int timeBeginPeriod(int milliseconds);

    /// <summary>One XRCade: its rooms and the connections it is in.</summary>
    private sealed class Side
    {
        public readonly InternetRooms Rooms;
        public IRoute Route;
        public readonly List<uint> Open = new();
        public int Closed, Messages;
        public long Bytes;
        public byte[] Last = Array.Empty<byte>();

        public Side(string service, string name, int version = Version) => Rooms = new InternetRooms(() => service, version, () => name);

        public void Update()
        {
            Rooms.Update();
            while (Route?.Next(out var what) == true)
            {
                if (what.Kind == RouteEventKind.Opened)
                {
                    Open.Add(what.Connection);
                }
                else if (what.Kind == RouteEventKind.Closed)
                {
                    Open.Remove(what.Connection);
                    Closed++;
                }
                else
                {
                    Messages++;
                    Bytes += what.Data.Length;
                    Last = what.Data;
                }
            }
        }
    }

    private static bool Until(Func<bool> done, double seconds, params Side[] sides)
    {
        var clock = Stopwatch.StartNew();
        while (true)
        {
            foreach (var side in sides)
                side.Update();
            if (done())
                return true;
            if (clock.Elapsed.TotalSeconds > seconds)
                return false;
            Thread.Sleep(2);
        }
    }

    public static void Run(Action<bool, string> check)
    {
        WebLink.AddressServers = Array.Empty<string>();
        if (OperatingSystem.IsWindows())
            timeBeginPeriod(1);
        var gate = new object();
        void Checked(bool ok, string what)
        {
            lock (gate)
                check(ok, what);
        }
        // They wait most of the time, so all at once.
        Task.WaitAll(new Action[] { () => Texts(Checked), () => Addresses(Checked), () => WithService(Checked), () => WithInvitation(Checked), () => Quiet(Checked), () => Speed(Checked) }
            .Select(part => Task.Factory.StartNew(part, TaskCreationOptions.LongRunning)).ToArray());
        WebLink.WaitForAll();
    }

    private static void WithService(Action<bool, string> check)
    {
        using var service = Process.Start(new ProcessStartInfo("node", new[] { "--no-warnings", LocalService(), "0" }) { RedirectStandardOutput = true });
        try
        {
            string address = service.StandardOutput.ReadLine();
            WithCode(address, check);
            WithPassword(address, check);
            Refusals(address, check);
        }
        finally
        {
            service.Kill();
        }
    }

    private static string LocalService([CallerFilePath] string here = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here), "../../server/rooms/test/local.mjs"));

    private static void Texts(Action<bool, string> check)
    {
        var invitation = new Invitation(InvitationKind.Invitation, 2, Guid.NewGuid(), "Zoë 玩家", "v=0\r\na=x\r\n");
        string text = invitation.ToText();
        check(Invitation.Read(text) == invitation, "an invitation survives being a text");
        check(Invitation.Read($"> Come and play:\r\n> {text[..20]}\r\n {text[20..]}\r\nbye.") is { Name: "Zoë 玩家" } || text[20..].Contains('>'), "with words around it");
        check(Invitation.Read(text[..^9]) == null, "a cut one is none");
        foreach (string wrong in new[] { null, "", "hello", "XRCADE.", "XRCADE..", "XRCADE.AAAA.", "XRCADE.\u00e4\u00f6.", new string('x', 100_000) })
            check(Invitation.Read(wrong) == null, $"not an invitation: {wrong?[..Math.Min(20, wrong.Length)]}");
        var random = new Random(1);
        for (int i = 0; i < 2000; i++)
        {
            var letters = text.ToCharArray();
            letters[random.Next(7, letters.Length)] = (char)random.Next(33, 126);
            Invitation.Read(new string(letters));
        }
        check(Invitation.Read(new Invitation(InvitationKind.Reply, 2, Guid.Empty, "a", new string('a', 1_000_000)).ToText()) == null, "a small text that unpacks into a huge one is refused");
    }

    private static void Addresses(Action<bool, string> check)
    {
        foreach (var (typed, address) in new[]
        {
            ("rooms.example.com", "https://rooms.example.com"), (" https://Rooms.example.com/ ", "https://rooms.example.com"), ("https://example.com:8443/xrcade/", "https://example.com:8443/xrcade"),
            ("http://192.168.1.20:8080", "http://192.168.1.20:8080"), ("http://100.101.1.2:8080", "http://100.101.1.2:8080"), ("http://nas.local:8080", "http://nas.local:8080"),
            ("http://localhost:8080", "http://localhost:8080"), ("http://[fd00::1]:8080", "http://[fd00::1]:8080"),
            ("http://rooms.example.com", null), ("http://203.0.113.5:8080", null), ("http://192.168.example.com", null), ("http://172.32.0.1", null), ("ftp://example.com", null),
            ("https://me@example.com", null), ("https://example.com/?a=b", null), ("https://", null), ("", null), ("two words", null), (new string('x', 300), null),
        })
            check(RoomAddress.Read(typed, out string problem) == address && problem.Length > 0 == (address == null), $"room service \"{typed[..Math.Min(30, typed.Length)]}\": {address ?? problem}");
        check(RoomAddress.Share("12345678", "", null) == "1234 5678" && RoomAddress.Share("12345678", "482913", "https://rooms.example.com") == "1234 5678 password 482913 https://rooms.example.com", "a code to pass on names its service");
        foreach (var (text, code, word, address) in new[]
        {
            ("1234 5678", "12345678", "", null), ("12345678", "12345678", "", null), ("Come and play: 1234 5678 https://rooms.example.com\r\nBob", "12345678", "", "https://rooms.example.com"),
            ("1234 5678 password 482913", "12345678", "482913", null), ("Join 1234 5678 password Hündchen! https://rooms.example.com now", "12345678", "Hündchen!", "https://rooms.example.com"),
            ("1234 5678 http://192.168.1.20:8080", "12345678", "", "http://192.168.1.20:8080"),
        })
            check(RoomAddress.ReadShared(text, out string found, out string password, out string where) && found == code && password == word && where == address, $"a copied code: {text.Trim()}");
        foreach (string text in new[] { null, "", "1234", "123456789", "1234 5678 http://rooms.example.com", "https://example.com/12345678", new Invitation(InvitationKind.Invitation, 2, Guid.NewGuid(), "a", "b").ToText() })
            check(!RoomAddress.ReadShared(text, out _, out _, out _), $"no code: {text?[..Math.Min(40, text.Length)]}");
    }

    private static void WithCode(string address, Action<bool, string> check)
    {
        Side host = new(address, "Host"), one = new(address, "One"), two = new(address, "Two");
        host.Route = host.Rooms.Open();
        check(Until(() => host.Rooms.Code.Length == 8, 5, host), "the room gets a code");
        var clock = Stopwatch.StartNew();
        one.Route = one.Rooms.JoinCode(host.Rooms.Code);
        two.Route = two.Rooms.JoinCode(host.Rooms.Code);
        check(Until(() => host.Open.Count == 2 && one.Open.Count == 1 && two.Open.Count == 1, 20, host, one, two), "two friends join with the code");
        Console.WriteLine($"      both joined after {clock.Elapsed.TotalSeconds:0.0} s");
        var big = new byte[400_000];
        new Random(2).NextBytes(big);
        host.Route.Send(host.Open[0], big, true);
        check(Until(() => one.Messages + two.Messages == 1, 5, host, one, two) && (one.Messages == 1 ? one : two).Last.SequenceEqual(big), "a big message arrives whole, at one friend only");
        one.Route.Send(one.Open[0], new byte[] { 1, 2, 3 }, false);
        check(Until(() => host.Messages == 1, 5, host, one, two) && host.Last.Length == 3, "a quick message arrives");
        one.Route.Close();
        check(Until(() => host.Open.Count == 1, 10, host, two), "the host notices that a friend leaves");
        string code = host.Rooms.Code;
        host.Route.Close();
        check(Until(() => two.Closed == 1, 10, two), "the friend notices that the room closes");
        Thread.Sleep(300);
        Refused(address, code, Version, "There is no room", check);
    }

    private static void WithPassword(string address, Action<bool, string> check)
    {
        byte[] key = RoomPassword.KeyOf("482913", "12345678");
        string signed = RoomPassword.Sign("v=0\r\nab", key);
        check(!signed.Contains("482913") && RoomPassword.Read(signed, key, out string plain) && plain == "v=0\r\nab", "a proof opens the room and does not show the password");
        check(!RoomPassword.Read("v=0\r\nab", key, out _) && !RoomPassword.Read(signed.Replace("ab", "ac"), key, out _) && !RoomPassword.Read(signed, RoomPassword.KeyOf("482913", "12345679"), out _), "no proof, one for another offer or for another room does not");
        check(RoomPassword.Read(signed, null, out plain) && plain == "v=0\r\nab", "an open room takes guests who bring a password");
        check(Enumerable.Range(0, 200).Select(_ => RoomPassword.Random()).All(p => p.Length == 6 && p.All(char.IsAsciiDigit)) && RoomPassword.Clean(" 482 913\n") == "482913" && RoomPassword.ProblemOf("abc").Length > 0, "random and typed passwords");

        Side host = new(address, "Host"), without = new(address, "Without"), wrong = new(address, "Wrong"), right = new(address, "Right");
        host.Rooms.Password = "482913";
        host.Route = host.Rooms.Open();
        Until(() => host.Rooms.Code.Length == 8, 5, host);
        string code = host.Rooms.Code;
        without.Route = without.Rooms.JoinCode(code);
        wrong.Route = wrong.Rooms.JoinCode(code, "482914");
        right.Route = right.Rooms.JoinCode(code, "482913");
        check(Until(() => without.Closed == 1 && wrong.Closed == 1 && right.Open.Count == 1, 20, host, without, wrong, right), "only the right password gets in");
        check(without.Rooms.Locked is { Wrong: false } asked && asked.Code == code && wrong.Rooms.Locked is { Wrong: true }, $"the others are asked for it: {without.Rooms.Problem}, {wrong.Rooms.Problem}");
        host.Rooms.Password = "";
        without.Route = without.Rooms.JoinCode(code);
        check(Until(() => without.Open.Count == 1, 20, host, without, right) && right.Open.Count == 1 && without.Rooms.Locked == null, "a password that is taken away lets everybody in, and nobody out");
        foreach (var side in new[] { host, without, wrong, right })
            side.Route.Close();
    }

    private static void Refused(string address, string code, int version, string why, Action<bool, string> check)
    {
        var late = new Side(address, "Late", version);
        late.Route = late.Rooms.JoinCode(code);
        check(Until(() => late.Closed == 1, 10, late) && late.Rooms.Problem.StartsWith(why), $"{why}: {late.Rooms.Problem}");
        late.Route.Close();
    }

    private static void Refusals(string address, Action<bool, string> check)
    {
        var host = new Side(address, "Host");
        host.Route = host.Rooms.Open();
        Until(() => host.Rooms.Code.Length == 8, 5, host);
        Refused(address, host.Rooms.Code, 99, "The room has a different version", check);
        host.Route.Close();
        const string nobody = "http://127.0.0.1:9";
        Refused(nobody, "12345678", Version, "The service for room codes cannot be reached", check);
        var alone = new Side(nobody, "Alone");
        alone.Route = alone.Rooms.Open();
        check(Until(() => alone.Rooms.Problem.Length > 0, 10, alone), "the host learns that there is no code");
        alone.Route.Close();
    }

    /// <summary>Without any service, through two strict home routers, with a friend who takes a while to send the reply.</summary>
    private static void WithInvitation(Action<bool, string> check)
    {
        const string nobody = "http://127.0.0.1:9";
        Side host = new(nobody, "Host"), guest = new(nobody, "Guest");
        using var routers = new Routers(delayMs: 40);
        host.Route = host.Rooms.Open();
        string invitation = null;
        host.Rooms.Invite(text => invitation = text);
        check(Until(() => invitation != null, 8, host) && invitation.Length < 1900, $"an invitation fits into a chat message: {invitation?.Length}");
        check(guest.Rooms.JoinInvitation("nothing", out _) == null && guest.Rooms.Problem.Length > 0, "another text is refused");
        guest.Route = guest.Rooms.JoinInvitation(routers.Outside(invitation, 0), out string name);
        check(name == "Host" && Until(() => guest.Rooms.Reply.Length > 0, 8, guest), "the friend gets a reply to send back");
        string reply = routers.Outside(guest.Rooms.Reply, 1);
        Until(() => false, 45, host, guest);
        check(guest.Closed == 0, "the friend still waits after 45 s");
        check(host.Rooms.TakeReply(invitation).Length > 0 && host.Rooms.AwaitsReply, "the own invitation is not a reply");
        check(host.Rooms.TakeReply(reply) == "", "the reply is taken");
        check(host.Rooms.TakeReply(reply).Length > 0, "but only once");
        check(Until(() => host.Open.Count == 1 && guest.Open.Count == 1, 20, host, guest), "the two are connected through strict routers");
        check(routers.Kept > 0, "the routers did keep something out");
        guest.Route.Close();
        check(Until(() => host.Open.Count == 0, 10, host), "the host notices that the friend leaves");
        host.Route.Close();
    }

    private static (Side Host, Side Guest) Pair(Routers routers, Action<bool, string> check)
    {
        const string nobody = "http://127.0.0.1:9";
        Side host = new(nobody, "Host"), guest = new(nobody, "Guest");
        host.Route = host.Rooms.Open();
        string invitation = null;
        host.Rooms.Invite(text => invitation = text);
        Until(() => invitation != null, 8, host);
        guest.Route = guest.Rooms.JoinInvitation(routers.Outside(invitation, 0), out _);
        Until(() => guest.Rooms.Reply.Length > 0, 8, guest);
        host.Rooms.TakeReply(routers.Outside(guest.Rooms.Reply, 1));
        check(Until(() => host.Open.Count == 1 && guest.Open.Count == 1, 20, host, guest), "a reply that comes at once connects too");
        return (host, guest);
    }

    private static void Quiet(Action<bool, string> check)
    {
        using var routers = new Routers(delayMs: 40);
        var (host, guest) = Pair(routers, check);
        Until(() => false, 40, host, guest);
        check(host.Open.Count == 1 && guest.Open.Count == 1, "a quiet connection stays");
        host.Route.Close();
        guest.Route.Close();
    }

    private static void Speed(Action<bool, string> check)
    {
        using var routers = new Routers(delayMs: 40);
        var (host, guest) = Pair(routers, check);
        if (host.Open.Count == 0)
            return;
        // 5 Mbit/s of pictures, 60 per second.
        var picture = new byte[5_000_000 / 8 / 60];
        var clock = Stopwatch.StartNew();
        int sent = 0;
        var onTheWay = new List<int>();
        Until(() =>
        {
            for (; sent < clock.Elapsed.TotalSeconds * 60 && sent < 360; sent++)
            {
                host.Route.Send(host.Open[0], picture, true);
                onTheWay.Add(sent + 1 - guest.Messages);
            }
            return sent == 360;
        }, 8, host, guest);
        // One moment says little: on a busy PC up to 40 are on the way for a second. Usually it is 3.
        int usual = onTheWay.Skip(180).Order().ElementAt(90), most = onTheWay.Max();
        Console.WriteLine($"      5 Mbit/s, 80 ms there and back: {usual} pictures on the way, at most {most}");
        check(usual < 10, $"5 Mbit/s with 80 ms there and back: {usual} pictures are on the way all the time");
        check(Until(() => guest.Messages == sent, 3, host, guest), $"all pictures arrive: {guest.Messages} of {sent}");
        host.Route.Close();
        guest.Route.Close();
    }

    /// <summary>
    /// Two home routers of the strict kind: something from outside only gets in when the PC behind the router has
    /// sent to that address within the last 30 seconds.
    /// </summary>
    private sealed class Routers : IDisposable
    {
        private readonly IPAddress _here = Here();
        private readonly UdpClient[] _outside = new UdpClient[2];
        private readonly int[] _inside = new int[2];
        private readonly double[] _sent = { -99, -99 };
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private readonly int _delayMs;
        private volatile bool _over;
        public int Kept;

        public Routers(int delayMs)
        {
            _delayMs = delayMs;
            for (int i = 0; i < 2; i++)
            {
                _outside[i] = new UdpClient(new IPEndPoint(_here, 0));
                _outside[i].Client.ReceiveBufferSize = _outside[i].Client.SendBufferSize = 1 << 22;
                const int NoConnectionReset = -1744830452;
                _outside[i].Client.IOControl(NoConnectionReset, new byte[4], null);
            }
            for (int i = 0; i < 2; i++)
                Carry(i, 1 - i);
        }

        private static IPAddress Here()
        {
            using var probe = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, 0);
            probe.Connect("192.0.2.1", 9);
            return ((IPEndPoint)probe.LocalEndPoint).Address;
        }

        /// <summary>The text with the router's address in place of the PC's own ones.</summary>
        public string Outside(string text, int side)
        {
            var invitation = Invitation.Read(text);
            var lines = invitation.Description.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
            string own = lines.First(l => l.StartsWith("a=candidate:") && l.Contains($" {_here} "));
            _inside[side] = int.Parse(own.Split(' ')[5]);
            string candidate = $"a=candidate:1 1 UDP 2114977791 {_here} {((IPEndPoint)_outside[side].Client.LocalEndPoint).Port} typ host";
            var rest = lines.Where(l => !l.StartsWith("a=candidate:") && l != "a=end-of-candidates").Append(candidate);
            return (invitation with { Description = string.Join("\r\n", rest) + "\r\n" }).ToText();
        }

        private void Carry(int to, int from)
        {
            var way = new System.Collections.Concurrent.BlockingCollection<(double Due, byte[] Data)>();
            new Thread(() =>
            {
                try
                {
                    while (!_over)
                    {
                        IPEndPoint sender = null;
                        byte[] data = _outside[to].Receive(ref sender);
                        if (sender.Port != _inside[from])
                            continue;
                        double now = _clock.Elapsed.TotalSeconds;
                        _sent[from] = now;
                        if (now - _sent[to] < 30)
                            way.Add((now + _delayMs / 1000.0, data));
                        else
                            Interlocked.Increment(ref Kept);
                    }
                }
                catch (Exception e) when (e is SocketException or ObjectDisposedException)
                {
                }
            }) { IsBackground = true }.Start();
            new Thread(() =>
            {
                try
                {
                    foreach (var (due, data) in way.GetConsumingEnumerable())
                    {
                        double wait = due - _clock.Elapsed.TotalSeconds;
                        if (wait > 0.001)
                            Thread.Sleep(TimeSpan.FromSeconds(wait));
                        _outside[from].Send(data, data.Length, new IPEndPoint(_here, _inside[to]));
                    }
                }
                catch (Exception e) when (e is SocketException or ObjectDisposedException)
                {
                }
            }) { IsBackground = true }.Start();
        }

        public void Dispose()
        {
            _over = true;
            foreach (var socket in _outside)
                socket.Dispose();
        }
    }
}
