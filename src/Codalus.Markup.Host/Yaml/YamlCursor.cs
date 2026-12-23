using System.Text.RegularExpressions;

namespace Codalus.Markup.Host.Yaml;

internal enum YamlCursorKind
{
    None,
    Key,
    Value,
}

/// <summary>
/// Where the caret is in a YAML document, read from the lines alone so it works while the document is being typed and
/// doesn't parse (M79b): a key being typed or a value after <c>key: </c>, the path of keys and sequence items (<c>"0"</c>)
/// to it, the span to replace, the keys its mapping already has, and the document's bounds (between <c>---</c> lines).
/// </summary>
internal sealed record YamlCursor(
    YamlCursorKind Kind,
    IReadOnlyList<string> Path,
    int ReplaceStart,
    int ReplaceEnd,
    IReadOnlySet<string> ExistingKeys,
    int Column,
    int DocumentStart,
    int DocumentEnd,
    bool InFlow)
{
    public static readonly YamlCursor None = new(YamlCursorKind.None, [], 0, 0, new HashSet<string>(), 0, 0, 0, false);

    private static readonly Regex s_line = new(@"^(?<indent> *)(?<dashes>(?:- +)*)(?<rest>.*)$", RegexOptions.CultureInvariant);
    private static readonly Regex s_keyValue = new(@"^(?<key>[^\s#:'""{}\[\],&*!|>%@`][^:#]*?|""[^""]*""|'[^']*'):(?: +(?<value>.*))?$", RegexOptions.CultureInvariant);

    public static YamlCursor Locate(string text, int offset)
    {
        offset = Math.Clamp(offset, 0, text.Length);
        var lines = Lines(text);
        var lineIndex = lines.FindLastIndex(l => l.Start <= offset);
        var line = lines[lineIndex];
        var (documentStart, documentEnd, firstLine, lastLine) = Document(text, lines, lineIndex);
        var prefix = text[line.Start..offset];
        if (IsDocumentMarker(text, line) || prefix.TrimStart().StartsWith('#') || prefix.Contains(" #", StringComparison.Ordinal) || prefix.Contains('\t', StringComparison.Ordinal))
        {
            return None;
        }

        var match = s_line.Match(prefix);
        var indent = match.Groups["indent"].Length;
        var dashes = match.Groups["dashes"];
        var rest = match.Groups["rest"].Value;
        var column = indent + dashes.Length;
        var wordEnd = offset;
        while (wordEnd < line.End && !char.IsWhiteSpace(text[wordEnd]) && text[wordEnd] is not (':' or '#' or ',' or ']' or '}'))
        {
            wordEnd++;
        }

        YamlCursorKind kind;
        int replaceStart;
        string? key = null;
        var keyValue = s_keyValue.Match(rest);
        if (keyValue.Success && keyValue.Groups["value"].Success)
        {
            kind = YamlCursorKind.Value;
            key = Unquote(keyValue.Groups["key"].Value.Trim());
            var value = keyValue.Groups["value"].Value;
            if (value.StartsWith('[') || value.StartsWith('{') || value.StartsWith('|') || value.StartsWith('>') || value.StartsWith('&') || value.StartsWith('*'))
            {
                return None; // flow collections, block scalars and anchors: not completed
            }

            replaceStart = offset - value.Length;
        }
        else if (rest.Length == 0 || Regex.IsMatch(rest, @"^[A-Za-z0-9_.\-/$]+$", RegexOptions.CultureInvariant))
        {
            kind = YamlCursorKind.Key;
            replaceStart = offset - rest.Length;
        }
        else
        {
            return None;
        }

        // The path: up from the caret's line, through the mapping's parents and the sequences' items.
        var path = new List<string>();
        var existing = new HashSet<string>(StringComparer.Ordinal);
        var need = column;
        var inSequence = dashes.Length > 0;
        var sequenceColumn = inSequence ? indent + dashes.Value.TrimEnd().LastIndexOf('-') : -1;
        if (inSequence)
        {
            path.Add("0");
        }

        var collecting = true;
        for (var i = lineIndex - 1; i >= firstLine; i--)
        {
            if (Parse(text, lines[i]) is not { } other)
            {
                continue;
            }

            if (inSequence)
            {
                if (other.DashColumn == sequenceColumn || other.KeyColumn > sequenceColumn)
                {
                    collecting = false;
                    continue; // another item of the same sequence, or its content
                }

                if (other.Key is null || other.HasValue)
                {
                    return None;
                }

                path.Add(other.Key);
                collecting = false;
                need = other.KeyColumn;
                inSequence = other.DashColumn >= 0;
                if (inSequence)
                {
                    sequenceColumn = other.DashColumn;
                    path.Add("0");
                }

                continue;
            }

            if (other.KeyColumn > need)
            {
                continue;
            }

            if (other.KeyColumn == need)
            {
                if (collecting && other.Key is not null)
                {
                    existing.Add(other.Key);
                }

                if (other.DashColumn >= 0)
                {
                    // The first key of the item the caret is in: the sequence's owner is further up.
                    path.Add("0");
                    inSequence = true;
                    sequenceColumn = other.DashColumn;
                    collecting = false;
                }

                continue;
            }

            if (other.Key is null || other.HasValue)
            {
                return None;
            }

            path.Add(other.Key);
            collecting = false;
            need = other.KeyColumn;
            if (other.DashColumn >= 0)
            {
                path.Add("0");
                inSequence = true;
                sequenceColumn = other.DashColumn;
            }
        }

        path.Reverse();

        // The keys below the caret in the same mapping.
        for (var i = lineIndex + 1; i <= lastLine; i++)
        {
            if (Parse(text, lines[i]) is not { } other)
            {
                continue;
            }

            if (other.KeyColumn < column || other.DashColumn >= 0 && other.DashColumn < column)
            {
                break;
            }

            if (other.KeyColumn == column && other.Key is not null)
            {
                existing.Add(other.Key);
            }
        }

        if (kind == YamlCursorKind.Value)
        {
            path.Add(key!);
        }

        return new YamlCursor(kind, path, replaceStart, wordEnd, existing, column, documentStart, documentEnd, false);
    }

    private sealed record LineInfo(int KeyColumn, int DashColumn, string? Key, bool HasValue);

    /// <summary>A line's key and where it starts, or null for a blank line, a comment, or text inside a block scalar.</summary>
    private static LineInfo? Parse(string text, (int Start, int End) line)
    {
        var content = text[line.Start..line.End];
        var match = s_line.Match(content);
        var rest = match.Groups["rest"].Value;
        if (rest.Length == 0 || rest.StartsWith('#'))
        {
            return null;
        }

        var dashes = match.Groups["dashes"];
        var dashColumn = dashes.Length > 0 ? match.Groups["indent"].Length + dashes.Value.TrimEnd().LastIndexOf('-') : -1;
        var keyColumn = match.Groups["indent"].Length + dashes.Length;
        var keyValue = s_keyValue.Match(StripComment(rest));
        if (!keyValue.Success)
        {
            return new LineInfo(keyColumn, dashColumn, null, true); // a scalar item or a continuation
        }

        var value = keyValue.Groups["value"].Success ? keyValue.Groups["value"].Value.Trim() : string.Empty;
        return new LineInfo(keyColumn, dashColumn, Unquote(keyValue.Groups["key"].Value.Trim()), value.Length > 0 && value[0] is not ('|' or '>' or '&' or '!'));
    }

    private static string StripComment(string rest)
    {
        var at = rest.IndexOf(" #", StringComparison.Ordinal);
        return (at >= 0 ? rest[..at] : rest).TrimEnd();
    }

    private static string Unquote(string key) =>
        key.Length >= 2 && (key[0] == '"' && key[^1] == '"' || key[0] == '\'' && key[^1] == '\'') ? key[1..^1] : key;

    private static bool IsDocumentMarker(string text, (int Start, int End) line) =>
        line.End - line.Start >= 3 && (string.CompareOrdinal(text, line.Start, "---", 0, 3) == 0 || string.CompareOrdinal(text, line.Start, "...", 0, 3) == 0)
        && (line.End - line.Start == 3 || char.IsWhiteSpace(text[line.Start + 3]));

    /// <summary>The document around <paramref name="lineIndex"/>: its offsets and its first and last lines.</summary>
    private static (int Start, int End, int FirstLine, int LastLine) Document(string text, List<(int Start, int End)> lines, int lineIndex)
    {
        var first = lineIndex;
        while (first > 0 && !IsDocumentMarker(text, lines[first - 1]))
        {
            first--;
        }

        var last = lineIndex;
        while (last < lines.Count - 1 && !IsDocumentMarker(text, lines[last + 1]))
        {
            last++;
        }

        return (lines[first].Start, lines[last].End, first, last);
    }

    /// <summary>The lines' spans (without their line breaks).</summary>
    internal static List<(int Start, int End)> Lines(string text)
    {
        var lines = new List<(int, int)>();
        var start = 0;
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '\n')
            {
                lines.Add((start, i > start && text[i - 1] == '\r' ? i - 1 : i));
                start = i + 1;
            }
        }

        lines.Add((start, text.Length));
        return lines;
    }

    /// <summary>The documents of a stream: each one's offset and text, split at <c>---</c> and <c>...</c> lines.</summary>
    internal static List<(int Start, string Text)> Documents(string text)
    {
        var documents = new List<(int, string)>();
        var start = 0;
        foreach (var line in Lines(text))
        {
            if (IsDocumentMarker(text, line))
            {
                documents.Add((start, text[start..line.Start]));
                start = Math.Min(text.Length, line.End + (line.End < text.Length && text[line.End] == '\r' ? 2 : 1));
            }
        }

        documents.Add((start, text[start..]));
        return documents;
    }
}
