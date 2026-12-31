using Codalus.Workbench.Git;

namespace Codalus.Workbench.Testing;

/// <summary>A project as a mutation run needs to know it.</summary>
/// <param name="References">The files of the projects it references itself: the tool changes no others.</param>
public sealed record MutationProject(string Path, bool IsTest, bool TestingPlatform, IReadOnlyList<string> References);

/// <summary>What the code is compared with when a run checks only your changes.</summary>
/// <param name="Commit">The commit where your work began, which the tool gets: a branch moves, and has others' changes.</param>
/// <param name="Name">The branch it was found by, or null for the last commit.</param>
/// <param name="Changed">The full paths of the files changed since, uncommitted and new ones too.</param>
public sealed record MutationBase(string Commit, string? Name, IReadOnlyList<string> Changed)
{
    private static readonly string[] s_branches = ["origin/HEAD", "origin/develop", "origin/main", "origin/master", "develop", "main", "master"];

    /// <summary>
    /// Where the current branch's work began: the newest commit it shares with the repository's main branches (the remote's
    /// default one, and <c>develop</c>, <c>main</c> or <c>master</c>). With nothing but uncommitted work, or no such branch,
    /// it's the last commit. Null when the folder is in no repository, or one without a commit.
    /// </summary>
    public static async Task<MutationBase?> FindAsync(GitService git, string folder, CancellationToken cancellationToken)
    {
        async Task<string?> Read(params string[] arguments)
        {
            var (exit, output, _) = await git.RunAsync(folder, arguments, cancellationToken, check: false, readOnly: true).ConfigureAwait(false);
            return exit == 0 ? output.Trim() : null;
        }

        // The way up, not the full path: git resolves links in that one (macOS's temp folder), and the projects' paths don't.
        if (await Read("rev-parse", "--show-cdup").ConfigureAwait(false) is not { } up || await Read("rev-parse", "--verify", "-q", "HEAD").ConfigureAwait(false) is not { Length: > 0 } head)
        {
            return null;
        }

        var current = await Read("symbolic-ref", "--short", "-q", "HEAD").ConfigureAwait(false);
        var (commit, name, ahead) = (head, (string?)null, int.MaxValue);
        foreach (var branch in s_branches.Where(b => b != current))
        {
            if (await Read("merge-base", "HEAD", branch).ConfigureAwait(false) is { Length: > 0 } shared
                && int.TryParse(await Read("rev-list", "--count", shared + "..HEAD").ConfigureAwait(false), out var count) && count < ahead)
            {
                (commit, name, ahead) = (shared, branch, count);
            }
        }

        if (name == "origin/HEAD")
        {
            name = await Read("rev-parse", "--abbrev-ref", "origin/HEAD").ConfigureAwait(false) ?? name;
        }

        var changed = await Read("-c", "core.quotePath=false", "diff", "--name-only", "-z", commit).ConfigureAwait(false) ?? string.Empty;
        var added = await Read("ls-files", "--others", "--exclude-standard", "--full-name", "-z", "--", ":/").ConfigureAwait(false) ?? string.Empty;
        return new(commit, ahead is 0 or int.MaxValue ? null : name, [.. (changed + '\0' + added).Split('\0', StringSplitOptions.RemoveEmptyEntries)
            .Distinct(StringComparer.Ordinal).Select(f => Path.GetFullPath(Path.Combine(folder, up, f)))]);
    }
}

/// <summary>Which test projects run against which projects' code (M81): one run of the tool for each pair.</summary>
public static class MutationPlan
{
    /// <summary>
    /// The runs for the test projects and the projects they test. With a <paramref name="since"/>, only those whose C# code,
    /// or whose tests' code, changed: the tool would build every other one to find nothing to check.
    /// </summary>
    /// <param name="scope">A project's file: a test project's runs, or the runs of the tests that reference the project. Null: all.</param>
    public static IReadOnlyList<MutationRunRequest> For(IReadOnlyCollection<MutationProject> projects, string? scope, MutationBase? since)
    {
        var known = projects.ToDictionary(p => p.Path, PathComparer);
        var changed = since?.Changed.Where(f => f.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)).Select(f => Owner(f, projects)).OfType<string>().ToHashSet(PathComparer);
        return
        [
            .. from test in projects
               where test.IsTest
               from reference in test.References.Distinct(PathComparer)
               where known.TryGetValue(reference, out var tested) && !tested.IsTest && reference.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase)
               where scope is null || PathComparer.Equals(scope, test.Path) || PathComparer.Equals(scope, reference)
               where changed is null || changed.Contains(reference) || changed.Contains(test.Path)
               orderby reference, test.Path
               select new MutationRunRequest(test.Path, reference, since?.Commit, test.TestingPlatform),
        ];
    }

    private static StringComparer PathComparer => OperatingSystem.IsLinux() ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;

    /// <summary>The project whose folder is the nearest one above the file.</summary>
    private static string? Owner(string file, IReadOnlyCollection<MutationProject> projects) =>
        projects.Where(p => file.StartsWith(Path.GetDirectoryName(p.Path) + Path.DirectorySeparatorChar, OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase))
            .MaxBy(p => p.Path.Length - Path.GetFileName(p.Path).Length)?.Path;
}
