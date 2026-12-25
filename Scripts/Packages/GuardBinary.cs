using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace Xrcade.Packages;

/// <summary>
/// Reads Godot's binary resources (.scn, .res and what the importers make) far enough to know every resource, node,
/// property and text in them. See ResourceLoaderBinary and SceneState in Godot. Anything unknown is an error.
/// </summary>
internal sealed class GuardBinary
{
    private const int NewestFormat = 6, LargestBytes = 512 << 20;
    private const uint UsesUids = 2, RealIsDouble = 4, HasScriptClass = 8, KnownFlags = 15;

    private readonly byte[] _data;
    private readonly GuardScene _scene = new();
    private string[] _names = Array.Empty<string>();
    private int _at;

    private GuardBinary(byte[] data, int start) => (_data, _at) = (data, start);

    public static bool IsResource(ReadOnlySpan<byte> head) => head.StartsWith("RSRC"u8) || head.StartsWith("RSCC"u8);

    public static GuardScene Read(byte[] data, Func<byte[], int, byte[]> unpack)
    {
        try
        {
            // Packed content has no "RSRC" of its own.
            return data.AsSpan().StartsWith("RSCC"u8) ? new GuardBinary(Unpack(data, unpack), 0).Read() : new GuardBinary(data, 4).Read();
        }
        catch (Exception e) when (e is ArgumentException or IndexOutOfRangeException or OverflowException or DecoderFallbackException)
        {
            throw new GuardException("a binary resource that cannot be read");
        }
    }

    // Blocks of a fixed size, each packed on its own.
    private static byte[] Unpack(byte[] data, Func<byte[], int, byte[]> unpack)
    {
        const int zstandard = 2, headBytes = 16;
        if (unpack == null)
            throw new GuardException("a compressed resource that cannot be read");
        int Number(int at) => checked((int)BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(at)));
        int mode = Number(4), blockBytes = Number(8), total = Number(12);
        if (mode != zstandard || blockBytes is < 1 or > 1 << 24 || total > LargestBytes)
            throw new GuardException("a resource that is compressed in an unknown way");
        int blocks = total / blockBytes + 1, at = headBytes + blocks * 4;
        var result = new byte[total];
        for (int i = 0; i < blocks; i++)
        {
            int packed = Number(headBytes + i * 4), size = i == blocks - 1 ? total % blockBytes : blockBytes;
            if (size == 0)
                break;
            var block = unpack(data.AsSpan(at, packed).ToArray(), size);
            if (block == null || block.Length != size)
                throw new GuardException("a compressed resource that is damaged");
            block.CopyTo(result, i * blockBytes);
            at += packed;
        }
        return result;
    }

    // ---- numbers and texts ---------------------------------------------------

    private uint U32()
    {
        uint value = BinaryPrimitives.ReadUInt32LittleEndian(_data.AsSpan(_at, 4));
        _at += 4;
        return value;
    }

    private int Count(int bytesEach)
    {
        int count = checked((int)(U32() & 0x7fffffff));
        if ((long)count * bytesEach > _data.Length - _at)
            throw new GuardException("a binary resource that cannot be read");
        return count;
    }

    private void Skip(long bytes)
    {
        if (bytes < 0 || bytes > _data.Length - _at)
            throw new GuardException("a binary resource that cannot be read");
        _at += (int)bytes;
    }

    private static readonly UTF8Encoding Utf8 = new(false, true);

    private string Text()
    {
        int length = Count(1);
        string text = Utf8.GetString(_data, _at, length);
        _at += length;
        int end = text.IndexOf('\0');
        return end < 0 ? text : text[..end];
    }

    private string Name()
    {
        uint id = U32();
        if ((id & 0x80000000) == 0)
            return _names[checked((int)id)];
        _at -= 4;
        return Text();
    }

    // ---- the file --------------------------------------------------------------

    private GuardScene Read()
    {
        if (U32() != 0 || U32() != 0)
            throw new GuardException("a binary resource in an unusual number format");
        U32();
        U32();
        if (U32() > NewestFormat)
            throw new GuardException("a binary resource of a newer Godot");
        _scene.Type = Text();
        Skip(8); // place of the import data
        uint flags = U32();
        if ((flags & RealIsDouble) != 0 || (flags & ~KnownFlags) != 0)
            throw new GuardException("a binary resource in an unusual number format");
        Skip(8); // uid
        if ((flags & HasScriptClass) != 0)
            _scene.ScriptClass = Text();
        Skip(11 * 4);
        _names = Enumerable.Range(0, Count(4)).Select(_ => Text()).ToArray();
        int externals = Count(8);
        for (int i = 0; i < externals; i++)
        {
            string type = Text(), path = Text();
            string uid = "";
            if ((flags & UsesUids) != 0)
            {
                ulong id = BinaryPrimitives.ReadUInt64LittleEndian(_data.AsSpan(_at, 8));
                Skip(8);
                uid = id == ulong.MaxValue ? "" : UidText(id);
            }
            _scene.Externals[i.ToString()] = new GuardExternal(type, path, uid, 0);
        }
        int count = Count(12);
        var places = new List<(string Path, long Offset)>();
        for (int i = 0; i < count; i++)
        {
            string path = Text();
            places.Add((path, BinaryPrimitives.ReadInt64LittleEndian(_data.AsSpan(_at, 8))));
            Skip(8);
        }
        for (int i = 0; i < count; i++)
        {
            _at = checked((int)places[i].Offset);
            if (_at < 0)
                throw new GuardException("a binary resource that cannot be read");
            var resource = new GuardResource(i.ToString(), Text(), 0, new());
            int properties = Count(8);
            for (int p = 0; p < properties; p++)
            {
                string name = Name();
                if (resource.Type == "PackedScene" && name == "_bundled")
                    ReadScene();
                else
                    resource.Properties.Add(new GuardProperty(name, Value(0), 0));
            }
            // The last one is the file itself.
            if (i == count - 1)
                _scene.Main = resource;
            else
                _scene.Resources.Add(resource);
        }
        return _scene;
    }

    /// <summary>The number as Godot writes it, "uid://...".</summary>
    private static string UidText(ulong id)
    {
        const string letters = "abcdefghijklmnopqrstuvwxy012345678"; // Godot leaves z and 9 out
        var text = new StringBuilder();
        do
        {
            text.Insert(0, letters[(int)(id % 34)]);
            id /= 34;
        }
        while (id > 0);
        return "uid://" + text;
    }

    private GuardValue Value(int depth) => Value(depth, null);

    /// <param name="numbers">Takes the content of a list of 32 bit numbers.</param>
    private GuardValue Value(int depth, List<int> numbers)
    {
        const int deepest = 60;
        if (depth > deepest)
            throw new GuardException("lists that go too deep");
        uint type = U32();
        switch (type)
        {
            case 1: return GuardValue.Other; // null
            case 3: return new GuardValue(ValueKind.Other, ((int)U32()).ToString());
            case 2 or 4: Skip(4); return GuardValue.Other; // bool, float
            case 40 or 41: Skip(8); return GuardValue.Other; // 64 bit
            case 10 or 45: Skip(8); return GuardValue.Other; // Vector2
            case 12 or 47: Skip(12); return GuardValue.Other; // Vector3
            case 11 or 46 or 13 or 14 or 20 or 50 or 51: Skip(16); return GuardValue.Other; // Rect2, Plane, Quaternion, Color, Vector4
            case 15 or 18: Skip(24); return GuardValue.Other; // AABB, Transform2D
            case 16: Skip(36); return GuardValue.Other;
            case 17: Skip(48); return GuardValue.Other;
            case 52: Skip(64); return GuardValue.Other; // Projection
            case 5 or 44: return new GuardValue(ValueKind.Text, Text());
            case 22:
                int names = BinaryPrimitives.ReadUInt16LittleEndian(_data.AsSpan(_at, 2)), more = BinaryPrimitives.ReadUInt16LittleEndian(_data.AsSpan(_at + 2, 2));
                Skip(4);
                string path = (more & 0x8000) != 0 ? "/" : "";
                path += string.Join('/', Enumerable.Range(0, names).Select(_ => Name()).ToArray());
                foreach (string sub in Enumerable.Range(0, more & 0x7fff).Select(_ => Name()).ToArray())
                    path += ":" + sub;
                return new GuardValue(ValueKind.NodePath, path);
            case 23: Skip(4); return GuardValue.Other; // RID
            case 24:
                uint kind = U32();
                return kind switch
                {
                    0 => GuardValue.Other,
                    1 => new GuardValue(ValueKind.Path, SecondText()),
                    2 => new GuardValue(ValueKind.Internal, U32().ToString()),
                    3 => new GuardValue(ValueKind.External, U32().ToString()),
                    _ => throw new GuardException("a binary resource that cannot be read"),
                };
            case 26:
                int pairs = Count(8);
                return new GuardValue(ValueKind.Table, "", Enumerable.Range(0, pairs * 2).Select(_ => Value(depth + 1)).ToArray());
            case 30:
                return new GuardValue(ValueKind.List, "", Enumerable.Range(0, Count(4)).Select(_ => Value(depth + 1)).ToArray());
            case 31:
                int bytes = Count(1);
                Skip(bytes);
                Skip((4 - bytes % 4) % 4);
                return GuardValue.Other;
            case 32:
                int length = Count(4);
                if (numbers != null)
                {
                    for (int i = 0; i < length; i++)
                        numbers.Add((int)U32());
                    return GuardValue.Other;
                }
                Skip(length * 4L);
                return GuardValue.Other;
            case 33: Skip(Count(4) * 4L); return GuardValue.Other;
            case 34: return new GuardValue(ValueKind.List, "", Enumerable.Range(0, Count(4)).Select(_ => new GuardValue(ValueKind.Text, Text())).ToArray());
            case 35: Skip(Count(12) * 12L); return GuardValue.Other;
            case 36 or 53: Skip(Count(16) * 16L); return GuardValue.Other;
            case 37 or 48 or 49: Skip(Count(8) * 8L); return GuardValue.Other;
        }
        throw new GuardException("a binary resource with an unknown value");
    }

    private string SecondText()
    {
        Text();
        return Text();
    }

    // ---- scenes ----------------------------------------------------------------

    private void ReadScene()
    {
        if (U32() != 26)
            throw new GuardException("a binary scene that cannot be read");
        int pairs = Count(8);
        var values = new Dictionary<string, GuardValue>(StringComparer.Ordinal);
        List<int> nodes = new(), connections = new();
        for (int i = 0; i < pairs; i++)
        {
            string key = Value(0).Text;
            var value = Value(0, key == "nodes" ? nodes : key == "conns" ? connections : null);
            if (!values.TryAdd(key, value))
                throw new GuardException("a binary scene that cannot be read");
        }
        string[] names = values.GetValueOrDefault("names")?.All.Select(v => v.Text).ToArray() ?? Array.Empty<string>();
        var variants = values.GetValueOrDefault("variants")?.All ?? Array.Empty<GuardValue>();
        var paths = values.GetValueOrDefault("node_paths")?.All ?? Array.Empty<GuardValue>();
        const string version = "3";
        if (values.GetValueOrDefault("version")?.Text != version)
            throw new GuardException("a binary scene of another Godot");
        const int flagPath = 1 << 30, mask = (1 << 24) - 1, propertyMask = flagPath - 1, instanced = 0x7fffffff, placeholder = 1 << 30, nameBits = 18;

        int at = 0;
        int Next(List<int> from) => from[at++];
        string PathOf(int id) => id < 0 || id == instanced ? null : (id & flagPath) != 0 ? paths[id & mask].Text : PathOfNode(id & mask);
        string PathOfNode(int index)
        {
            var node = _scene.Nodes[index];
            return node.Parent == null ? "." : node.Parent == "." ? node.Name : node.Parent + "/" + node.Name;
        }
        while (at < nodes.Count)
        {
            int parent = Next(nodes);
            Next(nodes); // owner
            int type = Next(nodes), name = Next(nodes), instance = Next(nodes), properties = Next(nodes);
            var node = new GuardNode(names[name & ((1 << nameBits) - 1)], type == instanced ? "" : names[type],
                _scene.Nodes.Count == 0 ? null : PathOf(parent) ?? throw new GuardException("a binary scene that cannot be read"),
                instance >= 0 && (instance & placeholder) == 0 ? variants[instance & mask] : null,
                instance >= 0 && (instance & placeholder) != 0 ? variants[instance & mask].Text : "", 0, new());
            for (int i = 0; i < properties; i++)
            {
                string property = names[Next(nodes) & propertyMask];
                node.Properties.Add(new GuardProperty(property, variants[Next(nodes)], 0));
            }
            int groups = Next(nodes);
            for (int i = 0; i < groups; i++)
                Next(nodes);
            _scene.Nodes.Add(node);
        }
        at = 0;
        while (at < connections.Count)
        {
            int from = Next(connections), to = Next(connections);
            Next(connections); // signal
            int method = Next(connections);
            Next(connections); // flags
            int binds = Next(connections);
            var bound = Enumerable.Range(0, binds).Select(_ => variants[Next(connections)]).ToList();
            Next(connections); // unbinds
            _scene.Connections.Add(new GuardConnection(PathOf(from) ?? "/", PathOf(to) ?? "/", names[method], 0, new GuardValue(ValueKind.List, "", bound)));
        }
    }
}
