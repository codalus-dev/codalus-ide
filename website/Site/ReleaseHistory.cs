namespace Codalus.Website.Site;

/// <summary>A minor version with its updates: <c>1.5.0</c> and <c>1.5.1</c> are 1.5's.</summary>
/// <param name="Name">The version without its patch number (<c>1.5</c>).</param>
/// <param name="First">The minor release itself (<c>1.5.0</c>), which has its new features.</param>
/// <param name="Updates">Its patch releases, newest first.</param>
/// <param name="Showcase">Its major features with their pictures, or none before 1.0.</param>
internal sealed record MinorRelease(string Name, ReleaseNote First, IReadOnlyList<ReleaseNote> Updates, ReleaseShowcase? Showcase)
{
    /// <summary>Its section's id on the Release history page.</summary>
    public string Id => "v" + Name;

    public bool IsPreview => Name.StartsWith("0.", StringComparison.Ordinal);
}

/// <summary>
/// The Release history page (<c>release-history/</c>, in the menu): every released minor version, newest first, with its
/// showcase (<see cref="Showcases"/>) or, for one that has none, its new features in words from <c>CHANGELOG.md</c>. Each
/// leads to the version's own page. It's all read from the two, so a release adds itself.
/// </summary>
internal static class ReleaseHistory
{
    /// <summary>The page, relative to the site's base.</summary>
    public const string Url = "release-history/";

    /// <summary>The first previews' news: their sections aren't lists that start with what's new.</summary>
    private static readonly Dictionary<string, string> s_firstPreviews = new(StringComparer.Ordinal)
    {
        ["0.2.0"] = "Remote development · Plugin API 1.0 · Fonts and colors, keyboard schemes and imported settings · A start window",
        ["0.1.0"] = "The first preview: the editor, the project system, NuGet, build and run, debugging, testing, Git, the terminal and C# Interactive",
    };

    /// <summary>What a version before 1.0 brought, in a line: the titles of its first new features.</summary>
    public static string InALine(ReleaseNote note) =>
        s_firstPreviews.TryGetValue(note.Version, out var line) ? line
        : note.News.Count == 0 ? "Fixes"
        : string.Join(" · ", note.News.Take(PreviewTitles).Select(n => n.Title.TrimEnd('.', ':')));

    private const int PreviewTitles = 4;

    /// <param name="notes">Every released version's notes, newest first (<see cref="ReleaseNotes.All"/>).</param>
    public static IReadOnlyList<MinorRelease> Of(IReadOnlyList<ReleaseNote> notes) =>
        notes.GroupBy(n => n.Version[..n.Version.LastIndexOf('.')], StringComparer.Ordinal)
            .Select(minor => new MinorRelease(minor.Key, minor.Last(), minor.SkipLast(1).ToList(), Showcases.For(minor.Key + ".0")))
            .ToList();
}
