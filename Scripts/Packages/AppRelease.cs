using System;
using System.IO;
using System.Text.Json;

namespace Xrcade.Packages;

/// <summary>
/// The file xrcade-app.json beside XRCade itself: the newest version of the program. Free of Godot types, see tests/Packages.Tests.
/// </summary>
public sealed record AppRelease(string Version)
{
    public const string FileName = "xrcade-app.json";
    public const int CurrentFormat = 1;
    public const int MaxBytes = 4 << 10;

    /// <exception cref="IOException">It is wrong. The message is for the player.</exception>
    public static AppRelease Parse(string json)
    {
        static IOException Wrong(string what) => new($"The {FileName} is wrong: {what}");
        try
        {
            using var document = JsonDocument.Parse(json.TrimStart('\uFEFF'));
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                throw Wrong("it is not an object");
            if (!root.TryGetProperty("format", out var format) || format.ValueKind != JsonValueKind.Number || !format.TryGetInt32(out int number) || number != CurrentFormat)
                throw Wrong($"format must be {CurrentFormat}");
            if (!root.TryGetProperty("version", out var value) || value.ValueKind != JsonValueKind.String)
                throw Wrong("version is missing");
            string version = value.GetString().Trim();
            return PackageManifest.IsVersion(version) ? new AppRelease(version) : throw Wrong("the version is not possible");
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException)
        {
            throw new IOException($"The {FileName} is damaged", e);
        }
    }
}
