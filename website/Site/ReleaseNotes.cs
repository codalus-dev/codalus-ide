using System.Text;
using System.Text.RegularExpressions;
using Markdig;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

namespace Codalus.Website.Site;

/// <summary>What one release has in it: its section of <c>CHANGELOG.md</c> as HTML, and the headline features.</summary>
/// <param name="Highlights">The first entries of its <b>New since …</b> list, for the home page.</param>
/// <param name="News">That list's entries without the fixes, which early sections have among them, for the Release history page.</param>
internal sealed record ReleaseNote(string Version, string Html, IReadOnlyList<ReleaseHighlight> Highlights, IReadOnlyList<ReleaseHighlight> News);

/// <summary>One headline feature of a release: its title, its first sentence, and its first link (the guide page about it).</summary>
internal sealed record ReleaseHighlight(string Title, string Summary, string? Link)
{
    public bool InGuide => Link?.StartsWith("docs/", StringComparison.Ordinal) == true;
}

/// <summary>
/// The released versions' notes, read from their <c>## X.Y.Z</c> sections of <c>CHANGELOG.md</c> when the site is built:
/// the newest stable release's for the What's new page and the home page, and each older one's for a page of its own
/// (<c>whats-new/1.3.0/</c>). A section newer than the stable release (the next version's) isn't released, so it has no page. A section's bold paragraphs (<c>**New since 1.2.0:**</c>) become its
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
    private (DateTime Stamp, IReadOnlyList<ReleaseNote> Notes, IReadOnlyList<string> Errors)? _cache;

    /// <summary>The newest stable release's notes, or <see langword="null"/> without one or without its section.</summary>
    public ReleaseNote? Latest => Load().Notes is [var first, ..] && first.Version == releases.Stable ? first : null;

    /// <summary>Every released version's notes, newest first: the stable release's and each older section's.</summary>
    public IReadOnlyList<ReleaseNote> All => Load().Notes;

    /// <summary>Links in the releases' sections that lead nowhere: the export fails with them.</summary>
    public IReadOnlyList<string> Errors => Load().Errors;

    /// <summary>A released version's notes, or <see langword="null"/> for a version without a released section.</summary>
    public ReleaseNote? For(string version) => All.FirstOrDefault(n => n.Version == version);

    /// <summary>The page of a version's notes: the What's new page for the newest, <c>whats-new/1.3.0/</c> for the others.</summary>
    public string PageOf(string version) => version == Latest?.Version ? Url : $"{Url}{version}/";

    private (IReadOnlyList<ReleaseNote> Notes, IReadOnlyList<string> Errors) Load()
    {
        var path = Path.Combine(options.RepoRoot, Source);
        var stamp = File.Exists(path) ? File.GetLastWriteTimeUtc(path) : default;
        lock (_lock)
        {
            if (_cache is not { } cache || cache.Stamp != stamp)
            {
                var errors = new List<string>();
                var notes = releases.Stable is { } stable && stamp != default ? ReadAll(File.ReadAllText(path), stable, errors) : [];
                cache = (stamp, notes, errors);
                _cache = cache;
            }

            return (cache.Notes, cache.Errors);
        }
    }

    /// <summary>The notes of the stable release and of every older <c>## X.Y.Z</c> section, newest first.</summary>
    internal List<ReleaseNote> ReadAll(string changelog, string stable, List<string> errors)
    {
        if (!Version.TryParse(stable, out var newest))
        {
            return [];
        }

        return VersionHeading().Matches(changelog)
            .Select(m => m.Groups["version"].Value)
            .Where(v => Version.TryParse(v, out var parsed) && parsed <= newest)
            .Distinct()
            .OrderByDescending(Version.Parse)
            .Select(v => Read(changelog, v, errors))
            .OfType<ReleaseNote>()
            .ToList();
    }

    internal ReleaseNote? Read(string changelog, string version, List<string> errors)
    {
        if (Section(changelog, version) is not { } section)
        {
            return null;
        }

        var page = version == releases.Stable ? Url : $"{Url}{version}/";
        var document = Markdown.Parse(BoldParagraphHeading().Replace(section, "## $1"), UserGuide.Pipeline);
        foreach (var link in document.Descendants<LinkInline>())
        {
            link.Url = guide.SiteLink(Source, page, link.Url ?? "", link.IsImage, errors);
        }

        var entries = Entries(document);
        return new ReleaseNote(
            version, document.ToHtml(UserGuide.Pipeline), entries.Take(HighlightCount).ToList(),
            entries.Where(e => !e.Title.StartsWith("Fixed", StringComparison.Ordinal)).ToList());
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
    private static List<ReleaseHighlight> Entries(MarkdownDocument document)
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

    /// <summary>A release's heading: <c>## 1.3.0</c>.</summary>
    [GeneratedRegex(@"^## (?<version>\d+\.\d+\.\d+)[ \t]*$", RegexOptions.Multiline)]
    private static partial Regex VersionHeading();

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
