using System.Text.Json;

namespace Codalus.Projects.Host;

/// <summary>
/// The parts of NuGet's <c>obj/project.assets.json</c> the Dependencies node needs: resolved package versions per
/// target framework, and what each package and each referenced project depends on (the transitive packages, and where
/// they come from). The file exists once the project has been restored.
/// </summary>
internal sealed class AssetsFile
{
    private readonly Dictionary<string, Dictionary<string, string>> _packages;
    private readonly Dictionary<string, Dictionary<string, string[]>> _dependencies;
    private readonly Dictionary<string, Dictionary<string, string[]>> _projects;
    private readonly Dictionary<string, string> _projectPaths;

    private AssetsFile(
        Dictionary<string, Dictionary<string, string>> packages,
        Dictionary<string, Dictionary<string, string[]>> dependencies,
        Dictionary<string, Dictionary<string, string[]>> projects,
        Dictionary<string, string> projectPaths) =>
        (_packages, _dependencies, _projects, _projectPaths) = (packages, dependencies, projects, projectPaths);

    public static AssetsFile? TryLoad(string? path, ICollection<string> diagnostics)
    {
        if (string.IsNullOrEmpty(path) || !File.Exists(path))
        {
            return null;
        }

        try
        {
            using var stream = File.OpenRead(path);
            using var document = JsonDocument.Parse(stream);
            var packages = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
            var dependencies = new Dictionary<string, Dictionary<string, string[]>>(StringComparer.OrdinalIgnoreCase);
            var projects = new Dictionary<string, Dictionary<string, string[]>>(StringComparer.OrdinalIgnoreCase);
            if (document.RootElement.TryGetProperty("targets", out var targets))
            {
                foreach (var target in targets.EnumerateObject())
                {
                    // Keys are "net10.0" or "net10.0/win-x64" (runtime-specific graphs); the plain one is enough here.
                    if (target.Name.Contains('/', StringComparison.Ordinal))
                    {
                        continue;
                    }

                    var versions = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    var edges = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
                    var referenced = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
                    foreach (var library in target.Value.EnumerateObject())
                    {
                        if (!library.Value.TryGetProperty("type", out var type) || library.Name.Split('/') is not [var name, var version])
                        {
                            continue;
                        }

                        string[] needed = library.Value.TryGetProperty("dependencies", out var needs) && needs.ValueKind == JsonValueKind.Object
                            ? [.. needs.EnumerateObject().Select(d => d.Name)]
                            : [];
                        switch (type.GetString())
                        {
                            case "package":
                                versions[name] = version;
                                edges[name] = needed;
                                break;
                            case "project":
                                referenced[name] = needed;
                                break;
                        }
                    }

                    packages[target.Name] = versions;
                    dependencies[target.Name] = edges;
                    projects[target.Name] = referenced;
                }
            }

            return new AssetsFile(packages, dependencies, projects, ProjectPaths(document.RootElement));
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            diagnostics.Add($"Could not read {path}: {ex.Message}");
            return null;
        }
    }

    /// <summary>The project files of the graph's projects by their names in it, as the file has them: relative to the restored project's folder.</summary>
    private static Dictionary<string, string> ProjectPaths(JsonElement root)
    {
        var paths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (root.TryGetProperty("libraries", out var libraries))
        {
            foreach (var library in libraries.EnumerateObject())
            {
                if (library.Value.TryGetProperty("type", out var type) && type.GetString() == "project"
                    && library.Name.Split('/') is [var name, _]
                    && (library.Value.TryGetProperty("msbuildProject", out var file) || library.Value.TryGetProperty("path", out file))
                    && file.GetString() is { Length: > 0 } path)
                {
                    paths[name] = path;
                }
            }
        }

        return paths;
    }

    /// <summary>The frameworks <paramref name="path"/> was restored for, as the project names them; none without a readable file.</summary>
    public static string[] RestoredFrameworks(string? path)
    {
        if (string.IsNullOrEmpty(path) || !File.Exists(path))
        {
            return [];
        }

        try
        {
            using var stream = File.OpenRead(path);
            using var document = JsonDocument.Parse(stream);
            return document.RootElement.TryGetProperty("project", out var project) && project.TryGetProperty("restore", out var restore)
                && restore.TryGetProperty("originalTargetFrameworks", out var frameworks) && frameworks.ValueKind == JsonValueKind.Array
                ? [.. frameworks.EnumerateArray().Select(f => f.GetString()).OfType<string>()]
                : [];
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <summary>
    /// The resolved version of <paramref name="package"/> for <paramref name="framework"/> (the TFM alias used in
    /// the project). Assets files key targets by normalized framework names, so an alias lookup falls back to the
    /// only target when the project has one.
    /// </summary>
    public string? ResolvedPackageVersion(string framework, string package)
    {
        var target = _packages.GetValueOrDefault(framework)
                     ?? _packages.FirstOrDefault(p => FrameworkMatches(p.Key, framework)).Value
                     ?? (_packages.Count == 1 ? _packages.Values.First() : null);
        return target?.GetValueOrDefault(package);
    }

    /// <summary>
    /// Every package resolved for <paramref name="framework"/>, with the packages it depends on (those that are packages
    /// of the graph: framework references and projects aren't).
    /// </summary>
    public IEnumerable<Protocol.PackageDependencyInfo> Graph(string framework)
    {
        if (KeyOf(framework) is not { } key)
        {
            yield break;
        }

        var versions = _packages[key];
        foreach (var (name, needs) in _dependencies[key])
        {
            yield return new Protocol.PackageDependencyInfo(framework, name, versions[name], [.. needs.Where(versions.ContainsKey)]);
        }
    }

    /// <summary>
    /// The projects restored for <paramref name="framework"/> (referenced by the project in <paramref name="directory"/>, or
    /// by one of those), with the packages and projects of the graph each depends on.
    /// </summary>
    public IEnumerable<Protocol.ProjectDependencyInfo> Projects(string framework, string directory)
    {
        if (KeyOf(framework) is not { } key)
        {
            yield break;
        }

        var (versions, projects) = (_packages[key], _projects[key]);
        foreach (var (name, needs) in projects)
        {
            if (_projectPaths.TryGetValue(name, out var path))
            {
                var file = Path.GetFullPath(Path.Combine(directory, Path.DirectorySeparatorChar == '\\' ? path : path.Replace('\\', '/')));
                yield return new Protocol.ProjectDependencyInfo(framework, name, file, [.. needs.Where(n => versions.ContainsKey(n) || projects.ContainsKey(n))]);
            }
        }
    }

    private string? KeyOf(string framework) =>
        _packages.ContainsKey(framework) ? framework
        : _packages.Keys.FirstOrDefault(k => FrameworkMatches(k, framework))
        ?? (_packages.Count == 1 ? _packages.Keys.First() : null);

    private static bool FrameworkMatches(string assetsKey, string alias) =>
        assetsKey.Replace(".", string.Empty, StringComparison.Ordinal)
            .Equals(alias.Replace(".", string.Empty, StringComparison.Ordinal), StringComparison.OrdinalIgnoreCase);
}
