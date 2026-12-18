using Avalonia.Media;
using AvaloniaEdit.Document;
using AvaloniaEdit.Rendering;
using Codalus.LanguageServices.Protocol;

namespace Codalus.Shell.Editor;

/// <summary>
/// Applies language-service semantic tokens to visible lines. Only a window of lines around the viewport is kept, so
/// memory stays proportional to the viewport even for 100k-line files. While an edit is in flight, the tokens move with
/// the text (<see cref="OnDocumentChanging"/>), so colors stay put until fresh tokens arrive.
/// </summary>
public sealed class SemanticColorizer : DocumentColorizingTransformer, IMinimapColors
{
    private Dictionary<int, LineToken[]> _lines = [];
    private (int Start, int End) _covered = (0, 0);
    private HashSet<int> _pinned = [];
    private EditorTheme _theme = EditorTheme.Dark;

    /// <summary>The colors the tokens are drawn in; another theme is another <see cref="Version"/> (the minimap's words keep their brushes).</summary>
    public EditorTheme Theme
    {
        get => _theme;
        set
        {
            if (!ReferenceEquals(_theme, value))
            {
                _theme = value;
                Version++;
            }
        }
    }

    IBrush? IMinimapColors.WordBrush(int line, int character) => TokenAt(line, character) is >= 0 and var type ? Theme.Token(type) : null;

    MinimapMark IMinimapColors.MarkOf(int line) => MinimapMark.None;

    /// <summary>True if every line in the zero-based, end-exclusive range has tokens.</summary>
    public bool Covers((int First, int Last) range) => range.First >= _covered.Start && range.Last <= _covered.End;

    public bool HasTokens => _lines.Count > 0;

    /// <summary>Changes each time the tokens do (the minimap keeps what it drew of each line until then).</summary>
    public int Version { get; private set; }

    /// <summary>The token type at a zero-based line and character, or -1.</summary>
    public int TokenAt(int line, int character)
    {
        if (!_lines.TryGetValue(line, out var tokens))
        {
            return -1;
        }

        foreach (var token in tokens)
        {
            if (token.Length > 0 && character >= token.Start && character < token.Start + token.Length)
            {
                return token.Type;
            }
        }

        return -1;
    }

    /// <summary>
    /// Replaces the token window with LSP-encoded <paramref name="data"/> covering lines [start, end). The tokens of
    /// pinned lines outside it are kept.
    /// </summary>
    public void Apply(int start, int end, int[] data)
    {
        var lines = Parse(data);
        foreach (var line in _pinned)
        {
            if ((line < start || line >= end) && _lines.TryGetValue(line, out var tokens))
            {
                lines[line] = tokens;
            }
        }

        _lines = lines;
        _covered = (start, end);
        Version++;
    }

    /// <summary>
    /// The zero-based lines sticky scroll pins above the text, whose tokens outlive the window around the viewport
    /// (a namespace or class header can be far above it).
    /// </summary>
    public void Pin(IEnumerable<int> lines) => _pinned = [.. lines];

    /// <summary>True if the zero-based line has tokens, or lies in the window (where a line can have none).</summary>
    public bool Knows(int line) => _lines.ContainsKey(line) || (line >= _covered.Start && line < _covered.End);

    /// <summary>Adds the tokens of one zero-based <paramref name="line"/> from LSP-encoded <paramref name="data"/> (a range request for it).</summary>
    public void ApplyLine(int line, int[] data)
    {
        _lines[line] = Parse(data).TryGetValue(line, out var tokens) ? tokens : [];
        Version++;
    }

    private static Dictionary<int, LineToken[]> Parse(int[] data)
    {
        var lines = new Dictionary<int, List<LineToken>>();
        int line = 0, character = 0;
        for (var i = 0; i + 4 < data.Length; i += 5)
        {
            line += data[i];
            character = data[i] == 0 ? character + data[i + 1] : data[i + 1];
            if (!lines.TryGetValue(line, out var list))
            {
                lines[line] = list = [];
            }

            list.Add(new LineToken(character, data[i + 2], data[i + 3]));
        }

        return lines.ToDictionary(kv => kv.Key, kv => kv.Value.ToArray());
    }

    public void Clear()
    {
        _lines = [];
        _covered = (0, 0);
        Version++;
    }

    /// <summary>
    /// Called before the document changes: moves the tokens with the text until fresh ones arrive. Tokens before the
    /// edit stay, tokens after it shift (along the line and down or up), a token the edit is inside grows or shrinks,
    /// and only tokens inside the replaced text go. Dropping the edited line's tokens instead drew it in the plain
    /// color on every keystroke until the service answered: a comment being typed blinked (C# has no grammar under
    /// its tokens, issue #710).
    /// </summary>
    public void OnDocumentChanging(DocumentChangeEventArgs e, TextDocument document)
    {
        // A group's edited lines: a group over most of a long document replaces all of it (DocumentEdits).
        Version++;
        var (offset, removal, insertion) = DocumentEdits.EditedSpan(e);
        offset = Math.Min(offset, document.TextLength);
        removal = Math.Min(removal, document.TextLength - offset);
        var first = document.GetLineByOffset(offset);
        var last = document.GetLineByOffset(offset + removal);
        var (startLine, startColumn) = (first.LineNumber - 1, offset - first.Offset);
        var (endLine, endColumn) = (last.LineNumber - 1, offset + removal - last.Offset);
        var inserted = e.InsertedText.Text.AsSpan(offset - e.Offset, insertion);
        var (breaks, lastLineLength) = LineBreaks(inserted);
        var delta = breaks - (endLine - startLine);

        var shifted = new Dictionary<int, LineToken[]>(_lines.Count);
        foreach (var (line, tokens) in _lines)
        {
            if (line < startLine)
            {
                shifted[line] = tokens;
            }
            else if (line > endLine)
            {
                shifted[line + delta] = tokens;
            }
        }

        if (startLine == endLine && breaks == 0)
        {
            // Within one line (typing, deleting a character): the line's tokens move with its text.
            if (_lines.TryGetValue(startLine, out var tokens))
            {
                shifted[startLine] = EditLine(tokens, startColumn, endColumn, inserted, document, first);
            }
        }
        else
        {
            // Lines split or joined: what's before the edit stays on its line, what's after it goes to the line the
            // inserted text ends on, after that text; the lines in between start over.
            var before = _lines.TryGetValue(startLine, out var head) ? Before(head, startColumn) : [];
            var after = _lines.TryGetValue(endLine, out var tail) ? After(tail, endColumn, breaks == 0 ? startColumn + insertion : lastLineLength) : [];
            foreach (var (line, tokens) in breaks == 0 ? [(startLine, [.. before, .. after])] : new[] { (startLine, before), (startLine + breaks, after) })
            {
                if (tokens.Length > 0)
                {
                    shifted[line] = tokens;
                }
            }
        }

        _lines = shifted;
        _covered = (_covered.Start, Math.Max(_covered.Start, _covered.End + delta));
    }

    /// <summary>
    /// The tokens of <paramref name="line"/> after its columns [<paramref name="start"/>, <paramref name="end"/>) are
    /// replaced by <paramref name="inserted"/>.
    /// </summary>
    private static LineToken[] EditLine(LineToken[] tokens, int start, int end, ReadOnlySpan<char> inserted, TextDocument document, DocumentLine line)
    {
        var insertion = inserted.Length;
        var diff = insertion - (end - start);
        var result = new List<LineToken>(tokens.Length);
        foreach (var token in tokens)
        {
            var tokenEnd = token.Start + token.Length;
            var newStart = token.Start < start ? token.Start : token.Start >= end ? token.Start + diff : start + insertion;
            var newEnd = tokenEnd > end ? tokenEnd + diff : tokenEnd <= start ? tokenEnd : start;
            if (insertion > 0 && end == start && tokenEnd == start && token.Start < start && TakesIn(token, inserted, document, line))
            {
                newEnd += insertion; // typing at the token's end: more of the comment, more of the name
            }

            if (newEnd > newStart)
            {
                result.Add(token with { Start = newStart, Length = newEnd - newStart });
            }
        }

        return [.. result];
    }

    /// <summary>
    /// Whether text typed right after a token is more of it until the service says otherwise: anything at the end of a
    /// line comment, and a word's characters after a word (a name, a keyword, a comment's last word).
    /// </summary>
    private static bool TakesIn(LineToken token, ReadOnlySpan<char> inserted, TextDocument document, DocumentLine line)
    {
        var tokenEnd = token.Start + token.Length;
        if ((token.Type == Comment || token.Type == XmlDocText) && tokenEnd == line.Length
            && !document.GetText(line.Offset + token.Start, token.Length).EndsWith("*/", StringComparison.Ordinal))
        {
            return true; // a line comment (a block comment's end is no longer the comment)
        }

        if (!IsWord(document.GetCharAt(line.Offset + tokenEnd - 1)))
        {
            return false;
        }

        foreach (var c in inserted)
        {
            if (!IsWord(c))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsWord(char c) => char.IsLetterOrDigit(c) || c == '_';

    private static readonly int Comment = TokenTypes.IndexOf("comment");
    private static readonly int XmlDocText = TokenTypes.IndexOf("xmlDocText");

    /// <summary>The tokens, cut at <paramref name="column"/>, before it.</summary>
    private static LineToken[] Before(LineToken[] tokens, int column) =>
        [.. tokens.Where(t => t.Start < column).Select(t => t with { Length = Math.Min(t.Length, column - t.Start) })];

    /// <summary>The tokens, cut at <paramref name="column"/>, after it, moved to start at <paramref name="to"/> instead.</summary>
    private static LineToken[] After(LineToken[] tokens, int column, int to) =>
        [.. tokens.Where(t => t.Start + t.Length > column).Select(t =>
        {
            var start = Math.Max(t.Start, column);
            return new LineToken(start - column + to, t.Start + t.Length - start, t.Type);
        })];

    /// <summary>The line breaks in <paramref name="text"/> (\r\n, \n or \r, as the document counts them) and the length of its last line.</summary>
    private static (int Breaks, int LastLineLength) LineBreaks(ReadOnlySpan<char> text)
    {
        var breaks = 0;
        var lastLineStart = 0;
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '\n' || (text[i] == '\r' && (i + 1 == text.Length || text[i + 1] != '\n')))
            {
                breaks++;
                lastLineStart = i + 1;
            }
        }

        return (breaks, text.Length - lastLineStart);
    }

    protected override void ColorizeLine(DocumentLine line)
    {
        if (!_lines.TryGetValue(line.LineNumber - 1, out var tokens))
        {
            return;
        }

        // A long line (a minified file's) is drawn up to its cut at most: each token past it split the line's elements
        // for nothing, thousands a line.
        var drawn = line.Offset + Math.Min(line.Length, LongLineCutter.MaxDrawnToCaret);
        foreach (var token in tokens)
        {
            var start = line.Offset + token.Start;
            var end = Math.Min(drawn, start + token.Length);
            if (start >= end || Theme.Token(token.Type) is not { } brush)
            {
                continue;
            }

            if (Theme.IsBold(token.Type))
            {
                ChangeLinePart(start, end, element =>
                {
                    element.TextRunProperties.SetForegroundBrush(brush);
                    var typeface = element.TextRunProperties.Typeface;
                    element.TextRunProperties.SetTypeface(new Typeface(typeface.FontFamily, typeface.Style, FontWeight.Bold));
                });
                continue;
            }

            ChangeLinePart(start, end, element => element.TextRunProperties.SetForegroundBrush(brush));
        }
    }

    private static string[]? s_lastLegend;
    private static int[]? s_lastMap;

    /// <summary>
    /// Rewrites token types from a server's legend to the shell's (<see cref="TokenTypes"/>), by name; unknown types
    /// become -1 (uncolored). The C# host uses the shell's legend, so its data passes unchanged.
    /// </summary>
    public static int[] Remap(int[] data, string[] legend)
    {
        if (legend.AsSpan().SequenceEqual(TokenTypes.All))
        {
            return data;
        }

        var map = s_lastLegend == legend ? s_lastMap! : [.. legend.Select(name => Array.IndexOf(TokenTypes.All, name switch
        {
            "decorator" => "macro",
            "typeParameter" => "typeParameter",
            // FsAutoComplete's own types (M36): members as methods, modules as types, computation expressions as keywords.
            "member" => "method",
            "module" => "class",
            "cexpr" => "keyword",
            _ => name,
        }))];
        (s_lastLegend, s_lastMap) = (legend, map);
        var result = (int[])data.Clone();
        for (var i = 3; i < result.Length; i += 5)
        {
            result[i] = (uint)result[i] < (uint)map.Length ? map[result[i]] : -1;
        }

        return result;
    }

    private readonly record struct LineToken(int Start, int Length, int Type);
}
