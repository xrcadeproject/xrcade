using System;
using System.Collections.Generic;
using System.Linq;

namespace Xrcade.Packages;

/// <summary>One GDScript file: its tokens, what it declares, and the rough type of an expression.</summary>
internal sealed class GuardScript
{
    public enum Scope { Member, Local, Lambda }

    /// <param name="Type">Name of a built-in type, "" when it is not known or an object.</param>
    /// <param name="Element">Type of what is inside an array or dictionary.</param>
    /// <param name="Data">Only numbers, texts and lists of them, at any depth.</param>
    public readonly record struct Kind(string Type, string Element = "", bool Data = false)
    {
        public static readonly Kind Unknown = new("");
        /// <summary>Not an object, so [] and get() cannot reach a method.</summary>
        public bool IsValue => Type.Length > 0 || Data;
        /// <summary>Cannot be a text either, so it cannot name anything.</summary>
        public bool IsPlain => Type is "int" or "float" or "bool" || Type.StartsWith("Vector", StringComparison.Ordinal) || Type is "Color" or "Rect2" or "Basis" or "Transform3D";
    }

    /// <param name="From">First token where the name is valid.</param>
    public sealed record Declaration(string Name, string What, Scope Scope, int At, int From, int End, int TypeAt, int ValueAt, bool Constant, bool LoopValue)
    {
        /// <summary>For functions: what they return.</summary>
        public bool Function => What == "func";
    }

    private readonly record struct Range(int From, int End, bool Lambda, int Indent);

    private static readonly HashSet<string> NumberFunctions = new(("abs absi absf ceil ceili ceilf floor floori floorf round roundi roundf clamp clampi clampf min mini minf "
        + "max maxi maxf posmod fposmod fmod wrap wrapi wrapf sign signi signf snapped snappedi snappedf lerp lerpf lerp_angle inverse_lerp remap smoothstep move_toward "
        + "randi randf randi_range randf_range sin cos tan asin acos atan atan2 sqrt pow exp log hash len ord deg_to_rad rad_to_deg nearest_po2 ease pingpong "
        + "linear_to_db db_to_linear is_equal_approx is_zero_approx is_nan is_inf is_finite typeof is_instance_valid is_same is_instance_of").Split(' '), StringComparer.Ordinal);
    /// <summary>These give back what they get, which could be a text.</summary>
    private static readonly HashSet<string> SameFunctions = new("abs ceil clamp floor lerp max min round sign snapped wrap".Split(' '), StringComparer.Ordinal);
    private static readonly HashSet<string> NumberMethods = new(("size length length_squared find rfind findn rfindn count to_int to_float hash unicode_at is_empty has has_all begins_with "
        + "ends_with contains is_valid_int is_valid_float decode_u8 decode_s8 decode_u16 decode_s16 decode_u32 decode_s32 decode_u64 decode_s64 decode_float decode_half decode_double "
        + "bsearch distance_to distance_squared_to dot angle hex_to_int bin_to_int get_slice_count").Split(' '), StringComparer.Ordinal);
    private static readonly HashSet<string> SameMethods = new("slice duplicate merged filter normalized abs clamp lerp snapped inverse rotated".Split(' '), StringComparer.Ordinal);
    private static readonly HashSet<string> TextMethods = new(("substr left right to_lower to_upper strip_edges replace format get_slice trim_prefix trim_suffix lpad rpad pad_zeros "
        + "capitalize get_string_from_ascii get_string_from_utf8 hex_encode join get_basename get_extension get_file").Split(' '), StringComparer.Ordinal);

    public readonly string File;
    public readonly IReadOnlyList<Token> Tokens;
    public readonly List<Declaration> Declarations = new();
    /// <summary>Path of the script of this package it extends, "" for none.</summary>
    public string Base = "";
    /// <summary>The scripts it extends, itself first.</summary>
    public IReadOnlyList<GuardScript> Chain = Array.Empty<GuardScript>();
    /// <summary>All scripts of the package.</summary>
    public IReadOnlyList<GuardScript> All = Array.Empty<GuardScript>();

    private readonly List<Range> _functions = new();
    private readonly int[] _pair;
    private readonly HashSet<int> _busy = new();

    public GuardScript(string file, string code)
    {
        File = file;
        Tokens = GuardTokens.Read(code);
        _pair = PairBrackets();
        FindFunctions();
        FindDeclarations();
    }

    // ---- brackets and blocks -------------------------------------------------

    private int[] PairBrackets()
    {
        var pair = new int[Tokens.Count];
        Array.Fill(pair, -1);
        var open = new Stack<int>();
        for (int i = 0; i < Tokens.Count; i++)
        {
            string text = Tokens[i].Kind == TokenKind.Sign ? Tokens[i].Text : "";
            if (text is "(" or "[" or "{")
            {
                open.Push(i);
            }
            else if (text is ")" or "]" or "}")
            {
                if (!open.TryPop(out int from) || (Tokens[from].Text, text) is not (("(", ")") or ("[", "]") or ("{", "}")))
                    throw new GuardException("brackets that do not fit together", Tokens[i].Line);
                pair[i] = from;
                pair[from] = i;
            }
        }
        if (open.Count > 0)
            throw new GuardException("a bracket that is not closed", Tokens[open.Peek()].Line);
        return pair;
    }

    public int PairOf(int at) => _pair[at];

    /// <summary>The token before, over line ends.</summary>
    public int Before(int at)
    {
        do at--;
        while (at >= 0 && Tokens[at].Kind == TokenKind.NewLine);
        return at;
    }

    public int After(int at)
    {
        do at++;
        while (at < Tokens.Count - 1 && Tokens[at].Kind == TokenKind.NewLine);
        return Math.Min(at, Tokens.Count - 1);
    }

    private Token Next(int at) => Tokens[After(at)];

    /// <summary>First token of the first line behind this one that is indented at most that much. Lines inside of brackets do not count.</summary>
    private int BlockEnd(int at, int indent)
    {
        bool lineStart = false;
        for (int i = at; i < Tokens.Count; i++)
        {
            if (Tokens[i].Kind == TokenKind.NewLine)
            {
                lineStart = true;
                continue;
            }
            if (lineStart && Tokens[i].Indent <= indent)
                return i;
            lineStart = false;
            if (_pair[i] < i && _pair[i] >= 0 && Tokens[i].Text is ")" or "]" or "}" && _pair[i] < at)
                return i;
            if (_pair[i] > i)
                i = _pair[i];
        }
        return Tokens.Count;
    }

    private bool StartsLine(int at)
    {
        for (int i = at - 1; i >= 0 && Tokens[i].Kind != TokenKind.NewLine; i--)
        {
            if (!Tokens[i].Is("static") && Tokens[i].Kind != TokenKind.Annotation && !(Tokens[i].Is(")") && _pair[i] > 1 && Tokens[_pair[i] - 1].Kind == TokenKind.Annotation && (i = _pair[i]) >= 0))
                return false;
        }
        return true;
    }

    private void FindFunctions()
    {
        for (int i = 0; i < Tokens.Count; i++)
        {
            if (!Tokens[i].Is("func"))
                continue;
            bool lambda = !StartsLine(i) || Tokens[i + 1].Kind != TokenKind.Name;
            _functions.Add(new Range(i, BlockEnd(i, Tokens[i].Indent), lambda, Tokens[i].Indent));
        }
    }

    // ---- declarations --------------------------------------------------------

    private void Declare(string what, int at, Scope scope, int from, int end, bool constant = false, bool loop = false)
    {
        if (Tokens[at].Kind != TokenKind.Name)
            throw new GuardException($"a name is missing behind '{what}'", Tokens[at].Line);
        int type = -1, value = -1, next = After(at);
        if (Tokens[next].Is(":"))
            type = next + 1; // a line end is no type: the pattern of a match
        else if (Tokens[next].Is(":=") || Tokens[next].Is("="))
            value = After(next);
        if (type >= 0 && Tokens[type].Kind == TokenKind.NewLine)
            type = -1;
        if (type >= 0)
        {
            int i = type;
            while (Tokens[i].Kind == TokenKind.Name || Tokens[i].Is("."))
                i = After(i);
            if (Tokens[i].Is("["))
                i = After(_pair[i]);
            if (Tokens[i].Is("="))
                value = After(i);
            // "var x: get = ..." has no type.
            if (Tokens[type].Text is "get" or "set")
                type = -1;
        }
        if (loop && Tokens[next].Is("in"))
            value = After(next);
        else if (loop && type >= 0)
            value = -1;
        Declarations.Add(new Declaration(Tokens[at].Text, what, scope, at, from, end, type, value, constant, loop));
    }

    private void DeclareParameters(int open, Scope scope, int from, int end)
    {
        for (int i = After(open); i < _pair[open]; i = After(i))
        {
            if (Tokens[i].Is("..."))
                i = After(i);
            Declare("parameter", i, scope, from, end);
            while (!Tokens[i].Is(",") && i < _pair[open])
                i = _pair[i] > i ? After(_pair[i]) : After(i);
            if (i >= _pair[open])
                break;
        }
    }

    private void FindDeclarations()
    {
        for (int i = 0; i < Tokens.Count; i++)
        {
            var token = Tokens[i];
            if (token.Kind == TokenKind.Name && token.Text == "set" && Tokens[i + 1].Is("(") && Next(_pair[i + 1]).Is(":") && StartsLine(i))
            {
                DeclareParameters(i + 1, Scope.Local, i, BlockEnd(i, token.Indent));
                continue;
            }
            if (token.Kind != TokenKind.Keyword)
                continue;
            int name = After(i);
            var function = FunctionAt(i);
            bool inside = function is { } f && f.From != i;
            switch (token.Text)
            {
                case "var" or "const":
                    int end = !inside ? Tokens.Count : BlockEnd(i, token.Indent - 1);
                    Declare(token.Text, name, inside ? Scope.Local : Scope.Member, inside ? i : 0, end, token.Text == "const");
                    break;
                case "for":
                    Declare("for", name, Scope.Local, i, BlockEnd(i, token.Indent), loop: true);
                    break;
                case "signal":
                    Declare("signal", name, Scope.Member, 0, Tokens.Count);
                    if (Next(name).Is("("))
                        DeclareParameters(After(name), Scope.Lambda, 0, 0);
                    break;
                case "class":
                    Declare("class", name, Scope.Member, 0, Tokens.Count);
                    break;
                case "enum":
                    if (Tokens[name].Kind == TokenKind.Name)
                    {
                        Declare("enum", name, Scope.Member, 0, Tokens.Count);
                        name = After(name);
                    }
                    if (!Tokens[name].Is("{"))
                        throw new GuardException("an enum without values", token.Line);
                    for (int v = After(name); v < _pair[name]; v = After(v))
                    {
                        Declarations.Add(new Declaration(Tokens[v].Text, "value", Scope.Member, v, 0, Tokens.Count, -1, -1, true, false));
                        while (!Tokens[v].Is(",") && v < _pair[name])
                            v = _pair[v] > v ? After(_pair[v]) : After(v);
                        if (v >= _pair[name])
                            break;
                    }
                    break;
                case "func":
                    var range = _functions.Find(r => r.From == i);
                    int open = name;
                    if (Tokens[name].Kind == TokenKind.Name)
                    {
                        open = After(name);
                        int returns = Tokens[open].Is("(") && Next(_pair[open]).Is("->") ? After(After(_pair[open])) : -1;
                        if (!range.Lambda)
                            Declarations.Add(new Declaration(Tokens[name].Text, "func", Scope.Member, name, 0, Tokens.Count, returns, -1, false, false));
                    }
                    if (!Tokens[open].Is("("))
                        throw new GuardException("a function without ()", token.Line);
                    DeclareParameters(open, range.Lambda ? Scope.Lambda : Scope.Local, i, range.End);
                    break;
            }
        }
    }

    private Range? FunctionAt(int at)
    {
        Range? found = null;
        foreach (var range in _functions)
        {
            if (range.From <= at && at < range.End && !range.Lambda)
                found = range;
        }
        return found;
    }

    /// <summary>Whether it is the name of something that is declared there, or a type behind it.</summary>
    public bool IsDeclaredAt(int at) => Declarations.Exists(d => d.At == at);

    public bool IsAccessor(int at)
    {
        if (Tokens[at].Text is not ("get" or "set"))
            return false;
        int next = After(at);
        return Tokens[next].Is(":") || Tokens[next].Is("=") && Tokens[After(next)].Kind == TokenKind.Name
            || Tokens[next].Is("(") && Next(_pair[next]).Is(":") && StartsLine(at);
    }

    // ---- types ---------------------------------------------------------------

    private Kind TypeAt(int at)
    {
        string name = Tokens[at].Text;
        if (Tokens[at].Is("void"))
            return Kind.Unknown;
        if (Next(at).Is("."))
            return IsOwnEnum(name, After(After(at))) ? new Kind("int") : Kind.Unknown;
        if (GuardPolicy.Types.Contains(name) && name is not ("Variant" or "Object" or "Nil"))
        {
            string element = "";
            if (Next(at).Is("["))
            {
                int open = After(at), last = After(open);
                if (name == "Dictionary")
                {
                    while (last < _pair[open] && !Tokens[last].Is(","))
                        last = After(last);
                    last = After(last);
                }
                element = TypeAt(last).Type;
            }
            return new Kind(name, element.Length > 0 ? element : ElementOf(name));
        }
        return Chain.Any(s => s.Declarations.Exists(d => d.What == "enum" && d.Name == name)) ? new Kind("int") : Kind.Unknown;
    }

    private bool IsOwnEnum(string owner, int at) => All.Any(s => s.Declarations.Exists(d => d.What == "enum" && d.Name == Tokens[at].Text)) && GuardPolicy.IsPascal(owner);

    private static string ElementOf(string type) => type switch
    {
        "PackedByteArray" or "PackedInt32Array" or "PackedInt64Array" => "int", "PackedFloat32Array" or "PackedFloat64Array" => "float",
        "PackedStringArray" or "String" or "StringName" => "String", "PackedVector2Array" => "Vector2", "PackedVector3Array" => "Vector3", "PackedColorArray" => "Color",
        _ when type.StartsWith("Vector", StringComparison.Ordinal) || type is "Color" => "float", "Basis" => "Vector3", _ => "",
    };

    private Kind KindOf(Declaration declared)
    {
        if (declared.What is "value")
            return new Kind("int");
        if (declared.What is "signal" or "class" or "enum")
            return Kind.Unknown;
        if (declared.TypeAt >= 0)
            return TypeAt(declared.TypeAt);
        if (declared.Function || declared.ValueAt < 0 || !_busy.Add(declared.At))
            return Kind.Unknown;
        try
        {
            int end = ExpressionEnd(declared.ValueAt);
            if (declared.LoopValue)
            {
                var list = KindOf(declared.ValueAt, end);
                return list.Type is "int" or "float" ? new Kind("int") : list.Data ? new Kind("", "", true) : list.Element.Length > 0 && list.Type != "Dictionary" ? new Kind(list.Element, ElementOf(list.Element)) : Kind.Unknown;
            }
            // Without := the type can change later.
            bool settled = declared.Constant || Tokens[Before(declared.ValueAt)].Is(":=");
            return settled ? KindOf(declared.ValueAt, end) : Kind.Unknown;
        }
        finally
        {
            _busy.Remove(declared.At);
        }
    }

    private int ExpressionEnd(int from)
    {
        int i = from;
        while (i < Tokens.Count && Tokens[i].Kind is not (TokenKind.NewLine or TokenKind.End) && !Tokens[i].Is(",") && !Tokens[i].Is(";") && !Tokens[i].Is(":") && !(_pair[i] >= 0 && _pair[i] < i))
            i = _pair[i] > i ? _pair[i] + 1 : i + 1;
        return i;
    }

    /// <summary>Type of a variable at this place, unknown when there is any doubt which one is meant.</summary>
    private Kind KindOfName(int at)
    {
        string name = Tokens[at].Text;
        var function = FunctionAt(at);
        var local = Declarations.Where(d => d.Name == name && d.Scope == Scope.Local && d.From <= at && at < d.End).ToList();
        var candidates = Declarations.Where(d => d.Name == name && d.Scope == Scope.Lambda && function is { } f && d.At >= f.From && d.At < f.End).Select(d => (this, d)).ToList();
        if (local.Count > 0)
        {
            candidates.Add((this, local.MaxBy(d => d.From)));
        }
        else
        {
            var members = Chain.SelectMany(s => s.Declarations.Where(d => d.Name == name && d.Scope == Scope.Member).Select(d => (s, d))).ToList();
            if (members.Count == 0 && (candidates.Count == 0 || GuardPolicy.Members.Contains(name)))
                return GuardPolicy.Constants.Contains(name) ? new Kind("int") : Kind.Unknown;
            candidates.AddRange(members);
        }
        return Agree(candidates.Select(c => c.Item2.Function ? Kind.Unknown : c.Item1.KindOf(c.Item2)));
    }

    private static Kind Agree(IEnumerable<Kind> kinds)
    {
        var all = kinds.Distinct().ToList();
        return all.Count == 1 ? all[0] : all.Count > 1 && all.All(k => k.IsPlain) ? new Kind("float") : Kind.Unknown;
    }

    /// <summary>Type of a property or the result of a function of this name on any object of the package.</summary>
    private Kind KindOfMember(string name, bool function, IEnumerable<GuardScript> scripts, bool anyObject)
    {
        if (anyObject && GuardPolicy.Members.Contains(name))
            return Kind.Unknown;
        return Agree(scripts.SelectMany(s => s.Declarations.Where(d => d.Name == name && d.Scope == Scope.Member)
            .Select(d => d.Function != function ? Kind.Unknown : function ? d.TypeAt < 0 ? Kind.Unknown : s.TypeAt(d.TypeAt) : s.KindOf(d))));
    }

    /// <summary>Type of the expression in [from, end). Unknown whenever it is not certain.</summary>
    public Kind KindOf(int from, int end)
    {
        while (from < end && Tokens[from].Kind == TokenKind.NewLine)
            from++;
        while (end > from && Tokens[end - 1].Kind == TokenKind.NewLine)
            end--;
        if (from >= end)
            return Kind.Unknown;
        if (Tokens[from].Is("(") && _pair[from] == end - 1)
            return KindOf(from + 1, end - 1);
        if (Tokens[from].Is("func"))
            return new Kind("Callable");
        if (Tokens[from].Is("await"))
            return Kind.Unknown;

        // Lowest first: a if b else c, comparison, then the rest.
        var parts = new List<int>();
        bool compares = false, choice = false;
        string cast = "";
        for (int i = from; i < end; i++)
        {
            var token = Tokens[i];
            if (_pair[i] > i)
            {
                i = _pair[i];
                continue;
            }
            if (token.Is("if") || token.Is("else"))
                choice = true;
            else if (token.Is("as"))
                cast = i + 2 == end ? Tokens[i + 1].Text : "?";
            else if (token.Kind == TokenKind.Keyword && token.Text is "and" or "or" or "in" or "is" or "not" || token.Kind == TokenKind.Sign && token.Text is "==" or "!=" or "<" or ">" or "<=" or ">=" or "&&" or "||" or "!")
                compares = true;
            else if (token.Kind == TokenKind.Sign && token.Text is "+" or "-" or "*" or "/" or "%" or "&" or "|" or "^" or "<<" or ">>" or "**" or "~" && !(token.Text == "%" && IsUniqueNode(i)))
                parts.Add(i);
        }
        if (choice)
        {
            int condition = FindTop(from, end, "if"), other = FindTop(from, end, "else");
            return condition < 0 || other < condition ? Kind.Unknown : Agree(new[] { KindOf(from, condition), KindOf(other + 1, end) });
        }
        if (compares)
            return new Kind("bool");
        if (cast.Length > 0)
            return GuardPolicy.Types.Contains(cast) && cast is not ("Variant" or "Object") ? new Kind(cast, ElementOf(cast)) : Kind.Unknown;
        if (parts.Count > 0)
        {
            var kinds = new List<Kind>();
            int start = from;
            foreach (int part in parts.Append(end))
            {
                if (part > start)
                    kinds.Add(KindOf(start, part));
                start = part + 1;
            }
            if (kinds.Count > 0 && kinds.All(k => k.IsPlain))
                return kinds.All(k => k.Type is "int" or "bool") ? new Kind("int") : Agree(kinds.Where(k => k.Type is not ("int" or "float")).DefaultIfEmpty(new Kind("float")));
            return kinds.Count > 0 && kinds[0].Type is "String" or "Array" ? kinds[0] with { Element = "", Data = false } : kinds.Exists(k => k.Type == "String") && kinds.All(k => k.IsValue) ? new Kind("String", "String") : Kind.Unknown;
        }
        return KindOfChain(from, end);
    }

    private int FindTop(int from, int end, string word)
    {
        for (int i = from; i < end; i++)
        {
            if (Tokens[i].Is(word))
                return i;
            if (_pair[i] > i)
                i = _pair[i];
        }
        return -1;
    }

    /// <summary>A name or literal with what follows it: .x, (...), [...].</summary>
    private Kind KindOfChain(int from, int end)
    {
        var token = Tokens[from];
        int i = from + 1;
        Kind kind;
        string lastName = "";
        bool self = token.Is("self");
        if (token.Kind == TokenKind.Number)
        {
            kind = new Kind(token.Text.Contains('.') ? "float" : "int");
        }
        else if (token.IsText)
        {
            kind = new Kind(token.Kind == TokenKind.Text ? "String" : token.Kind.ToString(), "String", true);
        }
        else if (token.Is("true") || token.Is("false"))
        {
            kind = new Kind("bool");
        }
        else if (token.Is("[") || token.Is("{"))
        {
            i = _pair[from] + 1;
            kind = new Kind(token.Is("[") ? "Array" : "Dictionary", "", IsData(from, i));
        }
        else if (token.Is("("))
        {
            i = _pair[from] + 1;
            kind = KindOf(from + 1, i - 1);
        }
        else if (token.Kind == TokenKind.Name)
        {
            lastName = token.Text;
            if (i < end && Tokens[i].Is("("))
            {
                int open = i;
                i = _pair[i] + 1;
                kind = Chain.Any(s => s.Declarations.Exists(d => d.Name == lastName && d.Scope == Scope.Member)) ? KindOfMember(lastName, true, Chain, false)
                    : Declarations.Exists(d => d.Name == lastName) ? Kind.Unknown
                    : lastName is "Callable" or "Signal" ? new Kind(lastName)
                    : GuardPolicy.Types.Contains(lastName) && lastName is not ("Object" or "Variant") ? new Kind(lastName, ElementOf(lastName))
                    : NumberFunctions.Contains(lastName) ? !SameFunctions.Contains(lastName) || Arguments(open).All(a => KindOf(a.From, a.End).IsPlain) ? new Kind("float") : Kind.Unknown : lastName == "range" ? new Kind("Array", "int")
                    : lastName is "str" or "char" or "var_to_str" or "type_string" or "error_string" ? new Kind("String", "String") : lastName == "Color8" ? new Kind("Color", "float") : Kind.Unknown;
                lastName = "";
            }
            else
            {
                kind = KindOfName(from);
            }
        }
        else
        {
            kind = Kind.Unknown;
        }
        while (i < end)
        {
            if (Tokens[i].Kind == TokenKind.NewLine)
            {
                i++;
            }
            else if (Tokens[i].Is("["))
            {
                kind = kind.Data ? new Kind("", "", true) : kind.Element.Length > 0 ? new Kind(kind.Element, ElementOf(kind.Element)) : Kind.Unknown;
                i = _pair[i] + 1;
                self = false;
                lastName = "";
            }
            else if (Tokens[i].Is("("))
            {
                kind = Kind.Unknown;
                i = _pair[i] + 1;
                self = false;
                lastName = "";
            }
            else if (Tokens[i].Is("."))
            {
                int at = After(i);
                if (at >= end)
                    return Kind.Unknown;
                string name = Tokens[at].Text;
                i = at + 1;
                var owners = self ? Chain : All;
                if (i < end && Tokens[i].Is("("))
                {
                    bool own = All.Any(s => s.Declarations.Exists(d => d.Name == name && d.Function));
                    kind = NumberMethods.Contains(name) && !own ? new Kind("int")
                        : kind.IsValue && SameMethods.Contains(name) ? kind with { Data = false }
                        : kind.IsValue && TextMethods.Contains(name) ? new Kind("String", "String")
                        : kind.IsValue && name is "keys" or "values" ? new Kind("Array")
                        : kind.IsValue && name == "split" ? new Kind("PackedStringArray", "String")
                        : name == "new" ? Kind.Unknown
                        : own ? KindOfMember(name, true, owners, !self) : Kind.Unknown;
                    i = _pair[i] + 1;
                    lastName = "";
                }
                else
                {
                    kind = kind.Type.Length > 0 && ElementOf(kind.Type) == "float" ? new Kind("float")
                        : kind.IsValue ? Kind.Unknown
                        : GuardPolicy.IsConstant(name) && GuardPolicy.IsPascal(lastName) && (GuardPolicy.Constants.Contains(name) || All.Any(s => s.Declarations.Exists(d => d.What == "value" && d.Name == name)))
                            && !All.Any(s => s.Declarations.Exists(d => d.What != "value" && d.Name == name)) ? new Kind("int")
                        : KindOfMember(name, false, owners, !self);
                    lastName = name;
                }
                self = false;
            }
            else
            {
                return Kind.Unknown;
            }
        }
        return kind;
    }

    /// <summary>Only values are inside, nothing that is worked out or could be an object.</summary>
    private bool IsData(int from, int end)
    {
        for (int i = from; i < end; i++)
        {
            var token = Tokens[i];
            if (token.Kind == TokenKind.Name && !GuardPolicy.Types.Contains(token.Text) && !GuardPolicy.Constants.Contains(token.Text)
                && !Chain.Any(s => s.Declarations.Exists(d => d.What == "value" && d.Name == token.Text)) || token.Text is "self" or "func" or "await" or "$" && !token.IsText)
                return false;
        }
        return true;
    }

    /// <summary>What fills the %d of a text: a number, or a list of numbers.</summary>
    public bool KindOfFormat(int from, int end) => KindOf(from, end).IsPlain
        || Tokens[from].Is("[") && _pair[from] == end - 1 && Arguments(from).All(a => KindOf(a.From, a.End).IsPlain);

    // ---- places in an expression ---------------------------------------------

    /// <summary>Whether the token can be the last one of a value, so that [ behind it reads from it.</summary>
    public bool EndsValue(int at) => at >= 0 && (Tokens[at].Kind is TokenKind.Name or TokenKind.Number || Tokens[at].IsText
        || Tokens[at].Kind == TokenKind.Keyword && Tokens[at].Text is "self" or "super" or "true" or "false" or "null" || Tokens[at].Is(")") || Tokens[at].Is("]") || Tokens[at].Is("}"));

    /// <summary>%Name, not a remainder.</summary>
    public bool IsUniqueNode(int at) => Tokens[at].Is("%") && !EndsValue(at - 1);

    /// <summary>First token of the value that ends before this one: "a.b(c)" in front of "[d]".</summary>
    public int StartOfValue(int before)
    {
        int at = Before(before);
        while (true)
        {
            if (Tokens[at].Is(")") || Tokens[at].Is("]"))
            {
                int open = _pair[at], front = Before(open);
                // f(x) or a[x]; else a bracket or a list of its own.
                if (front < 0 || !EndsValue(front) || Tokens[front].Kind == TokenKind.Keyword && Tokens[front].Text is not ("self" or "super"))
                    return PathStart(open);
                at = front;
                continue;
            }
            if (Tokens[at].Is("}"))
                return _pair[at];
            int dot = Before(at);
            if (dot >= 0 && Tokens[dot].Is("."))
            {
                at = Before(dot);
                continue;
            }
            return PathStart(at);
        }
    }

    // $A/B and %A: from the sign on.
    private int PathStart(int at)
    {
        int i = at;
        while (i > 0 && (Tokens[i - 1].Is("/") || Tokens[i - 1].Is("$") || Tokens[i - 1].Is("%") && IsUniqueNode(i - 1)
            || Tokens[i].Is("/") && Tokens[i - 1].Kind is TokenKind.Name or TokenKind.Keyword))
        {
            i--;
            if (Tokens[i].Is("$"))
                return i;
        }
        return Tokens[Math.Max(0, i)].Is("%") ? i : at;
    }

    /// <summary>The arguments between the bracket and its end, as [from, end).</summary>
    public List<(int From, int End)> Arguments(int open)
    {
        var found = new List<(int, int)>();
        int start = open + 1;
        for (int i = open + 1; i <= _pair[open]; i++)
        {
            if (Tokens[i].Is(",") || i == _pair[open])
            {
                int from = start, end = i;
                while (from < end && Tokens[from].Kind == TokenKind.NewLine)
                    from++;
                while (end > from && Tokens[end - 1].Kind == TokenKind.NewLine)
                    end--;
                if (end > from)
                    found.Add((from, end));
                start = i + 1;
            }
            else if (_pair[i] > i)
            {
                i = _pair[i];
            }
            else if (Tokens[i].Is("func"))
            {
                // A comma inside of the body of a lambda is not one between arguments.
                int end = _functions.Find(f => f.From == i).End;
                i = Math.Max(i, Math.Min(LambdaEnd(i), Math.Min(end, _pair[open])) - 1);
            }
        }
        return found;
    }

    // One line: to the comma at its level. Several lines: to the end of the block.
    private int LambdaEnd(int at)
    {
        int i = at;
        while (!Tokens[i].Is("("))
            i++;
        for (i = _pair[i] + 1; i < Tokens.Count; i++)
        {
            if (Tokens[i].Is(":") && Tokens[i + 1].Kind == TokenKind.NewLine)
                return Tokens.Count;
            if (Tokens[i].Is(",") || _pair[i] >= 0 && _pair[i] < i)
                return i;
            if (_pair[i] > i)
                i = _pair[i];
        }
        return i;
    }
}
