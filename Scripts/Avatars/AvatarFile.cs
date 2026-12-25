using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Xrcade.Avatars;

/// <summary>What an avatar file says about itself.</summary>
public sealed record AvatarInfo(string Hash, string Name, string Author, string License);

/// <summary>The file cannot be used as an avatar. The message is for the player.</summary>
public sealed class AvatarFileException : Exception
{
    public AvatarFileException(string message) : base(message) { }
}

/// <summary>
/// Checks a VRM file (0.x and 1.0) before the engine reads it. Avatars of other players come over the network,
/// so nothing in them is believed: every index, size and reference is checked, and no other file may be named.
/// </summary>
public sealed class AvatarFile
{
    public const string Extension = ".vrm";
    /// <summary>Largest avatar that can be imported, sent or received.</summary>
    public const int MostBytes = 100 * 1024 * 1024;

    private const uint Magic = 0x46546C67, JsonChunk = 0x4E4F534A, BinaryChunk = 0x004E4942;
    private const int MostNodes = 20_000, MostImageSide = 8192, MostNameLength = 60;
    private const long MostVertices = 2_000_000, MostIndices = 6_000_000, MostElements = 60_000_000, MostPixels = 160_000_000;

    private static readonly string[] NeededBones =
    {
        "hips", "spine", "head", "leftUpperArm", "leftLowerArm", "leftHand", "rightUpperArm", "rightLowerArm", "rightHand",
        "leftUpperLeg", "leftLowerLeg", "leftFoot", "rightUpperLeg", "rightLowerLeg", "rightFoot",
    };
    private static readonly HashSet<string> KnownExtensions = new()
    {
        "VRM", "VRMC_vrm", "VRMC_materials_mtoon", "VRMC_springBone", "VRMC_node_constraint", "VRMC_materials_hdr_emissiveMultiplier",
        "KHR_materials_unlit", "KHR_texture_transform", "KHR_materials_emissive_strength",
    };

    private readonly byte[] _file;
    private readonly JsonObject _json;
    private readonly int _binaryAt, _binaryLength;

    public AvatarInfo Info { get; }
    /// <summary>VRM 0.x.</summary>
    public bool IsOld { get; }
    /// <summary>PNG or JPEG of the avatar, empty when the file has none.</summary>
    public ReadOnlyMemory<byte> Picture { get; }

    /// <exception cref="AvatarFileException">The file is not a usable avatar.</exception>
    public static AvatarFile Read(byte[] file)
    {
        try
        {
            return new AvatarFile(file);
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException or ArgumentException
            or OverflowException or NullReferenceException or KeyNotFoundException or IndexOutOfRangeException or InvalidCastException)
        {
            throw new AvatarFileException("The file is damaged");
        }
    }

    public static string HashOf(ReadOnlySpan<byte> file) => Convert.ToHexStringLower(SHA256.HashData(file));

    private AvatarFile(byte[] file)
    {
        _file = file;
        if (file.Length > MostBytes)
            throw new AvatarFileException($"The file is larger than {MostBytes / 1024 / 1024} MB");
        if (file.Length < 20 || U32(0) != Magic || U32(4) != 2 || U32(16) != JsonChunk)
            throw new AvatarFileException("This is not a VRM file");
        long jsonLength = U32(12), total = U32(8);
        Demand(total <= file.Length && 20 + jsonLength <= total);
        _json = JsonNode.Parse(file.AsSpan(20, (int)jsonLength), default, new JsonDocumentOptions { MaxDepth = 64 }) as JsonObject;
        Demand(_json != null);
        long next = 20 + jsonLength;
        if (next + 8 <= total && U32((int)next + 4) == BinaryChunk)
        {
            _binaryAt = (int)next + 8;
            Demand(_binaryAt + (long)U32((int)next) <= total);
            _binaryLength = (int)U32((int)next);
        }

        var extensions = _json["extensions"] as JsonObject;
        IsOld = extensions?["VRMC_vrm"] == null;
        if ((IsOld ? extensions?["VRM"] : extensions["VRMC_vrm"]) is not JsonObject vrm)
            throw new AvatarFileException("This is a 3D model, but not an avatar");
        foreach (var name in Items("extensionsRequired"))
        {
            if (!KnownExtensions.Contains((string)name))
                throw new AvatarFileException($"The avatar needs {Short((string)name)}, which XRCade does not support");
        }
        CheckBuffers();
        CheckMeshes();
        CheckNodes();
        CheckBones(vrm);
        long pixels = CheckImages();
        if (pixels > MostPixels)
            throw new AvatarFileException("The textures are too large");

        var meta = vrm["meta"] as JsonObject ?? new JsonObject();
        string authors = meta["authors"] is JsonArray list ? string.Join(", ", list.Select(a => (string)a)) : Text(meta["author"]);
        Info = new AvatarInfo(HashOf(file), Short(Text(meta[IsOld ? "title" : "name"])), Short(authors), LicenseOf(meta));
        Picture = PictureOf(meta);
    }

    /// <summary>
    /// The file for the engine. An old avatar loses what it says about materials of version 1.0: some
    /// exporters write both, and its own description is the one that is used. What a file may leave out,
    /// but the add-on reads without asking, is filled in.
    /// </summary>
    public byte[] ForEngine()
    {
        var json = (JsonObject)_json.DeepClone();
        if (IsOld)
        {
            var used = json["extensionsUsed"] as JsonArray ?? new JsonArray();
            foreach (var item in used.Where(IsNewMaterial).ToArray())
                used.Remove(item);
            foreach (var material in json["materials"] as JsonArray ?? new JsonArray())
                (material["extensions"] as JsonObject)?.Remove("VRMC_materials_mtoon");
            CompleteOld((JsonObject)json["extensions"]["VRM"], Items("materials").Count);
        }
        else
        {
            CompleteNew((JsonObject)json["extensions"]["VRMC_vrm"]);
        }
        if (JsonNode.DeepEquals(json, _json))
            return _file;
        byte[] text = JsonSerializer.SerializeToUtf8Bytes(json);
        int padded = (text.Length + 3) & ~3, binary = (_binaryLength + 3) & ~3;
        var file = new byte[20 + padded + 8 + binary];
        Put(0, Magic);
        Put(4, 2);
        Put(8, (uint)file.Length);
        Put(12, (uint)padded);
        Put(16, JsonChunk);
        file.AsSpan(20, padded).Fill((byte)' ');
        text.CopyTo(file, 20);
        Put(20 + padded, (uint)binary);
        Put(24 + padded, BinaryChunk);
        _file.AsSpan(_binaryAt, _binaryLength).CopyTo(file.AsSpan(28 + padded));
        return file;

        void Put(int at, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(at), value);
        static bool IsNewMaterial(JsonNode name) => (string)name == "VRMC_materials_mtoon";
    }

    private static void CompleteOld(JsonObject vrm, int materials)
    {
        Child(vrm, "meta");
        var look = Child(vrm, "firstPerson");
        var offset = Child(look, "firstPersonBoneOffset");
        foreach (string axis in new[] { "x", "y", "z" })
            offset[axis] ??= 0;
        foreach (string way in new[] { "lookAtHorizontalOuter", "lookAtHorizontalInner", "lookAtVerticalUp", "lookAtVerticalDown" })
        {
            var range = Child(look, way);
            range["xRange"] ??= 90;
            range["yRange"] ??= 10;
        }
        foreach (var shape in Objects(List(Child(vrm, "blendShapeMaster"), "blendShapeGroups")))
        {
            shape["name"] ??= "";
            shape["presetName"] ??= "unknown";
            shape["isBinary"] ??= false;
            List(shape, "binds");
            List(shape, "materialValues");
        }
        var hair = Child(vrm, "secondaryAnimation");
        List(hair, "boneGroups");
        List(hair, "colliderGroups");
        var looks = List(vrm, "materialProperties");
        while (looks.Count < materials)
            looks.Add(new JsonObject());
        foreach (var material in Objects(looks))
        {
            // Without a shader of its own a material looks as the 3D model says.
            material["shader"] ??= "VRM_USE_GLTFSHADER";
            foreach (string kind in new[] { "floatProperties", "vectorProperties", "textureProperties", "keywordMap", "tagMap" })
                Child(material, kind);
        }
    }

    private static void CompleteNew(JsonObject vrm)
    {
        Child(vrm, "meta")["modification"] ??= "prohibited";
        var expressions = Child(vrm, "expressions");
        foreach (string kind in new[] { "preset", "custom" })
        {
            foreach (var expression in Child(expressions, kind).Select(e => e.Value).OfType<JsonObject>())
                expression["isBinary"] ??= false;
        }
    }

    private static JsonObject Child(JsonObject of, string name)
    {
        if (of[name] is not JsonObject)
            of[name] = new JsonObject();
        return (JsonObject)of[name];
    }

    private static JsonArray List(JsonObject of, string name)
    {
        if (of[name] is not JsonArray)
            of[name] = new JsonArray();
        return (JsonArray)of[name];
    }

    /// <summary>The objects of a list, after everything else in it was replaced by empty ones.</summary>
    private static IEnumerable<JsonObject> Objects(JsonArray list)
    {
        for (int i = 0; i < list.Count; i++)
        {
            if (list[i] is not JsonObject)
                list[i] = new JsonObject();
        }
        return list.Cast<JsonObject>();
    }

    // ---- checks -----------------------------------------------------------------

    private void CheckBuffers()
    {
        var buffers = Items("buffers");
        if (buffers.Count > 1 || buffers.Any(b => b["uri"] != null) || Items("images").Any(i => i["uri"] != null))
            throw new AvatarFileException("The avatar refers to other files");
        Demand(buffers.All(b => Number(b, "byteLength") <= _binaryLength + 3L));
        foreach (var view in Items("bufferViews"))
        {
            Demand(Number(view, "buffer") == 0 && Number(view, "byteStride") is 0 or >= 4 and <= 252);
            Demand(Number(view, "byteOffset") + Number(view, "byteLength") <= _binaryLength);
        }
        long elements = 0;
        foreach (var accessor in Items("accessors"))
        {
            long count = Number(accessor, "count"), size = SizeOf(accessor);
            elements += count;
            Demand(elements <= MostElements);
            if (accessor["bufferView"] != null)
                CheckRange(accessor, count, size);
            if (accessor["sparse"] is not { } sparse)
                continue;
            long changed = Number(sparse, "count");
            Demand(changed <= count);
            CheckRange(sparse["indices"], changed, ComponentSize(sparse["indices"]));
            CheckRange(sparse["values"], changed, size);
        }
    }

    private void CheckRange(JsonNode part, long count, long size)
    {
        var view = Item("bufferViews", part["bufferView"]);
        long stride = Number(view, "byteStride") is > 0 and var given ? given : size;
        Demand(count == 0 || Number(part, "byteOffset") + (count - 1) * stride + size <= Number(view, "byteLength"));
    }

    private static long SizeOf(JsonNode accessor)
    {
        long component = ComponentSize(accessor);
        return (string)accessor["type"] switch
        {
            "SCALAR" => component, "VEC2" => 2 * component, "VEC3" => 3 * component, "VEC4" => 4 * component,
            "MAT2" => 4 * component, "MAT3" => 9 * component, "MAT4" => 16 * component, _ => throw new FormatException(),
        };
    }

    private static long ComponentSize(JsonNode part) => Number(part, "componentType") switch
    {
        5120 or 5121 => 1, 5122 or 5123 => 2, 5125 or 5126 => 4, _ => throw new FormatException(),
    };

    private void CheckMeshes()
    {
        long vertices = 0, indices = 0;
        foreach (var primitive in Items("meshes").SelectMany(m => (JsonArray)m["primitives"]))
        {
            var attributes = (JsonObject)primitive["attributes"];
            long count = Number(Item("accessors", attributes["POSITION"]), "count");
            vertices += count;
            var targets = primitive["targets"] as JsonArray ?? new JsonArray();
            foreach (var (_, index) in attributes.Concat(targets.SelectMany(t => (JsonObject)t)))
                Demand(Number(Item("accessors", index), "count") == count);
            if (primitive["indices"] is { } shape)
            {
                var accessor = Item("accessors", shape);
                indices += Number(accessor, "count");
                CheckIndices(accessor, count);
            }
            if (primitive["material"] is { } material)
                Item("materials", material);
        }
        if (vertices > MostVertices || indices > MostIndices)
            throw new AvatarFileException("The avatar has too many polygons");
    }

    private void CheckIndices(JsonNode accessor, long vertices)
    {
        Demand((string)accessor["type"] == "SCALAR" && accessor["sparse"] == null);
        var view = Item("bufferViews", accessor["bufferView"]);
        long size = ComponentSize(accessor), count = Number(accessor, "count");
        long stride = Number(view, "byteStride") is > 0 and var given ? given : size;
        long at = _binaryAt + Number(view, "byteOffset") + Number(accessor, "byteOffset");
        for (long i = 0; i < count; i++, at += stride)
        {
            var here = _file.AsSpan((int)at);
            uint index = size == 1 ? here[0] : size == 2 ? BinaryPrimitives.ReadUInt16LittleEndian(here) : BinaryPrimitives.ReadUInt32LittleEndian(here);
            Demand(index < vertices);
        }
    }

    private void CheckNodes()
    {
        var nodes = Items("nodes");
        Demand(nodes.Count is > 0 and <= MostNodes);
        var parent = new int[nodes.Count];
        Array.Fill(parent, -1);
        for (int i = 0; i < nodes.Count; i++)
        {
            foreach (var child in nodes[i]["children"] as JsonArray ?? new JsonArray())
            {
                int index = Index(child, nodes.Count);
                Demand(parent[index] < 0);
                parent[index] = i;
            }
            if (nodes[i]["mesh"] is { } mesh)
                Item("meshes", mesh);
            if (nodes[i]["skin"] is { } skin)
                Item("skins", skin);
        }
        // Every node has one parent at most, so a ring is the only way never to arrive at a root.
        var good = new bool[nodes.Count];
        for (int i = 0; i < nodes.Count; i++)
        {
            int steps = 0;
            for (int at = i; at >= 0 && !good[at]; at = parent[at])
                Demand(++steps <= nodes.Count);
            for (int at = i; at >= 0 && !good[at]; at = parent[at])
                good[at] = true;
        }
        foreach (var skin in Items("skins"))
        {
            var joints = (JsonArray)skin["joints"];
            foreach (var joint in joints)
                Index(joint, nodes.Count);
            if (skin["inverseBindMatrices"] is { } binds)
                Demand(Number(Item("accessors", binds), "count") >= joints.Count);
        }
        foreach (var root in Items("scenes").SelectMany(s => s["nodes"] as JsonArray ?? new JsonArray()))
            Index(root, nodes.Count);
    }

    private void CheckBones(JsonObject vrm)
    {
        var bones = vrm["humanoid"]?["humanBones"];
        var found = IsOld ? ((JsonArray)bones).ToDictionary(b => (string)b["bone"], b => b["node"])
            : ((JsonObject)bones).ToDictionary(b => b.Key, b => b.Value["node"]);
        if (NeededBones.FirstOrDefault(b => !found.ContainsKey(b)) is { } missing)
            throw new AvatarFileException($"The avatar has no bone for \"{missing}\"");
        int nodes = Items("nodes").Count;
        foreach (var node in found.Values)
            Index(node, nodes);
    }

    private long CheckImages()
    {
        long pixels = 0;
        foreach (var image in Items("images"))
        {
            var (width, height) = SizeOfImage(BytesOf(image).Span);
            if (width is <= 0 or > MostImageSide || height is <= 0 or > MostImageSide)
                throw new AvatarFileException("A texture is too large or not a PNG or JPEG picture");
            pixels += (long)width * height;
        }
        foreach (var texture in Items("textures"))
        {
            if (texture["source"] is { } source)
                Item("images", source);
        }
        return pixels;
    }

    private static (int Width, int Height) SizeOfImage(ReadOnlySpan<byte> data)
    {
        if (data.Length > 24 && data[..8].SequenceEqual(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }))
            return (BinaryPrimitives.ReadInt32BigEndian(data[16..]), BinaryPrimitives.ReadInt32BigEndian(data[20..]));
        if (data.Length < 4 || data[0] != 0xFF || data[1] != 0xD8)
            return default;
        for (int at = 2; at + 9 < data.Length && data[at] == 0xFF;)
        {
            byte kind = data[at + 1];
            if (kind == 0xFF)
            {
                at++;
                continue;
            }
            // Start of frame: all of C0 to CF but the tables C4, C8 and CC.
            if (kind is >= 0xC0 and <= 0xCF && kind is not (0xC4 or 0xC8 or 0xCC))
                return (BinaryPrimitives.ReadUInt16BigEndian(data[(at + 7)..]), BinaryPrimitives.ReadUInt16BigEndian(data[(at + 5)..]));
            at += 2 + BinaryPrimitives.ReadUInt16BigEndian(data[(at + 2)..]);
        }
        return default;
    }

    // ---- description --------------------------------------------------------------

    private static string LicenseOf(JsonObject meta)
    {
        string name = Text(meta["licenseName"]).Replace('_', ' '), address = Text(meta["licenseUrl"]);
        if (name.Length > 0 && name != "Other")
            return Short(name.Replace("CC BY", "CC-BY"));
        return address.StartsWith("https://vrm.dev/licenses/", StringComparison.Ordinal) ? "VRM Public License" : name.Length > 0 || address.Length > 0 ? "Own terms" : "";
    }

    private ReadOnlyMemory<byte> PictureOf(JsonObject meta)
    {
        var image = meta["thumbnailImage"];
        if (IsOld)
        {
            if (meta["texture"] is not { } texture || (int)texture < 0 || (int)texture >= Items("textures").Count)
                return default;
            image = Items("textures")[(int)texture]["source"];
        }
        return image == null || (int)image < 0 || (int)image >= Items("images").Count ? default : BytesOf(Items("images")[(int)image]);
    }

    private static string Text(JsonNode node) => node is JsonValue value && value.TryGetValue(out string text) ? text.Trim() : "";

    /// <summary>One line without control characters, so that a name cannot disturb a menu or the log.</summary>
    private static string Short(string text)
    {
        var clean = new string(text.Where(c => !char.IsControl(c) && char.GetUnicodeCategory(c) != UnicodeCategory.Format).ToArray()).Trim();
        return clean.Length <= MostNameLength ? clean : new StringInfo(clean) is { LengthInTextElements: > MostNameLength } long_
            ? long_.SubstringByTextElements(0, MostNameLength - 1) + "\u2026" : clean;
    }

    // ---- reading --------------------------------------------------------------------

    private uint U32(int at) => BinaryPrimitives.ReadUInt32LittleEndian(_file.AsSpan(at));

    private JsonArray Items(string name) => _json[name] as JsonArray ?? new JsonArray();

    private JsonNode Item(string list, JsonNode index) => Items(list)[Index(index, Items(list).Count)];

    private static int Index(JsonNode node, int count)
    {
        int index = (int)node;
        Demand(index >= 0 && index < count);
        return index;
    }

    /// <summary>A whole number that is not negative, 0 when it is missing.</summary>
    private static long Number(JsonNode of, string name)
    {
        long value = of[name] is { } node ? (long)node : 0;
        Demand(value is >= 0 and <= int.MaxValue);
        return value;
    }

    private ReadOnlyMemory<byte> BytesOf(JsonNode image)
    {
        var view = Item("bufferViews", image["bufferView"]);
        return _file.AsMemory(_binaryAt + (int)Number(view, "byteOffset"), (int)Number(view, "byteLength"));
    }

    private static void Demand(bool good)
    {
        if (!good)
            throw new FormatException();
    }
}
