using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Concentus;
using Concentus.Enums;
using Godot;
using Xrcade.Settings;

namespace Xrcade.Play;

/// <summary>
/// The player's own voice: takes the microphone, removes noise, leaves out silence, and sends the rest as Opus.
/// Also the "Voice" settings page. The voices of the others are played by their <see cref="RemotePlayer"/>.
/// </summary>
public sealed partial class VoiceChat : Node, ISettingsPage
{
    public const int Rate = 48000, FrameSamples = 960; // 20 ms
    private const int BitsPerSecond = 32000, HangFrames = 20;
    private const float QuietestDb = -60, LoudestDb = -20;
    private const double TestSeconds = 60;
    private const string BusName = "Microphone", MuteButton = "ax_button";
    private const Key TalkKey = Key.V;

    public static readonly BoolSetting MicrophoneOn = new() { Path = "play.microphone", Label = "Microphone", Default = false };
    public static readonly ListSetting Device = new()
    {
        Path = "voice.device", Label = "Device", EmptyText = "Windows default",
        Options = () => AudioServer.GetInputDeviceList().Where(name => name != "Default").ToArray(),
    };
    public static readonly BoolSetting HoldToTalk = new() { Path = "voice.hold_to_talk", Label = "Talk", OffText = "Always", OnText = "While held", Default = false };
    public static readonly BoolSetting ButtonOn = new()
    {
        Path = "voice.button", Label = "Microphone button", Default = true,
        Hint = "X on the left controller (A on an Index), or V on the PC keyboard. Turns the microphone on and off, or is held to talk.",
    };
    public static readonly FloatSetting Gain = new()
    {
        Path = "voice.gain", Label = "Microphone volume", Percent = true, Min = 0, Max = 3, Step = 0.05f, Default = 1,
    };
    public static readonly BoolSetting NoiseFilterOn = new() { Path = "voice.noise_filter", Label = "Noise suppression", Default = true };
    public static readonly FloatSetting Threshold = new()
    {
        Path = "voice.threshold", Label = "Activation level", Unit = "%", Format = "0", Min = 0, Max = 100, Step = 1, Default = 40,
        Hint = "Anything quieter is not sent. Raise it until the bar stays below the mark while you are silent.",
    };
    public static readonly BoolSetting IconOn = new() { Path = "voice.icon", Label = "Microphone icon in view", Default = true };
    public static readonly FloatSetting Volume = new()
    {
        Path = "play.voice_volume", Label = "Volume of voices", Percent = true, Min = 0, Max = 3, Step = 0.1f, Default = 1, MinText = "Off",
    };
    public static readonly FloatSetting Range = new()
    {
        Path = "voice.range", Label = "Hearing distance", Unit = "m", Format = "0", Min = 3, Max = 25, Step = 1, Default = 25,
        Hint = "Voices get quieter with distance and end here.",
    };

    private readonly IOpusEncoder _encoder;
    private readonly float[] _frame = new float[FrameSamples];
    private readonly byte[] _packet = new byte[1200];
    private readonly Vector2[] _heard = new Vector2[FrameSamples];
    private AudioStreamPlayer _microphone, _monitor;
    private SoundOut _monitorOut;
    private AudioEffectCapture _capture;
    private NoiseFilter _filter;
    private int _filled, _hang;
    private uint _number;
    private double _step, _at, _testLeft;
    private float _before;
    private bool _buttonDown, _keyDown;

    /// <summary>The player speaks right now and others can hear it.</summary>
    public bool Speaking => _hang > 0 && MayTalk;
    /// <summary>Loudness of the microphone on the scale of <see cref="Threshold"/>, 0 to 100.</summary>
    public float Level { get; private set; }
    /// <summary>The player hears the own microphone.</summary>
    public bool IsTesting => _testLeft > 0;
    /// <summary>What the player says now would reach the others.</summary>
    public bool MayTalk => MicrophoneOn.Value && (!HoldToTalk.Value || _buttonDown || _keyDown);

    public VoiceChat()
    {
        _encoder = OpusCodecFactory.CreateEncoder(Rate, 1, OpusApplication.OPUS_APPLICATION_VOIP);
        _encoder.Bitrate = BitsPerSecond;
        _encoder.UseInbandFEC = true;
        _encoder.PacketLossPercent = 5;
        _encoder.Complexity = 5;
    }

    // ---- settings page --------------------------------------------------------------

    public string SettingsTitle => "Voice";
    public string SettingsIcon => UI.Icons.Microphone;
    public int SettingsOrder => -2;
    public string SettingsSection => "voice";
    public bool SettingsResetByTab => true;

    public IEnumerable<SettingDef> GetSettings() => new SettingDef[]
    {
        new TabBreak("Microphone"), MicrophoneOn, HoldToTalk, Device, Gain, new CustomSetting { Build = () => new MicrophoneTest(this) },
        new FoldSetting("Advanced"), Threshold, NoiseFilterOn, ButtonOn, IconOn,
        new TabBreak("Other players"), Volume, Range,
    };

    public override void _EnterTree()
    {
        AddToGroup(ISettingsPage.Group);
        Config.Changed += OnConfigChanged;
    }

    public override void _ExitTree()
    {
        Config.Changed -= OnConfigChanged;
        if (_microphone != null)
            Switch(false);
        _filter?.Dispose();
        _filter = null;
    }

    private void OnConfigChanged(string path)
    {
        if (_microphone != null && path is "voice" or "voice.device")
            Switch(false); // opens again with the other device
    }

    // ---- talking --------------------------------------------------------------------

    public override void _Process(double delta)
    {
        ReadButton();
        if (_testLeft > 0 && (_testLeft -= delta) <= 0)
            Test(false);
        bool on = IsTesting || MicrophoneOn.Value && PlayRoom.Instance.IsShared;
        if (on != (_microphone != null))
            Switch(on);
        if (!on)
            return;
        int available = _capture.GetFramesAvailable();
        if (available > 0)
            FeedFrames(_capture.GetBuffer(available), AudioServer.GetMixRate());
    }

    private void ReadButton()
    {
        bool down = ButtonOn.Value && XRServer.GetTracker("left_hand") is XRPositionalTracker hand && hand.Call(XRPositionalTracker.MethodName.GetInput, MuteButton) is { VariantType: Variant.Type.Bool } value && value.AsBool();
        if (down == _buttonDown)
            return;
        _buttonDown = down;
        if (down)
            OnButton();
    }

    public override void _UnhandledKeyInput(InputEvent ev)
    {
        if (ev is not InputEventKey { PhysicalKeycode: TalkKey, Echo: false } key || key.IsCommandOrControlPressed() || key.AltPressed || !ButtonOn.Value && key.Pressed)
            return;
        _keyDown = key.Pressed;
        if (key.Pressed)
            OnButton();
    }

    private void OnButton()
    {
        // Alone it would only surprise somebody who touched the button by accident.
        if (HoldToTalk.Value || !PlayRoom.Instance.IsShared && !IsTesting)
            return;
        MicrophoneOn.Value = !MicrophoneOn.Value;
        if (_buttonDown && XRHaptic.instance is { } haptic && IsInstanceValid(haptic))
            haptic.SendHapticPulse(XRHaptic.Hand.Left, MicrophoneOn.Value ? XRHaptic.HapticType.Medium : XRHaptic.HapticType.Light);
    }

    /// <summary>Plays the own microphone to the player for a while.</summary>
    public void Test(bool on)
    {
        if (on == IsTesting && on == (_monitor != null))
            return;
        _testLeft = on ? TestSeconds : 0;
        _monitor?.QueueFree();
        _monitor = null;
        _monitorOut = null;
        if (!on)
            return;
        AddChild(_monitor = new AudioStreamPlayer());
        _monitorOut = new SoundOut(_monitor, 0.06f);
    }

    // The microphone is only open while it is switched on and somebody is there, or during a test.
    private void Switch(bool on)
    {
        _filled = _hang = 0;
        Level = 0;
        if (!on)
        {
            _microphone.QueueFree();
            _microphone = null;
            AudioServer.RemoveBus(AudioServer.GetBusIndex(BusName));
            return;
        }
        // A device that is not plugged in: the one of Windows.
        string device = Device.Value;
        AudioServer.InputDevice = device.Length > 0 && AudioServer.GetInputDeviceList().Contains(device) ? device : "Default";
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
        _frame[_filled++] = sample;
        if (_filled < FrameSamples)
            return;
        _filled = 0;
        if (NoiseFilterOn.Value)
            (_filter ??= new NoiseFilter()).Clean(_frame);
        float gain = Gain.Value, sum = 0;
        for (int i = 0; i < _frame.Length; i++)
        {
            _frame[i] = Math.Clamp(_frame[i] * gain, -1, 1);
            sum += _frame[i] * _frame[i];
        }
        float db = Mathf.LinearToDb(MathF.Sqrt(sum / FrameSamples) + 1e-6f);
        Level = Math.Clamp((db - QuietestDb) / (LoudestDb - QuietestDb) * 100, 0, 100);
        if (Level > Threshold.Value || Threshold.Value <= 0)
            _hang = HangFrames;
        else if (_hang > 0)
            _hang--;
        // Numbers go on in silence, so the others know that nothing is missing.
        _number++;
        if (_hang == 0)
            return;
        if (_monitorOut != null)
        {
            for (int i = 0; i < _frame.Length; i++)
                _heard[i] = new Vector2(_frame[i], _frame[i]);
            _monitorOut.Add(_heard);
        }
        if (!MayTalk || !PlayRoom.Instance.IsShared)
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
