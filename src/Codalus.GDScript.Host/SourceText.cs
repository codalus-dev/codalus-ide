using System.Collections.Concurrent;
using Codalus.LanguageServices.Protocol;
using LspRange = Codalus.LanguageServices.Protocol.Range;

namespace Codalus.GDScript.Host;

/// <summary>A file's text with its line starts, for LSP positions (UTF-16 code units, as the parser's offsets).</summary>
internal sealed class SourceText
{
    private int[]? _lineStarts;

    public SourceText(string text) => Text = text;

    public string Text { get; }

    public int Length => Text.Length;

    public int[] LineStarts => _lineStarts ??= ComputeLineStarts(Text);

    public int LineCount => LineStarts.Length;

    public int OffsetAt(Position position)
    {
        var starts = LineStarts;
        if (position.Line >= starts.Length)
        {
            return Text.Length;
        }

        var lineStart = starts[Math.Max(0, position.Line)];
        var lineEnd = position.Line + 1 < starts.Length ? starts[position.Line + 1] : Text.Length;
        return Math.Min(lineStart + Math.Max(0, position.Character), lineEnd);
    }

    public Position PositionAt(int offset)
    {
        offset = Math.Clamp(offset, 0, Text.Length);
        var starts = LineStarts;
        var line = Array.BinarySearch(starts, offset);
        if (line < 0)
        {
            line = ~line - 1;
        }

        return new Position(line, offset - starts[line]);
    }

    public LspRange RangeOf(int start, int end) => new(PositionAt(start), PositionAt(Math.Max(start, end)));

    /// <summary>The 0-based line's text, without its line break.</summary>
    public string Line(int line)
    {
        var starts = LineStarts;
        if (line < 0 || line >= starts.Length)
        {
            return string.Empty;
        }

        var start = starts[line];
        var end = line + 1 < starts.Length ? starts[line + 1] : Text.Length;
        while (end > start && Text[end - 1] is '\n' or '\r')
        {
            end--;
        }

        return Text[start..end];
    }

    /// <summary>The offset just after the 0-based line's text (before its line break).</summary>
    public int LineEnd(int line) => LineStarts[line] + Line(line).Length;

    private static int[] ComputeLineStarts(string text)
    {
        var starts = new List<int> { 0 };
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '\n')
            {
                starts.Add(i + 1);
            }
        }

        return [.. starts];
    }
}

/// <summary>An open document: its text and version, changed by the client's edits.</summary>
internal sealed class OpenDocument(string uri, string path, string text, int version)
{
    private readonly Lock _gate = new();

    public string Uri { get; } = uri;

    public string Path { get; } = path;

    public SourceText Text { get; private set; } = new(text);

    public int Version { get; private set; } = version;

    public (SourceText Text, int Version) Snapshot
    {
        get
        {
            lock (_gate)
            {
                return (Text, Version);
            }
        }
    }

    public void Apply(int version, TextDocumentContentChangeEvent[] changes)
    {
        lock (_gate)
        {
            var text = Text;
            foreach (var change in changes)
            {
                if (change.Range is not { } range)
                {
                    text = new SourceText(change.Text);
                    continue;
                }

                var start = text.OffsetAt(range.Start);
                var end = Math.Max(start, text.OffsetAt(range.End));
                text = new SourceText(string.Concat(text.Text.AsSpan(0, start), change.Text, text.Text.AsSpan(end)));
            }

            Text = text;
            Version = version;
        }
    }
}

/// <summary>The open documents, by URI and by full path.</summary>
internal sealed class OpenDocuments
{
    private readonly ConcurrentDictionary<string, OpenDocument> _byUri = new(StringComparer.Ordinal);

    public OpenDocument? Open(TextDocumentItem item)
    {
        if (DocumentUris.ToPath(item.Uri) is not { } path)
        {
            return null;
        }

        var document = new OpenDocument(item.Uri, System.IO.Path.GetFullPath(path), item.Text, item.Version);
        _byUri[item.Uri] = document;
        return document;
    }

    public OpenDocument? Get(string uri) => _byUri.GetValueOrDefault(uri);

    public OpenDocument? Close(string uri) => _byUri.TryRemove(uri, out var document) ? document : null;

    public OpenDocument? ByPath(string path) => _byUri.Values.FirstOrDefault(d => Paths.Same(d.Path, path));

    public IReadOnlyCollection<OpenDocument> All => [.. _byUri.Values];
}

/// <summary>Path comparisons with the platform's case rules.</summary>
internal static class Paths
{
    public static StringComparer Comparer { get; } = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    public static StringComparison Comparison { get; } = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    public static bool Same(string a, string b) => string.Equals(a, b, Comparison);

    /// <summary>Whether <paramref name="path"/> is <paramref name="folder"/> or under it.</summary>
    public static bool IsUnder(string path, string folder)
    {
        folder = System.IO.Path.TrimEndingDirectorySeparator(folder);
        return path.StartsWith(folder, Comparison)
               && (path.Length == folder.Length || path[folder.Length] == System.IO.Path.DirectorySeparatorChar || path[folder.Length] == System.IO.Path.AltDirectorySeparatorChar);
    }
}
