using Codalus.Projects.Protocol;

namespace Codalus.Projects.Host;

/// <summary>Finds the framework each project of a solution is open for in the editor from who uses it (#943).</summary>
internal static class EditorFrameworks
{
    /// <summary>The framework of each of <paramref name="projects"/>, by path, with the ones the user <paramref name="picked"/>.</summary>
    public static Dictionary<string, string> Of(IReadOnlyDictionary<string, ProjectInfo> projects, IReadOnlyDictionary<string, string> picked, StringComparer paths)
    {
        // Who references each project with several frameworks, and for which of its own frameworks.
        var users = new Dictionary<string, List<(string Path, string Framework)>>(paths);
        foreach (var (path, info) in projects)
        {
            foreach (var reference in info.References)
            {
                if (reference is { Kind: ReferenceKinds.Project, Path: { } target } && !paths.Equals(target, path)
                    && projects.TryGetValue(target, out var used) && used.TargetFrameworks.Length > 1)
                {
                    if (!users.TryGetValue(target, out var list))
                    {
                        users[target] = list = [];
                    }

                    list.Add((path, reference.TargetFramework));
                }
            }
        }

        var frameworks = new Dictionary<string, string>(paths);
        var finding = new HashSet<string>(paths);
        foreach (var path in projects.Keys)
        {
            Find(path);
        }

        return frameworks;

        string Find(string path)
        {
            if (frameworks.TryGetValue(path, out var known))
            {
                return known;
            }

            var own = projects[path].TargetFrameworks;
            if (own.Length > 1 && picked.TryGetValue(path, out var choice) && own.FirstOrDefault(f => f.Equals(choice, StringComparison.OrdinalIgnoreCase)) is { } valid)
            {
                return frameworks[path] = valid;
            }

            if (own.Length == 1 || !users.TryGetValue(path, out var usedBy) || !finding.Add(path))
            {
                return finding.Contains(path) ? own[0] : frameworks[path] = own[0]; // (within a cycle, which MSBuild refuses, not kept)
            }

            // Only the users whose framework has the reference: it may be conditional on the framework.
            var needed = usedBy.Where(u => projects[u.Path].TargetFrameworks.Length == 1 || Find(u.Path).Equals(u.Framework, StringComparison.OrdinalIgnoreCase))
                .Select(u => Find(u.Path)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            finding.Remove(path);
            return frameworks[path] = TargetFrameworkMatch.ForUsers(own, needed);
        }
    }
}
