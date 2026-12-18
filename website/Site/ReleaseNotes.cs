using System.Text;
using System.Text.RegularExpressions;
using Markdig;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

namespace Codalus.Website.Site;

/// <summary>What one release has in it: its section of <c>CHANGELOG.md</c> as HTML, and the headline features.</summary>
/// <param name="Highlights">The first entries of its <b>New since …</b> list, for the home page.</param>
internal sealed record ReleaseNote(string Version, string Html, IReadOnlyList<ReleaseHighlight> Highlights);

/// <summary>One headline feature of a release: its title, its first sentence, and its first link (the guide page about it).</summary>
internal sealed record ReleaseHighlight(string Title, string Summary, string? Link)
{
    public bool InGuide => Link?.StartsWith("docs/", StringComparison.Ordinal) == true;
}

/// <summary>
/// The newest stable release's notes, read from its <c>## X.Y.Z</c> section of <c>CHANGELOG.md</c> when the site is built,
/// for the What's new page and the home page. A section's bold paragraphs (<c>**New since 1.2.0:**</c>) become its
/// headings, and its links lead where a guide page's do: the guide on the site, other files on GitHub.
/// </summary>
internal sealed partial class ReleaseNotes(SiteOptions options, Releases releases, UserGuide guide)
{
    /// <summary>The page the notes are on, relative to the site's base.</summary>
    public const string Url = "whats-new/";

    private const string Source = "CHANGELOG.md";

    /// <summary>The most the home page shows.</summary>
    internal const int HighlightCount = 6;

    internal const int SummaryLength = 240;

    private readonly Lock _lock = new();
    private (DateTime Stamp, ReleaseNote? Note, IReadOnlyList<string> Errors)? _cache;

    /// <summary>The newest stable release's notes, or <see langword="null"/> without one or without its section.</summary>
    public ReleaseNote? Latest => Load().Note;

    /// <summary>Links in the release's section that lead nowhere: the export fails with them.</summary>
    public IReadOnlyList<string> Errors => Load().Errors;

    private (ReleaseNote? Note, IReadOnlyList<string> Errors) Load()
    {
        var path = Path.Combine(options.RepoRoot, Source);
        var stamp = File.Exists(path) ? File.GetLastWriteTimeUtc(path) : default;
        lock (_lock)
        {
            if (_cache is not { } cache || cache.Stamp != stamp)
            {
                var errors = new List<string>();
                var note = releases.Stable is { } version && stamp != default ? Read(File.ReadAllText(path), version, errors) : null;
                cache = (stamp, note, errors);
                _cache = cache;
            }

            return (cache.Note, cache.Errors);
        }
    }

    internal ReleaseNote? Read(string changelog, string version, List<string> errors)
    {
        if (Section(changelog, version) is not { } section)
        {
            return null;
        }

        var document = Markdown.Parse(BoldParagraphHeading().Replace(section, "## $1"), UserGuide.Pipeline);
        foreach (var link in document.Descendants<LinkInline>())
        {
            link.Url = guide.SiteLink(Source, Url, link.Url ?? "", link.IsImage, errors);
        }

        return new ReleaseNote(version, document.ToHtml(UserGuide.Pipeline), Highlights(document));
    }

    /// <summary>The text under <c>## version</c>, up to the next release's heading.</summary>
    internal static string? Section(string changelog, string version)
    {
        var lines = changelog.ReplaceLineEndings("\n").Split('\n');
        var start = Array.FindIndex(lines, l => l.TrimEnd() == "## " + version);
        if (start < 0)
        {
            return null;
        }

        var end = Array.FindIndex(lines, start + 1, l => l.StartsWith("## ", StringComparison.Ordinal));
        return string.Join('\n', lines[(start + 1)..(end < 0 ? lines.Length : end)]).Trim();
    }

    /// <summary>The entries of the list under the first <b>New…</b> heading, else of the section's first list.</summary>
    private static List<ReleaseHighlight> Highlights(MarkdownDocument document)
    {
        ListBlock? list = null;
        var underNew = false;
        foreach (var block in document)
        {
            if (block is HeadingBlock heading)
            {
                underNew = UserGuide.InlineText(heading.Inline).StartsWith("New", StringComparison.OrdinalIgnoreCase);
            }
            else if (block is ListBlock found)
            {
                if (underNew)
                {
                    list = found;
                    break;
                }

                list ??= found;
            }
        }

        return list is null
            ? []
            : list.OfType<ListItemBlock>()
                .Select(item => item.OfType<ParagraphBlock>().FirstOrDefault() is { Inline: { } inline } ? Highlight(inline) : null)
                .OfType<ReleaseHighlight>()
                .Take(HighlightCount)
                .ToList();
    }

    /// <summary>
    /// An entry reads <c>**Title** ([user guide](…), [#1](…)): what it does.</c>: the title is its first bold text, the
    /// summary the first sentence after the colon that ends the links, and the link its first one.
    /// </summary>
    private static ReleaseHighlight? Highlight(ContainerInline paragraph)
    {
        if (paragraph.FirstChild is not EmphasisInline { DelimiterCount: 2 } strong)
        {
            return null;
        }

        var link = paragraph.Descendants<LinkInline>().FirstOrDefault()?.Url;
        var text = new StringBuilder();
        var afterColon = false;
        for (var inline = strong.NextSibling; inline is not null; inline = inline.NextSibling)
        {
            var part = Text(inline);
            if (!afterColon)
            {
                var colon = inline is LiteralInline ? part.IndexOf(':') : -1;
                if (colon < 0)
                {
                    continue;
                }

                afterColon = true;
                part = part[(colon + 1)..];
            }

            text.Append(part);
        }

        return new ReleaseHighlight(UserGuide.InlineText(strong), Summary(UserGuide.Collapse(text.ToString())), link);
    }

    /// <summary>
    /// The first sentence without its asides (in parentheses, or between dashes), cut at a word under
    /// <see cref="SummaryLength"/> characters.
    /// </summary>
    internal static string Summary(string text)
    {
        text = Aside().Replace(text, "");
        var sentence = SentenceEnd().Match(text) is { Success: true } end ? text[..end.Index] : text;
        sentence = sentence.Trim();
        if (sentence.Length > 0)
        {
            sentence = char.ToUpperInvariant(sentence[0]) + sentence[1..];
        }

        if (sentence.Length <= SummaryLength)
        {
            return sentence;
        }

        var cut = sentence.LastIndexOf(' ', SummaryLength - 1);
        return sentence[..(cut > 0 ? cut : SummaryLength)].TrimEnd(',', ';', ':', ' ', '(') + "…";
    }

    private static string Text(Inline inline) => inline switch
    {
        LiteralInline literal => literal.Content.ToString(),
        CodeInline code => code.Content,
        LineBreakInline => " ",
        ContainerInline container => UserGuide.InlineText(container),
        _ => "",
    };

    /// <summary>A paragraph that is only bold text ending with a colon: <c>**New since 1.2.0:**</c>.</summary>
    [GeneratedRegex(@"^\*\*([^*\n]+?):\*\*[ \t]*$", RegexOptions.Multiline)]
    private static partial Regex BoldParagraphHeading();

    /// <summary>An aside: <c> (a TFVC server workspace's file)</c> or <c> — the right side of a diff, … —</c>.</summary>
    [GeneratedRegex(@"\s*\([^()]*\)|\s+—[^—]*—(?=\s)")]
    private static partial Regex Aside();

    /// <summary>A sentence's end: a full stop followed by a space and a capital letter or a digit.</summary>
    [GeneratedRegex(@"(?<=[.!?])\s+(?=[\p{Lu}\d`])")]
    private static partial Regex SentenceEnd();
}
