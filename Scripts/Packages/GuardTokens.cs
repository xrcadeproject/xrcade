using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Xrcade.Packages;

/// <summary>Something the guard cannot read. What it cannot read is refused.</summary>
internal sealed class GuardException : Exception
{
    public readonly int Line;
    public GuardException(string message, int line = 0) : base(message) => Line = line;
}

internal enum TokenKind { Name, Keyword, Number, Text, StringName, NodePath, Annotation, Sign, NewLine, End }

/// <param name="Text">Texts are decoded: a name cannot hide behind an escape.</param>
/// <param name="Indent">Of the line it stands in.</param>
internal readonly record struct Token(TokenKind Kind, string Text, int Line, int Indent)
{
    public bool Is(string sign) => Kind is TokenKind.Sign or TokenKind.Keyword && Text == sign;
    public bool IsText => Kind is TokenKind.Text or TokenKind.StringName or TokenKind.NodePath;
}

/// <summary>Splits GDScript into tokens, the way Godot does. Whatever Godot might read differently is an error here.</summary>
internal static partial class GuardTokens
{
    [GeneratedRegex(@"\A(0[xX][0-9a-fA-F_]+|0[bB][01_]+|(?=\.?[0-9])[0-9_]*\.?[0-9_]*([eE][+-]?[0-9_]+)?)\z")]
    private static partial Regex Number();

    private static readonly HashSet<string> Keywords = new(StringComparer.Ordinal)
    {
        "if", "elif", "else", "for", "while", "match", "when", "break", "continue", "pass", "return", "class", "class_name", "extends", "is", "in", "as",
        "self", "super", "signal", "func", "static", "const", "enum", "var", "breakpoint", "await", "yield", "void", "and", "or", "not", "true", "false",
        "null", "namespace", "trait",
    };

    private static readonly string[] Signs =
    {
        "**=", "<<=", ">>=", "...", "->", ":=", "==", "!=", "<=", ">=", "&&", "||", "<<", ">>", "**", "+=", "-=", "*=", "/=", "%=", "&=", "|=", "^=", "..",
    };

    public static List<Token> Read(string code)
    {
        var tokens = new List<Token>();
        int at = 0, line = 1, indent = 0;
        bool lineStart = true;
        if (code.StartsWith('\uFEFF'))
            at = 1;
        char Peek(int offset = 0) => at + offset < code.Length ? code[at + offset] : '\0';
        void Add(TokenKind kind, string text, int from) => tokens.Add(new Token(kind, text, from, indent));

        while (at < code.Length)
        {
            char c = code[at];
            if (lineStart)
            {
                indent = 0;
                while (Peek() is ' ' or '\t')
                {
                    indent++;
                    at++;
                }
                lineStart = false;
                continue;
            }
            if (c == '\r' && Peek(1) == '\n')
            {
                at++;
                continue;
            }
            if (c == '\n')
            {
                Add(TokenKind.NewLine, "\n", line);
                at++;
                line++;
                lineStart = true;
                continue;
            }
            if (c is ' ' or '\t')
            {
                at++;
                continue;
            }
            if (c == '#')
            {
                while (at < code.Length && code[at] != '\n')
                {
                    if (code[at] == '\r' && Peek(1) != '\n' || code[at] == '\0')
                        throw new GuardException("a character in a comment that editors do not show", line);
                    at++;
                }
                continue;
            }
            if (c == '\\')
            {
                at++;
                if (Peek() == '\r')
                    at++;
                if (Peek() != '\n')
                    throw new GuardException("a \\ that does not end the line", line);
                at++;
                line++;
                while (Peek() is ' ' or '\t')
                    at++;
                continue;
            }
            if (c < ' ' || c == '\u007f')
                throw new GuardException("a character that editors do not show", line);
            int from = line;
            if (c is '"' or '\'')
            {
                Add(TokenKind.Text, ReadText(code, ref at, ref line, false), from);
                continue;
            }
            if (c is '&' or '^' && Peek(1) is '"' or '\'')
            {
                at++;
                Add(c == '&' ? TokenKind.StringName : TokenKind.NodePath, ReadText(code, ref at, ref line, false), from);
                continue;
            }
            if (c == 'r' && Peek(1) is '"' or '\'')
            {
                at++;
                Add(TokenKind.Text, ReadText(code, ref at, ref line, true), from);
                continue;
            }
            if (char.IsAsciiDigit(c) || c == '.' && char.IsAsciiDigit(Peek(1)))
            {
                int start = at;
                bool plain = !(c == '0' && Peek(1) is 'x' or 'X' or 'b' or 'B');
                while (char.IsAsciiLetterOrDigit(Peek()) || Peek() == '_' || Peek() == '.' && Peek(1) != '.' && plain
                    || Peek() is '+' or '-' && plain && code[at - 1] is 'e' or 'E')
                    at++;
                if (!Number().IsMatch(code[start..at]))
                    throw new GuardException($"'{code[start..at]}' is not a number", line);
                Add(TokenKind.Number, code[start..at], from);
                continue;
            }
            if (char.IsAsciiLetter(c) || c == '_')
            {
                int start = at;
                while (char.IsAsciiLetterOrDigit(Peek()) || Peek() == '_')
                    at++;
                string name = code[start..at];
                Add(Keywords.Contains(name) ? TokenKind.Keyword : TokenKind.Name, name, from);
                continue;
            }
            if (c == '@')
            {
                int start = ++at;
                while (char.IsAsciiLetterOrDigit(Peek()) || Peek() == '_')
                    at++;
                Add(TokenKind.Annotation, code[start..at], from);
                continue;
            }
            if (c > '~')
                throw new GuardException("a name with letters other than a-z", line);
            string sign = Array.Find(Signs, s => string.CompareOrdinal(code, at, s, 0, s.Length) == 0) ?? c.ToString();
            if (sign.Length == 1 && !"()[]{}.,:;=<>+-*/%&|^~!$?`".Contains(c))
                throw new GuardException($"'{c}' is not part of GDScript", line);
            at += sign.Length;
            Add(TokenKind.Sign, sign, from);
        }
        indent = 0;
        Add(TokenKind.NewLine, "\n", line);
        Add(TokenKind.End, "", line);
        return tokens;
    }

    private static string ReadText(string code, ref int at, ref int line, bool raw)
    {
        char quote = code[at];
        int first = line;
        bool triple = at + 2 < code.Length && code[at + 1] == quote && code[at + 2] == quote;
        at += triple ? 3 : 1;
        var text = new StringBuilder();
        while (true)
        {
            if (at >= code.Length)
                throw new GuardException("a text without an end", first);
            char c = code[at];
            if (c == quote && (!triple || at + 2 < code.Length && code[at + 1] == quote && code[at + 2] == quote))
            {
                at += triple ? 3 : 1;
                return text.ToString();
            }
            if (c == '\n')
            {
                if (!triple)
                    throw new GuardException("a text that goes over the end of the line", first);
                line++;
            }
            else if (c < ' ' && c is not ('\t' or '\r') || c is >= '\u202a' and <= '\u202e' or >= '\u2066' and <= '\u2069')
            {
                throw new GuardException("a text with characters that editors do not show", line);
            }
            if (c != '\\')
            {
                text.Append(c);
                at++;
                continue;
            }
            if (raw)
            {
                // The \ stays, and a quote behind it does not end the text.
                text.Append(c);
                at++;
                if (at < code.Length && (code[at] == quote || code[at] == '\\'))
                    text.Append(code[at++]);
                continue;
            }
            at++;
            text.Append(ReadEscape(code, ref at, ref line));
        }
    }

    /// <param name="at">Behind the \.</param>
    internal static string ReadEscape(string code, ref int at, ref int line)
    {
        char kind = at < code.Length ? code[at++] : '\0';
        switch (kind)
        {
            case 'a': return "\a";
            case 'b': return "\b";
            case 'f': return "\f";
            case 'n': return "\n";
            case 'r': return "\r";
            case 't': return "\t";
            case 'v': return "\v";
            case '"' or '\'' or '\\': return kind.ToString();
            case '\r' when at < code.Length && code[at] == '\n':
                at++;
                line++;
                return "";
            case '\n':
                line++;
                return "";
            case 'u' or 'U':
                int length = kind == 'u' ? 4 : 6;
                if (at + length > code.Length || !int.TryParse(code.AsSpan(at, length), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out int letter))
                    break;
                at += length;
                // Half a pair: Godot joins it with the next one.
                return letter > 0x10ffff ? "\ufffd" : letter is >= 0xd800 and <= 0xdfff ? ((char)letter).ToString() : char.ConvertFromUtf32(letter);
        }
        throw new GuardException("an unknown escape in a text", line);
    }
}
