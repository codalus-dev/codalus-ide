using System.Text.RegularExpressions;

namespace Codalus.Workbench.Ai.Rules;

/// <summary>A piece of a rules file that names something: a link's target, an import, or code.</summary>
/// <param name="Line">0-based.</param>
/// <param name="Column">0-based.</param>
internal sealed record AgentRulesSpan(AgentRulesSpanKind Kind, string Text, int Line, int Column);

internal enum AgentRulesSpanKind
{
    /// <summary>A Markdown link's or image's target.</summary>
    Link,

    /// <summary>An <c>@path</c> import, without the <c>@</c>.</summary>
    Import,

    /// <summary>Code in backticks.</summary>
    Code,

    /// <summary>A line of a fenced block of shell commands.</summary>
    Command,
}

/// <summary>Reads what a rules file names, line by line (Markdown as agents' files use it, not a whole parser).</summary>
internal static partial class AgentRulesText
{
    private static readonly HashSet<string> s_shells = new(StringComparer.OrdinalIgnoreCase) { "", "bash", "sh", "shell", "zsh", "console", "powershell", "pwsh", "ps1", "cmd", "bat" };

    [GeneratedRegex(@"(?<ticks>`+)(?<code>.+?)(?<!`)\k<ticks>(?!`)", RegexOptions.CultureInvariant)]
    private static partial Regex InlineCode();

    [GeneratedRegex(@"\]\(\s*<?(?<target>[^)\s>]+)>?(?:\s+[""'][^)]*)?\)", RegexOptions.CultureInvariant)]
    private static partial Regex Link();

    [GeneratedRegex(@"(?<=^|\s)@(?<path>[^\s`]*[^\s`.,;:!?)\]])", RegexOptions.CultureInvariant)]
    private static partial Regex Import();

    public static IEnumerable<AgentRulesSpan> Read(string text)
    {
        string? fence = null;
        var shell = false;
        var comment = false;
        var lines = text.Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i].TrimEnd('\r');
            var trimmed = line.TrimStart();
            if (fence is not null)
            {
                if (trimmed.StartsWith(fence, StringComparison.Ordinal) && trimmed.Trim(fence[0], ' ').Length == 0)
                {
                    fence = null;
                }
                else if (shell && trimmed.Length > 0)
                {
                    yield return new(AgentRulesSpanKind.Command, trimmed, i, line.Length - trimmed.Length);
                }

                continue;
            }

            if (!comment && (trimmed.StartsWith("```", StringComparison.Ordinal) || trimmed.StartsWith("~~~", StringComparison.Ordinal)))
            {
                var length = trimmed.TakeWhile(c => c == trimmed[0]).Count();
                fence = trimmed[..length];
                shell = s_shells.Contains(trimmed[length..].Trim().Split(' ')[0]);
                continue;
            }

            // Comments (whole lines of them) aren't instructions.
            if (comment || trimmed.StartsWith("<!--", StringComparison.Ordinal))
            {
                comment = !trimmed.Contains("-->", StringComparison.Ordinal);
                continue;
            }

            var rest = line.ToCharArray();
            foreach (Match code in InlineCode().Matches(line))
            {
                var inner = code.Groups["code"];
                yield return new(AgentRulesSpanKind.Code, inner.Value, i, inner.Index);
                Array.Fill(rest, '`', code.Index, code.Length); // code has neither links nor imports
            }

            var prose = new string(rest);
            foreach (Match link in Link().Matches(prose))
            {
                yield return new(AgentRulesSpanKind.Link, link.Groups["target"].Value, i, link.Groups["target"].Index);
            }

            foreach (Match import in Import().Matches(prose))
            {
                yield return new(AgentRulesSpanKind.Import, import.Groups["path"].Value, i, import.Groups["path"].Index);
            }
        }
    }
}
