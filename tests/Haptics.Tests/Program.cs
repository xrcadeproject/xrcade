using System;

int failures = 0;
const double Frame = 0.005;
void Check(bool ok, string what)
{
    Console.WriteLine($"{(ok ? "PASS" : "FAIL")}  {what}");
    if (!ok) failures++;
}

HapticMixer.Output? Press(double force)
{
    var mixer = new HapticMixer();
    mixer.Play(HapticMixer.Effect.ButtonPress, force, 0);
    return mixer.Next(0.020, Frame);
}

var soft = Press(0);
var hard = Press(1);
Check(soft is { } softOutput && hard is { } hardOutput && hardOutput.Amplitude > softOutput.Amplitude,
    "a hard press is stronger than a soft press");

var all = new HapticMixer();
foreach (HapticMixer.Effect effect in Enum.GetValues<HapticMixer.Effect>())
    all.Play(effect, 1, 0);
all.Holding = all.Tracing = 1;
all.Pull = 1;
bool bounded = true, any = false;
for (int frame = 0; frame < 200; frame++)
{
    if (all.Next(frame * Frame, Frame) is not { } output)
        continue;
    any = true;
    bounded &= output.Amplitude is >= 0 and <= 1;
}
Check(any && bounded, "all effects at once keep amplitude within 0..1");

var holding = new HapticMixer { Holding = 1 };
Check(holding.Next(0, 0.016) is { Amplitude: > 0 }, "Holding produces a hum");
Check(new HapticMixer().Next(0, 0.016) == null, "a silent mixer returns null");

var plain = new HapticMixer();
plain.Play(0, 0.010, 120, 0.2, 0);
Check(plain.Next(0, Frame) is { Amplitude: > 0 }, "a plain vibration plays");

double PullLevel(double pull)
{
    var mixer = new HapticMixer { Pull = pull };
    return mixer.Next(0, 0.016)?.Amplitude ?? 0;
}
Check(PullLevel(1) > PullLevel(0.3), "Pull 1 is stronger than Pull 0.3");

var once = new HapticMixer();
once.Play(HapticMixer.Effect.NoteHit, 1, 0);
var expected = once.Next(0.034, Frame);
var twice = new HapticMixer();
twice.Play(HapticMixer.Effect.NoteHit, 1, 0);
twice.Play(HapticMixer.Effect.NoteHit, 1, 0.034);
var actual = twice.Next(0.034, Frame);
Check(expected.HasValue && expected == actual, "the same effect twice within 35 ms counts once");

double Hit(double strength)
{
    var mixer = new HapticMixer();
    mixer.Play(HapticMixer.Effect.NoteHit, 1, 0, strength);
    return mixer.Next(0, Frame)?.Amplitude ?? 0;
}
Check(Hit(0) == 0 && Hit(0.5) > 0 && Hit(0.5) < Hit(1), "the strength of a note scales its hit, 0 is silent");
double Hum(double hold, double trace) => new HapticMixer { Holding = hold, Tracing = trace }.Next(0, 0.016)?.Amplitude ?? 0;
Check(Hum(0.5, 0) < Hum(1, 0) && Hum(0, 0.5) < Hum(0, 1) && Hum(0, 0.5) > 0, "the strength of a held or traced note scales its hum");
var silenced = new HapticMixer { Pull = 1, PullStrength = 0 };
Check(silenced.Next(0, 0.016) == null, "a pull at a note of strength 0 is silent");
var second = new HapticMixer();
second.Play(HapticMixer.Effect.NoteHit, 1, 0, 0);
second.Play(HapticMixer.Effect.NoteHit, 1, 0.010, 1);
Check(second.Next(0.010, Frame) != null, "a silent note does not swallow the next one");

var cleared = new HapticMixer { Holding = 1, Tracing = 1, Pull = 1 };
cleared.Play(HapticMixer.Effect.SnapOff, 1, 0);
cleared.Clear();
Check(cleared.Next(0, 0.016) == null, "Clear silences the mixer");

var hit = new HapticMixer();
hit.Play(HapticMixer.Effect.NoteHit, 1, 0);
Check(hit.Next(0, 0.016) is { } first && Math.Abs(first.Amplitude - 0.85) < 0.001, "parts that follow each other in one frame do not add up");
var late = new HapticMixer();
late.Play(HapticMixer.Effect.NoteHit, 1, 0);
Check(late.Next(0.5, 0.016) is { } skipped && Math.Abs(skipped.Amplitude - 0.85) < 0.001, "an impact that a long frame skipped is still felt");
Check(late.Next(0.516, 0.016) == null, "and only once");

Console.WriteLine(failures == 0 ? "All checks passed" : $"{failures} checks FAILED");
return failures;
