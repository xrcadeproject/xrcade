using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace Xrcade.Packages;

internal enum ValueKind { Other, Text, NodePath, List, Table, External, Internal, Path, Call }

/// <summary>A value of a scene or resource file. Only what the guard looks at is kept.</summary>
/// <param name="Text">The text, the id of a resource, or the name of what is made by a <see cref="ValueKind.Call"/>.</param>
/// <param name="Items">For a table: key, value, key, value.</param>
internal sealed record GuardValue(ValueKind Kind, string Text = "", IReadOnlyList<GuardValue> Items = null)
{
    public static readonly GuardValue Other = new(ValueKind.Other);
    public IReadOnlyList<GuardValue> All => Items ?? Array.Empty<GuardValue>();
}

internal sealed record GuardProperty(string Name, GuardValue Value, int Line);

internal sealed record GuardResource(string Id, string Type, int Line, List<GuardProperty> Properties);

/// <param name="Parent">Null for the root.</param>
internal sealed record GuardNode(string Name, string Type, string Parent, GuardValue Instance, string Placeholder, int Line, List<GuardProperty> Properties)
{
    /// <summary>Steps up to the root of the scene.</summary>
    public int Depth => Parent == null ? 0 : Parent == "." ? 1 : Parent.Count(c => c == '/') + 2;
}

internal sealed record GuardConnection(string From, string To, string Method, int Line, GuardValue Binds);

internal sealed record GuardExternal(string Type, string Path, string Uid, int Line);

/// <summary>A scene or resource file, from its text or its binary form.</summary>
internal sealed class GuardScene
{
    public string Type = "", ScriptClass = "", Uid = "";
    public readonly Dictionary<string, GuardExternal> Externals = new(StringComparer.Ordinal);
    public readonly List<GuardResource> Resources = new();
    public readonly List<GuardNode> Nodes = new();
    public readonly List<GuardConnection> Connections = new();
    /// <summary>What a .tres is, as opposed to the resources inside of it.</summary>
    public GuardResource Main;

    // ---- text ----------------------------------------------------------------

    public static GuardScene Read(string text) => new Reader(text).Read();

    /// <summary>Reads the text form, see ResourceFormatLoaderText and VariantParser in Godot.</summary>
    private sealed class Reader
    {
        private readonly string _text;
        private int _at, _line = 1;

        public Reader(string text) => (_text, _at) = (text, text.StartsWith('\uFEFF') ? 1 : 0);

        private char Peek(int offset = 0) => _at + offset < _text.Length ? _text[_at + offset] : '\0';

        private GuardException Wrong(string what) => new(what, _line);

        private void Skip()
        {
            while (_at < _text.Length)
            {
                char c = _text[_at];
                if (c == ';')
                {
                    while (_at < _text.Length && _text[_at] != '\n')
                        _at++;
                    continue;
                }
                if (c is not (' ' or '\t' or '\r' or '\n'))
                {
                    if (c < ' ')
                        throw Wrong("a character that editors do not show");
                    return;
                }
                if (c == '\n')
                    _line++;
                _at++;
            }
        }

        private void Expect(char sign)
        {
            Skip();
            if (Peek() != sign)
                throw Wrong($"'{sign}' is missing");
            _at++;
        }

        private string Word()
        {
            int start = _at;
            while (char.IsAsciiLetterOrDigit(Peek()) || Peek() == '_')
                _at++;
            if (start == _at)
                throw Wrong("something that is not part of a scene file");
            return _text[start.._at];
        }

        public GuardScene Read()
        {
            var scene = new GuardScene();
            List<GuardProperty> into = null;
            bool first = true;
            while (true)
            {
                Skip();
                if (_at >= _text.Length)
                    return first ? throw Wrong("the file is empty") : scene;
                if (Peek() != '[')
                {
                    if (into == null)
                        throw Wrong("a property that belongs to nothing");
                    int from = _line;
                    into.Add(new GuardProperty(PropertyName(), Value(0), from));
                    continue;
                }
                int line = _line;
                _at++;
                Skip();
                string tag = Word();
                var fields = Fields();
                string Text(string name) => fields.TryGetValue(name, out var value) ? value.Kind is ValueKind.Text ? value.Text : throw new GuardException($"'{name}' of [{tag}] is not a text", line) : "";
                string IdOf(string name) => fields.TryGetValue(name, out var value) ? value.Text : "";
                into = null;
                if (first != tag is "gd_scene" or "gd_resource")
                    throw Wrong("this is not a scene or resource of Godot 4");
                switch (tag)
                {
                    case "gd_scene" or "gd_resource":
                        scene.Type = tag == "gd_scene" ? "PackedScene" : Text("type");
                        scene.ScriptClass = Text("script_class");
                        scene.Uid = Text("uid");
                        break;
                    case "ext_resource":
                        if (!scene.Externals.TryAdd(IdOf("id"), new GuardExternal(Text("type"), Text("path"), Text("uid"), line)))
                            throw Wrong("two resources with the same id");
                        break;
                    case "sub_resource":
                        var resource = new GuardResource(IdOf("id"), Text("type"), line, new());
                        if (scene.Resources.Exists(r => r.Id == resource.Id))
                            throw Wrong("two resources with the same id");
                        scene.Resources.Add(resource);
                        into = resource.Properties;
                        break;
                    case "resource":
                        scene.Main = new GuardResource("", scene.Type, line, new());
                        into = scene.Main.Properties;
                        break;
                    case "node":
                        var node = new GuardNode(Text("name"), Text("type"), fields.ContainsKey("parent") ? Text("parent") : null, fields.GetValueOrDefault("instance"),
                            Text("instance_placeholder"), line, new());
                        scene.Nodes.Add(node);
                        into = node.Properties;
                        break;
                    case "connection":
                        scene.Connections.Add(new GuardConnection(Text("from"), Text("to"), Text("method"), line, fields.GetValueOrDefault("binds")));
                        break;
                    case "editable":
                        break;
                    default:
                        throw Wrong($"[{tag}] is unknown");
                }
                first = false;
            }
        }

        private Dictionary<string, GuardValue> Fields()
        {
            var fields = new Dictionary<string, GuardValue>(StringComparer.Ordinal);
            while (true)
            {
                Skip();
                if (Peek() == ']')
                {
                    _at++;
                    return fields;
                }
                string name = Word();
                Expect('=');
                if (!fields.TryAdd(name, Value(0)))
                    throw Wrong($"'{name}' is there twice");
            }
        }

        private string PropertyName()
        {
            string name;
            if (Peek() == '"')
            {
                name = Quoted();
            }
            else
            {
                int start = _at;
                while (Peek() > ' ' && Peek() != '=' && Peek() != ';' && Peek() != '"' && Peek() != '[')
                    _at++;
                name = _text[start.._at];
            }
            if (name.Length == 0)
                throw Wrong("a property without a name");
            Expect('=');
            return name;
        }

        private string Quoted()
        {
            int first = _line;
            _at++;
            var text = new StringBuilder();
            while (true)
            {
                if (_at >= _text.Length)
                    throw new GuardException("a text without an end", first);
                char c = _text[_at++];
                if (c == '"')
                    return text.ToString();
                if (c == '\n')
                    _line++;
                if (c == '\\')
                    text.Append(GuardTokens.ReadEscape(_text, ref _at, ref _line));
                else
                    text.Append(c);
            }
        }

        private List<GuardValue> Values(char end, int depth)
        {
            var items = new List<GuardValue>();
            while (true)
            {
                Skip();
                if (Peek() == end)
                {
                    _at++;
                    return items;
                }
                items.Add(Value(depth));
                Skip();
                if (Peek() == ',' || end == '}' && Peek() == ':')
                    _at++;
                else if (Peek() != end)
                    throw Wrong("a list that is not closed");
            }
        }

        private GuardValue Value(int depth)
        {
            const int deepest = 60;
            if (depth > deepest)
                throw Wrong("lists that go too deep");
            Skip();
            char c = Peek();
            if (c == '"')
                return new GuardValue(ValueKind.Text, Quoted());
            if (c is '&' or '^' && Peek(1) == '"')
            {
                _at++;
                return new GuardValue(c == '&' ? ValueKind.Text : ValueKind.NodePath, Quoted());
            }
            if (c is '[' or '{')
            {
                _at++;
                return new GuardValue(c == '[' ? ValueKind.List : ValueKind.Table, "", Values(c == '[' ? ']' : '}', depth + 1));
            }
            if (c == '#' || char.IsAsciiDigit(c) || c is '-' or '+' or '.')
            {
                do _at++;
                while (char.IsAsciiLetterOrDigit(Peek()) || Peek() is '.' or '+' or '-');
                return GuardValue.Other;
            }
            string name = Word();
            if (name is "true" or "false" or "null" or "nil" or "inf" or "nan" or "inf_neg")
                return GuardValue.Other;
            Skip();
            if (name is "Array" or "Dictionary" && Peek() == '[')
            {
                // Types of the content: names, or a script.
                _at++;
                var types = new List<GuardValue>();
                while (true)
                {
                    Skip();
                    types.Add(char.IsAsciiLetter(Peek()) ? TypeName(depth) : throw Wrong("a type is missing"));
                    Skip();
                    if (Peek() == ',')
                        _at++;
                    else if (Peek() == ']')
                        break;
                    else
                        throw Wrong("a type that is not closed");
                }
                _at++;
                Skip();
                Expect('(');
                return new GuardValue(ValueKind.List, "", types.Concat(Values(')', depth + 1)).ToList());
            }
            if (Peek() != '(')
                throw Wrong($"'{name}' is not a value");
            _at++;
            if (name == "Object")
                throw Wrong("an object that is written out in the file");
            var items = Values(')', depth + 1);
            string Only() => items.Count == 1 && items[0].Kind is ValueKind.Text or ValueKind.Other ? items[0].Text : throw Wrong($"{name}() needs one text");
            return name switch
            {
                "ExtResource" => new GuardValue(ValueKind.External, Only()),
                "SubResource" => new GuardValue(ValueKind.Internal, Only()),
                "Resource" => new GuardValue(ValueKind.Path, Only()),
                "NodePath" => new GuardValue(ValueKind.NodePath, Only()),
                "StringName" => new GuardValue(ValueKind.Text, Only()),
                _ => new GuardValue(ValueKind.Call, name, items),
            };
        }

        private GuardValue TypeName(int depth)
        {
            int start = _at;
            string name = Word();
            Skip();
            if (Peek() != '(')
                return GuardValue.Other;
            _at = start;
            return name is "ExtResource" or "SubResource" or "Resource" ? Value(depth + 1) : throw Wrong($"'{name}' is not a type");
        }
    }
}
