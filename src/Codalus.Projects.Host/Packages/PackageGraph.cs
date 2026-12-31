using System.Text.Json;

namespace Codalus.Projects.Host.Packages;

/// <summary>
/// The restored dependency graph from <c>obj/project.assets.json</c>: per target framework, every library (package or
/// project) with its resolved version and dependencies. Used for transitive packages and the dependency audit.
/// </summary>
internal sealed class PackageGraph
{
    private readonly Dictionary<string, FrameworkGraph> _frameworks;

    private PackageGraph(Dictionary<string, FrameworkGraph> frameworks, string[] packageFolders, string? projectName) =>
        (_frameworks, PackageFolders, ProjectName) = (frameworks, packageFolders, projectName);

    /// <summary>The name other projects' graphs have this project's library under.</summary>
    public string? ProjectName { get; }

    /// <summary>Where the restore found the packages: the global packages folder, then the fallback folders.</summary>
    public IReadOnlyList<string> PackageFolders { get; }

    public sealed record Library(string Id, string Version, string Type, string[] Dependencies);

    public sealed record FrameworkGraph(string Name, Dictionary<string, Library> Libraries);

    public IEnumerable<FrameworkGraph> Frameworks => _frameworks.Values;

    public static PackageGraph? TryLoad(string? path)
    {
        if (string.IsNullOrEmpty(path) || !File.Exists(path))
        {
            return null;
        }

        try
        {
            using var stream = File.OpenRead(path);
            using var document = JsonDocument.Parse(stream);
            var root = document.RootElement;
            string? projectName = null;
            var aliases = new List<string>();
            if (root.TryGetProperty("project", out var project) && project.TryGetProperty("restore", out var restore) && restore.TryGetProperty("projectName", out var name))
            {
                projectName = name.GetString();
            }

            if (project.ValueKind == JsonValueKind.Object && project.TryGetProperty("frameworks", out var projectFrameworks))
            {
                aliases.AddRange(projectFrameworks.EnumerateObject().Select(f => f.Name));
            }

            var frameworks = new Dictionary<string, FrameworkGraph>(StringComparer.OrdinalIgnoreCase);
            if (root.TryGetProperty("targets", out var targets))
            {
                foreach (var target in targets.EnumerateObject().Where(t => !t.Name.Contains('/', StringComparison.Ordinal)))
                {
                    var libraries = new Dictionary<string, Library>(StringComparer.OrdinalIgnoreCase);
                    foreach (var library in target.Value.EnumerateObject())
                    {
                        if (library.Name.Split('/') is not [var id, var version])
                        {
                            continue;
                        }

                        var type = library.Value.TryGetProperty("type", out var t) ? t.GetString() ?? "package" : "package";
                        var dependencies = library.Value.TryGetProperty("dependencies", out var d)
                            ? d.EnumerateObject().Select(p => p.Name).ToArray()
                            : [];
                        libraries[id] = new Library(id, version, type, dependencies);
                    }

                    var alias = aliases.FirstOrDefault(k => FrameworkMatches(target.Name, k)) ?? target.Name;
                    frameworks[alias] = new FrameworkGraph(alias, libraries);
                }
            }

            return new PackageGraph(frameworks, root.TryGetProperty("packageFolders", out var folders) ? [.. folders.EnumerateObject().Select(f => f.Name)] : [], projectName);
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public FrameworkGraph? Framework(string alias) =>
        _frameworks.GetValueOrDefault(alias)
        ?? _frameworks.Values.FirstOrDefault(f => FrameworkMatches(f.Name, alias))
        ?? (_frameworks.Count == 1 ? _frameworks.Values.First() : null);

    internal static bool FrameworkMatches(string assetsKey, string alias) =>
        assetsKey.Replace(".", string.Empty, StringComparison.Ordinal)
            .Equals(alias.Replace(".", string.Empty, StringComparison.Ordinal), StringComparison.OrdinalIgnoreCase);
}
