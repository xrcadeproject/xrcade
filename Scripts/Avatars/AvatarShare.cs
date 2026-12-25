using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using Xrcade.Play;
using Xrcade.Settings;

namespace Xrcade.Avatars;

/// <summary>
/// Autoload "AvatarShare": tells the other players in the room which avatar this one wears, and gets theirs.
/// A file is asked for only when this PC does not have it, comes in pieces beside everything else, and is
/// checked before it is used.
/// </summary>
public partial class AvatarShare : Node
{
    public static AvatarShare Instance { get; private set; }

    private const double LocalBytesPerSecond = 8e6, LocalWhilePlaying = 1e6, InternetBytesPerSecond = 500e3, InternetWhilePlaying = 60e3;
    private const double GiveUpSeconds = 30;
    private const int TellEveryBytes = AvatarUploads.MostOnTheWay / 4, HashBytes = 32, MostDownloads = 3;

    private sealed class Worn
    {
        public string Hash = "";
        public int Size;
        public float EyeHeight = 1.6f;
        /// <summary>The file is on this PC and has been checked.</summary>
        public bool Ready;
        /// <summary>Sent wrongly, or not at all. It is not asked for again until the player changes.</summary>
        public bool Failed;
    }

    private sealed class Download
    {
        public string Hash;
        public byte[] Bytes;
        public int Arrived, Told;
        public double Quiet;
    }

    private readonly Dictionary<int, Worn> _worn = new();
    private readonly Dictionary<int, Download> _downloads = new();
    private readonly HashSet<string> _checking = new();
    private readonly AvatarUploads _uploads = new();
    private readonly byte[] _piece = new byte[AvatarUploads.PieceBytes];
    private PlayRoom _room;
    private FileStream _file;
    private string _fileHash = "";

    /// <summary>A player wears another avatar now, or its file has arrived. Argument: the player's id.</summary>
    public event Action<int> Changed;

    /// <summary>Hash of the avatar to show for a player, "" for the plain body.</summary>
    public string ReadyFor(int player) => AvatarSettings.Others.Value && _worn.TryGetValue(player, out var worn) && worn.Ready ? worn.Hash : "";
    public float EyeHeightOf(int player) => _worn.TryGetValue(player, out var worn) ? worn.EyeHeight : 1.6f;
    /// <summary>For tests: bytes received since the start.</summary>
    public long ReceivedBytes { get; private set; }

    public override void _EnterTree() => Instance = this;

    public override void _Ready()
    {
        ProcessMode = ProcessModeEnum.Always;
        _room = PlayRoom.Instance;
        if (_room == null)
        {
            SetProcess(false);
            return;
        }
        _room.PlayerJoined += OnJoined;
        _room.PlayerLeft += OnLeft;
        _room.Received += OnReceived;
        Config.Changed += OnConfigChanged;
        AvatarStore.Changed += OnStoreChanged;
    }

    public override void _ExitTree()
    {
        if (Instance == this)
            Instance = null;
        CloseFile();
        if (_room == null)
            return;
        _room.PlayerJoined -= OnJoined;
        _room.PlayerLeft -= OnLeft;
        _room.Received -= OnReceived;
        Config.Changed -= OnConfigChanged;
        AvatarStore.Changed -= OnStoreChanged;
    }

    private void OnJoined(Player player) => Announce(player.Id);

    private void OnLeft(Player player)
    {
        _uploads.Stop(player.Id);
        _downloads.Remove(player.Id);
        _worn.Remove(player.Id);
        Fetch();
    }

    private void OnConfigChanged(string path)
    {
        if (!AvatarSettings.Concerns(path))
            return;
        Announce(0);
        if (path != AvatarSettings.Section && path != AvatarSettings.Others.Path)
            return;
        if (!AvatarSettings.Others.Value)
        {
            foreach (int player in _downloads.Keys.ToArray())
                Cancel(player);
        }
        foreach (int player in _worn.Keys.ToArray())
            Changed?.Invoke(player);
        Fetch();
    }

    /// <summary>The worn avatar was removed, or one that somebody else wears was imported.</summary>
    private void OnStoreChanged()
    {
        CloseFile();
        Announce(0);
        Fetch();
    }

    // ---- the own avatar --------------------------------------------------------------

    private void Announce(int to)
    {
        string hash = AvatarSettings.Selected;
        string path = AvatarStore.PathOf(hash);
        long size = path == null ? 0 : new FileInfo(path).Length;
        if (size is <= 0 or > AvatarFile.MostBytes)
            hash = "";
        if (hash != _fileHash)
        {
            // Who still gets the old one asks for the new one now.
            _uploads.Clear();
            CloseFile();
            _fileHash = hash;
        }
        _room.Send(Topic.Avatar, to, true, w =>
        {
            w.Write(AvatarSettings.EyeHeight);
            w.Write(hash.Length > 0 ? (int)size : 0);
            if (hash.Length > 0)
                w.Write(Convert.FromHexString(hash));
        });
    }

    private void OnWanted(Player player, BinaryReader from)
    {
        string hash = ReadHash(from);
        int arrived = from.ReadInt32();
        if (hash != _fileHash || !OpenFile())
            return;
        if (arrived == 0)
            AvatarStore.Log($"sending the avatar to {player.Name}");
        _uploads.Wanted(player.Id, arrived, (int)_file.Length);
    }

    private bool OpenFile()
    {
        if (_file != null)
            return true;
        try
        {
            _file = AvatarStore.PathOf(_fileHash) is { } path ? new FileStream(path, FileMode.Open, System.IO.FileAccess.Read, FileShare.Read | FileShare.Delete) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            AvatarStore.Log($"the avatar cannot be sent: {e.Message}", true);
        }
        return _file != null;
    }

    private void CloseFile()
    {
        _file?.Dispose();
        _file = null;
    }

    private void SendPieces(double delta)
    {
        if (_uploads.Count == 0)
        {
            CloseFile();
            return;
        }
        bool playing = RemotePlayers.SomebodyPlays;
        _uploads.Allow(delta, _room.IsLocal ? playing ? LocalWhilePlaying : LocalBytesPerSecond : playing ? InternetWhilePlaying : InternetBytesPerSecond);
        try
        {
            while (_uploads.Next(out int player, out int offset, out int length))
            {
                if (!OpenFile())
                    throw new IOException("the file is gone");
                _file.Position = offset;
                _file.ReadExactly(_piece, 0, length);
                _room.SendPiece(Topic.AvatarPart, player, w =>
                {
                    w.Write(Convert.FromHexString(_fileHash));
                    w.Write(offset);
                    w.Write(_piece, 0, length);
                });
            }
        }
        catch (IOException e)
        {
            AvatarStore.Log($"the avatar cannot be sent: {e.Message}", true);
            _uploads.Clear();
            CloseFile();
        }
    }

    // ---- avatars of others ---------------------------------------------------------------

    private void OnReceived(Player player, Topic topic, BinaryReader from)
    {
        if (topic == Topic.Avatar)
            OnAvatar(player, from);
        else if (topic == Topic.AvatarWanted)
            OnWanted(player, from);
        else if (topic == Topic.AvatarPart)
            OnPart(player, from);
    }

    private static string ReadHash(BinaryReader from)
    {
        byte[] hash = from.ReadBytes(HashBytes);
        return hash.Length == HashBytes ? Convert.ToHexStringLower(hash) : throw new IOException("no hash");
    }

    private void OnAvatar(Player player, BinaryReader from)
    {
        float eyes = from.ReadSingle();
        int size = from.ReadInt32();
        if (!float.IsFinite(eyes) || size is < 0 or > AvatarFile.MostBytes)
            throw new IOException("not an avatar");
        string hash = size > 0 ? ReadHash(from) : "";
        if (!_worn.TryGetValue(player.Id, out var worn))
            _worn[player.Id] = worn = new Worn();
        worn.EyeHeight = Math.Clamp(eyes, 0.5f, 3);
        if (worn.Hash == hash)
            return;
        // What the player wore before is no longer sent.
        _downloads.Remove(player.Id);
        (worn.Hash, worn.Size, worn.Ready, worn.Failed) = (hash, size, false, false);
        Fetch();
        // Without a new avatar the plain body comes back at once, otherwise the old one stays until it is here.
        if (hash.Length == 0)
            Changed?.Invoke(player.Id);
    }

    /// <summary>Asks for what is missing, the same file only once and not too many at a time.</summary>
    private void Fetch()
    {
        if (!AvatarSettings.Others.Value)
            return;
        foreach (var (player, worn) in _worn.ToArray())
        {
            if (worn.Hash.Length == 0 || worn.Ready || worn.Failed || _checking.Contains(worn.Hash))
                continue;
            if (AvatarStore.PathOf(worn.Hash) != null)
            {
                worn.Ready = true;
                Changed?.Invoke(player);
                continue;
            }
            if (_downloads.Count >= MostDownloads || _downloads.Values.Any(d => d.Hash == worn.Hash))
                continue;
            _downloads[player] = new Download { Hash = worn.Hash, Bytes = new byte[worn.Size] };
            Tell(player, worn.Hash, 0);
        }
    }

    private void Tell(int player, string hash, int arrived) => _room.Send(Topic.AvatarWanted, player, true, w =>
    {
        w.Write(Convert.FromHexString(hash));
        w.Write(arrived);
    });

    private void Cancel(int player)
    {
        if (_downloads.Remove(player, out var download))
            Tell(player, download.Hash, -1);
    }

    private void OnPart(Player player, BinaryReader from)
    {
        string hash = ReadHash(from);
        int offset = from.ReadInt32();
        // Pieces of an avatar the player has changed since, or that nobody wants any more, are still on their way.
        if (!_downloads.TryGetValue(player.Id, out var download) || download.Hash != hash || offset != download.Arrived)
            return;
        int length = (int)(from.BaseStream.Length - from.BaseStream.Position);
        if (length <= 0 || length > download.Bytes.Length - offset)
            throw new IOException("a piece that does not fit");
        from.BaseStream.ReadExactly(download.Bytes, offset, length);
        download.Arrived += length;
        download.Quiet = 0;
        ReceivedBytes += length;
        bool whole = download.Arrived == download.Bytes.Length;
        if (whole || download.Arrived - download.Told >= TellEveryBytes)
        {
            download.Told = download.Arrived;
            Tell(player.Id, hash, download.Arrived);
        }
        if (!whole)
            return;
        _downloads.Remove(player.Id);
        Check(player, download);
        Fetch();
    }

    private async void Check(Player from, Download download)
    {
        _checking.Add(download.Hash);
        try
        {
            var info = await Task.Run(() => AvatarStore.Keep(download.Hash, download.Bytes));
            AvatarStore.Log($"{from.Name}'s avatar has arrived, {download.Bytes.Length / 1e6:0.0} MB: {info.Name}");
        }
        catch (Exception e) when (e is AvatarFileException or IOException or UnauthorizedAccessException)
        {
            AvatarStore.Log($"{from.Name}'s avatar cannot be used: {e.Message}", true);
            if (_worn.TryGetValue(from.Id, out var worn) && worn.Hash == download.Hash)
                worn.Failed = true;
        }
        _checking.Remove(download.Hash);
        if (IsInstanceValid(this) && IsInsideTree())
            Fetch();
    }

    public override void _Process(double delta)
    {
        SendPieces(delta);
        foreach (var (player, download) in _downloads)
        {
            if ((download.Quiet += delta) < GiveUpSeconds)
                continue;
            AvatarStore.Log("an avatar does not arrive", true);
            if (_worn.TryGetValue(player, out var worn))
                worn.Failed = true;
            Cancel(player);
            Fetch();
            break;
        }
    }
}
