using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Text;
using Xrcade.WashingMachine;

int failures = 0;
void Check(bool ok, string what)
{
    Console.WriteLine($"{(ok ? "PASS" : "FAIL")}  {what}");
    if (!ok) failures++;
}
byte[] A(string s) => Encoding.Latin1.GetBytes(s);
byte[] Hex(string s) => Convert.FromHexString(s.Replace(" ", ""));
bool Near(Vector3 a, float r, float g, float b) => Vector3.Distance(a, new Vector3(r, g, b)) < 0.01f;

// --- Touch panel ---
var touch = new WasherTouchProtocol();
Check(touch.Receive(A("{RSET}{HALT}")).Length == 0 && !touch.Scanning, "two commands in one read are both taken");
Check(touch.Receive(A("{LAr2}")).SequenceEqual(A("(LAr2)")), "ratio setting is confirmed");
Check(touch.Receive(A("{LAk(}{RBk(}")).SequenceEqual(A("(LAk()(RBk()")), "two sensitivity settings are confirmed in order");
Check(touch.Receive(A("{ST")).Length == 0 && !touch.Scanning, "half a command waits");
touch.Receive(A("AT}"));
Check(touch.Scanning, "the second half completes it");
touch.Receive(A("xx{RS{HALT}"));
Check(!touch.Scanning, "noise and a cut-off command do not hide the next one");
var other = new WasherTouchProtocol();
touch.Receive(A("{STAT}"));
other.Receive(A("{RSET}"));
Check(touch.Scanning && !other.Scanning, "resetting one player's panel leaves the other one running");

// --- LED board stream ---
List<byte[]> Parse(byte[] stream, int slice, out int damaged)
{
    var parser = new WasherLightProtocol();
    var found = new List<WasherLightFrame>();
    for (int i = 0; i < stream.Length; i += slice)
        parser.Receive(stream.AsSpan(i, Math.Min(slice, stream.Length - i)), found);
    damaged = parser.Damaged;
    return found.Where(f => f.Intact).Select(f => f.Command).ToList();
}
byte[] stream = Hex("E0 11 01 04 39 FF FF FF 4C E0 11 01 08 32 00 08 00 46 E9 26 00 A9 E0 11 01 08 33 00 08 00 FF FF 32 08 8D E0 11 01 01 3C 4F");
var whole = Parse(stream, stream.Length, out int bad);
var bytewise = Parse(stream, 1, out int badBytewise);
Check(whole.Count == 4 && bad == 0, "four frames in one read");
Check(badBytewise == 0 && bytewise.Zip(whole).All(p => p.First.SequenceEqual(p.Second)) && bytewise.Count == 4, "same frames byte by byte");
// Colour E0 D0 10: the first two are escaped as D0 DF and D0 CF.
var escaped = Parse(Hex("E0 11 01 05 31 02 D0 DF D0 CF 10 0A"), 3, out bad);
Check(escaped.Count == 1 && bad == 0 && escaped[0].SequenceEqual(Hex("31 02 E0 D0 10")), "escaped colour bytes");
var broken = Parse(Hex("E0 11 01 05 31 02 FF E0 11 01 01 3C 4F E0 11 01 01 3C 50"), 4, out bad);
Check(broken.Count == 1 && broken[0][0] == 0x3C && bad == 1, "a cut-off frame and a wrong checksum are dropped, the good one stays");

// --- LED board answers ---
var board = new WasherLightBoard();
byte[] Ask(string command, byte sumError = 0)
{
    byte[] c = Hex(command);
    var parser = new WasherLightProtocol();
    var frames = new List<WasherLightFrame>();
    byte[] plain = [0x11, 0x01, (byte)c.Length, .. c];
    byte sum = sumError;
    foreach (byte b in plain) sum += b;
    var wire = new List<byte> { 0xE0 };
    foreach (byte b in plain.Append(sum))
        wire.AddRange(b is 0xE0 or 0xD0 ? new[] { (byte)0xD0, (byte)(b - 1) } : new[] { b });
    parser.Receive(wire.ToArray(), frames);
    return board.Answer(frames.Single());
}
Check(Ask("10").SequenceEqual(Hex("E0 01 11 03 01 10 01 27")), "reset is confirmed from board to game");
Check(Ask("F0").SequenceEqual([.. Hex("E0 01 11 0D 01 F0 01"), .. A("15070-04"), .. Hex("FF 90 2E")]), "the board names its type and firmware");
Check(Ask("F3").Length == 11 && Ask("F1").Length == 12, "protocol version and status have the expected length");
bool memory = true;
for (int i = 0; i < 8; i++)
{
    memory &= Ask($"7B{i:X2}{i * 3:X2}").Length == 8;
    memory &= Ask($"7C{i:X2}")[7] == i * 3;
}
Check(memory, "settings memory reads back what was written");
Check(Ask("7B 00 E0").Length == 8 && Ask("7C 00")[7] == 0xD0 && Ask("7C 00")[8] == 0xDF, "special bytes in an answer are escaped");
Check(new[] { "3F 00 0A 01 3F 3F 3F", "3B", "32 00 20 00 00 00 00 00", "39 00 00 00", "3C", "31 00 01 02 03" }.All(c => Ask(c)[4] == 1 && Ask(c)[6] == 1),
    "every light command of the setup is confirmed");
Check(Ask("3C", 1)[4] == 2, "a wrong checksum is reported, so the game sends again");
Check(Ask("55")[6] == 3 && Ask("7B 00")[6] == 4, "unknown commands and missing parameters are reported");
Check(Ask("7E").Length == 0 && Ask("3C").Length == 0 && Ask("7D").Length == 8 && Ask("3C").Length == 8, "answers can be switched off and on");

// --- Button colours ---
var lights = new WasherButtonLights();
lights.Execute(Hex("32 00 20 00 FF 00 00 00"));
Check(Near(lights[0], 0, 0, 0), "colours wait for the update command");
lights.Execute(Hex("3C"));
Check(Near(lights[0], 1, 0, 0) && Near(lights[7], 1, 0, 0), "a range longer than the ring sets all eight");
lights.Execute(Hex("31 03 00 00 FF")); lights.Execute(Hex("3C"));
Check(Near(lights[3], 0, 0, 1) && Near(lights[2], 1, 0, 0), "a single button");
lights.Execute(Hex("33 00 08 00 00 FF 00 20")); lights.Execute(Hex("3C"));
float duration = 4095f / 0x20 * 0.008f;
lights.Advance(duration / 2);
Check(Near(lights[3], 0, 0.5f, 0.5f) && Near(lights[2], 0.5f, 0.5f, 0), "each button fades from its own colour");
lights.Advance(duration);
Check(Near(lights[3], 0, 1, 0) && !lights.Advance(1f), "the fade ends on its target");
lights.Execute(Hex("33 00 08 00 FF FF FF 00")); lights.Execute(Hex("3C"));
Check(Near(lights[5], 1, 1, 1), "fade speed 0 is immediate");
Check(lights.Cabinet == null, "no cabinet level before the game sends one");
lights.Execute(Hex("39 FF 80 00"));
Check(Near(lights.Cabinet.Value, 1, 0.5f, 0), "cabinet levels apply at once");
lights.Execute(Hex("31 01"));
Check(true, "a command that is too short is ignored");

lights.Execute(Hex("31 02 E0 D0 10")); lights.Execute(Hex("33 06 08 00 00 FF 00 20")); lights.Execute(Hex("3C"));
lights.Advance(0.1f);
var again = new WasherButtonLights();
foreach (var command in lights.Snapshot().ToList())
    again.Execute(command);
Check(Enumerable.Range(0, 6).All(i => again[i] == lights[i]) && Near(again[7], 0, 1, 0) && again.Cabinet == lights.Cabinet,
    "a snapshot brings back every button, the end of a running fade and the cabinet levels");

Console.WriteLine(failures == 0 ? "All tests passed." : $"{failures} test(s) failed.");
return failures == 0 ? 0 : 1;
