using System;
using System.IO;
using Concentus;
using Concentus.Enums;
using Godot;

namespace Xrcade.Play;

/// <summary>
/// The player's own voice: takes the microphone, leaves out silence, and sends the rest as Opus. The
/// voices of the others are played by their <see cref="RemotePlayer"/>.
/// </summary>
public sealed partial class VoiceChat : Node
{
    public const int Rate = 48000, FrameSamples = 960; // 20 ms
    private const int BitsPerSecond = 32000;
    private const float QuietLevel = 0.006f; // about -44 dB
    private const int HangFrames = 20;
    private const string BusName = "Microphone";

    private readonly IOpusEncoder _encoder;
    private readonly float[] _frame = new float[FrameSamples];
    private readonly byte[] _packet = new byte[1200];
    private AudioStreamPlayer _microphone;
    private AudioEffectCapture _capture;
    private int _filled, _hang;
    private uint _number;
    private double _step, _at;
    private float _before;

    /// <summary>The player speaks right now and others can hear it.</summary>
    public bool Speaking => _hang > 0;

    public VoiceChat()
    {
        _encoder = OpusCodecFactory.CreateEncoder(Rate, 1, OpusApplication.OPUS_APPLICATION_VOIP);
        _encoder.Bitrate = BitsPerSecond;
        _encoder.UseInbandFEC = true;
        _encoder.PacketLossPercent = 5;
        _encoder.Complexity = 5;
    }

    public override void _Process(double delta)
    {
        bool on = PlayRoom.MicrophoneOn.Value && PlayRoom.Instance.IsShared;
        if (on != (_microphone != null))
            Switch(on);
        if (!on)
            return;
        int available = _capture.GetFramesAvailable();
        if (available > 0)
            FeedFrames(_capture.GetBuffer(available), AudioServer.GetMixRate());
    }

    // The microphone is only opened while it is switched on and somebody is there.
    private void Switch(bool on)
    {
        if (!on)
        {
            _microphone.QueueFree();
            _microphone = null;
            AudioServer.RemoveBus(AudioServer.GetBusIndex(BusName));
            _filled = _hang = 0;
            return;
        }
        int bus = AudioServer.BusCount;
        AudioServer.AddBus();
        AudioServer.SetBusName(bus, BusName);
        // Recorded before the mute, so nobody hears itself.
        AudioServer.SetBusMute(bus, true);
        AudioServer.AddBusEffect(bus, _capture = new AudioEffectCapture { BufferLength = 0.2f });
        AddChild(_microphone = new AudioStreamPlayer { Stream = new AudioStreamMicrophone(), Bus = BusName });
        _microphone.Play();
    }

    /// <summary>Sound to send, at any sample rate.</summary>
    public void FeedFrames(Vector2[] frames, float rate)
    {
        _step = rate / Rate;
        foreach (var frame in frames)
        {
            float now = (frame.X + frame.Y) / 2;
            for (; _at < 1; _at += _step)
                AddSample(Mathf.Lerp(_before, now, (float)_at));
            _at -= 1;
            _before = now;
        }
    }

    private void AddSample(float sample)
    {
        _frame[_filled++] = Math.Clamp(sample, -1, 1);
        if (_filled < FrameSamples)
            return;
        _filled = 0;
        float sum = 0;
        foreach (float value in _frame)
            sum += value * value;
        if (MathF.Sqrt(sum / FrameSamples) > QuietLevel)
            _hang = HangFrames;
        else if (_hang > 0)
            _hang--;
        // Numbers go on in silence, so the others know that nothing is missing.
        _number++;
        if (_hang == 0)
            return;
        int length = _encoder.Encode(_frame, FrameSamples, _packet, _packet.Length);
        PlayRoom.Instance.Send(Topic.Voice, 0, false, w =>
        {
            w.Write(_number);
            w.Write((ushort)length);
            w.Write(_packet, 0, length);
        });
    }
}

/// <summary>Turns the voice packets of one player into sound.</summary>
public sealed class VoiceDecoder
{
    private const int MostRepaired = 3;
    private readonly IOpusDecoder _decoder = OpusCodecFactory.CreateDecoder(VoiceChat.Rate, 1);
    private readonly float[] _samples = new float[VoiceChat.FrameSamples];
    private readonly SoundOut _out;
    private uint _last;

    public VoiceDecoder(SoundOut output) { _out = output; }

    public long Frames { get; private set; }
    /// <summary>Loudness of the last piece, 0 to 1.</summary>
    public float Level { get; private set; }

    public void Take(BinaryReader from)
    {
        uint number = from.ReadUInt32();
        byte[] packet = from.ReadBytes(from.ReadUInt16());
        int step = (int)(number - _last);
        if (step <= 0 && step > -50 || packet.Length == 0)
            return; // came too late
        try
        {
            if (step is > 1 and <= MostRepaired + 1)
            {
                for (int i = step; i > 2; i--)
                    Decode(default, false);
                Decode(packet, true); // the packet also holds the one before it, in lower quality
            }
            Decode(packet, false);
        }
        catch (OpusException) { } // damaged: the next one is on its way
        _last = number;
    }

    private void Decode(ReadOnlySpan<byte> packet, bool previous)
    {
        int count = _decoder.Decode(packet, _samples, VoiceChat.FrameSamples, previous);
        var frames = new Vector2[count];
        float sum = 0;
        for (int i = 0; i < count; i++)
        {
            frames[i] = new Vector2(_samples[i], _samples[i]);
            sum += _samples[i] * _samples[i];
        }
        Level = count == 0 ? 0 : MathF.Sqrt(sum / count);
        Frames++;
        _out.Add(frames);
    }
}
