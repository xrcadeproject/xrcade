using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace Xrcade.Cabinets;

/// <summary>Plain-text saved places for settings.json. No Godot types, see tests/Anchors.Tests.</summary>
public static class AnchorText
{
    private const int LongestText = 64;
    private static readonly CultureInfo Culture = CultureInfo.InvariantCulture;

    public static string Write(IEnumerable<Anchor> anchors)
    {
        if (anchors == null)
            throw new ArgumentNullException(nameof(anchors));
        var parts = new List<string>();
        foreach (Anchor anchor in anchors)
        {
            if (anchor == null)
                throw new ArgumentException("A place is missing", nameof(anchors));
            if (string.IsNullOrEmpty(anchor.Id) || anchor.Id.Length > LongestText
                || anchor.Id.Any(char.IsWhiteSpace) || anchor.Id.Any(char.IsControl))
                throw new ArgumentException("A place id is wrong", nameof(anchors));
            if (anchor.Label == null || anchor.Label.Length > LongestText)
                throw new ArgumentException("A place label is wrong", nameof(anchors));
            if (!float.IsFinite(anchor.Pose.X) || !float.IsFinite(anchor.Pose.Z) || !float.IsFinite(anchor.Pose.Yaw))
                throw new ArgumentException("A place pose is wrong", nameof(anchors));
            string value = $"{Format(anchor.Pose.X)},{Format(anchor.Pose.Z)},{Format(anchor.Pose.Yaw * 180f / MathF.PI)}";
            if (anchor.Added)
                value += "," + EscapeLabel(anchor.Label);
            parts.Add(anchor.Id + "=" + value);
        }
        return string.Join(";", parts);
    }

    public static List<Anchor> Read(string text, IEnumerable<string> ownIds = null)
    {
        var own = ownIds == null ? null : new HashSet<string>(ownIds, StringComparer.OrdinalIgnoreCase);
        var anchors = new List<Anchor>();
        if (string.IsNullOrWhiteSpace(text))
            return anchors;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string part in SplitEntries(text))
        {
            string entry = part.Trim();
            if (entry.Length == 0)
                continue;
            int equals = entry.IndexOf('=');
            if (equals <= 0)
                throw new IOException("A place needs an id and a pose");
            string id = entry[..equals].Trim();
            if (id.Length == 0 || id.Length > LongestText || id.Any(char.IsWhiteSpace) || id.Any(char.IsControl))
                throw new IOException("A place id is wrong");
            if (!seen.Add(id))
                throw new IOException("A place id is repeated");

            string value = entry[(equals + 1)..];
            int position = 0;
            string xText = ReadField(value, ref position, out bool afterX);
            if (!afterX)
                throw new IOException("A place needs three numbers");
            string zText = ReadField(value, ref position, out bool afterZ);
            if (!afterZ)
                throw new IOException("A place needs three numbers");
            string yawText = ReadField(value, ref position, out bool hasLabel);
            if (position > value.Length || (!hasLabel && position != value.Length))
                throw new IOException("A place pose is wrong");

            float x = ParseNumber(xText);
            float z = ParseNumber(zText);
            float degrees = ParseNumber(yawText);
            float yaw = Wrap(degrees * MathF.PI / 180f);
            if (!float.IsFinite(yaw))
                throw new IOException("A place pose is wrong");

            string label = "";
            if (hasLabel)
            {
                string rest = value[position..].Trim();
                if (rest.Length == 0)
                    throw new IOException("An added place needs a label");
                if (rest[0] == '"')
                {
                    label = ParseQuoted(rest, out int end);
                    if (rest[end..].Trim().Length > 0)
                        throw new IOException("A place label has extra text");
                }
                else
                {
                    label = rest;
                }
                if (label.Length > LongestText)
                    throw new IOException("A place label is too long");
            }

            bool added = hasLabel;
            if (!added && own != null && !own.Contains(id))
                continue;
            if (anchors.Count >= AnchorBoard.MaxRead)
                throw new IOException("Too many places");
            anchors.Add(new Anchor(id, label, new AnchorPose(x, z, yaw), 0f, added, !added));
        }
        return anchors;
    }

    private static string ReadField(string text, ref int position, out bool hasComma)
    {
        int start = position;
        while (position < text.Length && text[position] != ',')
            position++;
        hasComma = position < text.Length;
        string field = text[start..position].Trim();
        if (hasComma)
            position++;
        return field;
    }

    private static float ParseNumber(string text)
    {
        if (text.Length == 0 || !float.TryParse(text, NumberStyles.Float, Culture, out float value) || !float.IsFinite(value))
            throw new IOException("A place has a bad number");
        return value;
    }

    private static string Format(float value)
    {
        string text = value.ToString("0.#####", Culture);
        return text == "-0" ? "0" : text;
    }

    private static string EscapeLabel(string label)
    {
        if (label.Length == 0)
            return "\"\"";
        bool quote = label != label.Trim() || label[0] == '"';
        foreach (char c in label)
        {
            if (c is ';' or '"' or '\\' or '\r' or '\n' or '\t')
            {
                quote = true;
                break;
            }
        }
        if (!quote)
            return label;
        var text = new StringBuilder(label.Length + 2);
        text.Append('"');
        foreach (char c in label)
        {
            text.Append(c switch
            {
                '"' => "\\\"",
                '\\' => "\\\\",
                '\n' => "\\n",
                '\r' => "\\r",
                '\t' => "\\t",
                _ => c.ToString(),
            });
        }
        text.Append('"');
        return text.ToString();
    }

    private static string ParseQuoted(string text, out int end)
    {
        var label = new StringBuilder();
        int position = 1;
        while (position < text.Length)
        {
            char c = text[position++];
            if (c == '"')
            {
                end = position;
                return label.ToString();
            }
            if (c != '\\')
            {
                label.Append(c);
                continue;
            }
            if (position >= text.Length)
                throw new IOException("A place label is not closed");
            char escaped = text[position++];
            label.Append(escaped switch
            {
                '"' => '"',
                '\\' => '\\',
                'n' => '\n',
                'r' => '\r',
                't' => '\t',
                _ => throw new IOException("A place label has an unknown escape"),
            });
        }
        throw new IOException("A place label is not closed");
    }

    private static IEnumerable<string> SplitEntries(string text)
    {
        var entry = new StringBuilder();
        bool quoted = false;
        bool escaped = false;
        foreach (char c in text)
        {
            if (escaped)
            {
                entry.Append(c);
                escaped = false;
                continue;
            }
            if (quoted && c == '\\')
            {
                entry.Append(c);
                escaped = true;
                continue;
            }
            if (c == '"')
            {
                quoted = !quoted;
                entry.Append(c);
                continue;
            }
            if (!quoted && c == ';')
            {
                yield return entry.ToString();
                entry.Clear();
                continue;
            }
            entry.Append(c);
        }
        if (quoted)
            throw new IOException("A place label is not closed");
        yield return entry.ToString();
    }

    private static float Wrap(float yaw)
    {
        yaw %= MathF.Tau;
        if (yaw > MathF.PI)
            yaw -= MathF.Tau;
        else if (yaw <= -MathF.PI)
            yaw += MathF.Tau;
        return yaw;
    }
}
