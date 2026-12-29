using Codalus.LanguageServices.Protocol;
using Microsoft.CodeAnalysis;

namespace Codalus.LanguageServices.Host;

/// <summary>
/// The projects as other target frameworks than the loaded one compile them (#943), for the files their source generators
/// write there. The solution holds each project once, for its active framework (ADR 0005); one asked for here is that
/// solution with the project's inputs replaced by the framework's, as a switch to it would, on the side: nothing else sees
/// it, so no error, reference or symbol comes twice.
/// </summary>
internal sealed partial class WorkspaceManager
{
    /// <summary>How many of them keep their solution, and so their compilation, the last ones used.</summary>
    private const int KeptFrameworks = 3;

    private sealed class FrameworkEntry(string path, ProjectLoader.Parsed parsed)
    {
        public string Path { get; } = path;

        public SemaphoreSlim Gate { get; } = new(1, 1);

        public ProjectLoader.Parsed Parsed { get; set; } = parsed;

        /// <summary>The workspace's solution that <see cref="Fork"/> was made from, or brought up to.</summary>
        public Solution? Base { get; set; }

        public Solution? Fork { get; set; }

        public ProjectId? Id { get; set; }

        /// <summary>The folder Roslyn puts the paths of its generated files under.</summary>
        public string? GeneratedFolder { get; set; }

        public long Used { get; set; }
    }

    private readonly Dictionary<(string Path, string Framework), FrameworkEntry> _frameworks = new(new FrameworkKeyComparer()); // under _gate
    private long _frameworkUses;

    private sealed class FrameworkKeyComparer : IEqualityComparer<(string Path, string Framework)>
    {
        public bool Equals((string Path, string Framework) x, (string Path, string Framework) y) =>
            Paths.Comparer.Equals(x.Path, y.Path) && string.Equals(x.Framework, y.Framework, StringComparison.OrdinalIgnoreCase);

        public int GetHashCode((string Path, string Framework) key) =>
            HashCode.Combine(Paths.Comparer.GetHashCode(key.Path), StringComparer.OrdinalIgnoreCase.GetHashCode(key.Framework));
    }

    /// <summary>
    /// The project of <paramref name="data"/> for its target framework: the loaded one when it's that framework's, else the
    /// one on the side; null when the project isn't loaded, or isn't this host's.
    /// </summary>
    public async Task<Project?> FrameworkProjectAsync(ProjectData data, CancellationToken cancellationToken)
    {
        data = data with { Path = Path.GetFullPath(data.Path) };
        var key = (data.Path, data.TargetFramework);
        FrameworkEntry? entry;
        lock (_gate)
        {
            if (!_projects.TryGetValue(data.Path, out var loaded) || loaded.Parsed is not { } active)
            {
                return null;
            }

            if (string.Equals(active.Data.TargetFramework, data.TargetFramework, StringComparison.OrdinalIgnoreCase))
            {
                return _workspace.CurrentSolution.GetProject(loaded.Id);
            }

            if (_frameworks.TryGetValue(key, out entry) && !SameInputs(entry.Parsed.Data, data))
            {
                entry = null;
            }
        }

        if (entry is null)
        {
            if (_loader.Parse(data) is not { } parsed)
            {
                return null;
            }

            entry = new FrameworkEntry(data.Path, parsed);
            lock (_gate)
            {
                _frameworks[key] = entry;
                foreach (var analyzer in parsed.AnalyzerPaths)
                {
                    _analyzerFolders.TryAdd(Path.GetDirectoryName(analyzer)!, true);
                }
            }
        }

        return await CurrentAsync(entry, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// The document of a URI, as <see cref="FindDocumentAsync"/> finds it in <paramref name="solution"/>, or a generated file
    /// of a framework that isn't loaded, in a solution of its own.
    /// </summary>
    public async ValueTask<Document?> FindAsync(Solution solution, string uri, CancellationToken cancellationToken)
    {
        if (DocumentUris.GeneratedPath(uri) is { } path)
        {
            List<FrameworkEntry> candidates;
            lock (_gate)
            {
                candidates = [.. _frameworks.Values.Where(e => e.GeneratedFolder is { } folder && IsUnder(path, folder))];
            }

            foreach (var entry in candidates)
            {
                if (await CurrentAsync(entry, cancellationToken).ConfigureAwait(false) is not { } project)
                {
                    continue;
                }

                foreach (var generated in await project.GetSourceGeneratedDocumentsAsync(cancellationToken).ConfigureAwait(false))
                {
                    if (Paths.Comparer.Equals(generated.FilePath, path))
                    {
                        return generated;
                    }
                }
            }
        }

        return await FindDocumentAsync(solution, uri, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The target framework <paramref name="project"/> (the workspace's, or one from here) is compiled for.</summary>
    public string? FrameworkOf(Project project)
    {
        lock (_gate)
        {
            return _frameworks.Values.FirstOrDefault(e => e.Fork is { } fork && ReferenceEquals(fork, project.Solution) && e.Id == project.Id)?.Parsed.Data.TargetFramework
                ?? _projects.Values.FirstOrDefault(e => e.Id == project.Id)?.AppliedFramework;
        }
    }

    private static bool SameInputs(ProjectData x, ProjectData y) =>
        x.OutputPath == y.OutputPath && x.OutputRefPath == y.OutputRefPath && x.Arguments.SequenceEqual(y.Arguments)
        && (x.ProjectReferences ?? []).SequenceEqual(y.ProjectReferences ?? []);

    /// <summary>Drops what is kept for a framework of a project (null: for every one). Called under the lock.</summary>
    private void ForgetFramework(string path, string? framework)
    {
        foreach (var key in _frameworks.Keys.Where(k => Paths.Comparer.Equals(k.Path, path) && (framework is null || k.Framework.Equals(framework, StringComparison.OrdinalIgnoreCase))).ToList())
        {
            _frameworks.Remove(key);
        }
    }

    /// <summary>Whether a build made or rewrote an analyzer of the frameworks kept here (they take it when they're next asked for).</summary>
    private bool FrameworkAnalyzersChanged(ProjectLoader.AnalyzerPass pass)
    {
        List<ProjectLoader.Parsed> kept;
        lock (_gate)
        {
            kept = [.. _frameworks.Values.Select(e => e.Parsed)];
        }

        return kept.Any(p => !_loader.Analyzers(p.AnalyzerPaths, p.Analyzers, pass).SequenceEqual(p.Analyzers));
    }

    /// <summary>
    /// The framework's project in the workspace's solution as it is now. While only the text of files changed since the last
    /// time, they are brought over, so that the generators run again for what changed only; anything else makes it anew.
    /// </summary>
    private async Task<Project?> CurrentAsync(FrameworkEntry entry, CancellationToken cancellationToken)
    {
        await entry.Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var analyzers = _loader.Analyzers(entry.Parsed.AnalyzerPaths, entry.Parsed.Analyzers, new ProjectLoader.AnalyzerPass());
            if (!analyzers.SequenceEqual(entry.Parsed.Analyzers))
            {
                entry.Parsed = entry.Parsed with { Analyzers = analyzers };
                entry.Fork = null;
            }

            var now = _workspace.CurrentSolution;
            if (entry is { Fork: { } fork, Base: { } before } && !ReferenceEquals(before, now))
            {
                entry.Fork = await WithTextsAsync(fork, before, now, cancellationToken).ConfigureAwait(false);
                entry.Base = now;
            }

            lock (_gate)
            {
                if (entry.Fork is null)
                {
                    if (!_projects.TryGetValue(entry.Path, out var loaded) || loaded.Parsed is null || !_workspace.CurrentSolution.ContainsProject(loaded.Id))
                    {
                        return null;
                    }

                    entry.Id = loaded.Id;
                    entry.Base = _workspace.CurrentSolution;
                    entry.Fork = ForFramework(entry.Base, loaded, entry.Parsed);
                    entry.GeneratedFolder = entry.Fork.GetProject(loaded.Id)!.CompilationOutputInfo.GeneratedFilesOutputDirectory;
                }

                entry.Used = ++_frameworkUses;
                foreach (var old in _frameworks.Values.Where(e => e.Fork is not null).OrderByDescending(e => e.Used).Skip(KeptFrameworks))
                {
                    (old.Fork, old.Base) = (null, null);
                }

                return entry.Fork!.GetProject(entry.Id!);
            }
        }
        finally
        {
            entry.Gate.Release();
        }
    }

    /// <summary>
    /// <paramref name="solution"/> with the project as <paramref name="parsed"/> gives it. The project is added anew, not
    /// updated: an updated one keeps its generators' driver, which puts the files in the active framework's folder. Called
    /// under the lock.
    /// </summary>
    private Solution ForFramework(Solution solution, ProjectEntry loaded, ProjectLoader.Parsed parsed)
    {
        var entry = new ProjectEntry(loaded.Id) { Parsed = parsed };
        var references = References([.. _projects.Values.Where(e => e.Parsed is not null && e != loaded), entry], entry)[entry];
        solution = Apply(solution.RemoveProject(entry.Id), entry, parsed, null).WithProjectMetadataReferences(entry.Id, references.Metadata);
        try
        {
            solution = solution.WithProjectReferences(entry.Id, references.Projects);
        }
        catch (InvalidOperationException)
        {
            // They would close a cycle with what the other projects' active frameworks reference: it goes without them.
        }

        return solution.WithProjectCompilationOutputInfo(entry.Id,
            solution.GetProject(entry.Id)!.CompilationOutputInfo.WithGeneratedFilesOutputDirectory(FrameworkFolder(loaded.Parsed!.Data, parsed.Data)));
    }

    /// <summary>
    /// The folder the paths of the framework's generated files are under: its output folder, where Roslyn puts them, or a
    /// folder in it when the active framework has the same (<c>AppendTargetFrameworkToOutputPath</c>), which tells the two apart.
    /// </summary>
    private static string FrameworkFolder(ProjectData active, ProjectData other)
    {
        var folder = Path.GetDirectoryName(other.OutputPath) ?? Path.GetDirectoryName(other.Path)!;
        return Paths.Comparer.Equals(folder, Path.GetDirectoryName(active.OutputPath) ?? Path.GetDirectoryName(active.Path)!) ? Path.Combine(folder, other.TargetFramework) : folder;
    }

    /// <summary>
    /// <paramref name="fork"/> with the texts that changed from <paramref name="before"/> to <paramref name="now"/>, or null
    /// when something else changed between the two.
    /// </summary>
    private async Task<Solution?> WithTextsAsync(Solution fork, Solution before, Solution now, CancellationToken cancellationToken)
    {
        var changes = now.GetChanges(before);
        if (changes.GetAddedProjects().Any() || changes.GetRemovedProjects().Any())
        {
            return null;
        }

        foreach (var project in changes.GetProjectChanges())
        {
            if (project.ProjectId == _miscId)
            {
                continue; // a file no project has: none of the generators'
            }

            if (project.GetAddedDocuments().Any() || project.GetRemovedDocuments().Any()
                || project.GetAddedAdditionalDocuments().Any() || project.GetRemovedAdditionalDocuments().Any()
                || project.GetAddedAnalyzerConfigDocuments().Any() || project.GetRemovedAnalyzerConfigDocuments().Any() || project.GetChangedAnalyzerConfigDocuments().Any()
                || project.GetAddedMetadataReferences().Any() || project.GetRemovedMetadataReferences().Any()
                || project.GetAddedProjectReferences().Any() || project.GetRemovedProjectReferences().Any()
                || project.GetAddedAnalyzerReferences().Any() || project.GetRemovedAnalyzerReferences().Any()
                || !Equals(project.OldProject.CompilationOptions, project.NewProject.CompilationOptions)
                || !Equals(project.OldProject.ParseOptions, project.NewProject.ParseOptions))
            {
                return null;
            }

            // By path: the framework's own project has other ids for the same files, and may not have them all.
            foreach (var changed in project.GetChangedDocuments().Select(id => now.GetDocument(id)!).Where(d => d.FilePath is not null))
            {
                var text = await changed.GetTextAsync(cancellationToken).ConfigureAwait(false);
                foreach (var id in fork.GetDocumentIdsWithFilePath(changed.FilePath).Where(id => id.ProjectId == project.ProjectId && fork.ContainsDocument(id)))
                {
                    fork = fork.WithDocumentText(id, text);
                }
            }

            foreach (var changed in project.GetChangedAdditionalDocuments().Select(id => now.GetAdditionalDocument(id)!).Where(d => d.FilePath is not null))
            {
                var text = await changed.GetTextAsync(cancellationToken).ConfigureAwait(false);
                foreach (var id in fork.GetDocumentIdsWithFilePath(changed.FilePath).Where(id => id.ProjectId == project.ProjectId && fork.ContainsAdditionalDocument(id)))
                {
                    fork = fork.WithAdditionalDocumentText(id, text);
                }
            }
        }

        return fork;
    }
}
