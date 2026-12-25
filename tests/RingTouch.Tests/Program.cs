using System;
using System.Collections.Generic;
using System.IO.MemoryMappedFiles;
using System.Linq;
using Xrcade.Cabinets.Ring;
using Xrcade.GameState;
using Xrcade.Serial;

// Exercises RingTouchProtocol over a fake serial channel with the byte sequences of the real board.
int failures = 0;
void Check(bool ok, string what)
{
    Console.WriteLine($"{(ok ? "PASS" : "FAIL")}  {what}");
    if (!ok) failures++;
}
byte[] B(params int[] v) => v.Select(x => (byte)x).ToArray();
byte[] Ascii(string s) => System.Text.Encoding.ASCII.GetBytes(s);

// --- Setup handshake, answered like the real board (its hard-coded checksums included) ---
var ch = new FakeChannel();
var right = new RingTouchProtocol(ch, 'R');

ch.FromGame(0xA0, 0, 0, 0xA0);
Check(right.Poll(), "poll consumes GET_SYNC_BOARD_VER");
Check(ch.Sent.SequenceEqual(B(160, 49, 57, 48, 53, 50, 51, 44)), "sync board version");

var unitR = new List<byte> { 0xA8 }; unitR.AddRange(Ascii("190523")); unitR.Add((byte)'R');
for (int i = 0; i < 6; i++) unitR.AddRange(Ascii("190514"));
ch.Sent.Clear(); ch.FromGame(0xA8, 0, 0, 0xA8); right.Poll();
Check(ch.Sent.SequenceEqual(unitR.Append((byte)118)), "unit board version side R, checksum 118");

var chL = new FakeChannel();
var left = new RingTouchProtocol(chL, 'L');
chL.FromGame(0xA8, 0, 0, 0xA8); left.Poll();
Check(chL.Sent.Last() == 104 && chL.Sent[7] == (byte)'L', "unit board version side L, checksum 104");

ch.Sent.Clear(); ch.FromGame(0xA2, 0, 0, 0xA2); right.Poll();
Check(ch.Sent.SequenceEqual(B(162, 63, 29)), "mystery 1");
ch.Sent.Clear(); ch.FromGame(0x94, 0, 0, 0x94); right.Poll();
Check(ch.Sent.SequenceEqual(B(148, 0, 20)), "mystery 2");

string read1 = "    0    0    1    2    3    4    5   15   15   15   15   15   15   11   11   11";
ch.Sent.Clear(); ch.FromGame(0x72, 0, 0, 0x30); right.Poll();
var expected = Ascii(read1).ToList(); expected.Add((byte)Ascii(read1).Aggregate(0, (a, b) => a ^ b));
Check(ch.Sent.SequenceEqual(expected), "next read 0x30 = read1 + xor");
ch.Sent.Clear(); ch.FromGame(0x72, 0, 0, 0x31); right.Poll();
Check(ch.Sent.Count == 81 && ch.Sent[3] == (byte)'1', "next read 0x31 = read2");
ch.Sent.Clear(); ch.FromGame(0x72, 0, 0, 0x33); right.Poll();
Check(ch.Sent.Count == 81 && ch.Sent[2] == (byte)'1' && ch.Sent[3] == (byte)'0', "next read 0x33 = read3");

// NEXT_READ split over two chunks: the block byte arrives late.
ch.Sent.Clear(); ch.FromGame(0x72, 0); ch.Later(0, 0x31); right.Poll();
Check(ch.Sent.Count == 81 && ch.Sent[3] == (byte)'1', "next read waits for a late block byte");

// --- Touch streaming ---
Check(!right.SendTouch(), "no touch packets before START_AUTO_SCAN");
ch.Sent.Clear(); ch.FromGame(0xC9, 0, 0, 0, 0, 0, 0, 0, 0, 0); right.Poll();
Check(ch.Sent.SequenceEqual(B(201, 0, 73)), "start auto scan");
Check(right.Scanning, "scanning after START_AUTO_SCAN");

ch.Sent.Clear();
Check(right.SendTouch(), "touch packet sent while scanning");
Check(ch.Sent.Count == 36 && ch.Sent[0] == 0x81 && ch.Sent[35] == 0x01, "idle packet: 0x81 header, checksum 0x01");

// Area (0-based within side) -> bit area + area / 5 * 3 + 8 of a BitArray over the packet.
var reference = new byte[36];
void RefSet(int a, bool on) { int bit = a + a / 5 * 3 + 8; if (on) reference[bit / 8] |= (byte)(1 << (bit % 8)); else reference[bit / 8] &= (byte)~(1 << (bit % 8)); }
byte RefChecksum() { reference[0] = 129; reference[34] = 0; reference[35] = 128; byte x = 0; foreach (var b in reference) x ^= b; return x; }
bool allMatch = true;
var rng = new Random(1);
for (int step = 0; step < 500; step++)
{
    int cell = rng.Next(120); bool on = rng.Next(2) == 0;
    right.SetCell(cell, on); RefSet(cell, on);
    var p = right.BuildTouchPacket();
    byte refSum = RefChecksum();
    if (!p.Take(35).SequenceEqual(reference.Take(35)) || p[35] != refSum) { allMatch = false; break; }
}
Check(allMatch, "500 random cell changes match the board bit layout and checksum");

ch.Sent.Clear(); ch.FromGame(0x9A); right.Poll();
Check(!right.Scanning && !right.SendTouch(), "bad packet (0x9A) stops scanning");

// XRCade restarted: a new instance on the same game carries on, one on a new game waits.
ch.FromGame(0xC9); right.Poll();
Check(ch.SessionNote != null, "scanning is remembered");
var again = new FakeChannel { SessionNote = ch.SessionNote };
var restarted = new RingTouchProtocol(again, 'R');
Check(restarted.SendTouch() && again.Sent.Count == 36, "a restarted board sends touch to a game that is already scanning");
again.FromGame(0xA0); restarted.Poll();
Check(!restarted.SendTouch() && again.SessionNote == null, "a new set-up by the game stops and forgets scanning");
Check(!new RingTouchProtocol(new FakeChannel(), 'R').SendTouch(), "a new game gets no touch before it asks");

// A closed channel (game not running) never throws.
var closed = new FakeChannel { Open = false };
var p2 = new RingTouchProtocol(closed, 'R');
Check(!p2.Poll() && !p2.SendTouch(), "closed channel: nothing read or sent");

// --- LED mapping (two LEDs per cell) ---
var rgba = new byte[RingLedSharedMemory.LedBytes];
for (int led = 0; led < 480; led++) { rgba[led * 4] = (byte)(led % 256); rgba[led * 4 + 1] = (byte)(led / 256); rgba[led * 4 + 3] = 255; }
var cells = new (byte R, byte G, byte B)[480];
RingLedSharedMemory.ToCellColors(rgba, cells);
// LEDs 0,1 -> cell index 119; 240,241 -> 210; 2,3 [column 0, ring 1] -> 89.
Check(cells[238].R == 0 && cells[239].R == 1 && cells[420] == (240, 0, 0) && cells[421] == (241, 0, 0) && cells[178].R == 2 && cells[179].R == 3,
    "both LEDs of a pair land on the right cell");
Check(cells.Distinct().Count() == 480, "every LED is used once");

// --- LED frames from shared memory (the block of led_block.h, written here by hand) ---
using (var leds = new RingLedSharedMemory())
{
    int pid = Environment.ProcessId;
    Check(!leds.TryOpen(pid) && !leds.IsOpen, "no hook in the program: not open, no exception");
#pragma warning disable CA1416 // Windows only, like XRCade
    using var map = MemoryMappedFile.CreateNew(LedHook.MapName(pid), LedHook.Size);
#pragma warning restore CA1416
    using var view = map.CreateViewAccessor();
    Check(!leds.TryOpen(pid), "a block that is not ready is refused");
    var layout = new LedLayout("m", "f", 2, 4, 480, "rgbx");
    var read = new byte[RingLedSharedMemory.LedBytes];
    var sent = new byte[layout.Bytes];
    for (int i = 0; i < sent.Length; i++) sent[i] = i % 4 == 3 ? (byte)0 : (byte)(i * 7);
    void Put(long sequence, int bytes)
    {
        view.WriteArray(LedHook.FrameAt, sent, 0, sent.Length);
        view.Write(LedHook.FrameBytesAt, bytes);
        view.Write(LedHook.SequenceAt, sequence);
    }
    Put(8, sent.Length);
    view.Write(4, LedHook.Version);
    view.Write(0, LedHook.Magic);
    Check(leds.TryOpen(pid) && !leds.ReadFrame(layout, read), "the frame from before connecting does not count");
    Put(9, sent.Length);
    Check(!leds.ReadFrame(layout, read), "a frame that is being written is skipped");
    Put(10, sent.Length);
    Check(leds.ReadFrame(layout, read) && read.Where((_, i) => i % 4 != 3).SequenceEqual(sent.Where((_, i) => i % 4 != 3)), "a whole frame is read exactly");
    Check(!leds.ReadFrame(layout, read), "the same frame is not new again");
    Put(12, 0);
    Check(!leds.ReadFrame(layout, read), "a frame the hook marks as unusable is refused");
}

Console.WriteLine(failures == 0 ? "All tests passed." : $"{failures} test(s) failed.");
return failures == 0 ? 0 : 1;

/// <summary>Loopback stand-in for the game side of a serial port.</summary>
sealed class FakeChannel : ISerialChannel
{
    private readonly Queue<byte> _in = new();
    private readonly Queue<byte> _late = new();
    public readonly List<byte> Sent = new();
    public bool Open = true;
    public string SessionNote { get; set; }
    public void FromGame(params int[] bytes) { foreach (var b in bytes) _in.Enqueue((byte)b); }
    /// <summary>Bytes that only show up once the reader waits (a ReadByte on an empty buffer).</summary>
    public void Later(params int[] bytes) { foreach (var b in bytes) _late.Enqueue((byte)b); }
    public string Name => "fake";
    public bool IsOpen => Open;
    public int BytesToRead => _in.Count;
    public int ReadTimeout { get; set; }
    void ISerialChannel.Open() { }
    public void Close() => Open = false;
    public int Read(byte[] buffer, int offset, int count)
    {
        int n = 0;
        while (n < count && _in.Count > 0) buffer[offset + n++] = _in.Dequeue();
        return n;
    }
    public int ReadByte()
    {
        if (_in.Count == 0) { if (_late.Count == 0) return -1; while (_late.Count > 0) _in.Enqueue(_late.Dequeue()); }
        return _in.Dequeue();
    }
    public void Write(byte[] buffer, int offset, int count) { if (Open) Sent.AddRange(buffer.Skip(offset).Take(count)); }
    public void Dispose() { }
}
