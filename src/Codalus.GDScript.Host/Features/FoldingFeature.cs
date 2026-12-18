using Codalus.LanguageServices.Protocol;

namespace Codalus.GDScript.Host.Features;

/// <summary>
/// Folding as Godot's script editor folds: a line folds the more-indented lines after it (a function's body, a block,
/// a multi-line array or dictionary), <c>#region</c> … <c>#endregion</c>, and runs of comment lines.
/// </summary>
internal static class FoldingFeature
{
    public static FoldingRange[] Ranges(SourceText text)
    {
        var count = text.LineCount;
        var kinds = new LineKind[count];
        var indents = new int[count];
        MarkLines(text, kinds, indents);

        var ranges = new List<FoldingRange>();
        var open = new Stack<int>();
        var lastCode = -1;
        for (var line = 0; line < count; line++)
        {
            if (kinds[line] == LineKind.InString)
            {
                lastCode = line; // a multi-line string ends the statement it's in
                continue;
            }

            if (kinds[line] != LineKind.Code)
            {
                continue;
            }

            while (open.Count > 0 && indents[open.Peek()] >= indents[line])
            {
                Close(text, open.Pop(), lastCode, ranges);
            }

            open.Push(line);
            lastCode = line;
        }

        while (open.Count > 0)
        {
            Close(text, open.Pop(), lastCode, ranges);
        }

        Regions(text, kinds, ranges);
        Comments(text, kinds, indents, ranges);
        return [.. ranges.OrderBy(r => r.StartLine).ThenByDescending(r => r.EndLine)];
    }

    private enum LineKind
    {
        Blank,
        Comment,
        Code,
        InString,
    }

    private static void Close(SourceText text, int start, int end, List<FoldingRange> ranges)
    {
        if (end <= start)
        {
            return;
        }

        var first = text.Line(start).TrimStart();
        var member = first.StartsWith("func ", StringComparison.Ordinal) || first.StartsWith("static func ", StringComparison.Ordinal);
        ranges.Add(new FoldingRange(start, end) { StartCharacter = text.Line(start).TrimEnd().Length, Kind = member ? FoldingKinds.Member : null });
    }

    private static void Regions(SourceText text, LineKind[] kinds, List<FoldingRange> ranges)
    {
        var regions = new Stack<(int Line, string Name)>();
        for (var line = 0; line < kinds.Length; line++)
        {
            if (kinds[line] != LineKind.Comment)
            {
                continue;
            }

            var comment = text.Line(line).Trim();
            if (comment.StartsWith("#region", StringComparison.Ordinal))
            {
                regions.Push((line, comment["#region".Length..].Trim()));
            }
            else if (comment.StartsWith("#endregion", StringComparison.Ordinal) && regions.Count > 0)
            {
                var (start, name) = regions.Pop();
                ranges.Add(new FoldingRange(start, line) { Kind = FoldingKinds.Region, CollapsedText = name.Length > 0 ? name : null });
            }
        }
    }

    private static void Comments(SourceText text, LineKind[] kinds, int[] indents, List<FoldingRange> ranges)
    {
        bool IsComment(int line) => kinds[line] == LineKind.Comment && !IsRegionMarker(text.Line(line));
        var line = 0;
        while (line < kinds.Length)
        {
            if (!IsComment(line))
            {
                line++;
                continue;
            }

            var end = line;
            while (end + 1 < kinds.Length && IsComment(end + 1) && indents[end + 1] == indents[line])
            {
                end++;
            }

            if (end > line)
            {
                ranges.Add(new FoldingRange(line, end) { Kind = FoldingKinds.Comment });
            }

            line = end + 1;
        }
    }

    private static bool IsRegionMarker(string line)
    {
        var comment = line.TrimStart();
        return comment.StartsWith("#region", StringComparison.Ordinal) || comment.StartsWith("#endregion", StringComparison.Ordinal);
    }

    /// <summary>Each line's kind and indentation (tabs and spaces count one each); lines in a multi-line string are neither.</summary>
    private static void MarkLines(SourceText text, LineKind[] kinds, int[] indents)
    {
        var inString = '\0';
        for (var line = 0; line < kinds.Length; line++)
        {
            var content = text.Line(line);
            if (inString != '\0')
            {
                kinds[line] = LineKind.InString;
                inString = ScanStrings(content, 0, inString);
                continue;
            }

            var indent = 0;
            while (indent < content.Length && content[indent] is ' ' or '\t')
            {
                indent++;
            }

            indents[line] = indent;
            kinds[line] = indent == content.Length ? LineKind.Blank : content[indent] == '#' ? LineKind.Comment : LineKind.Code;
            if (kinds[line] == LineKind.Code)
            {
                inString = ScanStrings(content, indent, '\0');
            }
        }
    }

    /// <summary>The quote of a triple-quoted string still open at the line's end, or <c>\0</c>.</summary>
    private static char ScanStrings(string line, int from, char open)
    {
        var i = from;
        if (open != '\0')
        {
            var close = line.IndexOf(new string(open, 3), StringComparison.Ordinal);
            if (close < 0)
            {
                return open;
            }

            i = close + 3;
        }

        while (i < line.Length)
        {
            var c = line[i];
            if (c == '#')
            {
                return '\0';
            }

            if (c is '"' or '\'')
            {
                if (i + 2 < line.Length && line[i + 1] == c && line[i + 2] == c)
                {
                    var close = line.IndexOf(new string(c, 3), i + 3, StringComparison.Ordinal);
                    if (close < 0)
                    {
                        return c;
                    }

                    i = close + 3;
                    continue;
                }

                i++;
                while (i < line.Length && line[i] != c)
                {
                    i += line[i] == '\\' ? 2 : 1;
                }
            }

            i++;
        }

        return '\0';
    }
}
