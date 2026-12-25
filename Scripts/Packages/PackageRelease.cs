using System;
using System.IO;
using System.Linq;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace Xrcade.Packages;

/// <summary>
/// The file xrcade.json beside a package in a release: what the package is, so that XRCade can show it and look for updates
/// without loading all of it. See docs/package-sources.md. Free of Godot types.
/// </summary>
public sealed record PackageRelease(PackageKind Kind, string Id, string Name, string Author, string Version, int MinApi, string Description, string File, string Sha256, long Size)
{
    public const string FileName = "xrcade.json";
    public const int CurrentFormat = 1;
    public const int MaxBytes = 64 << 10;

    /// <exception cref="IOException">It is wrong. The message is for the player.</exception>
    public static PackageRelease Parse(string json)
    {
        static IOException Wrong(string what) => new($"The {FileName} of this release is wrong: {what}");
        try
        {
            using var document = JsonDocument.Parse(json.TrimStart('\uFEFF'));
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                throw Wrong("it is not an object");
            JsonElement Field(string name, JsonValueKind kind) => root.TryGetProperty(name, out var value) && value.ValueKind == kind ? value : throw Wrong($"{name} is missing");
            string Text(string name, int longest)
            {
                string text = Field(name, JsonValueKind.String).GetString().Trim();
                return text.Length > 0 && text.Length <= longest && PackageManifest.IsShowable(text) ? text : throw Wrong($"{name} cannot be shown");
            }
            long Number(string name, long least, long most) =>
                Field(name, JsonValueKind.Number).TryGetInt64(out long number) && number >= least && number <= most ? number : throw Wrong($"{name} is not possible");

            if (Number("format", 1, int.MaxValue) != CurrentFormat)
                throw new IOException("This cabinet needs a newer XRCade");
            string type = Text("type", 10), id = Text("id", 40), version = Text("version", 30), sha = Text("sha256", 64).ToUpperInvariant();
            var release = new PackageRelease(type == "room" ? PackageKind.Room : PackageKind.Cabinet, id, Text("name", PackageManifest.MaxName), Text("author", PackageManifest.MaxName),
                version, (int)Number("min_api", 1, int.MaxValue), root.TryGetProperty("description", out var about) && about.ValueKind == JsonValueKind.String && about.GetString().Length > 0
                    ? Text("description", PackageManifest.MaxDescription) : "", Text("file", 60), sha, Number("size", 1, PackageFile.MaxTotalBytes));
            return type is not ("cabinet" or "room") ? throw Wrong("the type is unknown")
                : !PackageManifest.IsId(id) ? throw Wrong("the id is not possible")
                : !PackageManifest.IsVersion(version) ? throw Wrong("the version is not possible")
                : sha.Length != 64 || !sha.All(char.IsAsciiHexDigit) ? throw Wrong("sha256 is not possible")
                : release.File != id + PackageFile.Extension ? throw Wrong($"the file must be {id}{PackageFile.Extension}")
                : release;
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException)
        {
            throw new IOException($"The {FileName} of this release is damaged", e);
        }
    }

    public string ToJson() => JsonSerializer.Serialize(new
    {
        format = CurrentFormat, type = Kind == PackageKind.Room ? "room" : "cabinet", id = Id, name = Name, author = Author, version = Version, min_api = MinApi,
        description = Description, file = File, sha256 = Sha256.ToLowerInvariant(), size = Size,
    }, new JsonSerializerOptions { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }) + "\n";

    /// <summary>What of a checked package differs from what this file says, null when nothing does.</summary>
    public string Mismatch(PackageManifest manifest) =>
        manifest.Id != Id ? "id" : manifest.Version != Version ? "version" : manifest.MinApi != MinApi ? "min_api" : manifest.Kind != Kind ? "type"
        : manifest.Name != Name ? "name" : manifest.Author != Author ? "author" : null;
}
