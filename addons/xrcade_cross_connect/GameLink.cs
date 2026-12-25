using System;
using System.Collections.Generic;
using System.IO.MemoryMappedFiles;
using System.Text;
using System.Threading;
using Xrcade.Serial;

namespace MaiCrossConnect
{
    /// <summary>
    /// Starts the mod in the running game and carries its messages. It does not know what they mean.
    /// The search runs on a thread of its own; everything else belongs to the caller's thread.
    /// </summary>
    public sealed class GameLink : IDisposable
    {
        /// <summary>From the game to a player, 0 for all.</summary>
        public delegate void Sender(int player, bool reliable, byte[] data);

        private enum What : byte { Text, Reliable, Unreliable, Left, State }

        private const uint Magic = 0x5353434D, Version = 1;
        private const int Ring = 256 * 1024, RingBytes = Ring + 8, ToGame = 16, FromGame = 16 + RingBytes, Size = 16 + 2 * RingBytes;
        private const int MaxAttempts = 50;

        private sealed class Game
        {
            public int ProcessId;
            public long Created;
            public MemoryMappedFile Map;
            public MemoryMappedViewAccessor View;
        }

        private readonly string _dll;
        private readonly Action<string> _log;
        private readonly ManualResetEventSlim _stop = new ManualResetEventSlim();
        private readonly Queue<string> _news = new Queue<string>();
        private readonly byte[] _length = new byte[4];
        private readonly Dictionary<(int, long), int> _attempts = new Dictionary<(int, long), int>();
        private volatile string _program = "";
        private volatile Game _game;
        private Game _open;

        /// <param name="dll">mai_cross_hook.dll with the mod beside it.</param>
        public GameLink(string dll, Action<string> log)
        {
            _dll = dll;
            _log = log;
            new Thread(Search) { IsBackground = true, Name = "mai cross connect" }.Start();
        }

        /// <summary>Name of the game's program, for example "game.exe".</summary>
        public string Program { get => _program; set => _program = SerialHookNames.NormalizeExe(value ?? ""); }
        /// <summary>The game runs with the mod.</summary>
        public bool Running => _open != null;
        /// <summary>What the sign in the game says about the other PC. Empty without a game.</summary>
        public string State { get; private set; } = "";

        private void Search()
        {
            while (!_stop.Wait(150))
            {
                try
                {
                    string program = _program;
                    var running = program.Length == 0 ? new List<SerialHookInjector.GameProcess>() : SerialHookInjector.Find(new[] { program });
                    var game = _game;
                    if (game != null)
                    {
                        if (!running.Exists(r => r.Pid == game.ProcessId && r.CreationTime == game.Created))
                            _game = null;
                        continue;
                    }
                    foreach (var process in running)
                    {
                        if (_game == null)
                            Attach(process);
                    }
                }
                catch (Exception e) when (e is System.IO.IOException || e is UnauthorizedAccessException || e is InvalidOperationException)
                {
                    Say(e.Message);
                }
            }
        }

#pragma warning disable CA1416 // only for Windows
        private void Attach(SerialHookInjector.GameProcess process)
        {
            var key = (process.Pid, process.CreationTime);
            _attempts.TryGetValue(key, out int attempts);
            if (attempts >= MaxAttempts)
                return;
            var map = MemoryMappedFile.CreateOrOpen($@"Local\mai-cross-{process.Pid}", Size);
            var view = map.CreateViewAccessor(0, Size);
            bool there = view.ReadUInt32(0) == Magic;
            var outcome = SerialHookInjector.Outcome.AlreadyLoaded;
            if (!there)
            {
                view.Write(4, Version);
                outcome = SerialHookInjector.Inject(process.Pid, _dll, out _);
            }
            if (view.ReadUInt32(0) == Magic)
            {
                Say($"{process.Exe} found (pid {process.Pid})");
                _game = new Game { ProcessId = process.Pid, Created = process.CreationTime, Map = map, View = view };
                return;
            }
            view.Dispose();
            map.Dispose();
            if (outcome == SerialHookInjector.Outcome.NotReady)
                return;
            _attempts[key] = ++attempts;
            if (attempts == MaxAttempts)
                Say($"{process.Exe} cannot be linked: the hook could not be loaded");
        }
#pragma warning restore CA1416

        private void Say(string text)
        {
            lock (_news)
                _news.Enqueue(text);
        }

        /// <summary>Call often. Passes on what the game has to say.</summary>
        public void Update(Sender send)
        {
            lock (_news)
            {
                while (_news.Count > 0)
                    _log(_news.Dequeue());
            }
            var game = _game;
            if (game != _open)
            {
                _open?.View.Dispose();
                _open?.Map.Dispose();
                if (_open != null)
                    _log("the game was closed");
                _open = game;
                State = "";
            }
            if (game == null)
                return;
            var view = game.View;
            uint written = view.ReadUInt32(FromGame), read = view.ReadUInt32(FromGame + 4);
            Thread.MemoryBarrier();
            while (read != written)
            {
                Copy(view, FromGame + 8, read, _length, false);
                var message = new byte[BitConverter.ToInt32(_length, 0)];
                Copy(view, FromGame + 8, read + 4, message, false);
                read += (uint)message.Length + 4;
                view.Write(FromGame + 4, read);
                var what = (What)message[0];
                if (what == What.Text)
                {
                    _log(Encoding.UTF8.GetString(message, 5, message.Length - 5));
                    continue;
                }
                if (what == What.State)
                {
                    State = Encoding.UTF8.GetString(message, 5, message.Length - 5);
                    continue;
                }
                var data = new byte[message.Length - 5];
                Array.Copy(message, 5, data, 0, data.Length);
                send(BitConverter.ToInt32(message, 1), what == What.Reliable, data);
            }
        }

        /// <summary>Hands the game a message of a player.</summary>
        public void Take(int player, byte[] data) => Put(What.Reliable, player, data);

        public void Left(int player) => Put(What.Left, player, new byte[0]);

        private void Put(What what, int player, byte[] data)
        {
            var view = _open?.View;
            if (view == null)
                return;
            var message = new byte[data.Length + 9];
            BitConverter.GetBytes(data.Length + 5).CopyTo(message, 0);
            message[4] = (byte)what;
            BitConverter.GetBytes(player).CopyTo(message, 5);
            data.CopyTo(message, 9);
            uint written = view.ReadUInt32(ToGame), read = view.ReadUInt32(ToGame + 4);
            if (message.Length > Ring - (written - read))
                return; // the game stands still
            Copy(view, ToGame + 8, written, message, true);
            Thread.MemoryBarrier();
            view.Write(ToGame, written + (uint)message.Length);
        }

        private static void Copy(MemoryMappedViewAccessor view, int start, uint at, byte[] data, bool write)
        {
            int offset = (int)(at & (Ring - 1)), first = Math.Min(data.Length, Ring - offset);
            if (write)
            {
                view.WriteArray(start + offset, data, 0, first);
                view.WriteArray(start, data, first, data.Length - first);
            }
            else
            {
                view.ReadArray(start + offset, data, 0, first);
                view.ReadArray(start, data, first, data.Length - first);
            }
        }

        public void Dispose() => _stop.Set();
    }
}
