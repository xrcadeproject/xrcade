using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;

/// <summary>Makes small VRM files, a figure of boxes, so that no real avatar has to be in the repository.</summary>
public static class TestAvatar
{
    // Name in VRM 1.0, parent, place of the joint for a figure that faces +Z, end of its box.
    private static readonly (string Name, string Parent, float X, float Y, float Z)[] Bones =
    {
        ("hips", "", 0, 0.95f, 0), ("spine", "hips", 0, 1.05f, 0), ("chest", "spine", 0, 1.2f, 0), ("neck", "chest", 0, 1.42f, 0), ("head", "neck", 0, 1.5f, 0),
        ("leftUpperArm", "chest", 0.17f, 1.38f, 0), ("leftLowerArm", "leftUpperArm", 0.43f, 1.38f, 0), ("leftHand", "leftLowerArm", 0.68f, 1.38f, 0),
        ("rightUpperArm", "chest", -0.17f, 1.38f, 0), ("rightLowerArm", "rightUpperArm", -0.43f, 1.38f, 0), ("rightHand", "rightLowerArm", -0.68f, 1.38f, 0),
        ("leftUpperLeg", "hips", 0.1f, 0.9f, 0), ("leftLowerLeg", "leftUpperLeg", 0.1f, 0.5f, 0), ("leftFoot", "leftLowerLeg", 0.1f, 0.08f, 0),
        ("rightUpperLeg", "hips", -0.1f, 0.9f, 0), ("rightLowerLeg", "rightUpperLeg", -0.1f, 0.5f, 0), ("rightFoot", "rightLowerLeg", -0.1f, 0.08f, 0),
        ("leftEye", "head", 0.03f, 1.58f, 0.08f), ("rightEye", "head", -0.03f, 1.58f, 0.08f),
    };

    /// <param name="old">VRM 0.x, which looks the other way.</param>
    /// <param name="ballast">Bytes nobody reads, to make the file larger.</param>
    /// <param name="change">Changes the description before it is written.</param>
    public static byte[] Make(bool old, string name = "Box figure", int ballast = 0, Action<JsonObject> change = null)
    {
        float side = old ? -1 : 1;
        var binary = new MemoryStream();
        var views = new JsonArray();
        var accessors = new JsonArray();
        List<float> positions = new(), normals = new(), weights = new(), open = new();
        var joints = new List<byte>();
        var indices = new List<ushort>();
        for (int i = 0; i < Bones.Length; i++)
        {
            var bone = Bones[i];
            var next = Bones.FirstOrDefault(b => b.Parent == bone.Name);
            var (x, y, z) = next.Name != null && bone.Name != "head" ? (next.X, next.Y, next.Z) : bone.Name.EndsWith("Hand") ? (bone.X * 1.2f, bone.Y, 0)
                : bone.Name.EndsWith("Foot") ? (bone.X, 0.02f, 0.14f) : (bone.X, bone.Y + (bone.Name == "head" ? 0.2f : 0.01f), bone.Z);
            float thick = bone.Name is "hips" or "spine" or "chest" ? 0.11f : bone.Name == "head" ? 0.08f : bone.Name.EndsWith("Eye") ? 0.012f : 0.035f;
            AddBox((bone.X, bone.Y, bone.Z), (x, y, z), thick, (byte)i);
        }

        int position = Add(positions.ToArray(), "VEC3", 3, true), normal = Add(normals.ToArray(), "VEC3", 3), weight = Add(weights.ToArray(), "VEC4", 4), morph = Add(open.ToArray(), "VEC3", 3, true);
        int joint = AddRaw(joints.ToArray(), 5121, "VEC4", joints.Count / 4), index = AddRaw(indices.SelectMany(BitConverter.GetBytes).ToArray(), 5123, "SCALAR", indices.Count);
        int binds = Add(Bones.SelectMany(b => new[] { 1f, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, -b.X * side, -b.Y, -b.Z * side, 1 }).ToArray(), "MAT4", 16);
        int picture = AddView(Png(8, 8));
        if (ballast > 0)
        {
            var filler = new byte[ballast];
            new Random(1).NextBytes(filler);
            AddView(filler);
        }

        var nodes = new JsonArray();
        foreach (var bone in Bones)
        {
            var above = Bones.FirstOrDefault(b => b.Name == bone.Parent);
            var node = new JsonObject
            {
                ["name"] = "J_" + bone.Name,
                ["translation"] = new JsonArray((bone.X - above.X) * side, bone.Y - above.Y, (bone.Z - above.Z) * side),
            };
            var children = Bones.Select((b, i) => (b, i)).Where(p => p.b.Parent == bone.Name).Select(p => (JsonNode)p.i).ToArray();
            if (children.Length > 0)
                node["children"] = new JsonArray(children);
            nodes.Add(node);
        }
        nodes.Add(new JsonObject { ["name"] = "Body", ["mesh"] = 0, ["skin"] = 0 });

        var bones = Bones.Select((b, i) => (b.Name, i)).ToArray();
        var json = new JsonObject
        {
            ["asset"] = new JsonObject { ["version"] = "2.0" },
            ["extensionsUsed"] = new JsonArray(old ? "VRM" : "VRMC_vrm"),
            ["scene"] = 0,
            ["scenes"] = new JsonArray(new JsonObject { ["nodes"] = new JsonArray(0, Bones.Length) }),
            ["nodes"] = nodes,
            ["skins"] = new JsonArray(new JsonObject { ["joints"] = new JsonArray(bones.Select(b => (JsonNode)b.i).ToArray()), ["inverseBindMatrices"] = binds }),
            ["meshes"] = new JsonArray(new JsonObject
            {
                ["name"] = "Body",
                ["primitives"] = new JsonArray(new JsonObject
                {
                    ["attributes"] = new JsonObject { ["POSITION"] = position, ["NORMAL"] = normal, ["JOINTS_0"] = joint, ["WEIGHTS_0"] = weight },
                    ["indices"] = index, ["material"] = 0,
                    ["targets"] = new JsonArray(new JsonObject { ["POSITION"] = morph }),
                }),
                ["extras"] = new JsonObject { ["targetNames"] = new JsonArray("open") },
            }),
            ["materials"] = new JsonArray(new JsonObject { ["name"] = "Skin", ["pbrMetallicRoughness"] = new JsonObject { ["baseColorFactor"] = new JsonArray(0.3, 0.6, 0.9, 1), ["metallicFactor"] = 0 } }),
            ["images"] = new JsonArray(new JsonObject { ["bufferView"] = picture, ["mimeType"] = "image/png" }),
            ["textures"] = new JsonArray(new JsonObject { ["source"] = 0 }),
            ["bufferViews"] = views, ["accessors"] = accessors,
            ["buffers"] = new JsonArray(new JsonObject { ["byteLength"] = binary.Length }),
            ["extensions"] = old ? new JsonObject
            {
                ["VRM"] = new JsonObject
                {
                    ["specVersion"] = "0.0",
                    ["meta"] = new JsonObject { ["title"] = name, ["author"] = "XRCade tests", ["licenseName"] = "CC0", ["texture"] = 0, ["version"] = "1" },
                    ["humanoid"] = new JsonObject { ["humanBones"] = new JsonArray(bones.Select(b => (JsonNode)new JsonObject { ["bone"] = b.Name, ["node"] = b.i }).ToArray()) },
                    ["firstPerson"] = new JsonObject
                    {
                        ["firstPersonBone"] = 4, ["firstPersonBoneOffset"] = new JsonObject { ["x"] = 0, ["y"] = 0.08, ["z"] = 0.08 }, ["meshAnnotations"] = new JsonArray(), ["lookAtTypeName"] = "Bone",
                    },
                    ["blendShapeMaster"] = new JsonObject
                    {
                        ["blendShapeGroups"] = new JsonArray(new JsonObject
                        {
                            ["name"] = "A", ["presetName"] = "a", ["materialValues"] = new JsonArray(),
                            ["binds"] = new JsonArray(new JsonObject { ["mesh"] = 0, ["index"] = 0, ["weight"] = 100 }),
                        }),
                    },
                    ["secondaryAnimation"] = new JsonObject { ["boneGroups"] = new JsonArray(), ["colliderGroups"] = new JsonArray() },
                    ["materialProperties"] = new JsonArray(),
                },
            } : new JsonObject
            {
                ["VRMC_vrm"] = new JsonObject
                {
                    ["specVersion"] = "1.0",
                    ["meta"] = new JsonObject { ["name"] = name, ["authors"] = new JsonArray("XRCade tests"), ["licenseUrl"] = "https://vrm.dev/licenses/1.0/", ["thumbnailImage"] = 0 },
                    ["humanoid"] = new JsonObject { ["humanBones"] = new JsonObject(bones.Select(b => KeyValuePair.Create(b.Name, (JsonNode)new JsonObject { ["node"] = b.i }))) },
                    ["expressions"] = new JsonObject
                    {
                        ["preset"] = new JsonObject
                        {
                            ["aa"] = new JsonObject { ["morphTargetBinds"] = new JsonArray(new JsonObject { ["node"] = Bones.Length, ["index"] = 0, ["weight"] = 1 }) },
                        },
                    },
                },
            },
        };
        change?.Invoke(json);
        return Pack(json, binary.ToArray());

        void AddBox((float X, float Y, float Z) from, (float X, float Y, float Z) to, float thick, byte bone)
        {
            var low = new[] { Math.Min(from.X, to.X) - thick, Math.Min(from.Y, to.Y) - thick / 3, Math.Min(from.Z, to.Z) - thick };
            var high = new[] { Math.Max(from.X, to.X) + thick, Math.Max(from.Y, to.Y) + thick / 3, Math.Max(from.Z, to.Z) + thick };
            for (int axis = 0; axis < 3; axis++)
            {
                for (int end = 0; end < 2; end++)
                {
                    int first = positions.Count / 3, u = (axis + 1) % 3, v = (axis + 2) % 3;
                    for (int corner = 0; corner < 4; corner++)
                    {
                        var at = new float[3];
                        at[axis] = end == 0 ? low[axis] : high[axis];
                        at[u] = corner is 1 or 2 ? high[u] : low[u];
                        at[v] = corner >= 2 ? high[v] : low[v];
                        positions.AddRange(new[] { at[0] * side, at[1], at[2] * side });
                        var out_ = new float[3];
                        out_[axis] = (end == 0 ? -1 : 1) * (axis == 1 ? 1 : side);
                        normals.AddRange(out_);
                        weights.AddRange(new[] { 1f, 0, 0, 0 });
                        joints.AddRange(new byte[] { bone, 0, 0, 0 });
                        open.AddRange(new[] { 0f, Bones[bone].Name == "head" ? -0.02f : 0, 0 });
                    }
                    foreach (int i in end == 1 ? new[] { 0, 1, 2, 0, 2, 3 } : new[] { 0, 2, 1, 0, 3, 2 })
                        indices.Add((ushort)(first + i));
                }
            }
        }

        int AddView(byte[] data)
        {
            while (binary.Length % 4 != 0)
                binary.WriteByte(0);
            views.Add(new JsonObject { ["buffer"] = 0, ["byteOffset"] = binary.Length, ["byteLength"] = data.Length });
            binary.Write(data);
            return views.Count - 1;
        }

        int AddRaw(byte[] data, int kind, string type, int count)
        {
            accessors.Add(new JsonObject { ["bufferView"] = AddView(data), ["componentType"] = kind, ["type"] = type, ["count"] = count });
            return accessors.Count - 1;
        }

        int Add(float[] data, string type, int each, bool limits = false)
        {
            int at = AddRaw(data.SelectMany(BitConverter.GetBytes).ToArray(), 5126, type, data.Length / each);
            if (limits)
            {
                accessors[at]["min"] = new JsonArray(Enumerable.Range(0, each).Select(c => (JsonNode)data.Where((_, i) => i % each == c).Min()).ToArray());
                accessors[at]["max"] = new JsonArray(Enumerable.Range(0, each).Select(c => (JsonNode)data.Where((_, i) => i % each == c).Max()).ToArray());
            }
            return at;
        }
    }

    /// <summary>For the change of <see cref="Make"/>: takes away all that a file may leave out.</summary>
    public static void LeaveOut(JsonObject json)
    {
        var (_, vrm) = ((JsonObject)json["extensions"]).First();
        foreach (string name in ((JsonObject)vrm).Select(p => p.Key).Where(k => k is not ("humanoid" or "specVersion")).ToArray())
            ((JsonObject)vrm).Remove(name);
    }

    private static byte[] Pack(JsonObject json, byte[] binary)
    {
        byte[] text = Encoding.UTF8.GetBytes(json.ToJsonString());
        int padded = (text.Length + 3) & ~3, whole = (binary.Length + 3) & ~3;
        var file = new MemoryStream();
        using var to = new BinaryWriter(file);
        to.Write("glTF"u8);
        to.Write(2);
        to.Write(20 + padded + 8 + whole);
        to.Write(padded);
        to.Write("JSON"u8);
        to.Write(text);
        to.Write(Enumerable.Repeat((byte)' ', padded - text.Length).ToArray());
        to.Write(whole);
        to.Write("BIN\0"u8);
        to.Write(binary);
        to.Write(new byte[whole - binary.Length]);
        return file.ToArray();
    }

    /// <summary>An orange picture. The size in its header can be a lie.</summary>
    public static byte[] Png(int width, int height)
    {
        var file = new MemoryStream();
        file.Write(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A });
        Chunk("IHDR", Big(width).Concat(Big(height)).Concat(new byte[] { 8, 2, 0, 0, 0 }).ToArray());
        var pixels = new MemoryStream();
        using (var zip = new ZLibStream(pixels, CompressionLevel.Fastest, true))
        {
            for (int row = 0; row < Math.Min(height, 64); row++)
                zip.Write(new byte[] { 0 }.Concat(Enumerable.Repeat(new byte[] { 250, 140, 40 }, Math.Min(width, 64)).SelectMany(p => p)).ToArray());
        }
        Chunk("IDAT", pixels.ToArray());
        Chunk("IEND", Array.Empty<byte>());
        return file.ToArray();

        static byte[] Big(int value) => BitConverter.GetBytes(value).Reverse().ToArray();
        void Chunk(string name, byte[] data)
        {
            byte[] body = Encoding.ASCII.GetBytes(name).Concat(data).ToArray();
            uint crc = 0xFFFFFFFF;
            foreach (byte b in body)
            {
                crc ^= b;
                for (int i = 0; i < 8; i++)
                    crc = (crc & 1) != 0 ? crc >> 1 ^ 0xEDB88320 : crc >> 1;
            }
            file.Write(Big(data.Length));
            file.Write(body);
            file.Write(Big((int)~crc));
        }
    }
}
