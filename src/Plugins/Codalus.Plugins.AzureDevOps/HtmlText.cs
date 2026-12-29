using System.Net;
using System.Text.RegularExpressions;

namespace Codalus.Plugins.AzureDevOps;

/// <summary>The text of a work item's HTML fields: lines and list items kept, everything else dropped.</summary>
internal static partial class HtmlText
{
    public static string? ToPlainText(string? html)
    {
        if (string.IsNullOrWhiteSpace(html))
        {
            return null;
        }

        var text = Hidden().Replace(html, string.Empty);
        text = Whitespace().Replace(text, " ");
        text = ListItem().Replace(text, "\n- ");
        text = LineBreak().Replace(text, "\n");
        text = WebUtility.HtmlDecode(Tag().Replace(text, string.Empty)).Replace('\u00A0', ' ');
        var lines = text.Split('\n').Select(l => l.Trim());
        text = BlankLines().Replace(string.Join('\n', lines), "\n\n").Trim();
        return text.Length == 0 ? null : text;
    }

    [GeneratedRegex(@"<!--.*?-->|<(script|style)\b.*?</\1\s*>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex Hidden();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();

    [GeneratedRegex(@"<li\b[^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex ListItem();

    [GeneratedRegex(@"<br\b[^>]*>|</?(p|div|ul|ol|h[1-6]|tr|pre|table|blockquote)\b[^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex LineBreak();

    [GeneratedRegex(@"</?[a-z][^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex Tag();

    [GeneratedRegex(@"\n{3,}")]
    private static partial Regex BlankLines();
}
