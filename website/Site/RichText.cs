using System.Net;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Components;

namespace Codalus.Website.Site;

/// <summary>A line of the site's own text with <c>**bold**</c> and <c>`code`</c> in it (<see cref="ShowcaseFeature"/>), as HTML.</summary>
internal static partial class RichText
{
    public static MarkupString Html(string text) =>
        new(Code().Replace(Bold().Replace(WebUtility.HtmlEncode(text), "<strong>$1</strong>"), "<code>$1</code>"));

    [GeneratedRegex(@"\*\*(.+?)\*\*")]
    private static partial Regex Bold();

    [GeneratedRegex("`(.+?)`")]
    private static partial Regex Code();
}
