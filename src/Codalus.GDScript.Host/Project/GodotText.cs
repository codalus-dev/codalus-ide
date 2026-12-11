using System.Text;

namespace Codalus.GDScript.Host.Project;

/// <summary>
/// A section of Godot's text formats (<c>project.godot</c>'s ConfigFile, and <c>.tscn</c>/<c>.tres</c>): its heading's tag
/// and attributes (<c>[node name="Player" type="Node2D" parent="."]</c>), and its <c>key = value</c> properties, each value
/// as written (a value may span lines: dictionaries, arrays, multi-line strings).
/// </summary>
/// <remarks>
/// A minimal reader of what the GDScript host needs (autoloads, input actions, warning settings, scenes' nodes and their
/// scripts). TODO(issue): share the scene readers of <c>src/Codalus.Godot</c> once both are merged.
/// </remarks>
internal sealed record GodotSection(string Tag, IReadOnlyDictionary<string, string> Attributes, int Line, int Offset)
{
    public List<GodotProperty> Properties { get; } = [];

    public string? Attribute(string name) => Attributes.TryGetValue(name, out var value) ? value : null;

    public string? Property(string key) => Properties.FirstOrDefault(p => p.Key == key)?.Value;
}

/// <summary>A <c>key = value</c> line of a section: its 0-based line and the offset of its key.</summary>
internal sealed record GodotProperty(string Key, string Value, int Line, int Offset);

internal static class GodotText
{
    /// <summary>The sections of <paramref name="text"/>; properties before the first heading go in a section with an empty tag.</summary>
    public static List<GodotSection> Read(string text)
    {
        var sections = new List<GodotSection>();
        var current = new GodotSection(string.Empty, new Dictionary<string, string>(StringComparer.Ordinal), 0, 0);
        sections.Add(current);
        var line = 0;
        var i = 0;
        while (i < text.Length)
        {
            var lineStart = i;
            var lineEnd = text.IndexOf('\n', i);
            if (lineEnd < 0)
            {
                lineEnd = text.Length;
            }

            var content = text.AsSpan(i, lineEnd - i).Trim();
            if (content.Length == 0 || content[0] == ';' || content[0] == '#')
            {
                i = lineEnd + 1;
                line++;
                continue;
            }

            if (content[0] == '[')
            {
                // A heading, possibly over lines while a value's brackets are open.
                var end = ValueEnd(text, i + (text.AsSpan(i).IndexOf('[')) + 1, ']');
                var heading = text[(text.IndexOf('[', i) + 1)..Math.Min(end, text.Length)];
                current = Heading(heading, line, lineStart);
                sections.Add(current);
                var consumed = Math.Min(end + 1, text.Length);
                line += CountLines(text, i, consumed);
                i = NextLine(text, consumed, ref line);
                continue;
            }

            var equals = text.IndexOf('=', i, lineEnd - i);
            if (equals < 0)
            {
                i = lineEnd + 1;
                line++;
                continue;
            }

            var key = text[i..equals].Trim();
            var keyOffset = i + (text.AsSpan(i, equals - i).Length - text.AsSpan(i, equals - i).TrimStart().Length);
            var valueStart = equals + 1;
            var valueEnd = ValueEnd(text, valueStart, '\n');
            current.Properties.Add(new GodotProperty(key, text[valueStart..valueEnd].Trim(), line, keyOffset));
            line += CountLines(text, i, valueEnd);
            i = valueEnd;
            if (i < text.Length && text[i] == '\n')
            {
                i++;
                line++;
            }
        }

        return sections;
    }

    /// <summary>A string value's text (<c>"res://a.gd"</c> → <c>res://a.gd</c>), unescaped; null when it isn't one.</summary>
    public static string? String(string? value)
    {
        if (value is null)
        {
            return null;
        }

        value = value.Trim();
        if (value.StartsWith('&') || value.StartsWith('^'))
        {
            value = value[1..];
        }

        if (value.Length < 2 || value[0] != '"' || value[^1] != '"')
        {
            return null;
        }

        var builder = new StringBuilder(value.Length);
        for (var i = 1; i < value.Length - 1; i++)
        {
            if (value[i] == '\\' && i + 1 < value.Length - 1)
            {
                i++;
                builder.Append(value[i] switch { 'n' => '\n', 't' => '\t', _ => value[i] });
            }
            else
            {
                builder.Append(value[i]);
            }
        }

        return builder.ToString();
    }

    /// <summary>The argument of <c>ExtResource("1_abc")</c> (or Godot 3's <c>ExtResource(1)</c>), or null.</summary>
    public static string? ExtResourceId(string? value)
    {
        if (value is null || !value.StartsWith("ExtResource(", StringComparison.Ordinal) || !value.EndsWith(')'))
        {
            return null;
        }

        var argument = value["ExtResource(".Length..^1].Trim();
        return String(argument) ?? argument;
    }

    // The end of a value starting at start: the first `terminator` outside strings and brackets (or the end of the text).
    private static int ValueEnd(string text, int start, char terminator)
    {
        var depth = 0;
        for (var i = start; i < text.Length; i++)
        {
            var c = text[i];
            if (c == '"')
            {
                i = StringEnd(text, i);
                continue;
            }

            if (depth == 0 && c == terminator)
            {
                return i;
            }

            switch (c)
            {
                case '[' or '{' or '(':
                    depth++;
                    break;
                case ']' or '}' or ')':
                    depth--;
                    if (depth < 0 && terminator == c)
                    {
                        return i;
                    }

                    break;
            }
        }

        return text.Length;
    }

    private static int StringEnd(string text, int quote)
    {
        for (var i = quote + 1; i < text.Length; i++)
        {
            if (text[i] == '\\')
            {
                i++;
            }
            else if (text[i] == '"')
            {
                return i;
            }
        }

        return text.Length - 1;
    }

    private static int CountLines(string text, int from, int to)
    {
        var count = 0;
        for (var i = from; i < to && i < text.Length; i++)
        {
            if (text[i] == '\n')
            {
                count++;
            }
        }

        return count;
    }

    private static int NextLine(string text, int from, ref int line)
    {
        var next = text.IndexOf('\n', from);
        if (next < 0)
        {
            return text.Length;
        }

        line++;
        return next + 1;
    }

    private static GodotSection Heading(string heading, int line, int offset)
    {
        var attributes = new Dictionary<string, string>(StringComparer.Ordinal);
        var i = 0;
        while (i < heading.Length && !char.IsWhiteSpace(heading[i]))
        {
            i++;
        }

        var tag = heading[..i];
        while (i < heading.Length)
        {
            while (i < heading.Length && char.IsWhiteSpace(heading[i]))
            {
                i++;
            }

            var nameStart = i;
            while (i < heading.Length && heading[i] != '=' && !char.IsWhiteSpace(heading[i]))
            {
                i++;
            }

            var name = heading[nameStart..i];
            if (i >= heading.Length || heading[i] != '=')
            {
                if (name.Length > 0)
                {
                    attributes[name] = string.Empty;
                }

                continue;
            }

            i++;
            var valueStart = i;
            var depth = 0;
            while (i < heading.Length)
            {
                var c = heading[i];
                if (c == '"')
                {
                    i = StringEnd(heading, i) + 1;
                    continue;
                }

                if (c is '(' or '[' or '{')
                {
                    depth++;
                }
                else if (c is ')' or ']' or '}')
                {
                    depth--;
                }
                else if (depth <= 0 && char.IsWhiteSpace(c))
                {
                    break;
                }

                i++;
            }

            var raw = heading[valueStart..Math.Min(i, heading.Length)];
            attributes[name] = String(raw) ?? raw;
        }

        return new GodotSection(tag, attributes, line, offset);
    }
}
