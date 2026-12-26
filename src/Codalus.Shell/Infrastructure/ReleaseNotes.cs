using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Codalus.Shell.Infrastructure;

/// <summary>One headline of a release: its bold title and the first sentence after it, as plain text.</summary>
public sealed record ReleaseHeadline(string Title, string Summary);

/// <summary>
/// A release's notes: its version, its headlines (the <b>New since …</b> list), the version they are from and its section
/// as Markdown. A patch release's notes have no such list, so it shows its minor release's, whose section follows its own.
/// </summary>
public sealed record ReleaseNotesSection(string Version, IReadOnlyList<ReleaseHeadline> Headlines, string HeadlinesVersion, string Markdown)
{
    /// <summary>The headlines' version as the Start page names it: <c>1.4</c> for 1.4.0 and its patches, <c>1.4.1</c> for a patch with headlines of its own.</summary>
    public string ShortVersion => HeadlinesVersion.EndsWith(".0", StringComparison.Ordinal) ? HeadlinesVersion[..^2] : HeadlinesVersion;
}

/// <summary>
/// The release notes the shell carries (the Start page's What's new, Help → What's New before an update has brought
/// any): <c>CHANGELOG.md</c>, compiled in when the shell is built (<c>Codalus.Shell.CHANGELOG.md</c>). The section shown is
/// the newest at or below the running version, below it for a nightly, so a nightly of the next version shows the last release's.
/// </summary>
public static partial class ReleaseNotes
{
    private const string Resource = "Codalus.Shell.CHANGELOG.md";
    private const string Repository = "https://github.com/codalus-dev/codalus-ide/blob/master/";
    private const int SummaryLength = 140;

    private static readonly Lazy<string?> s_changelog = new(() =>
    {
        using var stream = typeof(ReleaseNotes).Assembly.GetManifestResourceStream(Resource);
        if (stream is null)
        {
            return null;
        }

        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    });

    /// <summary>The notes for <paramref name="version"/> from the compiled-in changelog, or null without a section for it.</summary>
    public static ReleaseNotesSection? ForVersion(string version) => s_changelog.Value is { } changelog ? Read(changelog, version) : null;

    /// <summary>
    /// The newest section of <paramref name="changelog"/> at or below <paramref name="version"/>; below it for a prerelease
    /// (a nightly of 1.5.0 shows 1.4.0's: the 1.5.0 section is still being written).
    /// </summary>
    public static ReleaseNotesSection? Read(string changelog, string version)
    {
        if (!TryParse(version, out var running))
        {
            return null;
        }

        var prerelease = version.Split('+')[0].Contains('-', StringComparison.Ordinal);

        var text = changelog.Replace("\r\n", "\n", StringComparison.Ordinal);
        var headings = SectionHeading().Matches(text);
        Match? best = null;
        Version? bestVersion = null;
        foreach (Match heading in headings)
        {
            if (TryParse(heading.Groups[1].Value, out var candidate) && (prerelease ? candidate < running : candidate <= running) && (bestVersion is null || candidate > bestVersion))
            {
                best = heading;
                bestVersion = candidate;
            }
        }

        if (best is null)
        {
            return null;
        }

        var newest = best.Groups[1].Value;
        var section = Section(best);
        var headlines = Headlines(section);
        var headlinesVersion = newest;
        var markdown = new StringBuilder(section);

        // A patch without a New list: its minor release's sections below it, down to the one that has one.
        for (var below = Next(best); headlines.Count == 0 && below is not null; below = Next(below))
        {
            if (!TryParse(below.Groups[1].Value, out var older) || (older.Major, older.Minor) != (bestVersion!.Major, bestVersion.Minor))
            {
                break;
            }

            section = Section(below);
            headlines = Headlines(section);
            headlinesVersion = below.Groups[1].Value;
            markdown.Append("\n\n## ").Append(headlinesVersion).Append("\n\n").Append(section);
        }

        // Nothing with headlines: the notes are this version's own.
        return headlines.Count == 0
            ? new ReleaseNotesSection(newest, headlines, newest, Section(best))
            : new ReleaseNotesSection(newest, headlines, headlinesVersion, markdown.ToString());

        Match? Next(Match heading) => headings.FirstOrDefault(h => h.Index > heading.Index);
        string Section(Match heading) => text[(heading.Index + heading.Length)..(Next(heading)?.Index ?? text.Length)].Trim('\n');
    }

    /// <summary>
    /// The entries of the section's first bold paragraph's list (<c>**New since 1.3.0:**</c>), each <c>- **Title**
    /// (links): text</c> or <c>- **Title:** text</c>; empty when the section has none.
    /// </summary>
    public static IReadOnlyList<ReleaseHeadline> Headlines(string section)
    {
        var result = new List<ReleaseHeadline>();
        var inNew = false;
        foreach (var line in section.Split('\n'))
        {
            if (line.StartsWith("**", StringComparison.Ordinal))
            {
                if (inNew)
                {
                    break; // the next bold paragraph: Fixed and changed
                }

                inNew = line.StartsWith("**New", StringComparison.Ordinal);
                continue;
            }

            if (inNew && Entry().Match(line) is { Success: true } entry)
            {
                result.Add(new ReleaseHeadline(PlainText(entry.Groups[1].Value).TrimEnd(':', ' '), Summary(entry.Groups[2].Value)));
            }
        }

        return result;
    }

    /// <summary>
    /// The section as a page of its own: a title, and its links to the repository's files made absolute (the Markdown
    /// preview opens web links only).
    /// </summary>
    public static string AsPage(ReleaseNotesSection notes, string title) =>
        $"# {title}\n\n" + RelativeLink().Replace(notes.Markdown, m => $"]({Repository}{m.Groups[1].Value})");

    /// <summary>The first sentence of an entry's text, without its leading links and its Markdown, at most 140 characters.</summary>
    private static string Summary(string rest)
    {
        var text = rest.TrimStart();
        if (text.StartsWith('('))
        {
            // The links after the title: ([user guide](…), [#676](…)), balanced.
            var depth = 0;
            for (var i = 0; i < text.Length; i++)
            {
                depth += text[i] switch { '(' => 1, ')' => -1, _ => 0 };
                if (depth == 0)
                {
                    text = text[(i + 1)..];
                    break;
                }
            }
        }

        text = PlainText(text.TrimStart(':', ' '));
        var end = SentenceEnd().Match(text);
        if (end.Success)
        {
            text = text[..(end.Index + 1)];
        }

        if (text.Length > SummaryLength)
        {
            var cut = text.LastIndexOf(' ', SummaryLength - 1);
            text = text[..(cut > 40 ? cut : SummaryLength - 1)].TrimEnd(',', ';', ':') + "…";
        }

        return text.Length > 0 ? char.ToUpper(text[0], CultureInfo.InvariantCulture) + text[1..] : text;
    }

    /// <summary>Markdown's links, bold, italics and code marks taken out, the text kept.</summary>
    private static string PlainText(string markdown)
    {
        var text = MarkdownLink().Replace(markdown, "$1");
        text = text.Replace("**", string.Empty, StringComparison.Ordinal).Replace("`", string.Empty, StringComparison.Ordinal);
        return text.Trim();
    }

    private static bool TryParse(string version, out Version parsed)
    {
        var core = version.Split('-', '+')[0];
        if (System.Version.TryParse(core, out var v) && v.Build >= 0)
        {
            parsed = new Version(v.Major, v.Minor, v.Build);
            return true;
        }

        parsed = new Version();
        return false;
    }

    [GeneratedRegex(@"^## (\d+\.\d+\.\d+)[ \t]*$", RegexOptions.Multiline)]
    private static partial Regex SectionHeading();

    [GeneratedRegex(@"^- \*\*(.+?)\*\*(.*)$")]
    private static partial Regex Entry();

    [GeneratedRegex(@"\[([^\]]*)\]\([^)]*\)")]
    private static partial Regex MarkdownLink();

    [GeneratedRegex(@"\.(?=\s|$)")]
    private static partial Regex SentenceEnd();

    [GeneratedRegex(@"\]\((?!https?://|mailto:|#)([^)\s]+)\)")]
    private static partial Regex RelativeLink();
}
