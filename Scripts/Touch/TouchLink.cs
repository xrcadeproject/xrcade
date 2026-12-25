using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Xrcade.Serial;

namespace Xrcade.Touch;

/// <summary>
/// The fingers on the window of one game program. Every <see cref="GameTouch"/> of that program shares one
/// link, because the game has one touch screen. A background thread finds the game and keeps in contact.
/// </summary>
internal abstract class TouchLink
{
    /// <param name="DllPath">Full path of the touch hook DLL.</param>
    /// <param name="Log">Called on any thread; true: a warning.</param>
    public sealed record Setup(string DllPath, Action<string, bool> Log);

    protected const int SearchIntervalMs = 500;

    protected struct Contact
    {
        public bool Down;
        public uint Downs;
        public float X, Y, Size;
        public TouchMode Mode;
    }

    private static readonly Dictionary<(string Exe, bool System), TouchLink> Links = new();

    protected readonly string Exe;
    protected readonly object Gate = new();
    protected readonly Contact[] Contacts = new Contact[TouchBlock.Slots];
    protected readonly AutoResetEvent Wake = new(false);
    protected volatile bool Stopping;
    protected volatile bool Connected;
    protected SerialHookInjector.GameProcess Game;
    private readonly Setup _setup;
    private readonly HashSet<string> _warned = new();
    private int _users, _nextSlot;

    protected TouchLink(string exe, Setup setup) => (Exe, _setup) = (exe, setup);

    protected string DllPath => _setup.DllPath;

    /// <summary>The link to <paramref name="program"/>; give it back with <see cref="Release"/>.</summary>
    /// <param name="touchScreen">The game should be told that the PC has a touch screen.</param>
    public static TouchLink Acquire(string program, bool system, bool touchScreen, Setup setup)
    {
        var key = (SerialHookNames.NormalizeExe(program), system);
        lock (Links)
        {
            if (!Links.TryGetValue(key, out var link))
            {
                Links[key] = link = system ? new SystemTouchLink(key.Item1, setup) : new HookTouchLink(key.Item1, setup);
                new Thread(link.Run) { IsBackground = true, Name = "XRCade touch" }.Start();
            }
            link._users++;
            if (touchScreen)
                link.ShowTouchScreen();
            return link;
        }
    }

    public void Release()
    {
        lock (Links)
        {
            if (--_users > 0)
                return;
            foreach (var key in Links.Where(l => l.Value == this).Select(l => l.Key).ToArray())
                Links.Remove(key);
        }
        lock (Gate)
        {
            for (int i = 0; i < Contacts.Length; i++)
                Contacts[i].Down = false;
            Stopping = true;
            Leave();
        }
        Wake.Set();
    }

    /// <summary>The game runs and has a window that takes touches.</summary>
    public bool IsConnected => Connected;

    /// <summary>A new finger; returns its slot, or -1 when all are in use. Seen by the game after <see cref="Flush"/>.</summary>
    public int Down(float x, float y, float size, TouchMode mode)
    {
        lock (Gate)
        {
            // Goes round, so a finger that taps again gets a fresh slot.
            for (int n = 0; n < Contacts.Length; n++)
            {
                int slot = (_nextSlot + n) % Contacts.Length;
                ref var contact = ref Contacts[slot];
                if (contact.Down)
                    continue;
                _nextSlot = slot + 1;
                contact = new Contact { Down = true, Downs = contact.Downs + 1, X = x, Y = y, Size = size, Mode = mode };
                return slot;
            }
        }
        return -1;
    }

    public void Move(int slot, float x, float y)
    {
        lock (Gate)
            (Contacts[slot].X, Contacts[slot].Y) = (x, y);
    }

    public void Up(int slot)
    {
        lock (Gate)
            Contacts[slot].Down = false;
    }

    /// <summary>Hands everything since the last call to the game, as one moment of the touch screen.</summary>
    public abstract void Flush();

    /// <summary>Called once with <see cref="Gate"/> held: nothing may stay pressed after it.</summary>
    protected abstract void Leave();

    protected virtual void ShowTouchScreen() { }

    protected abstract void Run();

    /// <summary>True when another process (or none) is the game now.</summary>
    protected bool FindGame()
    {
        // A loader may start the game through a short-lived process of the same name: follow the newest.
        var game = SerialHookInjector.Find(new[] { Exe }).OrderByDescending(g => g.CreationTime).FirstOrDefault();
        if (game == Game)
            return false;
        Game = game;
        _warned.Clear();
        return true;
    }

    protected void Info(string message) => _setup.Log($"{Exe}: {message}", false);

    /// <summary>Warns once per run of the game.</summary>
    protected void Warn(string message)
    {
        if (_warned.Add(message))
            _setup.Log($"{Exe}: {message}", true);
    }
}
