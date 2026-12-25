using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace Xrcade.Packages;

/// <summary>What <see cref="ScriptGuard"/> found. Without problems the package keeps to the rules, which is not the same as harmless.</summary>
public sealed record GuardReport(IReadOnlyList<string> Problems, bool HasScripts, PackageAbilities Abilities);

/// <summary>
/// Looks through the scripts, scenes and resources of a package for ways out of it. Godot has no sandbox: this makes
/// harm difficult, it cannot rule it out. Names, files and values that are not known to be fine are refused.
/// docs/package-sources.md says what is checked. Free of Godot types, see tests/Packages.Tests.
/// </summary>
public sealed class ScriptGuard
{
    /// <summary>Goes up with every change of what is refused, so that installed packages are checked again.</summary>
    public const int Version = 1;

    private readonly string _own;
    private readonly GuardRules _rules;
    private readonly List<string> _problems = new();
    private readonly List<GuardScript> _scripts = new();
    private readonly List<(string File, GuardScene Scene)> _scenes = new();
    private readonly Dictionary<string, string> _uids = new(StringComparer.Ordinal);
    /// <summary>How many steps a script can go up without leaving the cabinet.</summary>
    private readonly Dictionary<string, int> _depths = new(StringComparer.Ordinal);
    private readonly HashSet<string> _names = new(StringComparer.Ordinal), _functions = new(StringComparer.Ordinal), _pascalOwners = new(StringComparer.Ordinal);
    private readonly HashSet<string> _files = new(StringComparer.Ordinal);
    private string _mainScene = "";
    private PackageAbilities _abilities;
    private bool _hasScripts, _moves;

    /// <param name="folder">The package's folder, such as "mods/neon/".</param>
    /// <param name="mainScene">File name of the scene that is put into the room.</param>
    public ScriptGuard(string folder, string mainScene, GuardRules rules) => (_own, _mainScene, _rules) = ("res://" + folder, folder + mainScene, rules);

    private void Refuse(string file, int line, string what)
    {
        string problem = line > 0 ? $"{file}, line {line}: {what}" : $"{file}: {what}";
        if (!_problems.Contains(problem))
            _problems.Add(problem);
    }

    /// <summary>Whether <see cref="Add"/> wants the content of a file.</summary>
    public static bool Wants(string file, ReadOnlySpan<byte> head) =>
        PackageFile.ExtensionOf(file) is "gd" or "gdc" or "tscn" or "tres" or "scn" or "res" or "mesh" or "anim" or "uid" or "import" or "remap" || GuardBinary.IsResource(head);

    public void Add(string file, byte[] content)
    {
        string type = PackageFile.ExtensionOf(file);
        _files.Add(file);
        try
        {
            if (type == "gdc")
                throw new GuardException("a compiled script cannot be checked. Export it as text");
            if (GuardBinary.IsResource(content))
            {
                Add(file, GuardBinary.Read(content, _rules.Unpack));
                return;
            }
            if (type is "scn" or "res" or "mesh" or "anim")
                throw new GuardException("a binary resource that cannot be read");
            string text = new UTF8Encoding(false, true).GetString(content);
            switch (type)
            {
                case "gd":
                    _hasScripts = true;
                    _scripts.Add(new GuardScript(file, text));
                    break;
                case "tscn" or "tres":
                    Add(file, GuardScene.Read(text));
                    break;
                case "uid":
                    _uids[text.Trim()] = "res://" + file[..^".uid".Length];
                    break;
                case "import" or "remap":
                    foreach (string line in text.Split('\n').Select(l => l.Trim()))
                    {
                        // A script or scene under another name.
                        if (type == "remap" && line.Contains(".gd", StringComparison.OrdinalIgnoreCase) || line.StartsWith("path", StringComparison.Ordinal)
                            && new[] { ".gd\"", ".gdc\"", ".tscn\"", ".tres\"" }.Any(e => line.TrimEnd().EndsWith(e, StringComparison.OrdinalIgnoreCase)))
                            Refuse(file, 0, "leads to a script or scene of another name");
                        if (line.StartsWith("uid=\"", StringComparison.Ordinal))
                            _uids[line[5..].TrimEnd('"')] = "res://" + file[..^(type.Length + 1)];
                    }
                    break;
            }
        }
        catch (GuardException e)
        {
            Refuse(file, e.Line, e.Message);
        }
        catch (DecoderFallbackException)
        {
            Refuse(file, 0, "it is not UTF-8 text");
        }
    }

    private void Add(string file, GuardScene scene)
    {
        _scenes.Add((file, scene));
        if (scene.Uid.Length > 0)
            _uids[scene.Uid] = "res://" + file;
        foreach (var resource in scene.Resources.Where(r => r.Type == "GDScript"))
        {
            _hasScripts = true;
            string name = $"{file} (script {resource.Id})";
            var source = resource.Properties.FindAll(p => p.Name == "script/source");
            if (source.Count != 1 || source[0].Value.Kind != ValueKind.Text)
                throw new GuardException("a script without its text", resource.Line);
            try
            {
                _scripts.Add(new GuardScript(name, source[0].Value.Text));
            }
            catch (GuardException e)
            {
                Refuse(name, e.Line, e.Message);
            }
        }
    }

    public GuardReport Finish()
    {
        foreach (var script in _scripts)
        {
            script.All = _scripts;
            FindBase(script);
            foreach (var declared in script.Declarations)
            {
                _names.Add(declared.Name);
                if (declared.Function)
                    _functions.Add(declared.Name);
            }
            _moves |= script.Tokens.Any(t => GuardPolicy.Moves.Contains(t.Text));
        }
        // Names that always stand for something of the package's own code.
        _pascalOwners.UnionWith(_scripts.SelectMany(s => s.Declarations.Select(d => (d.Name, Own: d.What is "class" or "enum" || d.What == "const" && IsOwnPreload(s, d))))
            .GroupBy(d => d.Name).Where(g => g.All(d => d.Own)).Select(g => g.Key));
        foreach (var script in _scripts)
        {
            var chain = new List<GuardScript> { script };
            while (chain[^1].Base.Length > 0 && _scripts.Find(s => s.File == chain[^1].Base) is { } parent && !chain.Contains(parent))
                chain.Add(parent);
            script.Chain = chain;
        }
        foreach (var (file, scene) in _scenes)
            Guarded(file, () => CheckScene(file, scene));
        foreach (var script in _scripts)
        {
            // What a script inherits runs on the same node.
            if (_depths.TryGetValue(script.File, out int depth))
            {
                foreach (var parent in script.Chain)
                    _depths[parent.File] = Math.Min(depth, _depths.GetValueOrDefault(parent.File, depth));
            }
        }
        foreach (var script in _scripts)
            Guarded(script.File, () => CheckScript(script));
        return new GuardReport(_problems, _hasScripts, _abilities);
    }

    private bool IsOwnPreload(GuardScript script, GuardScript.Declaration declared) => declared.ValueAt >= 0 && script.Tokens[declared.ValueAt].Text == "preload"
        && script.Tokens[declared.ValueAt + 2].Text is var path && path.StartsWith(_own, StringComparison.Ordinal) && path.EndsWith(".gd", StringComparison.Ordinal)
        && script.Tokens[script.PairOf(declared.ValueAt + 1) + 1].Kind == TokenKind.NewLine;

    /// <summary>How many steps up a script can take.</summary>
    private int DepthOf(GuardScript script) => _depths.TryGetValue(script.File, out int depth) ? _moves ? Math.Min(depth, 1) : depth : 1;

    private void Guarded(string file, Action check)
    {
        try { check(); }
        catch (GuardException e) { Refuse(file, e.Line, e.Message); }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or IndexOutOfRangeException) { Refuse(file, 0, "it cannot be read"); }
    }

    // ---- files ---------------------------------------------------------------

    /// <summary>Why a file cannot be used, null when it can.</summary>
    private string PathProblem(string path, bool code = false)
    {
        string file = path.Split("::")[0];
        if (!file.StartsWith("res://", StringComparison.Ordinal))
            return $"'{Short(path)}' is outside of the package";
        if (file.Contains('\\') || file["res://".Length..].Split('/').Any(p => p is "" or "." or ".."))
            return $"'{Short(path)}' is not a plain path";
        if (file.StartsWith(_own, StringComparison.Ordinal))
            return null;
        if (_rules.Scripts.Contains(path))
        {
            _abilities |= GuardPolicy.AbilityOf(file[(file.LastIndexOf('/') + 1)..].Split('.')[0]);
            return null;
        }
        if (!code && file == path && GuardPolicy.SharedTypes.Contains(PackageFile.ExtensionOf(file)) && !file.StartsWith("res://mods/", StringComparison.Ordinal)
            && !file.StartsWith("res://.", StringComparison.Ordinal))
            return null;
        return $"'{Short(path)}' is not open to packages";
    }

    private static string Short(string text)
    {
        const int longest = 80;
        string line = new(text.Take(longest).Select(c => char.IsControl(c) ? ' ' : c).ToArray());
        return text.Length > longest ? line + "..." : line;
    }

    /// <summary>Why a text cannot be in a package, null when it can.</summary>
    private string TextProblem(string text)
    {
        if (GuardPolicy.DeniedTexts.Contains(text))
            return $"the text '{text}' names something outside of the package";
        if (text.StartsWith("res://", StringComparison.OrdinalIgnoreCase))
            return PathProblem(text);
        string start = text.TrimStart();
        if (start.StartsWith("uid://", StringComparison.OrdinalIgnoreCase))
            return $"'{Short(text)}': use the res:// path";
        if (start.StartsWith("user://", StringComparison.OrdinalIgnoreCase) || start.StartsWith("file:", StringComparison.OrdinalIgnoreCase)
            || start.StartsWith(@"\\", StringComparison.Ordinal) || start.StartsWith("//", StringComparison.Ordinal)
            || start.Length > 2 && char.IsAsciiLetter(start[0]) && start[1] == ':' && start[2] is '/' or '\\')
            return $"'{Short(text)}' is a file outside of the package";
        return null;
    }

    /// <summary>Why a path to a node cannot be used, null when it can.</summary>
    /// <param name="depth">How often it may go up.</param>
    private string NodePathProblem(string path, int depth)
    {
        string[] halves = path.Split(':');
        if (path.StartsWith('/'))
            return halves[0] is "/root/XRCade" or "/root/GameStates" ? null : $"'{Short(path)}' leads out of the package";
        int up = 0;
        foreach (string part in halves[0].Split('/'))
        {
            up += part == ".." ? 1 : part is "" or "." ? 0 : -1;
            if (up > depth)
                return $"'{Short(path)}' leads out of the package";
        }
        return halves.Skip(1).Select(name => MemberProblem(name, false)).FirstOrDefault(p => p != null);
    }

    private const string TargetProblem = "'target' of another node could choose the program that is captured. Use another name";

    /// <summary>Why something cannot be named in a text, such as in call("...") or an animation. Null when it can.</summary>
    /// <param name="own">The object is one of the package.</param>
    private string MemberProblem(string name, bool own)
    {
        string first = name.Split('/')[0];
        if (GuardPolicy.Denied.Contains(first) || name.StartsWith("tracks/", StringComparison.Ordinal) || GuardPolicy.DeniedProperties.Contains(name) || GuardPolicy.Special.Contains(first))
            return $"'{Short(name)}' cannot be used by its name";
        if (first == GuardPolicy.CaptureTarget && !own)
            return TargetProblem;
        if (_rules.ApiNames.Contains(first))
            return null;
        if (GuardPolicy.IsPascal(first) || first.StartsWith('_'))
            return own && _names.Contains(first) ? null : $"'{Short(name)}' is not open to packages";
        return name.Contains('/') || first.Length == 0 || first.All(char.IsAsciiDigit) || GuardPolicy.Members.Contains(first) || _names.Contains(first)
            ? null : $"'{Short(name)}' is unknown";
    }

    // ---- scenes and resources --------------------------------------------------

    private void CheckScene(string file, GuardScene scene)
    {
        foreach (var external in scene.Externals.Values)
        {
            bool code = external.Type.EndsWith("Script", StringComparison.Ordinal) || external.Type is "PackedScene" && !IsModel(external.Path);
            if (PathProblem(external.Path, code) is string wrong)
                Refuse(file, external.Line, wrong);
            // Godot follows the uid and only then the path.
            string known = external.Uid.Length == 0 ? null : _rules.UidPath(external.Uid) ?? _uids.GetValueOrDefault(external.Uid);
            if (known != null && known != external.Path)
                Refuse(file, external.Line, $"the uid of '{Short(external.Path)}' belongs to another file");
        }
        if (scene.Type is "GDScript" || scene.Main?.Type is "GDScript")
            Refuse(file, 0, "a script in a resource file. Save it as .gd");
        foreach (var resource in scene.Resources.Append(scene.Main).Where(r => r != null && r.Type != "GDScript"))
            CheckResource(file, scene, resource);
        foreach (var node in scene.Nodes)
            CheckNode(file, scene, node);
        foreach (var connection in scene.Connections)
        {
            foreach (string path in new[] { connection.From, connection.To })
            {
                if (NodePathProblem(path, 0) is string wrong)
                    Refuse(file, connection.Line, wrong);
            }
            if (!_functions.Contains(connection.Method) && MemberProblem(connection.Method, false) is string method)
                Refuse(file, connection.Line, method);
            if (connection.Binds != null)
                CheckValue(file, scene, connection.Binds, connection.Line, 0, false);
        }
    }

    private static bool IsModel(string path) => PackageFile.ExtensionOf(path) is "glb" or "gltf";

    private void CheckType(string file, int line, string type)
    {
        if (!GuardPolicy.Classes.Contains(type))
            Refuse(file, line, $"{Short(type)} is not open to packages");
    }

    private void CheckResource(string file, GuardScene scene, GuardResource resource)
    {
        if (resource.Type.Length > 0 && !(resource.Type == "PackedScene" && resource == scene.Main))
        {
            if (resource.Type == "PackedScene")
                Refuse(file, resource.Line, "a scene inside of a resource");
            CheckType(file, resource.Line, resource.Type);
        }
        bool animation = resource.Type == "Animation";
        string script = ScriptOf(file, scene, resource.Properties);
        foreach (var property in resource.Properties)
        {
            CheckProperty(file, scene, property, script, 0);
            if (animation)
                CheckAnimation(file, property.Value, property.Line);
        }
    }

    /// <summary>The functions that an animation calls.</summary>
    private void CheckAnimation(string file, GuardValue value, int line)
    {
        for (int i = 0; value.Kind == ValueKind.Table && i + 1 < value.All.Count; i += 2)
        {
            if (value.All[i].Kind == ValueKind.Text && value.All[i].Text == "method")
            {
                string method = value.All[i + 1].Text;
                if (value.All[i + 1].Kind != ValueKind.Text || !_functions.Contains(method) && MemberProblem(method, false) != null)
                    Refuse(file, line, $"an animation cannot call '{Short(method)}'");
            }
        }
        foreach (var item in value.All)
            CheckAnimation(file, item, line);
    }

    private void CheckNode(string file, GuardScene scene, GuardNode node)
    {
        if (node.Type.Length > 0)
            CheckType(file, node.Line, node.Type);
        if (node.Parent != null && NodePathProblem(node.Parent, 0) is string parent)
            Refuse(file, node.Line, parent);
        if (node.Placeholder.Length > 0 && PathProblem(node.Placeholder, true) is string placeholder)
            Refuse(file, node.Line, placeholder);
        // The root of a scene that is used in another one stands at least one below that one's root.
        bool main = file == _mainScene || !_files.Contains(_mainScene) || _files.Contains(_mainScene + ".remap");
        int depth = node.Depth + (main ? 0 : 1);
        if (node.Instance != null)
            CheckValue(file, scene, node.Instance, node.Line, depth, false);
        string script = ScriptOf(file, scene, node.Properties);
        if (script.Length > 0)
            _depths[script] = Math.Min(depth, _depths.GetValueOrDefault(script, depth));
        foreach (var property in node.Properties)
            CheckProperty(file, scene, property, script, depth);
    }

    /// <summary>File of the script on a node or resource, "" for none.</summary>
    private string ScriptOf(string file, GuardScene scene, List<GuardProperty> properties)
    {
        var script = properties.FindLast(p => p.Name == "script");
        if (script == null || script.Value == GuardValue.Other || script.Value.Kind == ValueKind.Other)
            return "";
        if (script.Value.Kind == ValueKind.External && scene.Externals.TryGetValue(script.Value.Text, out var external))
        {
            if (PathProblem(external.Path, true) is string wrong)
                Refuse(file, script.Line, wrong);
            return external.Path.StartsWith("res://", StringComparison.Ordinal) ? external.Path[6..] : "?";
        }
        if (script.Value.Kind == ValueKind.Internal && scene.Resources.Exists(r => r.Id == script.Value.Text && r.Type == "GDScript"))
            return $"{file} (script {script.Value.Text})";
        Refuse(file, script.Line, "a script that cannot be found");
        return "?";
    }

    private void CheckProperty(string file, GuardScene scene, GuardProperty property, string script, int depth)
    {
        string name = property.Name, first = name.Split('/')[0];
        bool own = script.EndsWith(".gd", StringComparison.Ordinal) && script.StartsWith(_own["res://".Length..], StringComparison.Ordinal) || script.EndsWith(')');
        if (GuardPolicy.DeniedProperties.Contains(name) && !(property.Value.Kind == ValueKind.Text && property.Value.Text.Length == 0))
            Refuse(file, property.Line, $"'{name}' cannot be set by a package");
        else if (name == GuardPolicy.CaptureTarget && !own && script.Length > 0)
            Refuse(file, property.Line, TargetProblem);
        else if (name.StartsWith("metadata/xrcade", StringComparison.OrdinalIgnoreCase))
            Refuse(file, property.Line, $"'{Short(name)}' belongs to XRCade");
        else if ((GuardPolicy.IsPascal(first) || first.StartsWith('_') && script.EndsWith(".cs", StringComparison.Ordinal)) && !_rules.ApiNames.Contains(first) && !(own && _names.Contains(first)))
            Refuse(file, property.Line, $"'{Short(name)}' is not open to packages");
        CheckValue(file, scene, property.Value, property.Line, depth, name == "script");
    }

    private void CheckValue(string file, GuardScene scene, GuardValue value, int line, int depth, bool script)
    {
        switch (value.Kind)
        {
            case ValueKind.Text when TextProblem(value.Text) is string text:
                Refuse(file, line, text);
                break;
            case ValueKind.NodePath when NodePathProblem(value.Text, depth) is string path:
                Refuse(file, line, path);
                break;
            case ValueKind.Path when PathProblem(value.Text) is string resource:
                Refuse(file, line, resource);
                break;
            case ValueKind.External when !scene.Externals.ContainsKey(value.Text):
                Refuse(file, line, "a resource that cannot be found");
                break;
            case ValueKind.Internal when !scene.Resources.Exists(r => r.Id == value.Text):
                Refuse(file, line, "a resource that cannot be found");
                break;
            case ValueKind.Call when !GuardPolicy.Types.Contains(value.Text) || value.Text is "Object" or "Callable" or "Signal":
                Refuse(file, line, $"{Short(value.Text)}() is not a value a package can have");
                break;
        }
        foreach (var item in value.All)
            CheckValue(file, scene, item, line, depth, false);
    }

    // ---- scripts ---------------------------------------------------------------

    private void FindBase(GuardScript script)
    {
        var tokens = script.Tokens;
        for (int i = 0; i < tokens.Count; i++)
        {
            if (!tokens[i].Is("extends"))
                continue;
            var parent = tokens[script.After(i)];
            string path = parent.Kind == TokenKind.Text ? parent.Text : "";
            if (parent.Kind == TokenKind.Name && !GuardPolicy.Classes.Contains(parent.Text))
            {
                var named = script.Declarations.Find(d => d.Name == parent.Text && d.What == "const");
                if (named is { ValueAt: >= 0 } && tokens[named.ValueAt].Text == "preload" && tokens[named.ValueAt + 1].Is("("))
                    path = tokens[named.ValueAt + 2].Text;
                else if (!script.Declarations.Exists(d => d.Name == parent.Text && d.What == "class"))
                    Refuse(script.File, parent.Line, $"extends {parent.Text}: not open to packages");
            }
            if (path.Length > 0 && (!path.StartsWith(_own, StringComparison.Ordinal) || PathProblem(path, true) != null))
                Refuse(script.File, parent.Line, $"extends '{Short(path)}': only scripts of the package can be extended");
            else if (path.Length > 0 && script.Base.Length == 0)
                script.Base = path["res://".Length..];
        }
    }

    private void CheckScript(GuardScript script)
    {
        var tokens = script.Tokens;
        foreach (var declared in script.Declarations)
        {
            string name = declared.Name;
            if (GuardPolicy.Denied.Contains(name) || GuardPolicy.Special.Contains(name) || GuardPolicy.OtherClasses.Contains(name) || GuardPolicy.Classes.Contains(name)
                || GuardPolicy.Functions.Contains(name) || GuardPolicy.Types.Contains(name) || _rules.TakenNames.Contains(name) || _rules.ApiClasses.Contains(name))
                Refuse(script.File, tokens[declared.At].Line, $"the name '{name}' is taken. Choose another one");
            else if (GuardPolicy.IsPascal(name) && _rules.ApiNames.Contains(name) && declared.What is not ("enum" or "class") && !IsOwnPreload(script, declared))
                Refuse(script.File, tokens[declared.At].Line, $"XRCade has a '{name}'. Write names of your own like_this");
        }
        for (int i = 0; i < tokens.Count; i++)
        {
            var token = tokens[i];
            string wrong = token.Kind switch
            {
                TokenKind.Annotation => GuardPolicy.Annotations.Contains(token.Text) ? null : $"@{token.Text} is not open to packages",
                TokenKind.Text or TokenKind.StringName => TextProblem(token.Text),
                TokenKind.NodePath => NodePathProblem(token.Text, DepthOf(script)),
                TokenKind.Name => NameProblem(script, i),
                TokenKind.Keyword when token.Text == "class_name" => "class_name does not work in a package. Use preload",
                TokenKind.Sign when token.Text == "$" || script.IsUniqueNode(i) => ShortPathProblem(script, i),
                TokenKind.Sign when token.Text == "[" => IndexProblem(script, i),
                TokenKind.Sign when token.Text == "`" => "` is not part of GDScript",
                _ => null,
            };
            if (wrong != null)
                Refuse(script.File, token.Line, wrong);
        }
    }

    /// <summary>$A/B, $"../A" and %A.</summary>
    private string ShortPathProblem(GuardScript script, int at)
    {
        var tokens = script.Tokens;
        int i = at + 1;
        if (tokens[i].IsText)
            return NodePathProblem(tokens[i].Text, DepthOf(script));
        if (!tokens[at].Is("$"))
            return tokens[i].Kind == TokenKind.Name ? null : "a path to a node that cannot be read";
        var path = new StringBuilder();
        while (tokens[i].Is("/") || tokens[i].Is("%") || tokens[i].Kind is TokenKind.Name or TokenKind.Keyword && !(path.Length > 0 && tokens[i - 1].Kind is TokenKind.Name or TokenKind.Keyword))
            path.Append(tokens[i++].Text);
        return path.Length == 0 ? "a path to a node that cannot be read" : NodePathProblem(path.ToString(), 0);
    }

    // Part of $A/B or %A: a node, not a name of the script.
    private static bool IsPathPart(GuardScript script, int at)
    {
        var tokens = script.Tokens;
        int i = at;
        while (i > 0 && (tokens[i - 1].Is("/") || tokens[i - 1].Is("%") || tokens[i - 1].Is("$") || tokens[i].Is("/") && tokens[i - 1].Kind is TokenKind.Name or TokenKind.Keyword))
        {
            i--;
            if (tokens[i].Is("$"))
                return true;
            if (tokens[i].Is("%") && script.IsUniqueNode(i))
                return i == at - 1;
        }
        return false;
    }

    /// <summary>a[b]: on an object, b can name any of its methods.</summary>
    private string IndexProblem(GuardScript script, int at)
    {
        int before = at - 1;
        while (before >= 0 && script.Tokens[before].Kind == TokenKind.NewLine && IsInBrackets(script, at))
            before--;
        if (!script.EndsValue(before) || script.Tokens[before].Text is "Array" or "Dictionary" && script.Tokens[before].Kind == TokenKind.Name)
            return null;
        var keys = script.Arguments(at);
        if (keys.Count != 1)
            return "an index that cannot be read";
        if (script.KindOf(script.StartOfValue(at), at).IsValue)
            return null;
        return KeyProblem(script, keys[0], "Give the variable in front of [ ] a type, such as Dictionary, or the index the type int");
    }

    private static bool IsInBrackets(GuardScript script, int at)
    {
        for (int i = 0; i < at; i++)
        {
            if (script.PairOf(i) > at)
                return true;
        }
        return false;
    }

    /// <summary>A name that is given as a text: only one that stands there as a whole can be checked.</summary>
    private string KeyProblem(GuardScript script, (int From, int End) key, string advice, bool own = false)
    {
        var token = script.Tokens[key.From];
        if (key.End == key.From + 1 && token.IsText)
        {
            string name = token.Text;
            // Also a key of a dictionary, so an unknown one is fine as long as nothing of XRCade could be meant.
            return name.Split(':').Select(n => MemberProblem(n, own)).FirstOrDefault(p => p != null && !p.EndsWith("unknown", StringComparison.Ordinal));
        }
        return script.KindOf(key.From, key.End).IsPlain ? null : "a name that is put together while it runs. " + advice;
    }

    /// <summary>A path that is a whole text, or one with a number in it.</summary>
    private string PathArgumentProblem(GuardScript script, (int From, int End) path, int depth)
    {
        var tokens = script.Tokens;
        if (!tokens[path.From].IsText)
            return "a path to a node that is put together while it runs. Use a text, with %d for a number";
        string text = tokens[path.From].Text;
        if (path.End == path.From + 1)
            return NodePathProblem(text, depth);
        bool numbers = tokens[path.From + 1].Is("%") && script.KindOfFormat(path.From + 2, path.End) && text.Split('%').Skip(1).All(p => p.TrimStart("0123456789".ToCharArray()).StartsWith('d'))
            || tokens[path.From + 1].Is("+") && tokens[path.From + 2] is { Kind: TokenKind.Name, Text: "str" } && script.PairOf(path.From + 3) == path.End - 1
            && script.KindOf(path.From + 4, path.End - 1).IsPlain;
        return numbers ? NodePathProblem(text, depth) : "a path to a node that is put together while it runs. Use a text, with %d for a number";
    }

    private string NameProblem(GuardScript script, int at)
    {
        var tokens = script.Tokens;
        string name = tokens[at].Text;
        if (IsPathPart(script, at))
            return null;
        int before = script.Before(at), after = script.After(at);
        bool member = before >= 0 && tokens[before].Is(".");
        if (!member && script.IsDeclaredAt(at) || !member && script.IsAccessor(at))
            return null; // looked at with the declarations
        if (GuardPolicy.Denied.Contains(name))
            return $"'{name}' reaches outside of the package";
        if (GuardPolicy.AbilityOf(name) is var ability and not PackageAbilities.None && !member)
            _abilities |= ability;
        bool self = !member || tokens[script.Before(before)] is { Kind: TokenKind.Keyword, Text: "self" or "super" } && !(script.Before(script.Before(before)) >= 0 && tokens[script.Before(script.Before(before))].Is("."));
        if (GuardPolicy.Special.Contains(name))
            return SpecialProblem(script, at, name, self, before);
        return member ? MemberNameProblem(script, name, before, self) : FreeNameProblem(script, name, at, after);
    }

    private string FreeNameProblem(GuardScript script, string name, int at, int after)
    {
        // { name = value }
        if (script.Tokens[after].Is("=") && IsTableKey(script, at))
            return null;
        if (script.Tokens[after].Is(".") && GuardPolicy.OpenParts.Contains($"{name}.{script.Tokens[script.After(after)].Text}"))
            return null;
        if (_names.Contains(name) || _rules.ApiClasses.Contains(name) || GuardPolicy.Classes.Contains(name) || GuardPolicy.Types.Contains(name) || GuardPolicy.Constants.Contains(name)
            || GuardPolicy.Functions.Contains(name) || GuardPolicy.Members.Contains(name) || GuardPolicy.Enums.Contains(name))
            return null;
        return GuardPolicy.OtherClasses.Contains(name) || _rules.TakenNames.Contains(name) ? $"{name} reaches outside of the package" : $"'{name}' is unknown";
    }

    private static bool IsTableKey(GuardScript script, int at)
    {
        int before = script.Before(at);
        return before >= 0 && (script.Tokens[before].Is("{") || script.Tokens[before].Is(",") && Enumerable.Range(0, before).Any(i => script.Tokens[i].Is("{") && script.PairOf(i) > at));
    }

    private string MemberNameProblem(GuardScript script, string name, int dot, bool self)
    {
        if (name == GuardPolicy.CaptureTarget && !self)
            return TargetProblem;
        if (_rules.ApiNames.Contains(name))
            return null;
        int ownerAt = script.Before(dot);
        string owner = script.Tokens[ownerAt].Kind == TokenKind.Name ? script.Tokens[ownerAt].Text : "";
        bool ofClass = owner.Length > 0 && char.IsAsciiLetterUpper(owner[0]) && (_pascalOwners.Contains(owner) || GuardPolicy.Classes.Contains(owner) || GuardPolicy.Types.Contains(owner));
        if (GuardPolicy.IsPascal(name))
            return self && _names.Contains(name) || ofClass && (_names.Contains(name) || GuardPolicy.Enums.Contains(name)) ? null
                : _names.Contains(name) ? $"'.{name}': XRCade could be meant. Write names of your own like_this" : $"'.{name}' is not open to packages";
        if (name.StartsWith('_'))
            return self ? null : $"'.{name}': names with _ are only for the script itself";
        if (_names.Contains(name) || GuardPolicy.Members.Contains(name) || GuardPolicy.Constants.Contains(name))
            return null;
        if (GuardPolicy.OpenParts.Contains($"{owner}.{name}"))
            return null;
        // A dictionary can be read like that too.
        return script.KindOf(script.StartOfValue(dot), dot).Type == "Dictionary" ? null : $"'.{name}' is unknown";
    }

    /// <summary>Functions that reach further than others, each in the form where that can be followed.</summary>
    private string SpecialProblem(GuardScript script, int at, string name, bool self, int before)
    {
        const string callAdvice = "Use a text, or give the variable the type Callable, Signal or Dictionary";
        var tokens = script.Tokens;
        int open = script.After(at), depth = DepthOf(script);
        if (name == "owner")
            return self ? null : "'.owner' leads out of the package";
        if (name is "Callable" or "Signal" && (!tokens[open].Is("(") || script.Arguments(open).Count < 2))
            return null;
        if (!tokens[open].Is("("))
            return $"'{name}' can only be called";
        var arguments = script.Arguments(open);
        int behind = script.After(script.PairOf(open));
        string follows = tokens[behind].Is(".") ? tokens[script.After(behind)].Text : "";
        // What is in front of the dot is a value, not an object: nothing can be named there.
        bool value = !self && script.KindOf(script.StartOfValue(before), before).IsValue;
        switch (name)
        {
            case "load" or "preload":
                if (!self || tokens[script.Before(at)].Is("."))
                    return "'load' of an object reads files";
                return arguments.Count < 1 || arguments[0].End != arguments[0].From + 1 || tokens[arguments[0].From].Kind != TokenKind.Text ? $"{name}() needs a text with a path"
                    : PathProblem(tokens[arguments[0].From].Text, true) is string own ? PathProblem(tokens[arguments[0].From].Text) == null ? null : own : null;
            case "get_tree":
                return GuardPolicy.OfTree.Contains(follows) ? null : $"get_tree() can only be used with {string.Join(", ", GuardPolicy.OfTree)}";
            case "get_viewport":
                return GuardPolicy.OfViewport.Contains(follows) ? null : $"get_viewport() can only be used with {string.Join(", ", GuardPolicy.OfViewport)}";
            case "get_parent" or "get_parent_node_3d" or "get_owner":
                return !self ? $"{name}() of another node can lead out of the package" : depth < 1 ? $"{name}() leads out of the package" : null;
            case "get_node" or "get_node_or_null" or "has_node" or "get_node_and_resource" or "has_node_and_resource":
                return arguments.Count == 0 ? null : PathArgumentProblem(script, arguments[0], self ? depth : 0);
            case "create" when arguments.Count != 2:
                return null;
            case "Callable" or "Signal" or "create" or "tween_property":
                return arguments.Count < 2 ? $"{name}() needs a text as its second value" : KeyProblem(script, arguments[1], "Use a text", tokens[arguments[0].From].Is("self") && arguments[0].End == arguments[0].From + 1);
            case "set_meta":
                return arguments.Count > 0 && arguments[0].End == arguments[0].From + 1 && tokens[arguments[0].From].IsText
                    && !tokens[arguments[0].From].Text.StartsWith("xrcade", StringComparison.OrdinalIgnoreCase) ? null : "set_meta() needs a text that does not start with xrcade";
            case "connect" when arguments.Count == 1:
                return null;
            case "connect" when arguments.Count > 1 && !tokens[arguments[0].From].IsText && script.KindOf(arguments[1].From, arguments[1].End).IsPlain:
                return null; // signal.connect(function, flags)
            case "disconnect" or "is_connected" when arguments.Count == 1:
                return null;
            case "callv":
                return value || arguments.Count == 0 ? null : KeyProblem(script, arguments[0], callAdvice, self);
        }
        return value || arguments.Count == 0 ? null : KeyProblem(script, arguments[0], callAdvice, self);
    }
}
