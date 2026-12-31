using Codalus.Projects.Protocol;

namespace Codalus.Workbench.Packages;

/// <summary>What brings a package in: a package or a project that the project references itself.</summary>
/// <param name="Name">The package's id, or the project's name (its file's).</param>
/// <param name="ProjectPath">The project's file; null for a package.</param>
public sealed record PackageOrigin(string Name, string? ProjectPath);

/// <summary>A package the project doesn't reference itself, and everything that brings it in: packages first, by name.</summary>
public sealed record TransitivePackageOrigins(string Name, string Version, IReadOnlyList<PackageOrigin> Origins);

/// <summary>
/// A step on the way to a package: a reference of the project, or what the step before it depends on. Only the steps that
/// lead to the package are here, and <see cref="Next"/> is worked out when it's asked for: the paths of a large graph can be
/// far more than its packages.
/// </summary>
public sealed class PackagePathStep
{
    private readonly Lazy<IReadOnlyList<PackagePathStep>> _next;

    internal PackagePathStep(string name, string? version, string? projectPath, bool isTarget, Func<IReadOnlyList<PackagePathStep>> next)
    {
        (Name, Version, ProjectPath, IsTarget) = (name, version, projectPath, isTarget);
        _next = new Lazy<IReadOnlyList<PackagePathStep>>(next);
    }

    public string Name { get; }

    /// <summary>A package's restored version; null for a project.</summary>
    public string? Version { get; }

    /// <summary>The project's file; null for a package.</summary>
    public string? ProjectPath { get; }

    /// <summary>The package the path leads to: its last step.</summary>
    public bool IsTarget { get; }

    public IReadOnlyList<PackagePathStep> Next => _next.Value;
}

/// <summary>
/// Where the packages of a project's restore come from, for one target framework: read from what the build host sent
/// (<see cref="ProjectInfo.Packages"/> and <see cref="ProjectInfo.ReferencedProjects"/>), with no request. A path starts at
/// a reference of the project itself, never at a project that only another one references. Safe to read from any thread.
/// </summary>
public sealed class PackageOrigins
{
    private readonly record struct Node(string Name, string? Version, string? ProjectPath, int[] Needs);

    private readonly Node[] _nodes; // the packages, then the projects
    private readonly Dictionary<string, int> _byName;
    private readonly int[] _references; // the project's own: packages by name, then projects by name
    private readonly Lazy<IReadOnlyList<TransitivePackageOrigins>> _packages;
    private readonly Lazy<int[][]> _neededBy;

    private PackageOrigins(Node[] nodes, Dictionary<string, int> byName, int[] references)
    {
        (_nodes, _byName, _references) = (nodes, byName, references);
        _packages = new Lazy<IReadOnlyList<TransitivePackageOrigins>>(FindOrigins);
        _neededBy = new Lazy<int[][]>(NeededBy);
        var own = references.ToHashSet();
        Count = nodes.Where((n, i) => n.ProjectPath is null && !own.Contains(i)).Count();
    }

    /// <summary>How many packages the project gets without referencing them.</summary>
    public int Count { get; }

    /// <summary>The packages the project gets without referencing them, by name.</summary>
    public IReadOnlyList<TransitivePackageOrigins> Packages => _packages.Value;

    public static PackageOrigins Of(ProjectInfo project, string framework)
    {
        var packages = project.Packages.Where(p => p.TargetFramework == framework).ToList();
        var projects = project.ReferencedProjects.Where(p => p.TargetFramework == framework).ToList();
        var byName = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in packages.Select(p => p.Name).Concat(projects.Select(p => p.Name)))
        {
            byName.TryAdd(name, byName.Count);
        }

        var nodes = new Node[byName.Count];
        foreach (var package in packages)
        {
            nodes[byName[package.Name]] = new Node(package.Name, package.Version, null, Indexes(package.Dependencies));
        }

        foreach (var referenced in projects.Where(p => nodes[byName[p.Name]].Name is null))
        {
            nodes[byName[referenced.Name]] = new Node(System.IO.Path.GetFileNameWithoutExtension(referenced.Path), null, referenced.Path, Indexes(referenced.Dependencies));
        }

        var paths = projects.GroupBy(p => p.Path, Projects.SolutionService.PathComparer).ToDictionary(g => g.Key, g => byName[g.First().Name], Projects.SolutionService.PathComparer);
        var references = new List<int>();
        foreach (var reference in project.References.Where(r => r.TargetFramework == framework))
        {
            // A framework that is a package (NETStandard.Library, .NET Framework's reference assemblies) brings packages in too.
            if (reference.Kind is ReferenceKinds.Package or ReferenceKinds.Framework && byName.TryGetValue(reference.Name, out var package) && nodes[package].ProjectPath is null)
            {
                references.Add(package);
            }
            else if (reference is { Kind: ReferenceKinds.Project, Path: { } path } && paths.TryGetValue(path, out var referenced))
            {
                references.Add(referenced);
            }
        }

        return new PackageOrigins(nodes, byName,
        [
            .. references.Distinct().OrderBy(i => nodes[i].ProjectPath is not null).ThenBy(i => nodes[i].Name, StringComparer.OrdinalIgnoreCase),
        ]);

        int[] Indexes(string[] names) => [.. names.Where(byName.ContainsKey).Select(n => byName[n]).Distinct()];
    }

    /// <summary>The package, when the project gets it without referencing it.</summary>
    public TransitivePackageOrigins? Find(string name) =>
        Packages.FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    /// <summary>The project's references that lead to the package, each with the steps down to it; none for a package it doesn't get.</summary>
    public IReadOnlyList<PackagePathStep> PathsTo(string name)
    {
        if (!_byName.TryGetValue(name, out var target))
        {
            return [];
        }

        var leads = Leading(target);
        return Steps(_references, []);

        IReadOnlyList<PackagePathStep> Steps(IEnumerable<int> from, int[] before) =>
        [
            .. from.Where(i => leads[i] && !before.Contains(i)) // no step twice: a graph can have a cycle
                .OrderBy(i => _nodes[i].ProjectPath is not null).ThenBy(i => _nodes[i].Name, StringComparer.OrdinalIgnoreCase)
                .Select(i => new PackagePathStep(_nodes[i].Name, _nodes[i].Version, _nodes[i].ProjectPath, i == target,
                    () => i == target ? [] : Steps(_nodes[i].Needs, [.. before, i]))),
        ];
    }

    private List<TransitivePackageOrigins> FindOrigins()
    {
        var origins = new List<PackageOrigin>?[_nodes.Length];
        var pending = new Stack<int>();
        foreach (var reference in _references)
        {
            var origin = new PackageOrigin(_nodes[reference].Name, _nodes[reference].ProjectPath);
            var seen = new bool[_nodes.Length];
            seen[reference] = true;
            pending.Push(reference);
            while (pending.TryPop(out var at))
            {
                foreach (var needed in _nodes[at].Needs)
                {
                    if (!seen[needed])
                    {
                        seen[needed] = true;
                        (origins[needed] ??= []).Add(origin);
                        pending.Push(needed);
                    }
                }
            }
        }

        var own = _references.ToHashSet();
        return
        [
            .. _nodes.Select((node, index) => (node, index))
                .Where(n => n.node.ProjectPath is null && !own.Contains(n.index))
                .OrderBy(n => n.node.Name, StringComparer.OrdinalIgnoreCase)
                .Select(n => new TransitivePackageOrigins(n.node.Name, n.node.Version ?? string.Empty, origins[n.index] ?? [])),
        ];
    }

    /// <summary>Whether each node leads to <paramref name="target"/>, itself included.</summary>
    private bool[] Leading(int target)
    {
        var leads = new bool[_nodes.Length];
        leads[target] = true;
        var pending = new Stack<int>([target]);
        while (pending.TryPop(out var at))
        {
            foreach (var from in _neededBy.Value[at])
            {
                if (!leads[from])
                {
                    leads[from] = true;
                    pending.Push(from);
                }
            }
        }

        return leads;
    }

    private int[][] NeededBy()
    {
        var neededBy = Enumerable.Range(0, _nodes.Length).Select(_ => new List<int>()).ToArray();
        for (var i = 0; i < _nodes.Length; i++)
        {
            foreach (var needed in _nodes[i].Needs)
            {
                neededBy[needed].Add(i);
            }
        }

        return [.. neededBy.Select(n => n.ToArray())];
    }
}
