using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using Xrcade.Avatars;

int failed = 0, checks = 0;
void Check(bool ok, string what)
{
    checks++;
    if (ok)
        return;
    failed++;
    Console.WriteLine("FAIL  " + what);
}

string Problem(byte[] file)
{
    try
    {
        AvatarFile.Read(file);
        return "";
    }
    catch (AvatarFileException e)
    {
        return e.Message;
    }
}

void Refused(string what, Action<JsonObject> change, string words = "damaged")
{
    foreach (bool old in new[] { true, false })
    {
        string problem = Problem(TestAvatar.Make(old, change: change));
        Check(problem.Contains(words), $"{what} is refused ({(old ? "0.x" : "1.0")}): \"{problem}\"");
    }
}

// ---- good files -----------------------------------------------------------
foreach (bool old in new[] { true, false })
{
    byte[] bytes = TestAvatar.Make(old, "Ä \u0007name\u202E");
    var file = AvatarFile.Read(bytes);
    Check(file.IsOld == old, "the version is known");
    Check(file.Info.Name == "Ä name", $"the name has no control characters: {file.Info.Name}");
    Check(file.Info.Author == "XRCade tests" && file.Info.License == (old ? "CC0" : "VRM Public License"), $"author and licence: {file.Info}");
    Check(file.Info.Hash == AvatarFile.HashOf(bytes) && file.Info.Hash.Length == 64, "the hash is the one of the file");
    Check(file.Picture.Span[1] == 'P', "the picture is found");
    byte[] complete = file.ForEngine();
    Check(ReferenceEquals(AvatarFile.Read(complete).ForEngine(), complete), "a complete file is used as it is");
    var bare = AvatarFile.Read(TestAvatar.Make(old, change: TestAvatar.LeaveOut));
    Check(Problem(bare.ForEngine()) == "", "a file with nothing but bones is completed");
}
{
    var both = AvatarFile.Read(TestAvatar.Make(true, change: j =>
    {
        ((JsonArray)j["extensionsUsed"]).Add("VRMC_materials_mtoon");
        j["materials"][0]["extensions"] = new JsonObject { ["VRMC_materials_mtoon"] = new JsonObject(), ["KHR_materials_unlit"] = new JsonObject() };
    }));
    byte[] cleaned = both.ForEngine();
    string text = Encoding.UTF8.GetString(cleaned);
    Check(!text.Contains("VRMC_materials_mtoon") && text.Contains("KHR_materials_unlit"), "an old avatar keeps only its own materials");
    Check(Problem(cleaned) == "", "and is still a good file");
}
Check(AvatarFile.Read(TestAvatar.Make(false, new string('x', 500))).Info.Name.Length <= 60, "a long name is cut");

// ---- bad files ----------------------------------------------------------------
Check(Problem(Array.Empty<byte>()).Contains("not a VRM"), "an empty file");
Check(Problem(Encoding.ASCII.GetBytes(new string('a', 100))).Contains("not a VRM"), "some other file");
Refused("a model that is no avatar", j => j.Remove("extensions"), "not an avatar");
Refused("a buffer in another file", j => j["buffers"][0]["uri"] = "file:///C:/secret.bin", "other files");
Refused("a picture in another file", j => j["images"][0]["uri"] = "../secret.png", "other files");
Refused("an unknown extension", j => j["extensionsRequired"] = new JsonArray("KHR_draco_mesh_compression"), "does not support");
Refused("a view outside of the file", j => j["bufferViews"][0]["byteLength"] = 1_000_000_000);
Refused("a view before the file", j => j["bufferViews"][0]["byteOffset"] = -4);
Refused("an accessor larger than its view", j => j["accessors"][0]["count"] = 100_000);
Refused("an endless number", j => j["accessors"][0]["count"] = long.MaxValue);
Refused("attributes of different lengths", j => j["accessors"][1]["count"] = 3);
Refused("a missing accessor", j => j["meshes"][0]["primitives"][0]["attributes"]["POSITION"] = 99);
Refused("a missing material", j => j["meshes"][0]["primitives"][0]["material"] = 4);
Refused("a missing joint", j => j["skins"][0]["joints"][0] = 500);
Refused("a node in two places", j => j["nodes"][1]["children"] = new JsonArray(4));
Refused("nodes in a ring", j =>
{
    j["nodes"][19]["children"] = new JsonArray(0);
    j["nodes"][4]["children"] = new JsonArray(17, 18, 19);
});
Refused("a wrong type", j => j["nodes"] = "none");
Refused("text for a number", j => j["accessors"][0]["count"] = "many");
{
    // The index of a corner that does not exist: the second accessor from the end is the list of corners.
    byte[] bytes = TestAvatar.Make(false);
    var json = JsonNode.Parse(bytes.AsSpan(20, BitConverter.ToInt32(bytes, 12)));
    int view = (int)json["accessors"][(int)json["meshes"][0]["primitives"][0]["indices"]]["bufferView"];
    int at = 28 + BitConverter.ToInt32(bytes, 12) + (int)json["bufferViews"][view]["byteOffset"];
    (bytes[at], bytes[at + 1]) = (0xFF, 0xFF);
    Check(Problem(bytes).Contains("damaged"), "a corner that does not exist is refused");
}
{
    byte[] bytes = TestAvatar.Make(false), wide = TestAvatar.Png(60_000, 60_000);
    int at = bytes.AsSpan().IndexOf(wide.AsSpan(0, 16));
    wide.AsSpan(16, 8).CopyTo(bytes.AsSpan(at + 16));
    Check(Problem(bytes).Contains("too large"), "a picture that would not fit into memory is refused");
}
foreach (string bone in new[] { "head", "leftHand", "rightFoot" })
{
    Refused($"no {bone}", j =>
    {
        if (j["extensions"]["VRM"]?["humanoid"]["humanBones"] is JsonArray list)
            list.Remove(list.First(b => (string)b["bone"] == bone));
        else
            ((JsonObject)j["extensions"]["VRMC_vrm"]["humanoid"]["humanBones"]).Remove(bone);
    }, bone);
}
{
    // Whatever is broken, the only answer is a message for the player.
    var random = new Random(7);
    byte[] good = TestAvatar.Make(true);
    int json = BitConverter.ToInt32(good, 12);
    for (int i = 0; i < 4000; i++)
    {
        var bad = (byte[])good.Clone();
        for (int n = random.Next(1, 6); n > 0; n--)
            bad[random.Next(0, 20 + json)] = (byte)random.Next(256);
        if (i % 4 == 0)
            bad = bad[..random.Next(bad.Length)];
        try
        {
            Problem(bad);
        }
        catch (Exception e)
        {
            Check(false, $"broken file {i}: {e.GetType().Name} {e.StackTrace?.Split('\n')[0]}");
            break;
        }
    }
    checks++;
}

// ---- real avatars, when some are given ------------------------------------------
foreach (string path in args)
{
    byte[] bytes = File.ReadAllBytes(path);
    string problem = Problem(bytes);
    Check(problem == "", $"{Path.GetFileName(path)}: {problem}");
    if (problem == "")
        Console.WriteLine($"      {Path.GetFileName(path)}: {AvatarFile.Read(bytes).Info with { Hash = "" }}");
}

// ---- sending ---------------------------------------------------------------------
{
    var uploads = new AvatarUploads();
    uploads.Wanted(5, 1000, 50_000);
    Check(uploads.Count == 0, "nobody begins in the middle");
    const int Size = 1_000_000;
    uploads.Wanted(5, 0, Size);
    uploads.Allow(10, 1e9);
    int sent = 0;
    while (uploads.Next(out int to, out int offset, out int length))
    {
        Check(to == 5 && offset == sent, "pieces come in order");
        sent += length;
    }
    Check(sent == AvatarUploads.MostOnTheWay, $"without an answer it waits after {sent} bytes");
    uploads.Wanted(5, 900_000, Size);
    Check(!uploads.Next(out _, out _, out _), "an answer to what was never sent does not count");
    while (sent < Size)
    {
        uploads.Wanted(5, sent, Size);
        uploads.Allow(1, 1e9);
        while (uploads.Next(out _, out int offset, out int length))
        {
            Check(offset == sent, "it goes on where it stopped");
            sent += length;
        }
    }
    Check(sent == Size, "all of it is sent, and no more");
    uploads.Wanted(5, Size, Size);
    Check(uploads.Count == 0, "then it is over");
}
{
    var uploads = new AvatarUploads();
    var got = new Dictionary<int, int> { [2] = 0, [3] = 0, [4] = 0 };
    foreach (int player in got.Keys)
        uploads.Wanted(player, 0, 10_000_000);
    for (int frame = 0; frame < 900; frame++)
    {
        uploads.Allow(1 / 90.0, 500_000);
        while (uploads.Next(out int to, out int offset, out int length))
        {
            got[to] = offset + length;
            uploads.Wanted(to, offset + length, 10_000_000);
        }
    }
    int all = got.Values.Sum();
    Check(all is > 4_800_000 and < 5_200_000, $"three receivers share one budget: {all} bytes in 10 s");
    Check(got.Values.Max() - got.Values.Min() <= AvatarUploads.PieceBytes, "and get the same");
    uploads.Stop(3);
    uploads.Allow(1, 1e6);
    while (uploads.Next(out int to, out _, out _))
        Check(to != 3, "who has left gets nothing");
}

Console.WriteLine(failed == 0 ? $"PASS, {checks} checks" : $"{failed} of {checks} checks failed");
return failed;
