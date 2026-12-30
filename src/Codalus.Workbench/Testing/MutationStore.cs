namespace Codalus.Workbench.Testing;

/// <summary>A project's files with their mutants, of every test project that ran against it.</summary>
public sealed record MutatedProject(string Path, IReadOnlyList<MutatedFile> Files)
{
    public string Name => System.IO.Path.GetFileNameWithoutExtension(Path);

    public MutationCounts Counts { get; } = Files.Aggregate(default(MutationCounts), (sum, file) => sum + file.Counts);
}

/// <summary>
/// The latest mutation results (M81), for their window and the editor's marks: a new run replaces them. Thread-safe;
/// <see cref="Changed"/> is raised on any thread.
/// </summary>
public sealed class MutationStore
{
    private readonly Lock _gate = new();
    private readonly SortedDictionary<string, MutatedProject> _projects = new(StringComparer.OrdinalIgnoreCase);
    private DateTimeOffset? _ranAt;
    private bool _isVisible = true;

    /// <summary>Results arrived, were cleared, or <see cref="IsVisible"/> changed.</summary>
    public event EventHandler? Changed;

    /// <summary>When the shown results' run began (null: none): a file saved later no longer matches them for sure.</summary>
    public DateTimeOffset? RanAt
    {
        get
        {
            lock (_gate)
            {
                return _ranAt;
            }
        }
    }

    public IReadOnlyList<MutatedProject> Projects
    {
        get
        {
            lock (_gate)
            {
                return [.. _projects.Values];
            }
        }
    }

    public bool HasResults => RanAt is not null;

    /// <summary>Whether the editor marks the mutants that no test noticed.</summary>
    public bool IsVisible
    {
        get => Volatile.Read(ref _isVisible);
        set
        {
            if (Interlocked.Exchange(ref _isVisible, value) != value)
            {
                Changed?.Invoke(this, EventArgs.Empty);
            }
        }
    }

    /// <summary>A run begins: the results of the one before are gone.</summary>
    public void Begin(DateTimeOffset now)
    {
        lock (_gate)
        {
            _projects.Clear();
            _ranAt = now;
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Adds what one test project's tests found in a project: with another's results, the best one counts for each mutant.</summary>
    public void Add(string project, MutationReport report)
    {
        lock (_gate)
        {
            var files = _projects.TryGetValue(project, out var before) ? before.Files.Concat(report.Files) : report.Files;
            _projects[project] = new(project, [.. files.GroupBy(f => f.Path, StringComparer.OrdinalIgnoreCase).Select(g => g.Aggregate(Merge)).OrderBy(f => f.Path, StringComparer.OrdinalIgnoreCase)]);
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Clear()
    {
        lock (_gate)
        {
            _projects.Clear();
            _ranAt = null;
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>The mutants of a file that no test noticed, in its order.</summary>
    public IReadOnlyList<Mutant> UndetectedIn(string path)
    {
        lock (_gate)
        {
            return [.. _projects.Values.SelectMany(p => p.Files).Where(f => f.Path.Equals(path, StringComparison.OrdinalIgnoreCase)).SelectMany(f => f.Mutants).Where(m => m.IsUndetected)];
        }
    }

    private static MutatedFile Merge(MutatedFile a, MutatedFile b) =>
        new(a.Path, [.. a.Mutants.Concat(b.Mutants)
            .GroupBy(m => (m.Start, m.End, m.Mutator, m.Replacement))
            .Select(g => g.MinBy(m => Rank(m.Status))! with
            {
                CoveredBy = [.. g.SelectMany(m => m.CoveredBy).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)],
                KilledBy = [.. g.SelectMany(m => m.KilledBy).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)],
            })
            .OrderBy(m => m.Start.Line).ThenBy(m => m.Start.Character).ThenBy(m => m.End.Line).ThenBy(m => m.End.Character)]);

    private static int Rank(MutantStatus status) => status switch
    {
        MutantStatus.Killed => 0,
        MutantStatus.Timeout => 1,
        MutantStatus.Survived => 2,
        MutantStatus.NoCoverage => 3,
        _ => 4,
    };
}
