using System;
using System.Buffers.Binary;
using System.IO;
using System.Runtime.InteropServices;
using Concentus;
using Concentus.Enums;
using Godot;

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
    private int _processId;
    private uint _number;
    private string _problem = "";

    private AudioStreamPlayer _player;
    private SoundOut _out;
    private uint _expected;

    private readonly short[] _piece = new short[CodedFrames * 2];
    private readonly byte[] _coded = new byte[1200];
    private int _filled;
    private IOpusEncoder _encoder;
    private IOpusDecoder _decoder;

    public GameSoundShare() { }
    public GameSoundShare(string cabinet) { _cabinet = cabinet; }

    /// <summary>Pieces that did not arrive.</summary>
    public long Missing { get; private set; }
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
        _processId = processId;
        _source?.Call("close");
        _source = null;
        if (processId == 0)
            return;
        _source = ClassDB.Instantiate("GameSound").As<RefCounted>();
        _source?.Call("open", processId);
    }

    public override void _Process(double delta)
    {
        if (_source == null)
            return;
        if (_source.Call("get_problem").AsString() is { Length: > 0 } problem && problem != _problem)
            PlayRoom.Log($"the game's sound cannot be shared: {_problem = problem}", true);
        byte[] sound = _source.Call("read").AsByteArray();
        if (PlayRoom.Instance?.IsLocal == false)
        {
            SendCoded(MemoryMarshal.Cast<byte, short>(sound));
            return;
        }
        for (int at = 0; at < sound.Length; at += MostFrames * FrameBytes)
        {
            int length = Math.Min(sound.Length - at, MostFrames * FrameBytes), from = at;
            _number++;
            PlayRoom.Instance?.Send(Topic.GameSound, 0, false, w =>
            {
                w.Write(_cabinet);
                w.Write(_number);
                w.Write(false);
                w.Write((ushort)(length / FrameBytes));
                w.Write(sound, from, length);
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
        float volume = PlayRoom.GameVolume.Value;
        if (_player == null)
        {
            AddChild(_player = new AudioStreamPlayer { Name = "GameSound" });
            _out = new SoundOut(_player, coded ? InternetReserveSeconds : ReserveSeconds);
            _expected = number;
        }
        _player.VolumeDb = Mathf.LinearToDb(volume);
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
