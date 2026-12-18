using System.Text;
using Codalus.LanguageServices.Protocol;

namespace Codalus.GDScript.Host.Features;

/// <summary>
/// Format Document for GDScript, whitespace only: every indentation in the file's own style (tabs or spaces, whichever
/// most of its lines use, else the editor's), no trailing whitespace, one final newline. Text in multi-line strings is
/// left as it is. The result is checked token by token against the original (Godot's tokenizer, indentation included):
/// if it would read differently, nothing is changed.
/// </summary>
internal static class FormattingFeature
{
    public static TextEdit[] Format(SourceText text, FormattingOptions options)
    {
        var source = text.Text;
        var tabSize = Math.Max(1, options.TabSize);
        var lines = SplitLines(source);
        var inString = StringLines(lines);
        var useTabs = UseTabs(lines, inString, options);

        var formatted = new string[lines.Count];
        for (var i = 0; i < lines.Count; i++)
        {
            var (content, _) = lines[i];
            if (inString[i].Starts)
            {
                formatted[i] = inString[i].Ends ? content : TrimEnd(content); // text of a string: as it is
                continue;
            }

            var line = inString[i].Ends ? content : TrimEnd(content);
            var indent = 0;
            while (indent < line.Length && line[indent] is ' ' or '\t')
            {
                indent++;
            }

            if (indent == line.Length)
            {
                formatted[i] = inString[i].Ends ? line : string.Empty;
                continue;
            }

            formatted[i] = Reindent(line[..indent], tabSize, useTabs) is { } newIndent ? newIndent + line[indent..] : line;
        }

        // One final newline: trailing empty lines go.
        var last = lines.Count - 1;
        while (last > 0 && formatted[last].Length == 0 && !inString[last].Starts)
        {
            last--;
        }

        var newline = source.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var result = new StringBuilder();
        for (var i = 0; i <= last; i++)
        {
            result.Append(formatted[i]).Append(i < last ? lines[i].LineBreak : newline);
        }

        var output = last == 0 && formatted[0].Length == 0 ? string.Empty : result.ToString();
        if (output == source || !SameTokens(source, output, tabSize))
        {
            return [];
        }

        return Edits(text, lines, formatted, last, output);
    }

    private static TextEdit[] Edits(SourceText text, List<(string Content, string LineBreak)> lines, string[] formatted, int last, string output)
    {
        var edits = new List<TextEdit>();
        var offset = 0;
        for (var i = 0; i <= last && i < lines.Count; i++)
        {
            if (formatted[i] != lines[i].Content)
            {
                edits.Add(new TextEdit(text.RangeOf(offset, offset + lines[i].Content.Length), formatted[i]));
            }

            offset += lines[i].Content.Length + lines[i].LineBreak.Length;
        }

        // The end: what follows the last line's text becomes one newline.
        var lastEnd = text.LineStarts[Math.Min(last, text.LineCount - 1)] + lines[last].Content.Length;
        var tail = text.Text[lastEnd..];
        var newTail = output.Length == 0 ? string.Empty : output[(output.Length - (output.EndsWith("\r\n", StringComparison.Ordinal) ? 2 : 1))..];
        if (tail != newTail)
        {
            edits.Add(new TextEdit(text.RangeOf(lastEnd, text.Length), newTail));
        }

        return [.. edits];
    }

    private static string TrimEnd(string line) => line.TrimEnd(' ', '\t');

    /// <summary>An indentation in the file's style, as wide as it was; null when it can't be (spaces that aren't whole tabs).</summary>
    private static string? Reindent(string indent, int tabSize, bool useTabs)
    {
        var width = 0;
        foreach (var c in indent)
        {
            width += c == '\t' ? tabSize : 1;
        }

        if (!useTabs)
        {
            return new string(' ', width);
        }

        return width % tabSize == 0 ? new string('\t', width / tabSize) : null;
    }

    private static bool UseTabs(List<(string Content, string LineBreak)> lines, (bool Starts, bool Ends)[] inString, FormattingOptions options)
    {
        int tabs = 0, spaces = 0;
        for (var i = 0; i < lines.Count; i++)
        {
            var content = lines[i].Content;
            if (inString[i].Starts || content.Length == 0 || content.Trim().Length == 0)
            {
                continue;
            }

            if (content[0] == '\t')
            {
                tabs++;
            }
            else if (content[0] == ' ')
            {
                spaces++;
            }
        }

        return tabs == spaces ? !options.InsertSpaces : tabs > spaces;
    }

    private static List<(string Content, string LineBreak)> SplitLines(string source)
    {
        var lines = new List<(string, string)>();
        var start = 0;
        for (var i = 0; i < source.Length; i++)
        {
            if (source[i] == '\n')
            {
                var end = i > start && source[i - 1] == '\r' ? i - 1 : i;
                lines.Add((source[start..end], source[end..(i + 1)]));
                start = i + 1;
            }
        }

        lines.Add((source[start..], string.Empty));
        return lines;
    }

    /// <summary>For each line, whether it starts in a multi-line string, and whether it ends in one.</summary>
    private static (bool Starts, bool Ends)[] StringLines(List<(string Content, string LineBreak)> lines)
    {
        var result = new (bool, bool)[lines.Count];
        var open = '\0';
        for (var i = 0; i < lines.Count; i++)
        {
            var starts = open != '\0';
            open = OpenQuoteAtEnd(lines[i].Content, open);
            result[i] = (starts, open != '\0');
        }

        return result;
    }

    private static char OpenQuoteAtEnd(string line, char open)
    {
        var i = 0;
        while (i < line.Length)
        {
            var c = line[i];
            if (open != '\0')
            {
                if (c == '\\')
                {
                    i += 2;
                    continue;
                }

                if (c == open && i + 2 < line.Length && line[i + 1] == open && line[i + 2] == open)
                {
                    open = '\0';
                    i += 3;
                    continue;
                }

                i++;
                continue;
            }

            if (c == '#')
            {
                return '\0';
            }

            if (c is '"' or '\'')
            {
                if (i + 2 < line.Length && line[i + 1] == c && line[i + 2] == c)
                {
                    open = c;
                    i += 3;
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

        return open;
    }

    /// <summary>Whether both texts are the same tokens (indentation included), the formatted one with no more errors.</summary>
    private static bool SameTokens(string before, string after, int tabSize)
    {
        var (oldTokens, oldErrors) = Tokens(before, tabSize);
        var (newTokens, newErrors) = Tokens(after, tabSize);
        return newErrors <= oldErrors && oldTokens.SequenceEqual(newTokens);
    }

    private static (List<string> Tokens, int Errors) Tokens(string source, int tabSize)
    {
        var tokenizer = new GDScriptTokenizer { TabSize = tabSize };
        tokenizer.SetSourceCode(source);
        var tokens = new List<string>();
        var errors = 0;
        var depth = 0;
        for (var guard = 0; guard < 1_000_000; guard++)
        {
            var token = tokenizer.Scan();
            switch (token.Type)
            {
                case TokenType.Eof:
                    return (tokens, errors);
                case TokenType.Error:
                    errors++;
                    continue;
                case TokenType.ParenthesisOpen or TokenType.BracketOpen or TokenType.BraceOpen:
                    tokenizer.SetMultilineMode(++depth > 0);
                    break;
                case TokenType.ParenthesisClose or TokenType.BracketClose or TokenType.BraceClose:
                    depth = Math.Max(0, depth - 1);
                    tokenizer.SetMultilineMode(depth > 0);
                    break;
            }

            tokens.Add(token.Type + ":" + token.Literal.ToString());
        }

        return (tokens, errors);
    }
}
