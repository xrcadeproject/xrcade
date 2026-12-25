using System;
using System.Collections.Generic;
using Godot;
using Xrcade.Cabinets;
using Xrcade.Settings;

namespace Xrcade.IoBoard;

/// <summary>
/// The arcade USB I/O board of the cabinet's game: press its buttons, insert coins, set analog values and
/// read the lamps. The board's own emulation or the real board keeps working; a button counts as pressed
/// when either side holds it. Put it anywhere in a cabinet. See docs/io-board.md.
/// </summary>
[GlobalClass]
public partial class GameIoBoard : Node
{
    /// <summary>Emitted when the game starts or stops reading its board.</summary>
    [Signal] public delegate void connected_changedEventHandler(bool connected);
    /// <summary>Emitted when the game switches an output, e.g. a lamp or the coin lock. See <see cref="GetOutput"/>.</summary>
    [Signal] public delegate void output_changedEventHandler(int bits);

    /// <summary>Executable name of the game, for scenes outside of a cabinet. Empty: the cabinet's game.</summary>
    [Export]
    public string GameProgramOverride
    {
        get => _programOverride;
        set
        {
            _programOverride = value ?? "";
            if (IsInsideTree())
                Connect();
        }
    }

    /// <summary>Bits (1, 2, 4, 8 ...) of player 1's buttons that this game sees as pressed when they are 0.</summary>
    [Export] public int ActiveLowPlayer1 { get; set; }
    /// <summary>The same for player 2.</summary>
    [Export] public int ActiveLowPlayer2 { get; set; }

    /// <summary>True while the game reads its board, so that buttons arrive.</summary>
    public new bool IsConnected { get; private set; }

    /// <summary>The first 32 general outputs, one bit each.</summary>
    public int OutputBits { get; private set; }

    private string _programOverride = "";
    private IoBoardService.Lease _lease;
    private string _cabinetId = "";
    /// <summary>What this node holds, with the active-low flag it was pressed with.</summary>
    private readonly Dictionary<(int Player, int Bit), bool> _held = new();
    private readonly Dictionary<int, ushort> _claimed = new();
    private readonly HashSet<string> _warned = new();

    public override void _EnterTree()
    {
        _cabinetId = CabinetContext.IdOf(this);
        Config.Changed += OnConfigChanged;
        Connect();
    }

    public override void _ExitTree()
    {
        Config.Changed -= OnConfigChanged;
        ReleaseAll();
        Disconnect();
        Update();
    }

    public override void _Process(double delta) => Update();

    // ---- buttons -----------------------------------------------------------

    /// <summary>Holds a button until <see cref="Release"/>. "Coin" inserts one coin instead.</summary>
    /// <param name="player">1 or 2.</param>
    /// <param name="button">Test, Service, Start, Coin, VolumeUp, VolumeDown or a bit number from 0 to 15.</param>
    public void Press(int player, string button)
    {
        if (IoBoardButtons.IsCoin(button))
            InsertCoin(player);
        else if (TryBit(button, out int bit))
            PressBit(player, bit);
    }

    public void Release(int player, string button)
    {
        if (!IoBoardButtons.IsCoin(button) && TryBit(button, out int bit))
            ReleaseBit(player, bit);
    }

    public void SetButton(int player, string button, bool down)
    {
        if (down) Press(player, button);
        else Release(player, button);
    }

    /// <summary>Holds a button by its number, because games use the bits differently.</summary>
    /// <param name="bit">0 to 15.</param>
    public void PressBit(int player, int bit)
    {
        if (!InRange(player, 1, IoBoardLink.Players, "player") || !InRange(bit, 0, IoBoardLink.Bits - 1, "bit") || _held.ContainsKey((player, bit)))
            return;
        bool activeLow = ((player == 1 ? ActiveLowPlayer1 : ActiveLowPlayer2) >> bit & 1) != 0;
        _held[(player, bit)] = activeLow;
        _lease?.Link.Press(player, bit, activeLow);
    }

    public void ReleaseBit(int player, int bit)
    {
        if (_held.Remove((player, bit), out bool activeLow))
            _lease?.Link.Release(player, bit, activeLow);
    }

    /// <summary>Lets go of every button, analog channel and spinner this node holds.</summary>
    public void ReleaseAll()
    {
        HoldAll(false);
        _held.Clear();
        _claimed.Clear();
    }

    /// <summary>One coin. Returns false when no game reads the board; coins are not kept for later.</summary>
    /// <param name="slot">1 or 2.</param>
    public bool InsertCoin(int slot) =>
        InRange(slot, 1, IoBoardLink.CoinSlots, "coin slot") && _lease != null && _lease.Link.InsertCoin(slot);

    // An overload instead of an optional parameter: GDScript cannot leave those out.
    public bool InsertCoin() => InsertCoin(1);

    // ---- analog ------------------------------------------------------------

    /// <summary>Takes over an analog input (steering wheel, pedal, lever) until <see cref="ReleaseAnalog"/>.</summary>
    /// <param name="channel">0 to 7.</param>
    /// <param name="value">0 to 1.</param>
    public void SetAnalog(int channel, float value)
    {
        if (InRange(channel, 0, IoBoardLink.AnalogChannels - 1, "analog channel"))
            SetValue(channel, (ushort)Mathf.RoundToInt(Mathf.Clamp(value, 0f, 1f) * ushort.MaxValue));
    }

    public void ReleaseAnalog(int channel) => ReleaseValue(channel);

    /// <summary>Takes over a rotary counter until <see cref="ReleaseSpinner"/>. It counts on past 65535 from 0.</summary>
    /// <param name="channel">0 to 3.</param>
    public void SetSpinner(int channel, int value)
    {
        if (InRange(channel, 0, IoBoardLink.Spinners - 1, "spinner"))
            SetValue(IoBoardLink.AnalogChannels + channel, unchecked((ushort)value));
    }

    public void ReleaseSpinner(int channel) => ReleaseValue(IoBoardLink.AnalogChannels + channel);

    private void SetValue(int channel, ushort value)
    {
        bool known = _claimed.ContainsKey(channel);
        _claimed[channel] = value;
        if (known) _lease?.Link.SetValue(channel, value);
        else _lease?.Link.Claim(channel, value);
    }

    private void ReleaseValue(int channel)
    {
        if (_claimed.Remove(channel))
            _lease?.Link.Unclaim(channel);
    }

    // ---- outputs -----------------------------------------------------------

    /// <summary>One of the board's general outputs: bit 0 to 7 is the first byte, 8 to 15 the second and so on.</summary>
    public bool GetOutput(int bit) => bit is >= 0 and < 32 && (OutputBits >> bit & 1) != 0;

    /// <summary>The newest raw values the game sent. Makes a copy, so do not call it every frame.</summary>
    /// <param name="kind">"General", "Pwm" (dimmed lamps) or "Unique" (e.g. coloured lights of some cabinets).</param>
    public byte[] GetOutputBytes(string kind)
    {
        if (!Enum.TryParse(kind, true, out IoBoardOutput output) || !Enum.IsDefined(output))
        {
            WarnOnce($"\"{kind}\" is no kind of output; use General, Pwm or Unique");
            return Array.Empty<byte>();
        }
        return _lease?.Link.GetOutputs(output) ?? new byte[IoBoardMemory.OutputBytes];
    }

    /// <summary>A coloured lamp: three bytes in a row, red, green and blue. Cheap enough for every frame.</summary>
    /// <param name="kind">As in <see cref="GetOutputBytes"/>.</param>
    /// <param name="firstByte">Position of the red byte.</param>
    public Color GetOutputColor(string kind, int firstByte)
    {
        IoBoardOutput output = kind switch
        {
            "General" => IoBoardOutput.General, "Pwm" => IoBoardOutput.Pwm, "Unique" => IoBoardOutput.Unique, _ => (IoBoardOutput)(-1),
        };
        if (!Enum.IsDefined(output))
        {
            WarnOnce($"\"{kind}\" is no kind of output; use General, Pwm or Unique");
            return Colors.Black;
        }
        if (_lease == null || !InRange(firstByte, 0, IoBoardMemory.OutputBytes - 3, "output byte"))
            return Colors.Black;
        var link = _lease.Link;
        return Color.Color8(link.GetOutput(output, firstByte), link.GetOutput(output, firstByte + 1), link.GetOutput(output, firstByte + 2));
    }

    // ---- connection --------------------------------------------------------

    private void OnConfigChanged(string path)
    {
        if (IoBoardService.Affects(path, _cabinetId))
            Connect();
    }

    private void Connect()
    {
        HoldAll(false);
        var old = _lease;
        string program = _programOverride.Length > 0 ? _programOverride : CabinetContext.ProgramOf(this);
        _lease = IoBoardService.Of(program, _cabinetId);
        // After the new one: a link that stays the same is not interrupted.
        old?.Dispose();
        HoldAll(true);
    }

    private void Disconnect()
    {
        _lease?.Dispose();
        _lease = null;
    }

    private void HoldAll(bool down)
    {
        if (_lease == null)
            return;
        foreach (var ((player, bit), activeLow) in _held)
        {
            if (down) _lease.Link.Press(player, bit, activeLow);
            else _lease.Link.Release(player, bit, activeLow);
        }
        foreach (var (channel, value) in _claimed)
        {
            if (down) _lease.Link.Claim(channel, value);
            else _lease.Link.Unclaim(channel);
        }
    }

    private void Update()
    {
        bool connected = _lease != null && _lease.Link.IsConnected;
        if (connected != IsConnected)
        {
            IsConnected = connected;
            EmitSignal(SignalName.connected_changed, connected);
        }
        int bits = _lease == null ? 0 : unchecked((int)_lease.Link.GeneralOutputs);
        if (bits != OutputBits)
        {
            OutputBits = bits;
            EmitSignal(SignalName.output_changed, bits);
        }
    }

    // ---- mistakes in a script: one warning each ----------------------------

    private bool TryBit(string button, out int bit)
    {
        bit = IoBoardButtons.BitOf(button);
        if (bit < 0)
            WarnOnce($"\"{button}\" is no button; use {IoBoardButtons.InspectorHint.Replace(",", ", ")} or a number from 0 to 15");
        return bit >= 0;
    }

    private bool InRange(int value, int min, int max, string what)
    {
        if (value >= min && value <= max)
            return true;
        WarnOnce($"{what} {value} does not exist; use {min} to {max}");
        return false;
    }

    private void WarnOnce(string message)
    {
        if (_warned.Add(message))
            IoBoardService.Log($"{Name}: {message}", true);
    }
}
