using Codalus.Projects.Protocol;

namespace Codalus.Workbench.CodeMaps;

/// <summary>What a dependency graph shows: packages that others bring in, and only what leads to some of its nodes.</summary>
/// <param name="Transitive">Whether packages that only other packages ask for show.</param>
/// <param name="Filter">Shows the nodes whose name has this text and every path to them; empty for all.</param>
/// <param name="PathsTo">Shows every path from the projects to this node (Why Is This Here); it wins over the filter.</param>
public sealed record DependencyGraphOptions(bool Transitive = false, string? Filter = null, string? PathsTo = null);

/// <summary>A project, or one version of a package, in a <see cref="DependencyGraph"/>.</summary>
/// <param name="Id"><c>project:</c> and its path from the solution's folder, or <c>package:</c>, its id in lower case, <c>/</c> and its version.</param>
/// <param name="Name">The project's name, or the package's id.</param>
/// <param name="Version">A package's resolved version; the one asked for, or null, when it isn't restored.</param>
/// <param name="Path">A project's file.</param>
/// <param name="Frameworks">A project's target frameworks, or those that use the package.</param>
/// <param name="Direct">Whether a project references it (a project always counts as one).</param>
public sealed record DependencyNode(string Id, string Name, string? Version, string? Path, IReadOnlyList<string> Frameworks, bool Direct)
{
    public bool IsProject => Path is not null;

    /// <summary>The package's other versions in the solution.</summary>
    public IReadOnlyList<string> OtherVersions { get; init; } = [];

    /// <summary>What the build host says of the project; null for one the solution doesn't have.</summary>
    public ProjectInfo? Project { get; init; }

    /// <summary>Whether the project references itself through others.</summary>
    public bool InCycle { get; init; }
}

/// <summary>A reference of a project, or of a package to one it needs, in some target frameworks.</summary>
public sealed record DependencyEdge(string Source, string Target, string Category, IReadOnlyList<string> Frameworks)
{
    /// <summary>
    /// The restores (a project and a framework) it's in; empty for project references. The same package brings in another
    /// version of a package in another project, so a path stays in one restore.
    /// </summary>
    internal IReadOnlySet<string> Restores { get; init; } = new HashSet<string>();
}

/// <summary>
/// The solution's projects and the packages they bring in (M87): who references whom, from each project's evaluation
/// and its restore. A package in several versions is a node for each. Read from what the IDE has loaded: nothing runs.
/// </summary>
public sealed class DependencyGraph
{
    public const string ProjectCategory = "Project";
    public const string PackageCategory = "Package";

    /// <summary>A package that only other packages ask for.</summary>
    public const string TransitiveCategory = "TransitivePackage";

    public const string ProjectReference = "ProjectReference";
    public const string PackageReference = "PackageReference";
    public const string PackageDependency = "PackageDependency";

    /// <summary>A project reference that closes a cycle: its projects can't build.</summary>
    public const string CyclicReference = "CyclicReference";

    private readonly Dictionary<string, DependencyNode> _nodes;
    private readonly ILookup<string, DependencyEdge> _incoming;

    private DependencyGraph(IReadOnlyList<DependencyNode> nodes, IReadOnlyList<DependencyEdge> edges, IReadOnlyList<string> notRestored)
    {
        Nodes = nodes;
        Edges = edges;
        NotRestored = notRestored;
        _nodes = nodes.ToDictionary(n => n.Id, StringComparer.Ordinal);
        _incoming = edges.ToLookup(e => e.Target, StringComparer.Ordinal);
    }

    public IReadOnlyList<DependencyNode> Nodes { get; }

    public IReadOnlyList<DependencyEdge> Edges { get; }

    /// <summary>The projects with a package that isn't restored: what it brings in isn't known.</summary>
    public IReadOnlyList<string> NotRestored { get; }

    public DependencyNode? Find(string id) => _nodes.GetValueOrDefault(id);

    public static string ProjectId(string path, string? directory) =>
        "project:" + (directory is null ? path : System.IO.Path.GetRelativePath(directory, path)).Replace('\\', '/');

    public static string PackageId(string id, string? version) => "package:" + id.ToLowerInvariant() + "/" + version;

    /// <summary>The graph of these projects; ids of projects are relative to <paramref name="directory"/>, so a saved graph can move.</summary>
    public static DependencyGraph Build(IEnumerable<ProjectInfo> projects, string? directory)
    {
        var all = projects.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ThenBy(p => p.Path, StringComparer.Ordinal).ToList();
        var paths = OperatingSystem.IsLinux() ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;
        var known = all.GroupBy(p => p.Path, paths).ToDictionary(g => g.Key, g => ProjectId(g.Key, directory), paths);

        var projectNodes = new Dictionary<string, DependencyNode>(StringComparer.Ordinal);
        var packages = new Dictionary<string, Package>(StringComparer.Ordinal);
        var edges = new Dictionary<(string Source, string Target, string Category), SortedSet<string>>();
        var order = new List<(string Source, string Target, string Category)>();
        var notRestored = new List<string>();

        var restores = new Dictionary<(string Source, string Target, string Category), HashSet<string>>();
        void AddEdge(string source, string target, string category, string framework, string? project = null)
        {
            if (!edges.TryGetValue((source, target, category), out var frameworks))
            {
                edges[(source, target, category)] = frameworks = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
                order.Add((source, target, category));
            }

            frameworks.Add(framework);
            if (project is not null)
            {
                if (!restores.TryGetValue((source, target, category), out var known))
                {
                    restores[(source, target, category)] = known = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                }

                known.Add(project + "|" + framework);
            }
        }

        string AddPackage(string name, string? version, string framework, bool direct)
        {
            var id = PackageId(name, version);
            if (!packages.TryGetValue(id, out var package))
            {
                packages[id] = package = new Package(name, version);
            }

            package.Frameworks.Add(framework);
            package.Direct |= direct;
            return id;
        }

        foreach (var project in all)
        {
            var id = known[project.Path];
            projectNodes[id] = new DependencyNode(id, project.Name, null, project.Path, project.TargetFrameworks, Direct: true) { Project = project };
            if (project.References.Any(r => r.Kind == ReferenceKinds.Package && !r.Resolved))
            {
                notRestored.Add(project.Name);
            }

            // A framework's packages by name: a graph has one version of each.
            var restored = project.Packages.GroupBy(p => p.TargetFramework, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToDictionary(p => p.Key, p => p.First(), StringComparer.OrdinalIgnoreCase), StringComparer.OrdinalIgnoreCase);

            foreach (var reference in project.References)
            {
                if (reference.Kind == ReferenceKinds.Project && reference.Path is { } path)
                {
                    // A project the solution doesn't have is still what this one needs.
                    if (!known.TryGetValue(path, out var target))
                    {
                        known[path] = target = ProjectId(path, directory);
                        projectNodes[target] = new DependencyNode(target, System.IO.Path.GetFileNameWithoutExtension(path), null, path, [], Direct: true);
                    }

                    AddEdge(id, target, ProjectReference, reference.TargetFramework);
                }
                else if (reference.Kind == ReferenceKinds.Package)
                {
                    var package = restored.GetValueOrDefault(reference.TargetFramework)?.GetValueOrDefault(reference.Name);
                    AddEdge(id, AddPackage(package?.Name ?? reference.Name, package?.Version ?? reference.Version, reference.TargetFramework, direct: true), PackageReference, reference.TargetFramework, id);
                }
            }

            // What the packages bring in. Only from this project's own packages: a referenced project's have their own path.
            foreach (var (framework, byName) in restored)
            {
                var pending = new Queue<string>(project.References
                    .Where(r => r.Kind == ReferenceKinds.Package && string.Equals(r.TargetFramework, framework, StringComparison.OrdinalIgnoreCase))
                    .Select(r => r.Name));
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                while (pending.TryDequeue(out var name))
                {
                    if (!seen.Add(name) || !byName.TryGetValue(name, out var package))
                    {
                        continue;
                    }

                    var source = PackageId(package.Name, package.Version);
                    foreach (var needed in package.Dependencies)
                    {
                        if (byName.TryGetValue(needed, out var dependency))
                        {
                            AddEdge(source, AddPackage(dependency.Name, dependency.Version, framework, direct: false), PackageDependency, framework, id);
                            pending.Enqueue(needed);
                        }
                    }
                }
            }
        }

        var cycles = Cycles(projectNodes.Keys, order.Where(e => e.Category == ProjectReference).Select(e => (e.Source, e.Target)));
        var versions = packages.Values.ToLookup(p => p.Name, p => p.Version, StringComparer.OrdinalIgnoreCase);
        var nodes = projectNodes.Values.Select(n => n with { InCycle = cycles.ContainsKey(n.Id) })
            .Concat(packages
                .OrderBy(p => p.Value.Name, StringComparer.OrdinalIgnoreCase).ThenBy(p => p.Value.Version, StringComparer.OrdinalIgnoreCase)
                .Select(p => new DependencyNode(p.Key, p.Value.Name, p.Value.Version, null, [.. p.Value.Frameworks], p.Value.Direct)
                {
                    OtherVersions = [.. versions[p.Value.Name].Where(v => v is not null && v != p.Value.Version).Select(v => v!).Order(StringComparer.OrdinalIgnoreCase)],
                }))
            .ToList();
        return new DependencyGraph(
            nodes,
            [.. order.Select(e => new DependencyEdge(
                e.Source,
                e.Target,
                e.Category == ProjectReference && cycles.TryGetValue(e.Source, out var one) && cycles.TryGetValue(e.Target, out var other) && one == other ? CyclicReference : e.Category,
                [.. edges[e]])
            {
                Restores = restores.GetValueOrDefault(e) ?? [],
            })],
            notRestored);
    }

    /// <summary>The nodes and edges to show, in the graph's order.</summary>
    public (IReadOnlyList<DependencyNode> Nodes, IReadOnlyList<DependencyEdge> Edges) Select(DependencyGraphOptions options)
    {
        if (options.PathsTo is { } to && _nodes.TryGetValue(to, out var target))
        {
            // The paths go through whatever they go through, transitive packages too.
            return PathsTo([target], directOnly: false);
        }

        var nodes = options.Transitive ? Nodes : [.. Nodes.Where(n => n.Direct)];
        if (options.Filter?.Trim() is { Length: > 0 } filter)
        {
            return PathsTo([.. nodes.Where(n => n.Name.Contains(filter, StringComparison.OrdinalIgnoreCase))], directOnly: !options.Transitive);
        }

        var shown = nodes.Select(n => n.Id).ToHashSet(StringComparer.Ordinal);
        return (nodes, [.. Edges.Where(e => shown.Contains(e.Source) && shown.Contains(e.Target))]);
    }

    /// <summary>These nodes and every path from the projects to them.</summary>
    /// <param name="directOnly">Leaves out the paths through packages that only other packages ask for.</param>
    private (IReadOnlyList<DependencyNode> Nodes, IReadOnlyList<DependencyEdge> Edges) PathsTo(IReadOnlyList<DependencyNode> targets, bool directOnly)
    {
        var shown = targets.Select(n => n.Id).ToHashSet(StringComparer.Ordinal);
        var through = new HashSet<DependencyEdge>(ReferenceEqualityComparer.Instance);
        var projects = new HashSet<string>(targets.Where(n => n.IsProject).Select(n => n.Id), StringComparer.Ordinal);

        // From the packages back to the projects, one restore at a time.
        foreach (var restore in targets.SelectMany(n => _incoming[n.Id]).SelectMany(e => e.Restores).ToHashSet(StringComparer.OrdinalIgnoreCase))
        {
            Walk(targets.Where(n => !n.IsProject).Select(n => n.Id), edge => edge.Restores.Contains(restore), source =>
            {
                if (_nodes[source].IsProject)
                {
                    projects.Add(source);
                    return false;
                }

                return true;
            });
        }

        // And from those to the projects that reference them.
        Walk(projects, edge => edge.Restores.Count == 0, _ => true);
        return ([.. Nodes.Where(n => shown.Contains(n.Id))], [.. Edges.Where(through.Contains)]);

        void Walk(IEnumerable<string> from, Func<DependencyEdge, bool> takes, Func<string, bool> continues)
        {
            var seen = new HashSet<string>(from, StringComparer.Ordinal);
            var pending = new Queue<string>(seen);
            while (pending.TryDequeue(out var id))
            {
                foreach (var edge in _incoming[id].Where(e => takes(e) && (!directOnly || _nodes[e.Source].Direct)))
                {
                    through.Add(edge);
                    shown.Add(edge.Source);
                    if (continues(edge.Source) && seen.Add(edge.Source))
                    {
                        pending.Enqueue(edge.Source);
                    }
                }
            }
        }
    }

    /// <summary>The nodes that reach themselves, each with the number of its cycle group (Tarjan's strongly connected components, without recursion).</summary>
    private static Dictionary<string, int> Cycles(IEnumerable<string> nodes, IEnumerable<(string Source, string Target)> edges)
    {
        var next = edges.ToLookup(e => e.Source, e => e.Target, StringComparer.Ordinal);
        var result = new Dictionary<string, int>(StringComparer.Ordinal);
        var index = new Dictionary<string, int>(StringComparer.Ordinal);
        var low = new Dictionary<string, int>(StringComparer.Ordinal);
        var stack = new Stack<string>();
        var onStack = new HashSet<string>(StringComparer.Ordinal);
        var groups = 0;
        foreach (var root in nodes)
        {
            if (index.ContainsKey(root))
            {
                continue;
            }

            var work = new Stack<(string Node, IEnumerator<string> Targets)>();
            void Enter(string node)
            {
                index[node] = low[node] = index.Count;
                stack.Push(node);
                onStack.Add(node);
                work.Push((node, next[node].GetEnumerator()));
            }

            Enter(root);
            while (work.TryPeek(out var top))
            {
                if (top.Targets.MoveNext())
                {
                    var target = top.Targets.Current;
                    if (!index.TryGetValue(target, out var reached))
                    {
                        Enter(target);
                    }
                    else if (onStack.Contains(target))
                    {
                        low[top.Node] = Math.Min(low[top.Node], reached);
                    }

                    continue;
                }

                work.Pop();
                if (work.TryPeek(out var parent))
                {
                    low[parent.Node] = Math.Min(low[parent.Node], low[top.Node]);
                }

                if (low[top.Node] != index[top.Node])
                {
                    continue;
                }

                var group = new List<string>();
                string member;
                do
                {
                    member = stack.Pop();
                    onStack.Remove(member);
                    group.Add(member);
                }
                while (member != top.Node);

                if (group.Count > 1 || next[top.Node].Contains(top.Node))
                {
                    groups++;
                    foreach (var one in group)
                    {
                        result[one] = groups;
                    }
                }
            }
        }

        return result;
    }

    private sealed class Package(string name, string? version)
    {
        public string Name { get; } = name;

        public string? Version { get; } = version;

        public SortedSet<string> Frameworks { get; } = new(StringComparer.OrdinalIgnoreCase);

        public bool Direct { get; set; }
    }
}
