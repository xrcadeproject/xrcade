using System;
using System.Buffers.Binary;
using System.IO;
using System.Runtime.InteropServices;
using Concentus;
using Concentus.Enums;
using Godot;
using Xrcade.Sound;

namespace Xrcade.Play;

/// <summary>Sends what a game plays to the players on other PCs, or plays what arrives from one.</summary>
public sealed partial class GameSoundShare : Node
{
    private const int FrameBytes = 4, MostFrames = 300; // a packet fits into one network packet
    private const float ReserveSeconds = 0.045f, InternetReserveSeconds = 0.1f;
    // Over the internet the sound is coded: 20 ms at a time.
    private const int Rate = 48000, CodedFrames = 960, CodedBitsPerSecond = 128_000;
    private const int MostMissing = 10;

    private readonly string _cabinet;
    private RefCounted _source;
    private SharedSoundReader _sharedReader;
    private int _sharedPid;
    private int _processId;
    private uint _number;
    private string _problem = "";

    private AudioStreamPlayer _player;
    private SoundOut _out;
    private uint _expected;
    private float _distanceLevel = 1f;
    private int _appliedPid;

    private readonly short[] _piece = new short[CodedFrames * 2];
    private readonly byte[] _coded = new byte[1200];
    private int _filled;
    private IOpusEncoder _encoder;
    private IOpusDecoder _decoder;

    public GameSoundShare() { }
    public GameSoundShare(string cabinet) { _cabinet = cabinet; }

    /// <summary>Pieces that did not arrive.</summary>
    public long Missing { get; private set; }
    /// <summary>This sound is being sent to another PC for the recorded program.</summary>
    public bool IsSharing => _processId > 0;
    public int ProcessId => _processId;
    public double Waiting => _out?.Waiting ?? 0;
    /// <summary>How often the sound ran out.</summary>
    public int Gaps => _out?.Gaps ?? 0;
    public long Played { get; private set; }
    public float Loudest { get; private set; }

    /// <summary>Records this program, 0 for none.</summary>
    public void Record(int processId)
    {
        if (processId == _processId)
            return;
        if (_appliedPid > 0)
            GameVolume.Active?.SetGuestListening(_appliedPid, false);
        _processId = processId;
        _appliedPid = processId;
        if (processId > 0)
            GameVolume.Active?.SetGuestListening(processId, true);
        _source?.Call("close");
        _source = null;
        _sharedReader?.Dispose();
        _sharedReader = null;
        _sharedPid = 0;
        if (processId == 0)
            return;
        if (!(GameSounds.Instance?.RoomShareSource(_cabinet, out _) ?? false))
            OpenLoopback(processId);
    }

    /// <summary>Volume factor from the cabinet's distance to the listener, as computed by <see cref="GameSounds"/>.</summary>
    public void SetDistanceLevel(float level)
    {
        _distanceLevel = Math.Clamp(float.IsFinite(level) ? level : 0f, 0f, 1f);
        UpdateVolume();
    }

    private void UpdateVolume()
    {
        if (_player == null)
            return;
        float volume = PlayRoom.GameVolume.Value * _distanceLevel * SoundSettings.OutputScale;
        _player.VolumeDb = volume <= 0.00001f ? -80f : Mathf.LinearToDb(volume);
    }

    public override void _Process(double delta)
    {
        if (_processId <= 0)
            return;
        if (GameSounds.Instance != null && GameSounds.Instance.RoomShareSource(_cabinet, out int sharedPid))
        {
            UseShared(sharedPid);
            return;
        }
        UseLoopback();
    }

    private void OpenLoopback(int processId)
    {
        _source = ClassDB.Instantiate("GameSound").As<RefCounted>();
        _source?.Call("open", processId);
    }

    private void UseShared(int processId)
    {
        if (_source != null)
        {
            byte[] pending = _source.Call("read").AsByteArray();
            if (pending.Length > 0)
                EmitCaptured(pending);
            _source.Call("close");
            _source = null;
        }
        if (_sharedReader == null || _sharedPid != processId)
        {
            _sharedReader?.Dispose();
            _sharedPid = processId;
            _sharedReader = new SharedSoundReader(processId);
        }
        short[] pcm = _sharedReader.ReadPcm16();
        if (pcm.Length > 0)
            SendPcm(pcm);
    }

    private void UseLoopback()
    {
        if (_sharedReader != null)
        {
            _sharedReader.Dispose();
            _sharedReader = null;
            _sharedPid = 0;
        }
        if (_source == null)
            OpenLoopback(_processId);
        if (_source == null)
            return;
        if (_source.Call("get_problem").AsString() is { Length: > 0 } problem && problem != _problem)
            PlayRoom.Log($"the game's sound cannot be shared: {_problem = problem}", true);
        byte[] sound = _source.Call("read").AsByteArray();
        if (sound.Length > 0)
        {
            EmitCaptured(sound);
        }
    }

    private void EmitCaptured(byte[] sound)
    {
        float applied = _processId > 0 ? GameVolume.Active?.AppliedVolumeOf(_processId) ?? 1f : 1f;
        float divisor = Math.Clamp(float.IsFinite(applied) ? applied : 1f, 0.001f, 1f);
        short[] pcm = GameSoundCapture.ToPcm16(sound, divisor);
        SendPcm(pcm);
    }

    private void SendPcm(short[] pcm)
    {
        if (pcm.Length == 0)
            return;
        if (PlayRoom.Instance?.IsLocal == false)
        {
            SendCoded(pcm);
            return;
        }
        byte[] bytes = MemoryMarshal.AsBytes(pcm.AsSpan()).ToArray();
        for (int at = 0; at < bytes.Length; at += MostFrames * FrameBytes)
        {
            int length = Math.Min(bytes.Length - at, MostFrames * FrameBytes), from = at;
            _number++;
            PlayRoom.Instance?.Send(Topic.GameSound, 0, false, w =>
            {
                w.Write(_cabinet);
                w.Write(_number);
                w.Write(false);
                w.Write((ushort)(length / FrameBytes));
                w.Write(bytes, from, length);
            });
        }
    }

    private void SendCoded(ReadOnlySpan<short> sound)
    {
        if (_encoder == null)
        {
            _encoder = OpusCodecFactory.CreateEncoder(Rate, 2, OpusApplication.OPUS_APPLICATION_AUDIO);
            _encoder.Bitrate = CodedBitsPerSecond;
            _encoder.Complexity = 5;
        }
        while (sound.Length > 0)
        {
            int count = Math.Min(sound.Length, _piece.Length - _filled);
            sound[..count].CopyTo(_piece.AsSpan(_filled));
            sound = sound[count..];
            if ((_filled += count) < _piece.Length)
                return;
            _filled = 0;
            int length = _encoder.Encode(_piece, CodedFrames, _coded, _coded.Length);
            _number++;
            PlayRoom.Instance.Send(Topic.GameSound, 0, false, w =>
            {
                w.Write(_cabinet);
                w.Write(_number);
                w.Write(true);
                w.Write((ushort)length);
                w.Write(_coded, 0, length);
            });
        }
    }

    private byte[] Decode(byte[] packet)
    {
        _decoder ??= OpusCodecFactory.CreateDecoder(Rate, 2);
        var samples = new short[CodedFrames * 2];
        try
        {
            int count = _decoder.Decode(packet, samples, CodedFrames);
            return MemoryMarshal.AsBytes(samples.AsSpan(0, count * 2)).ToArray();
        }
        catch (OpusException)
        {
            return Array.Empty<byte>(); // damaged: the next one is on its way
        }
    }

    public void Play(BinaryReader from)
    {
        uint number = from.ReadUInt32();
        bool coded = from.ReadBoolean();
        int count = from.ReadUInt16();
        byte[] data = from.ReadBytes(coded ? count : count * FrameBytes);
        if (coded)
        {
            data = Decode(data);
            count = data.Length / FrameBytes;
        }
        if (data.Length < count * FrameBytes || count == 0)
            return;
        if (_player == null)
        {
            AddChild(_player = new AudioStreamPlayer { Name = "GameSound" });
            _out = new SoundOut(_player, coded ? InternetReserveSeconds : ReserveSeconds);
            _expected = number;
        }
        UpdateVolume();
        int missing = (int)(number - _expected);
        if (missing < 0 && missing > -MostMissing)
            return; // came too late
        _expected = number + 1;
        if (missing is > 0 and < MostMissing)
        {
            Missing += missing;
            _out.Add(new Vector2[count * missing]);
        }
        var frames = new Vector2[count];
        for (int i = 0; i < count; i++)
            frames[i] = new Vector2(Sample(i * FrameBytes), Sample(i * FrameBytes + 2));
        Played += count;
        Loudest = Math.Max(Loudest, frames[0].X);
        _out.Add(frames);

        float Sample(int at) => BinaryPrimitives.ReadInt16LittleEndian(data.AsSpan(at)) / 32768f;
    }

    public override void _ExitTree() => Record(0);
}
