namespace Codalus.Workbench.Languages;

/// <summary>A color in a text: where it is, its value and how it's written.</summary>
public readonly record struct CssColorSpan(int Offset, int Length, CssColor Color, CssColorSyntax Syntax);

/// <summary>
/// Finds the colors of style sheets (CSS, SCSS, Less) and of the CSS in HTML and Razor (<c>&lt;style&gt;</c> elements and
/// <c>style</c> attributes) from the text alone: no language server is needed, and it takes a few milliseconds for a
/// megabyte. A color is one only where CSS has values: <c>#add</c> and <c>.red</c> in a selector aren't, nor what's in a
/// comment, a string or a <c>url()</c>, nor a name where a property takes names of its own (<c>animation: red 1s</c>).
/// </summary>
public static class CssColorScanner
{
    /// <summary>The longest color function read, in characters.</summary>
    private const int MaxFunction = 200;

    /// <summary>The Sass rules whose colors count though a block follows them: <c>@include button(#fff) { … }</c>.</summary>
    private static readonly HashSet<string> s_valueRules = new(StringComparer.OrdinalIgnoreCase) { "include", "return", "if", "else", "each", "mixin", "function", "debug", "warn" };

    /// <summary>Whether documents of a language have colors to find.</summary>
    public static bool Supports(string? languageId) => languageId is "css" or "scss" or "less" or "html" or "razor" or "aspnetcorerazor";

    /// <summary>The colors in <paramref name="text"/>, in order; none for a language without CSS.</summary>
    public static List<CssColorSpan> Scan(string? languageId, string text)
    {
        var colors = new List<CssColorSpan>();
        if (languageId is "css" or "scss" or "less")
        {
            ScanCss(text, 0, text.Length, languageId, colors);
        }
        else if (Supports(languageId))
        {
            ScanMarkup(text, languageId != "html", colors);
        }

        return colors;
    }

    // ------------------------------------------------------------------ markup

    private static void ScanMarkup(string text, bool razor, List<CssColorSpan> colors)
    {
        var at = 0;
        while (at < text.Length)
        {
            var next = razor ? text.AsSpan(at).IndexOfAny('<', '@') : text.AsSpan(at).IndexOf('<');
            if (next < 0)
            {
                return;
            }

            at += next;
            if (text[at] == '@')
            {
                at = Starts(text, at, "@*") ? After(text, at + 2, "*@") : at + 1;
            }
            else if (Starts(text, at, "<!--"))
            {
                at = After(text, at + 4, "-->");
            }
            else if (at + 1 < text.Length && char.IsAsciiLetter(text[at + 1]))
            {
                var nameEnd = at + 1;
                while (nameEnd < text.Length && (char.IsAsciiLetterOrDigit(text[nameEnd]) || text[nameEnd] is '-' or ':' or '.'))
                {
                    nameEnd++;
                }

                var name = text.AsSpan(at + 1, nameEnd - at - 1);
                var isStyle = name.Equals("style", StringComparison.OrdinalIgnoreCase);
                var isScript = name.Equals("script", StringComparison.OrdinalIgnoreCase);
                at = ScanTag(text, nameEnd, colors, out var hasContent);
                if (hasContent && (isStyle || isScript))
                {
                    var end = text.IndexOf(isStyle ? "</style" : "</script", at, StringComparison.OrdinalIgnoreCase);
                    end = end < 0 ? text.Length : end;
                    if (isStyle)
                    {
                        ScanCss(text, at, end, "css", colors);
                    }

                    at = end;
                }
            }
            else
            {
                at++;
            }
        }
    }

    /// <summary>A tag's attributes, from the end of its name: the CSS of a <c>style</c>. Returns where the tag ends.</summary>
    private static int ScanTag(string text, int at, List<CssColorSpan> colors, out bool hasContent)
    {
        hasContent = false;
        while (at < text.Length)
        {
            var c = text[at];
            if (c == '>')
            {
                hasContent = text[at - 1] != '/';
                return at + 1;
            }

            if (c == '<')
            {
                return at; // not a tag after all, or one being typed
            }

            if (!char.IsAsciiLetter(c))
            {
                at++;
                continue;
            }

            var nameStart = at;
            while (at < text.Length && (char.IsAsciiLetterOrDigit(text[at]) || text[at] is '-' or '_' or ':' or '.'))
            {
                at++;
            }

            var isStyle = text.AsSpan(nameStart, at - nameStart).Equals("style", StringComparison.OrdinalIgnoreCase) && text[nameStart - 1] != '@';
            var value = at;
            while (value < text.Length && char.IsWhiteSpace(text[value]))
            {
                value++;
            }

            if (value >= text.Length || text[value] != '=')
            {
                continue;
            }

            value++;
            while (value < text.Length && char.IsWhiteSpace(text[value]))
            {
                value++;
            }

            if (value >= text.Length || text[value] is not ('"' or '\''))
            {
                at = value;
                continue;
            }

            var end = text.IndexOf(text[value], value + 1);
            if (end < 0)
            {
                return at; // the closing quote isn't typed yet
            }

            if (isStyle)
            {
                ScanCss(text, value + 1, end, "css", colors);
            }

            at = end + 1;
        }

        return at;
    }

    private static bool Starts(string text, int at, string value) => string.CompareOrdinal(text, at, value, 0, value.Length) == 0;

    /// <summary>The offset after the next <paramref name="mark"/>, or the text's end.</summary>
    private static int After(string text, int at, string mark)
    {
        var found = at >= text.Length ? -1 : text.IndexOf(mark, at, StringComparison.Ordinal);
        return found < 0 ? text.Length : found + mark.Length;
    }

    // ------------------------------------------------------------------ CSS

    /// <summary>
    /// The colors of text[start..end], statement by statement: one that ends with <c>;</c> or <c>}</c> is a declaration,
    /// whose colors after the colon count; one that opens a block is a selector or a rule, whose don't.
    /// </summary>
    private static void ScanCss(string text, int start, int end, string language, List<CssColorSpan> colors)
    {
        var lineComments = language is "scss" or "less";
        var at = start;
        var parentheses = 0;
        var value = false; // after the statement's colon
        var valueRule = false; // a Sass rule that takes values
        var ownNames = false; // the property's values are names of its own
        var statement = colors.Count; // the first color of this statement
        var wordStart = start;
        var wordEnd = start; // the last word before the colon: the property

        void EndStatement(bool block)
        {
            if (block && !valueRule)
            {
                colors.RemoveRange(statement, colors.Count - statement);
            }

            statement = colors.Count;
            parentheses = 0;
            value = valueRule = ownNames = false;
        }

        while (at < end)
        {
            var c = text[at];
            switch (c)
            {
                case '/' when at + 1 < end && text[at + 1] == '*':
                    at = Math.Min(end, After(text, at + 2, "*/"));
                    continue;
                case '/' when lineComments && at + 1 < end && text[at + 1] == '/':
                    at = LineEnd(text, at, end);
                    continue;
                case '"' or '\'':
                    at = StringEnd(text, at, end);
                    continue;
                case '\\':
                    at += 2;
                    continue;
                case '(':
                    parentheses++;
                    at++;
                    continue;
                case ')':
                    parentheses = Math.Max(0, parentheses - 1);
                    at++;
                    continue;
                case ';':
                    // Less separates a mixin's arguments with it too.
                    if (parentheses == 0 || language != "less")
                    {
                        EndStatement(block: false);
                    }

                    at++;
                    continue;
                case '}':
                    EndStatement(block: false);
                    at++;
                    continue;
                case '{':
                    EndStatement(block: true);
                    at++;
                    continue;
                case ':':
                    if (parentheses == 0 && !value)
                    {
                        value = true;
                        ownNames = TakesNames(text.AsSpan(wordStart, wordEnd - wordStart));
                    }

                    at++;
                    continue;
                case '#' or '@' when at + 1 < end && text[at + 1] == '{':
                    at = Math.Min(end, After(text, at + 2, "}")); // Sass's and Less's interpolation
                    continue;
            }

            var counts = value || valueRule || (language == "less" && parentheses > 0);
            if (c == '#')
            {
                var hexEnd = WordEnd(text, at + 1, end);
                if (counts && CssColor.TryParse(text.AsSpan(at, hexEnd - at), out var hex, out var hexSyntax))
                {
                    colors.Add(new CssColorSpan(at, hexEnd - at, hex, hexSyntax));
                }

                at = Math.Max(at + 1, hexEnd);
            }
            else if (c is '.' or '$' or '%' or '@' or '&' || char.IsAsciiDigit(c))
            {
                // A class, a variable, a placeholder, a rule or a number with its unit: never a color's name.
                var nameEnd = WordEnd(text, at + 1, end);
                if (c == '@' && !value && s_valueRules.Contains(text[(at + 1)..nameEnd]))
                {
                    valueRule = true;
                }

                (wordStart, wordEnd) = (at, nameEnd);
                at = nameEnd;
            }
            else if (IsWord(c))
            {
                var nameEnd = WordEnd(text, at, end);
                var name = text.AsSpan(at, nameEnd - at);
                if (nameEnd < end && text[nameEnd] == '(')
                {
                    if (name.Equals("url", StringComparison.OrdinalIgnoreCase))
                    {
                        at = UrlEnd(text, nameEnd + 1, end);
                    }
                    else if (counts && CssColor.FormatOf(name) is not null && FunctionEnd(text, nameEnd, end) is { } functionEnd
                        && CssColor.TryParse(text.AsSpan(at, functionEnd - at), out var color, out var syntax))
                    {
                        colors.Add(new CssColorSpan(at, functionEnd - at, color, syntax));
                        at = functionEnd;
                    }
                    else
                    {
                        at = nameEnd; // the colors among its arguments, one by one
                    }

                    continue;
                }

                // Not a map's key (red: #f00) nor a Sass module (red.$x).
                if (counts && !ownNames && (nameEnd >= end || text[nameEnd] is not (':' or '.' or '\\')) && CssColorNames.TryGet(name, out var named))
                {
                    colors.Add(new CssColorSpan(at, nameEnd - at, named, new CssColorSyntax(CssColorFormat.Name)));
                }

                if (!value)
                {
                    (wordStart, wordEnd) = (at, nameEnd);
                }

                at = nameEnd;
            }
            else
            {
                at++;
            }
        }
    }

    private static bool IsWord(char c) => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' || c > 127;

    private static int WordEnd(string text, int at, int end)
    {
        while (at < end && IsWord(text[at]))
        {
            at++;
        }

        return at;
    }

    private static int LineEnd(string text, int at, int end)
    {
        var length = text.AsSpan(at, end - at).IndexOfAny('\r', '\n');
        return length < 0 ? end : at + length;
    }

    /// <summary>After a string's closing quote, or at the line's end when it isn't closed.</summary>
    private static int StringEnd(string text, int at, int end)
    {
        var quote = text[at++];
        while (at < end && text[at] is not ('\r' or '\n'))
        {
            if (text[at] == quote)
            {
                return at + 1;
            }

            at += text[at] == '\\' ? 2 : 1;
        }

        return Math.Min(at, end);
    }

    /// <summary>After an unquoted or quoted <c>url(…)</c>, or where the line ends when it isn't closed.</summary>
    private static int UrlEnd(string text, int at, int end)
    {
        while (at < end && text[at] is not ('\r' or '\n'))
        {
            if (text[at] == ')')
            {
                return at + 1;
            }

            at = text[at] is '"' or '\'' ? StringEnd(text, at, end) : at + 1;
        }

        return at;
    }

    /// <summary>After the parenthesis that closes a function whose arguments have none of their own, or null.</summary>
    private static int? FunctionEnd(string text, int open, int end)
    {
        var length = Math.Min(end - open - 1, MaxFunction);
        var close = text.AsSpan(open + 1, length).IndexOfAny("();{}");
        return close >= 0 && text[open + 1 + close] == ')' ? open + close + 2 : null;
    }

    /// <summary>Whether a property's values are names the author made up (an animation, a grid area, a font).</summary>
    private static bool TakesNames(ReadOnlySpan<char> property)
    {
        foreach (var prefix in (ReadOnlySpan<string>)["animation", "grid", "font", "counter", "container", "view-transition", "transition", "will-change", "scroll-timeline", "view-timeline", "timeline", "anchor", "position", "list-style-type", "page"])
        {
            if (property.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }
}
