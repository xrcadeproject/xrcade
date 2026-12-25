using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Godot;

namespace Xrcade.Avatars;

/// <summary>
/// The avatar files on this PC. The player's own ones are in user://avatars, those of other players in
/// user://avatars/received. A file is named after the hash of its content, so the same avatar is kept and
/// sent only once.
/// </summary>
public static class AvatarStore
{
    private const string Folder = "user://avatars", ReceivedFolder = "user://avatars/received";
    private const long MostReceivedBytes = 1024L * 1024 * 1024;
    private const int PictureSide = 512;

    private static List<AvatarInfo> _own;

    /// <summary>An avatar was imported or removed. On the main thread.</summary>
    public static event Action Changed;

    /// <summary>The player's own avatars by name.</summary>
    public static IReadOnlyList<AvatarInfo> Own => _own ??= ReadOwn();

    public static AvatarInfo Find(string hash) => Own.FirstOrDefault(a => a.Hash == hash);

    /// <summary>Where the file with this content is, null when this PC does not have it.</summary>
    public static string PathOf(string hash)
    {
        if (!IsHash(hash))
            return null;
        return new[] { Folder, ReceivedFolder }.Select(folder => In(folder, hash + AvatarFile.Extension)).FirstOrDefault(File.Exists);
    }

    public static Texture2D PictureOf(string hash)
    {
        string path = In(Folder, hash + ".png");
        return File.Exists(path) && Image.LoadFromFile(path) is { } image && !image.IsEmpty() ? ImageTexture.CreateFromImage(image) : null;
    }

    /// <summary>Copies a file into the player's avatars.</summary>
    /// <exception cref="AvatarFileException">It is not a usable avatar.</exception>
    /// <param name="name">For a file that says no name of its own. Without it, the file's name.</param>
    public static async Task<AvatarInfo> Import(string path, string name = null)
    {
        var info = await Task.Run(() =>
        {
            try
            {
                if (new FileInfo(path).Length > AvatarFile.MostBytes)
                    throw new AvatarFileException($"The file is larger than {AvatarFile.MostBytes / 1024 / 1024} MB");
                byte[] bytes = File.ReadAllBytes(path);
                var file = AvatarFile.Read(bytes);
                var found = file.Info.Name.Length > 0 ? file.Info : file.Info with { Name = name ?? Path.GetFileNameWithoutExtension(path) };
                Directory.CreateDirectory(In(Folder));
                SavePicture(file, In(Folder, found.Hash + ".png"));
                Save(In(Folder, found.Hash + AvatarFile.Extension), bytes);
                // Last, because the list is made from these.
                Save(In(Folder, found.Hash + ".json"), JsonSerializer.SerializeToUtf8Bytes(found));
                return found;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Log($"{Path.GetFileName(path)} cannot be imported: {e.Message}", true);
                throw new AvatarFileException("The file cannot be read or saved");
            }
        });
        _own = null;
        Log($"{info.Name} imported");
        Changed?.Invoke();
        return info;
    }

    public static void Remove(string hash)
    {
        if (!IsHash(hash))
            return;
        foreach (string extension in new[] { ".json", ".png", AvatarFile.Extension })
            Delete(In(Folder, hash + extension));
        _own = null;
        Changed?.Invoke();
    }

    /// <summary>
    /// Checks an avatar that arrived and keeps it, so that it does not have to be sent the next time. The oldest
    /// ones go when there are too many. Not on the main thread.
    /// </summary>
    public static AvatarInfo Keep(string hash, byte[] bytes)
    {
        if (AvatarFile.HashOf(bytes) != hash)
            throw new AvatarFileException("Another file arrived than announced");
        var file = AvatarFile.Read(bytes);
        Directory.CreateDirectory(In(ReceivedFolder));
        long left = MostReceivedBytes - bytes.Length;
        foreach (var old in new DirectoryInfo(In(ReceivedFolder)).GetFiles().OrderByDescending(f => f.LastWriteTimeUtc))
        {
            left -= old.Length;
            if (left < 0)
                Delete(old.FullName);
        }
        Save(In(ReceivedFolder, hash + AvatarFile.Extension), bytes);
        return file.Info;
    }

    /// <summary>VRM files in the folders where people keep downloads, newest first.</summary>
    public static IReadOnlyList<(string Path, DateTime Changed)> FindFiles() => Packages.PackageStore.FindFiles(AvatarFile.Extension);

    private static List<AvatarInfo> ReadOwn()
    {
        var found = new List<AvatarInfo>();
        if (!Directory.Exists(In(Folder)))
            return found;
        foreach (string path in Directory.EnumerateFiles(In(Folder), "*.json"))
        {
            try
            {
                var info = JsonSerializer.Deserialize<AvatarInfo>(File.ReadAllBytes(path));
                if (info?.Name != null && IsHash(info.Hash) && File.Exists(In(Folder, info.Hash + AvatarFile.Extension)))
                    found.Add(info);
            }
            catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
            {
                Log($"{Path.GetFileName(path)} cannot be read: {e.Message}", true);
            }
        }
        return found.OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    private static void SavePicture(AvatarFile file, string path)
    {
        if (file.Picture.IsEmpty)
            return;
        byte[] data = file.Picture.ToArray();
        var image = new Image();
        if ((data[0] == 0xFF ? image.LoadJpgFromBuffer(data) : image.LoadPngFromBuffer(data)) != Error.Ok || image.IsEmpty())
            return;
        float scale = Math.Min(1, (float)PictureSide / Math.Max(image.GetWidth(), image.GetHeight()));
        if (scale < 1)
            image.Resize(Math.Max(1, (int)(image.GetWidth() * scale)), Math.Max(1, (int)(image.GetHeight() * scale)), Image.Interpolation.Lanczos);
        image.SavePng(path);
    }

    /// <summary>All of the file or nothing, also when XRCade is closed meanwhile.</summary>
    private static void Save(string path, byte[] bytes)
    {
        string half = $"{path}.{Guid.NewGuid():N}.part";
        try
        {
            File.WriteAllBytes(half, bytes);
            File.Move(half, path, true);
        }
        finally
        {
            File.Delete(half);
        }
    }

    private static void Delete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log($"{Path.GetFileName(path)} cannot be deleted: {e.Message}", true);
        }
    }

    public static bool IsHash(string text) => text is { Length: 64 } && text.All(char.IsAsciiHexDigitLower);

    private static string In(string folder, string file = "") => Path.Combine(ProjectSettings.GlobalizePath(folder), file);

    internal static void Log(string message, bool warning = false)
    {
        string line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [Avatars] {message}";
        if (warning)
            GD.PushWarning(line);
        else
            GD.Print(line);
    }
}
