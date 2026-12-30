using System;
using System.Collections.Generic;

/// <summary>
/// What one controller vibrates like at a moment: short impacts, laid over each other, and the hum of a note that is
/// held. Knows no Godot. A controller plays one strength and frequency at a time, so the loudest part sets the frequency.
/// </summary>
public sealed class HapticMixer
{
    public enum Effect
    {
        /// <summary>The hand meets glass.</summary>
        GlassTouch,
        GlassLeave,
        /// <summary>From one touch cell to the next without leaving the glass.</summary>
        Crossing,
        /// <summary>A button: its cap gives way, then stops hard.</summary>
        ButtonPress,
        ButtonLeave,
        /// <summary>On top of a touch: there was a note.</summary>
        NoteHit,
        /// <summary>The hand moved over a part of a note that is swiped. Comes again with every part.</summary>
        SwipeTick,
        /// <summary>A held note ended while the hand was on it.</summary>
        HoldEnd,
        /// <summary>The hand was pulled off something it stuck to.</summary>
        SnapOff,
    }

    /// <param name="Frequency">Hertz. 0: the controller's own.</param>
    /// <param name="Seconds">How long to play it. The next output replaces it.</param>
    public readonly record struct Output(double Frequency, double Amplitude, double Seconds);

    // Starts after Delay with Amplitude and fades to nothing over Seconds. Curve 0: does not fade.
    private readonly record struct Part(double Delay, double Seconds, double Frequency, double Amplitude, double Curve, bool ByForce);
    private sealed class Voice
    {
        public readonly double Start, End, Frequency, Amplitude, Curve;
        public bool Played;

        public Voice(double start, double end, double frequency, double amplitude, double curve)
        {
            Start = start;
            End = end;
            Frequency = frequency;
            Amplitude = amplitude;
            Curve = curve;
        }
    }

    private static readonly Dictionary<Effect, Part[]> Effects = new()
    {
        [Effect.GlassTouch] = new Part[] { new(0, 0.010, 230, 0.75, 0, true), new(0.010, 0.030, 170, 0.35, 2, true) },
        [Effect.GlassLeave] = new Part[] { new(0, 0.008, 230, 0.12, 0, false) },
        [Effect.Crossing] = new Part[] { new(0, 0.008, 250, 0.22, 0, false) },
        [Effect.ButtonPress] = new Part[] { new(0, 0.008, 240, 0.40, 0, false), new(0.016, 0.014, 110, 1.0, 0, true), new(0.030, 0.045, 80, 0.5, 2, true) },
        [Effect.ButtonLeave] = new Part[] { new(0, 0.010, 200, 0.40, 0, false), new(0.014, 0.018, 130, 0.18, 1, false) },
        [Effect.NoteHit] = new Part[] { new(0, 0.014, 190, 0.85, 0, false), new(0.014, 0.050, 140, 0.45, 2, false) },
        [Effect.SwipeTick] = new Part[] { new(0, 0.012, 220, 0.65, 0, false), new(0.012, 0.020, 170, 0.25, 2, false) },
        [Effect.HoldEnd] = new Part[] { new(0, 0.012, 210, 0.55, 0, false), new(0.045, 0.014, 240, 0.35, 0, false) },
        [Effect.SnapOff] = new Part[] { new(0, 0.012, 200, 1.0, 0, false), new(0.026, 0.040, 90, 0.4, 2, false) },
    };

    // Several cells of one touch arrive in a few physics steps: one touch, not several.
    private const double SameTouch = 0.035;
    // Below this nothing is felt, and the controller is left alone.
    private const double Silence = 0.02;
    private const double Weakest = 0.45;

    private readonly List<Voice> _voices = new();
    private readonly Dictionary<Effect, double> _last = new();

    /// <summary>Multiplies the length of impacts.</summary>
    public double DurationScale = 1;

    /// <summary>How strong the hum of a held note is. 1: as designed, 0: none is held.</summary>
    public double Holding;

    /// <summary>The same for the finer hum of notes that a hand only has to be on.</summary>
    public double Tracing;

    /// <summary>How far the hand pulls at what it sticks to, 0 to 1 where it comes off. Adds resistance.</summary>
    public double Pull;

    /// <summary>How strong the resistance is. 1: as designed.</summary>
    public double PullStrength = 1;

    /// <param name="force">How hard, 0 to 1. Only impacts of the hand itself get weaker with it.</param>
    /// <param name="strength">What the player chose. 1: as designed, 0: nothing is played.</param>
    public void Play(Effect effect, double force, double now, double strength = 1)
    {
        if (strength <= 0 || _last.TryGetValue(effect, out double before) && now - before < SameTouch)
            return;
        _last[effect] = now;
        double byForce = Weakest + (1 - Weakest) * Math.Clamp(force, 0, 1);
        foreach (var part in Effects[effect])
            Add(part.Delay, part.Seconds, part.Frequency, part.Amplitude * strength * (part.ByForce ? byForce : 1), part.Curve, now);
    }

    /// <summary>A plain vibration.</summary>
    public void Play(double delay, double seconds, double frequency, double amplitude, double now) =>
        Add(delay, seconds, frequency, amplitude, 0, now);

    private void Add(double delay, double seconds, double frequency, double amplitude, double curve, double now)
    {
        double start = now + delay * DurationScale;
        _voices.Add(new Voice(start, start + seconds * DurationScale, frequency, amplitude, curve));
    }

    public void Clear()
    {
        _voices.Clear();
        Holding = Tracing = Pull = 0;
    }

    /// <summary>What to play from now until the next call, <paramref name="frame"/> seconds later. Null: nothing.</summary>
    public Output? Next(double now, double frame)
    {
        double windowEnd = now + frame;
        // Parts only fall after they start, so the peak of this frame is at now or at a part's start.
        // A part not yet played is felt at its start even after a long frame skipped it.
        var times = new List<double> { now };
        foreach (var voice in _voices)
        {
            if (!voice.Played && voice.Start < windowEnd && !times.Contains(voice.Start))
                times.Add(voice.Start);
        }
        double power = 0, frequency = 0, until = 0;
        foreach (double at in times)
        {
            double loudest = 0, hertz = 0, sum = 0;
            void Mix(double level, double hz)
            {
                sum += level * level;
                if (level > loudest)
                    (loudest, hertz) = (level, hz);
            }
            foreach (var voice in _voices)
            {
                if (at < voice.Start || at >= voice.End)
                    continue;
                double left = 1 - (at - voice.Start) / (voice.End - voice.Start);
                Mix(voice.Amplitude * Math.Pow(left, voice.Curve), voice.Frequency);
            }
            if (Holding > 0 || Pull > 0)
            {
                // A slow swell keeps a long hold alive, the skin stops feeling an even hum.
                double hum = Holding * (0.13 + 0.04 * Math.Sin(at * 2 * Math.PI * 5));
                double pull = Math.Clamp(Pull, 0, 1);
                Mix(hum + 0.5 * pull * pull * PullStrength, 90 + 90 * pull);
            }
            if (Tracing > 0)
                Mix(Tracing * (0.11 + 0.05 * Math.Sin(at * 2 * Math.PI * 12)), 200);
            if (sum > power)
                (power, frequency) = (sum, hertz);
        }
        foreach (var voice in _voices)
        {
            if (voice.Start < windowEnd && (voice.End > now || !voice.Played))
            {
                until = Math.Max(until, voice.End);
                voice.Played = true;
            }
        }
        if (Holding > 0 || Pull > 0 || Tracing > 0)
            until = double.PositiveInfinity;
        _voices.RemoveAll(v => v.Played && v.End <= now);
        double amplitude = Math.Min(1, Math.Sqrt(power));
        // A little longer than the frame, so that a late one leaves no gap.
        return amplitude < Silence ? null : new Output(frequency, amplitude, Math.Clamp(until - now, 0.005, Math.Max(0.005, frame * 1.5)));
    }
}
