using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json;
using Xrcade.Packages;

int failed = 0;
string folder = Path.Combine(Path.GetTempPath(), "xrcade-package-tests-" + Environment.ProcessId);
Directory.CreateDirectory(folder);
var rules = new PackageRules
{
    ApiVersion = 1,
    FileExists = f => f is "project.godot" or "Scenes/Main/main.tscn" or "mods/taken/cabinet.tscn",
    IdProblem = id => id == "ring" ? "'ring' is a cabinet of XRCade" : null,
    IsKey = k => k is "F1" or "Enter",
    Guard = () => GuardTests.Rules,
};

const string Cabinet = """
    { "format": 1, "type": "cabinet", "id": "neon", "name": "Neon", "author": "Someone", "version": "1.0.0", "min_api": 1,
      "scene": "cabinet.tscn", "width": 0.8 }
    """;
const string Scene = "[gd_scene format=3]\n[node name=\"Neon\" type=\"Node3D\"]\n";

try
{
    Manifest();
    RoomSettings();
    GoodPackages();
    HostilePackages();
    Scripts();
    Clean();
    Builder();
    Schema();
    GuardTests.Run(Check);
    KeyTests.Run(Check);
    SourceTests.Run(Check, folder);
    CatalogTests.Run((ok, what) => Check(ok, what), folder);
}
finally
{
    Directory.Delete(folder, true);
}
Console.WriteLine(failed == 0 ? "packages: all checks passed" : $"packages: {failed} checks FAILED");
return failed;

void Check(bool ok, string what, object detail = null)
{
    Console.WriteLine($"  {(ok ? "ok  " : "FAIL")}  {what}{(ok || detail == null ? "" : ": " + detail)}");
    if (!ok) failed++;
}

string With(string field, string value) => Cabinet.TrimEnd()[..^1] + $", \"{field}\": {value} }}";
string Change(string from, string to) => Cabinet.Contains(from) ? Cabinet.Replace(from, to) : throw new Exception(from);

void Wrong(string json, string expected)
{
    var manifest = PackageManifest.Parse(json, out var errors, rules.IsKey);
    Check(manifest == null && errors.Any(e => e.Contains(expected)), $"manifest: {expected}", string.Join(" | ", errors));
}

void Manifest()
{
    var good = PackageManifest.Parse(With("settings", """
        [ { "name": "lamp", "label": "Lamp", "type": "bool", "default": true },
          { "name": "speed", "label": "Speed", "type": "number", "min": 1, "max": 5, "step": 1, "default": 2, "unit": "x" },
          { "name": "style", "label": "Style", "type": "choice", "options": ["Red", "Blue"], "default": "Blue" },
          { "name": "start", "label": "Start", "type": "key", "default": "F1" } ]
        """), out var errors, rules.IsKey);
    Check(good != null && good.Settings.Count == 4 && good.ScenePath == "res://mods/neon/cabinet.tscn" && good.Settings[2].DefaultText == "Blue",
        "manifest: complete one is read", string.Join(" | ", errors));
    Wrong("{ \"format\": 1,", "not valid JSON");
    Wrong("[]", "must be a JSON object");
    Wrong("{}", "id is missing");
    Wrong(With("name", "\"Twice\""), "not valid JSON");
    Wrong(Change("\"format\": 1", "\"format\": 2"), "needs a newer XRCade");
    Wrong(Change("\"cabinet\"", "\"chair\""), "type must be");
    Wrong(Change("\"neon\"", "\"Neon\""), "id may only have");
    Wrong(Change("\"neon\"", "\"../ring\""), "id may only have");
    Wrong(Change("\"neon\"", "\"ne\\non\""), "characters that cannot be shown");
    Wrong(Change("\"Someone\"", "7"), "author must be a text");
    Wrong(Change("\"Someone\"", "\"a\\u202Eb\""), "author has characters");
    Wrong(Change("\"Someone\"", "\"\\ud800\""), "author has characters");
    Wrong(Change("\"Neon\"", "\"" + new string('x', 41) + "\""), "name may have at most");
    Wrong(Change("1.0.0", "one"), "version must be numbers");
    Wrong(Change("\"min_api\": 1", "\"min_api\": 1.5"), "min_api must be a whole number");
    Wrong(Change("cabinet.tscn", "../other/cabinet.tscn"), "not a path inside the package");
    Wrong(Change("cabinet.tscn", "C:/cabinet.tscn"), "not a path inside the package");
    Wrong(Change("cabinet.tscn", "cabinet.gd"), "scene must end with");
    Wrong(Change("0.8", "0"), "width must be between");
    Wrong(Change("0.8", "1e999"), "width is not a usable number");
    Wrong(With("wdith", "1"), "wdith is not a field");
    Wrong(With("walk_area", "[0,0,5,5]"), "walk_area is not a field");
    Wrong(With("spawn_offset", "[1, 2]"), "spawn_offset must be a list of 3 numbers");
    Wrong(With("settings", "[ { \"name\": \"game_program\", \"label\": \"x\", \"type\": \"bool\" } ]"), "is a setting XRCade has already");
    Wrong(With("settings", "[ { \"name\": \"start_file\", \"label\": \"x\", \"type\": \"choice\", \"options\": [ \"a.bat\", \"b.bat\" ], \"default\": \"a.bat\" } ]"), "is a setting XRCade has already");
    Wrong(With("settings", "[ { \"name\": \"custom_resolution\", \"label\": \"x\", \"type\": \"bool\" } ]"), "is a setting XRCade has already");
    Wrong(With("settings", "[ { \"name\": \"resolution_scale\", \"label\": \"x\", \"type\": \"number\", \"min\": 0.1, \"max\": 4, \"step\": 0.05, \"default\": 1 } ]"), "is a setting XRCade has already");
    Wrong(With("settings", "[ { \"name\": \"a\", \"label\": \"x\", \"type\": \"key\", \"default\": \"Wheel\" } ]"), "there is no key 'Wheel'");
    Wrong(With("settings", "[ { \"name\": \"a\", \"label\": \"x\", \"type\": \"number\", \"min\": 2, \"max\": 1 } ]"), "min must be less than max");
    Wrong(With("settings", "[ { \"name\": \"a\", \"label\": \"x\", \"type\": \"choice\", \"options\": [\"b\"] } ]"), "at least two");
    Wrong(With("settings", "[ { \"name\": \"a\", \"label\": \"x\", \"type\": \"bool\" }, { \"name\": \"a\", \"label\": \"y\", \"type\": \"bool\" } ]"), "two settings");
}

void RoomSettings()
{
    const string Room = """
        { "format": 1, "type": "room", "id": "hall", "name": "Hall", "author": "Someone", "version": "1.0.0", "min_api": 3,
          "scene": "room.tscn", "settings": [ { "name": "lamp", "label": "Lamp", "type": "bool", "default": true },
          { "name": "speed", "label": "Speed", "type": "number", "min": 1, "max": 5, "step": 1, "default": 2 } ] }
        """;
    var room = PackageManifest.Parse(Room, out var errors, rules.IsKey);
    Check(room != null && room.Kind == PackageKind.Room && room.Settings.Count == 2 && room.Settings[1].DefaultNumber == 2,
        "manifest: settings of a room are read", string.Join(" | ", errors));
    Wrong(Room.Replace("\"type\": \"bool\"", "\"type\": \"switch\""), "settings[0].type must be bool, number, choice or key");
    Wrong(Room.Replace("\"max\": 5", "\"max\": 0"), "settings[1]: 'speed': min must be less than max");
}

string Zip(params (string Name, object Body)[] files)
{
    string path = Path.Combine(folder, Guid.NewGuid() + ".xrcade");
    using var zip = new ZipArchive(File.Create(path), ZipArchiveMode.Create);
    foreach (var (name, body) in files)
    {
        using var stream = zip.CreateEntry(name).Open();
        stream.Write(body as byte[] ?? Encoding.UTF8.GetBytes((string)body));
    }
    return path;
}

string Package(params (string, object)[] more) =>
    Zip(new (string, object)[] { ("mods/neon/manifest.json", Cabinet), ("mods/neon/cabinet.tscn", Scene) }.Concat(more).ToArray());

void Refused(string path, string expected, string what)
{
    var report = PackageFile.Inspect(path, rules);
    Check(!report.Ok && report.Errors.Any(e => e.Contains(expected)), $"refused: {what}", string.Join(" | ", report.Errors));
}

void GoodPackages()
{
    var report = PackageFile.Inspect(Package(), rules);
    Check(report.Ok && !report.HasScripts && report.Manifest.Name == "Neon" && report.Files.Count == 2, "accepted: scene only", string.Join(" | ", report.Errors));
    report = PackageFile.Inspect(Package(
        ("mods/neon/a.png.import", "[remap]\nimporter=\"texture\"\npath=\"res://.godot/imported/a.png-1.ctex\"\n[deps]\nsource_file=\"res://mods/neon/a.png\"\n"),
        (".godot/imported/a.png-1.ctex", "GST2....")), rules);
    Check(report.Ok && !report.HasScripts, "accepted: imported picture", string.Join(" | ", report.Errors));
}

void HostilePackages()
{
    Refused(Package(("../evil.tscn", Scene)), "not a path inside", "..");
    Refused(Package(("mods/neon/../../project.godot", "x")), "not a path inside", ".. in the middle");
    Refused(Package(("/evil.tscn", Scene)), "not a path inside", "absolute path");
    Refused(Package(("C:/evil.tscn", Scene)), "not a path inside", "path with a drive");
    Refused(Package(("mods\\neon\\a.tscn", Scene)), "not a path inside", "backslashes");
    Refused(Package(("project.godot", "x")), "outside of mods/neon/", "project.godot");
    Refused(Package(("override.cfg", "x")), "outside of mods/neon/", "override.cfg");
    Refused(Package((".godot/global_script_class_cache.cfg", "x")), "outside of mods/neon/", "class cache");
    Refused(Package((".godot/uid_cache.bin", "x")), "outside of mods/neon/", "uid cache");
    Refused(Package(("Scenes/Main/main.tscn", Scene)), "outside of mods/neon/", "a scene of XRCade");
    Refused(Package(("mods/other/a.tscn", Scene)), "outside of mods/neon/", "folder of another package");
    foreach (string type in new[] { "dll", "exe", "cs", "gdextension", "so", "pck", "zip", "bat", "cfg" })
        Refused(Package(("mods/neon/a." + type, "x")), "not allowed", "." + type);
    Refused(Package(("mods/neon/a.dll.txt", "MZ\0\0 program")), "is a program", "renamed program");
    Refused(Package(("mods/neon/CABINET.tscn", Scene)), "twice", "same name in other case");
    Refused(Package((".godot/imported/b.ctex", "x")), "does not belong", "imported file without its source");
    Refused(Package(("mods/neon/a.png.import", "[remap]\npath=\"res://Scenes/Main/main.tscn\"")), "not in the package", "import of a foreign file");
    Refused(Package(("mods/neon/a.png.import", "[remap]\n\"path\"=\"res://Scenes/Main/main.tscn\"")), "not in the package", "import with a quoted key");
    Refused(Package(("mods/neon/a.png.import", "[remap]\nimporter=\"texture\" path=\"res://Scenes/Main/main.tscn\"")), "not in the package", "import with two keys in a line");
    Check(PackageFile.Inspect(Package(
        (".godot/imported/tri.glb-1.scn", GuardTests.BinaryScene("MeshInstance3D")),
        ("mods/neon/tri.glb.import", "[remap]\nimporter=\"scene\"\npath=\"res://.godot/imported/tri.glb-1.scn\"\n[params]\nmaterials/extract_path=\"\"\nimport_script/path=\"\"\n")), rules).Ok, "an imported model");
    Refused(Package(("mods/neon/a.tscn.remap", "[remap]\n path = \"C:/evil.tscn\"")), "not in the package", "remap to a local file");
    Refused(Package(("mods/neon/b.tscn", "[gd_scene format=3]\n[ext_resource type=\"PackedScene\" path=\"user://evil.tscn\" id=\"1\"]")), "outside of the package", "scene that loads user://");
    Refused(Package(("mods/neon/b.tscn", "[gd_scene format=3]\n[ext_resource type=\"PackedScene\" path=\"//server/evil.tscn\" id=\"1\"]")), "outside of the package", "scene that loads from a server");
    Refused(Zip(("cabinet.tscn", Scene)), "not an XRCade package", "zip without a manifest");
    Refused(Zip(("mods/neon/manifest.json", "{ broken"), ("mods/neon/cabinet.tscn", Scene)), "not valid JSON", "broken JSON");
    Refused(Zip(("mods/other/manifest.json", Cabinet), ("mods/other/cabinet.tscn", Scene)), "The id is 'neon'", "id and folder differ");
    Refused(Package(("mods/two/manifest.json", Cabinet)), "more than one manifest", "two manifests");
    Refused(Zip(("mods/neon/manifest.json", Cabinet)), "scene 'cabinet.tscn' is not", "no scene");
    Refused(Zip(("mods/ring/manifest.json", Change("\"neon\"", "\"ring\"")), ("mods/ring/cabinet.tscn", Scene)), "is a cabinet of XRCade", "id of a built-in cabinet");
    Refused(Zip(("mods/taken/manifest.json", Change("\"neon\"", "\"taken\"")), ("mods/taken/cabinet.tscn", Scene)), "has already", "file that exists");
    Refused(Zip(("mods/neon/manifest.json", Change("\"min_api\": 1", "\"min_api\": 9")), ("mods/neon/cabinet.tscn", Scene)), "needs a newer XRCade", "newer API");
    Refused(Package(Enumerable.Range(0, PackageFile.MaxEntries).Select(i => ($"mods/neon/{i}.txt", (object)"")).ToArray()), "files, at most", "too many files");

    string text = Path.Combine(folder, "text.xrcade");
    File.WriteAllText(text, "not a zip");
    Refused(text, "cannot be read", "not a zip");
    Refused(Path.Combine(folder, "missing.xrcade"), "cannot be read", "missing file");

    // 1100 MB of zeros in about 1 MB.
    string bomb = Path.Combine(folder, "bomb.xrcade");
    using (var zip = new ZipArchive(File.Create(bomb), ZipArchiveMode.Create))
    {
        foreach (var (name, body) in new[] { ("mods/neon/manifest.json", Cabinet), ("mods/neon/cabinet.tscn", Scene) })
        {
            using var stream = zip.CreateEntry(name).Open();
            stream.Write(Encoding.UTF8.GetBytes(body));
        }
        byte[] zeros = new byte[1 << 20];
        for (int part = 0; part < 3; part++)
        {
            using var stream = zip.CreateEntry($"mods/neon/{part}.txt").Open();
            for (int i = 0; i < 367; i++)
                stream.Write(zeros);
        }
    }
    Refused(bomb, "MB when unpacked", $"zip bomb of {new FileInfo(bomb).Length >> 10} KB");

    // A bomb that claims to be small: change the sizes in the list at the end of the zip.
    byte[] liar = File.ReadAllBytes(Package(("mods/neon/big.txt", new string('a', 500_000))));
    int patched = 0;
    for (int i = 0; i + 46 < liar.Length; i++)
    {
        if (BitConverter.ToUInt32(liar, i) == 0x02014b50 && BitConverter.ToUInt32(liar, i + 24) == 500_000)
        {
            BitConverter.GetBytes(10u).CopyTo(liar, i + 24);
            patched++;
        }
    }
    string liarPath = Path.Combine(folder, "liar.xrcade");
    File.WriteAllBytes(liarPath, liar);
    var report = PackageFile.Inspect(liarPath, rules);
    string cut = Path.Combine(folder, "cut.zip");
    if (report.Ok)
        PackageFile.WriteClean(liarPath, cut);
    using var result = report.Ok ? ZipFile.OpenRead(cut) : null;
    Check(patched == 1 && (!report.Ok || result.GetEntry("mods/neon/big.txt").Length == 10), "wrong sizes in the zip unpack to no more than they say", string.Join(" | ", report.Errors));
}

void Scripts()
{
    void Has(bool expected, string what, params (string, object)[] files)
    {
        var report = PackageFile.Inspect(Package(files), rules);
        Check(report.Ok && report.HasScripts == expected, $"scripts {(expected ? "found" : "not claimed")}: {what}", string.Join(" | ", report.Errors));
    }
    Has(true, "gd file", ("mods/neon/a.gd", "extends Node"));
    Has(true, "script inside a scene", ("mods/neon/b.tscn", "[gd_scene format=3]\n[sub_resource type=\"GDScript\" id=\"1\"]\nscript/source = \"extends Node\""));
    Has(true, "escaped text in a scene", ("mods/neon/b.tscn", "[gd_scene format=3]\n[sub_resource type=\"GDScr\\u0069pt\" id=\"1\"]\nscript/source = \"extends Node\""));
    Has(false, "scene", ("mods/neon/b.tscn", Scene));
}

void Clean()
{
    string source = Package(("mods/neon/a.gd", "extends Node"));
    string clean = Path.Combine(folder, "clean.zip");
    PackageFile.WriteClean(source, clean);
    var report = PackageFile.Inspect(clean, rules);
    Check(report.Ok && report.Files.SequenceEqual(PackageFile.Inspect(source, rules).Files), "clean copy has the same files", string.Join(" | ", report.Errors));
}

void Builder()
{
    string project = Path.Combine(folder, "project");
    void Put(string name, string text)
    {
        string path = Path.Combine(project, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        File.WriteAllText(path, text);
    }
    string target = Path.Combine(folder, "out", "neon.xrcade");
    List<string> Build(out List<string> notes) => PackageBuilder.Build(project, "neon", target, rules, out notes);

    Put("Scripts/Api/GameScreen.cs", "");
    Put("mods/neon/manifest.json", Cabinet);
    Put("mods/neon/cabinet.tscn", "[gd_scene format=3]\n[ext_resource type=\"Script\" path=\"res://Scripts/Api/GameScreen.cs\" id=\"1\"]\n[ext_resource type=\"Texture2D\" path=\"res://mods/neon/a.png\" id=\"2\"]\n[node name=\"Neon\" type=\"Node3D\"]\n");
    Put("mods/neon/a.png", "png");
    Put("mods/neon/Source/a.kra", "x");
    Put("mods/neon/tests/check.gd", "extends SceneTree\nfunc _init(): OS.execute(\"x\", [])\n");
    Put("mods/neon/README.md", "x");
    Put("mods/neon/LICENSE", "x");
    Put("mods/neon/parts/LICENSE", "x");
    Put("mods/neon/.github/workflows/release.yml", "x");
    var errors = Build(out _);
    Check(errors.Any(e => e.Contains("a.png is not imported yet")) && !File.Exists(target), "builder: picture without import is refused", string.Join(" | ", errors));

    Put("mods/neon/a.png.import", "[remap]\npath=\"res://.godot/imported/a.png-1.ctex\"\n[deps]\nsource_file=\"res://mods/neon/a.png\"\ndest_files=[\"res://.godot/imported/a.png-1.ctex\"]\n");
    Put(".godot/imported/a.png-1.ctex", "ctex");
    errors = Build(out var left);
    var report = PackageFile.Inspect(target, rules);
    Check(errors.Count == 0 && report.Ok && report.Files.Count == 6 && report.Files.Contains("mods/neon/LICENSE") && report.Files.Contains(".godot/imported/a.png-1.ctex") && !report.Files.Contains("mods/neon/a.png"),
        "builder: writes a package that passes the import", string.Join(" | ", errors.Concat(report.Errors)));
    Check(left.Count == 3 && left.Any(l => l.Contains("parts/LICENSE")) && left.Any(l => l.Contains("Source/")) && left.Any(l => l.Contains("tests/")), "builder: names what it left out", string.Join(" | ", left));

    string release = Path.Combine(folder, "release");
    errors = PackageBuilder.BuildRelease(project, "neon", release, rules, out _);
    var about = errors.Count == 0 ? PackageRelease.Parse(File.ReadAllText(Path.Combine(release, PackageRelease.FileName))) : null;
    string made = Path.Combine(release, "neon.xrcade");
    Check(about != null && about.Mismatch(report.Manifest) == null && about.Size == new FileInfo(made).Length
        && about.Sha256 == Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(made))), "builder: writes a release that XRCade can read", string.Join(" | ", errors));

    void Bad(string name, string text, string expected)
    {
        Put(name, text);
        var found = Build(out _);
        Check(found.Any(e => e.Contains(expected)), $"builder: {expected}", string.Join(" | ", found));
        File.Delete(Path.Combine(project, name));
    }
    Bad("mods/neon/a.cs", "", "C# cannot be part");
    Bad("mods/neon/a.gd", "@tool\nclass_name Blinker\nextends Node", "class_name Blinker is unknown");
    Bad("mods/neon/b.gd", "var a = preload(\"res://mods/other/x.tscn\")", "is not part of XRCade");
    Bad("mods/neon/b.gd", "var a = preload(\"res://mods/neon/x.tscn\")", "which does not exist");
    Bad("mods/neon/b.gd", "var a = preload(\"res://mods/neon/tests/check.gd\")", "is left out of packages");
    Check(PackageBuilder.Build(project, "..", target, rules, out _)[0].Contains("not an id"), "builder: checks the id");
    Check(!Directory.EnumerateFiles(Path.GetDirectoryName(target), "*.tmp").Any(), "builder: leaves no draft behind");
}

void Schema()
{
    using var schema = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "schema.json")));
    var root = schema.RootElement;
    // The fields of the schema and of the reader are the same: the reader takes exactly these.
    foreach (var (branch, type) in new[] { ("then", "cabinet"), ("else", "room") })
    {
        foreach (var field in root.GetProperty(branch).GetProperty("properties").EnumerateObject())
        {
            PackageManifest.Parse($"{{ \"format\": 1, \"type\": \"{type}\", \"{field.Name}\": null }}".Replace("\"format\": 1, \"type\": \"" + type + "\", \"format\"", $"\"type\": \"{type}\", \"format\"")
                .Replace($"\"type\": \"{type}\", \"type\": null", $"\"type\": \"{type}\""), out var errors);
            Check(!errors.Any(e => e.Contains("is not a field")), $"schema: {type} has {field.Name}", string.Join(" | ", errors));
        }
    }
    Check(root.GetProperty("properties").GetProperty("format").GetProperty("const").GetInt32() == PackageManifest.CurrentFormat, "schema: format");
}
