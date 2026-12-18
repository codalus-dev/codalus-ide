namespace Codalus.GDScript.Host.Features;

/// <summary>Where a position is on its line: in a comment, in a string (and which), or in code.</summary>
internal readonly record struct LinePlace(bool InComment, int StringStart, int StringEnd, char Quote)
{
    public bool InString => StringStart >= 0;
}

/// <summary>Text-level facts the features need while the code is being typed (and may not parse): strings, comments, words.</summary>
internal static class Lexical
{
    /// <summary>GDScript's keywords and the constants written as names, for completion.</summary>
    public static readonly string[] Keywords =
    [
        "and", "as", "assert", "await", "break", "breakpoint", "class", "class_name", "const", "continue", "elif", "else",
        "enum", "extends", "false", "for", "func", "if", "in", "is", "match", "not", "null", "or", "pass", "preload",
        "return", "self", "signal", "static", "super", "true", "var", "void", "when", "while", "INF", "NAN", "PI", "TAU",
    ];

    /// <summary>Names that can't be declared (keywords and the reserved <c>namespace</c>, <c>trait</c> and <c>yield</c>).</summary>
    public static readonly HashSet<string> Reserved = new([.. Keywords, "namespace", "trait", "yield"], StringComparer.Ordinal);

    public static bool IsIdentifierChar(char c) => char.IsLetterOrDigit(c) || c == '_';

    /// <summary>Whether <paramref name="name"/> can name a declaration: an identifier that isn't a keyword.</summary>
    public static bool IsValidName(string name) =>
        name.Length > 0 && (char.IsLetter(name[0]) || name[0] == '_') && name.All(IsIdentifierChar) && !Reserved.Contains(name);

    /// <summary>Where the identifier that ends at <paramref name="offset"/> starts.</summary>
    public static int WordStart(string text, int offset)
    {
        var start = Math.Clamp(offset, 0, text.Length);
        while (start > 0 && IsIdentifierChar(text[start - 1]))
        {
            start--;
        }

        return start;
    }

    /// <summary>The identifier at <paramref name="offset"/> (the caret on it or just after it), or null.</summary>
    public static (int Start, int End)? WordAt(string text, int offset)
    {
        offset = Math.Clamp(offset, 0, text.Length);
        var start = WordStart(text, offset);
        var end = offset;
        while (end < text.Length && IsIdentifierChar(text[end]))
        {
            end++;
        }

        return end > start ? (start, end) : null;
    }

    /// <summary>
    /// What <paramref name="offset"/> is in, scanning its line: a comment, a string (its content's start, its end or the
    /// line's, and its quote), or code. Strings that span lines (<c>"""</c>) are seen from their own line only.
    /// </summary>
    public static LinePlace PlaceAt(string text, int offset)
    {
        offset = Math.Clamp(offset, 0, text.Length);
        var lineStart = text.LastIndexOf('\n', Math.Max(0, offset - 1)) + 1;
        if (offset == 0)
        {
            lineStart = 0;
        }

        var i = lineStart;
        while (i < offset)
        {
            var c = text[i];
            if (c == '#')
            {
                return new LinePlace(true, -1, -1, '\0');
            }

            if (c is '"' or '\'')
            {
                var triple = i + 2 < text.Length && text[i + 1] == c && text[i + 2] == c;
                var contentStart = i + (triple ? 3 : 1);
                var end = StringEnd(text, contentStart, c, triple);
                if (end < 0 || end >= offset)
                {
                    return contentStart <= offset ? new LinePlace(false, contentStart, end < 0 ? LineEnd(text, offset) : end, c) : new LinePlace(false, -1, -1, '\0');
                }

                i = end + (triple ? 3 : 1);
                continue;
            }

            i++;
        }

        return new LinePlace(false, -1, -1, '\0');
    }

    /// <summary>The string literal <paramref name="offset"/> is in, as its content's span and text, or null.</summary>
    public static (int Start, int End, string Value)? StringAt(string text, int offset)
    {
        var place = PlaceAt(text, offset);
        return place.InString ? (place.StringStart, place.StringEnd, text[place.StringStart..place.StringEnd]) : null;
    }

    /// <summary>The code before <paramref name="offset"/> on its line, without trailing whitespace.</summary>
    public static string Before(string text, int offset)
    {
        var lineStart = offset == 0 ? 0 : text.LastIndexOf('\n', offset - 1) + 1;
        return text[lineStart..offset].TrimEnd();
    }

    private static int StringEnd(string text, int from, char quote, bool triple)
    {
        for (var i = from; i < text.Length; i++)
        {
            var c = text[i];
            if (c == '\\')
            {
                i++;
                continue;
            }

            if (!triple && c == '\n')
            {
                return -1;
            }

            if (c == quote && (!triple || (i + 2 < text.Length && text[i + 1] == quote && text[i + 2] == quote)))
            {
                return i;
            }
        }

        return -1;
    }

    private static int LineEnd(string text, int offset)
    {
        var end = text.IndexOf('\n', offset);
        end = end < 0 ? text.Length : end;
        return end > 0 && text[end - 1] == '\r' ? end - 1 : end;
    }
}
