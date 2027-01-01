using System.Globalization;
using Avalonia;
using Codalus.Shell.Infrastructure;
using Codalus.Workbench.Localization;
using Codalus.Workbench.Testing;

namespace Codalus.Shell.ViewModels;

/// <summary>One visible line of the Mutation Results tree: a project, a file or a mutant.</summary>
public sealed class MutationRowViewModel(string key, int depth, string label, string? detail, MutationCounts counts, Mutant? mutant, string? path, bool hasChildren, bool expanded) : ObservableObject, ITreeRow
{
    private bool _isExpanded = expanded;

    public string Key { get; } = key;

    public int Depth { get; } = depth;

    public Thickness Indent => new(4 + (Depth * TreeMetrics.IndentPerLevel), 0, 0, 0);

    public string Label { get; } = label;

    /// <summary>What came of a mutant, or a file's folder.</summary>
    public string? Detail { get; } = detail;

    public MutationCounts Counts { get; } = counts;

    /// <summary>The mutant of a mutant's row.</summary>
    public Mutant? Mutant { get; } = mutant;

    /// <summary>The file of a file's row.</summary>
    public string? Path { get; } = path;

    public bool IsMutant => Mutant is not null;

    public string Icon => Mutant switch
    {
        null => Path is null ? "package" : "file",
        { OnlyFailingTests: true } or { Status: MutantStatus.NoCoverage } => "eye-off",
        { Status: MutantStatus.Survived } => "warning",
        { IsDetected: true } => "check-circle",
        _ => "info",
    };

    public string Score => IsMutant ? string.Empty : Percent(Counts.Score);

    /// <summary>The noticed share, for the bar (0 to 1).</summary>
    public double Ratio => (Counts.Score ?? 0) / 100;

    public bool HasBar => !IsMutant && Counts.Score is not null;

    public string Undetected => IsMutant ? string.Empty : (Counts.Survived + Counts.NoCoverage).ToString(CultureInfo.CurrentCulture);

    public bool HasChildren { get; } = hasChildren;

    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            if (SetField(ref _isExpanded, value))
            {
                OnPropertyChanged(nameof(Chevron));
            }
        }
    }

    public string? Chevron => HasChildren ? (_isExpanded ? "chevron-down" : "chevron-right") : null;

    public string AccessibleName => IsMutant
        ? $"{Label}, {Detail}"
        : Localizer.Format("msg.mutation.rowAccessibleName", "{0}, score {1}, {2} changes not noticed", Label, Score, Undetected);

    public static string Percent(double? value) => CoverageCounts.Percent(value);

    /// <summary>Whether it's the same row with the same content, so it can stay when the tree is shown again.</summary>
    internal bool Is(MutationRowViewModel other) =>
        Key == other.Key && Depth == other.Depth && Counts == other.Counts && ReferenceEquals(Mutant, other.Mutant) && HasChildren == other.HasChildren && Label == other.Label && Detail == other.Detail;
}

/// <summary>
/// Mutation Results (M81, ADR 0164): the last run's score as project → file → the changes no test noticed (or all of
/// them), and for the selected one the code before and after, and the tests that ran it.
/// </summary>
public sealed class MutationResultsViewModel : ObservableObject
{
    public const string ToolWindowId = "mutationResults";

    private readonly ShellHost _shell;
    private readonly MutationStore _store;
    private readonly HashSet<string> _collapsed = new(StringComparer.OrdinalIgnoreCase);
    private MutationRowViewModel? _selected;
    private string _filterText = string.Empty;
    private string _summary = string.Empty;
    private string? _progress;
    private string? _message;
    private string? _scope;
    private bool _failed;
    private bool _warning;
    private bool _offersAll;
    private bool _showAll;
    private bool _refreshQueued;

    public MutationResultsViewModel(ShellHost shell)
    {
        _shell = shell;
        _store = shell.Mutations;
        _store.Changed += (_, _) => QueueRefresh();
        RunCommand = new RelayCommand(() => _ = shell.RunMutationTestsAsync(everything: false, project: null), () => !IsRunning);
        RunAllCommand = new RelayCommand(() => _ = shell.RunMutationTestsAsync(everything: true, project: null), () => !IsRunning);
        StopCommand = new RelayCommand(shell.CancelMutationTests, () => IsRunning);
        ClearCommand = new RelayCommand(
            () =>
            {
                Message = null;
                _store.Clear();
            },
            () => !IsRunning && (HasRows || _store.HasResults || Message is not null));
        OutputCommand = new RelayCommand(shell.ShowMutationOutput);
        CollapseAllCommand = new RelayCommand(() =>
        {
            foreach (var project in _store.Projects)
            {
                _collapsed.Add(project.Path);
            }

            Refresh();
        });
        ShowChangeCommand = new RelayCommand(() => _ = SelectedMutant is { } mutant ? shell.ShowMutantChangeAsync(mutant) : Task.CompletedTask, () => SelectedMutant is not null);
        RunTestsCommand = new RelayCommand(() => _ = SelectedMutant is { } mutant ? shell.RunMutantTestsAsync(mutant) : Task.CompletedTask, () => SelectedMutant is { CoveredBy.Count: > 0 });
        Refresh();
    }

    public ResettableCollection<MutationRowViewModel> Rows { get; } = [];

    public RelayCommand RunCommand { get; }

    public RelayCommand RunAllCommand { get; }

    public RelayCommand StopCommand { get; }

    public RelayCommand ClearCommand { get; }

    public RelayCommand OutputCommand { get; }

    public RelayCommand CollapseAllCommand { get; }

    public RelayCommand ShowChangeCommand { get; }

    public RelayCommand RunTestsCommand { get; }

    public bool IsRunning => _progress is not null;

    /// <summary>What the run is doing; null when none is running.</summary>
    public string? ProgressText
    {
        get => _progress;
        private set
        {
            if (SetField(ref _progress, value))
            {
                OnPropertyChanged(nameof(IsRunning));
                OnPropertyChanged(nameof(ShowsEmpty));
                RaiseCommands();
            }
        }
    }

    /// <summary>Why the last run has no results, or not all of them.</summary>
    public string? Message
    {
        get => _message;
        private set
        {
            if (SetField(ref _message, value))
            {
                OnPropertyChanged(nameof(HasMessage));
                OnPropertyChanged(nameof(ShowsEmpty));
                RaiseCommands();
            }
        }
    }

    public bool HasMessage => _message is not null;

    /// <summary>Whether <see cref="Message"/> is a failure, whose whole text is in the output.</summary>
    public bool IsFailure
    {
        get => _failed;
        private set => SetField(ref _failed, value);
    }

    /// <summary>Whether <see cref="Message"/> has the warning's icon: a failure, or results that say less than they seem to.</summary>
    public bool IsWarning
    {
        get => _warning;
        private set => SetField(ref _warning, value);
    }

    /// <summary>Whether the message is answered by running on all code.</summary>
    public bool OffersAll
    {
        get => _offersAll;
        private set => SetField(ref _offersAll, value);
    }

    public bool HasRows => Rows.Count > 0;

    public bool ShowsEmpty => !HasRows && !IsRunning && !HasMessage;

    public string EmptyText => _store.HasResults
        ? _filterText.Trim().Length > 0
            ? Localizer.Get("msg.mutation.noMatch", "Nothing matches the search.")
            : _store.Projects.Sum(p => p.Counts.Total) == 0
                ? Localizer.Get("msg.mutation.nothingToChange", "There was no code to change in what was checked.")
                : Localizer.Get("msg.mutation.allNoticed", "The tests noticed every change.")
        : Localizer.Get("msg.mutation.noneYet", "Mutation tests change your code a little at a time and run your tests: a change no test notices shows what they miss. Run them with Test → Mutation Tests → Run Mutation Tests.");

    public string Summary
    {
        get => _summary;
        private set => SetField(ref _summary, value);
    }

    /// <summary>Shows the changes that the tests noticed too, and those that couldn't be tested.</summary>
    public bool ShowAll
    {
        get => _showAll;
        set
        {
            if (SetField(ref _showAll, value))
            {
                Refresh();
            }
        }
    }

    public string FilterText
    {
        get => _filterText;
        set
        {
            if (SetField(ref _filterText, value ?? string.Empty))
            {
                Refresh();
            }
        }
    }

    public MutationRowViewModel? Selected
    {
        get => _selected;
        set
        {
            if (SetField(ref _selected, value))
            {
                foreach (var name in new[] { nameof(HasDetails), nameof(DetailsTitle), nameof(DetailsStatus), nameof(Original), nameof(Replacement), nameof(HasReplacement), nameof(CoveringTests), nameof(HasCoveringTests) })
                {
                    OnPropertyChanged(name);
                }

                RaiseCommands();
            }
        }
    }

    public Mutant? SelectedMutant => _selected?.Mutant;

    public bool HasDetails => SelectedMutant is not null;

    public string DetailsTitle => SelectedMutant is { } mutant ? $"{mutant.Mutator} · {Path.GetFileName(mutant.Path)}:{mutant.Start.Line + 1}" : string.Empty;

    public string DetailsStatus => SelectedMutant is { } mutant ? Explain(mutant) : string.Empty;

    public string Original => Unindented(SelectedMutant?.Original ?? string.Empty, SelectedMutant?.Start.Character ?? 0);

    public string Replacement => Unindented(SelectedMutant?.Replacement ?? string.Empty, SelectedMutant?.Start.Character ?? 0) is { Length: > 0 } text ? text : Localizer.Get("msg.mutation.removed", "(nothing: the code is removed)");

    public bool HasReplacement => SelectedMutant?.Replacement is not null;

    public string CoveringTests => string.Join(Environment.NewLine, SelectedMutant?.CoveredBy ?? []);

    public bool HasCoveringTests => SelectedMutant is { CoveredBy.Count: > 0 };

    /// <summary>A run begins.</summary>
    internal void Begin()
    {
        Message = null;
        IsFailure = false;
        IsWarning = false;
        OffersAll = false;
        ProgressText = Localizer.Get("msg.mutation.starting", "Starting…");
    }

    internal void Progress(string text) => ProgressText = text;

    /// <summary>What the results that come next are of, said with them: a stopped or failed run's too.</summary>
    internal void Scope(string scope) => _scope = scope;

    /// <summary>The run ended, with why it has no results or not all of them.</summary>
    internal void End(string? message, bool failed = false, bool offerAll = false, bool warning = false)
    {
        IsFailure = failed;
        IsWarning = failed || warning;
        OffersAll = offerAll;
        Message = message;
        ProgressText = null;
        Refresh();
    }

    private void RaiseCommands()
    {
        foreach (var command in new[] { RunCommand, RunAllCommand, StopCommand, ClearCommand, ShowChangeCommand, RunTestsCommand })
        {
            command.RaiseCanExecuteChanged();
        }
    }

    private void QueueRefresh()
    {
        if (_refreshQueued)
        {
            return;
        }

        _refreshQueued = true;
        Ui.Post(() =>
        {
            _refreshQueued = false;
            Refresh();
        });
    }

    /// <summary>Shows the rows in place, keeping the expansion and the selection by key.</summary>
    public void Refresh()
    {
        var selected = _selected?.Key;
        var filter = _filterText.Trim();
        var rows = new List<MutationRowViewModel>();
        var projects = _store.Projects;
        foreach (var project in projects)
        {
            var files = project.Files.Select(f => (File: f, Mutants: Shown(f, project, filter))).Where(f => f.Mutants.Count > 0).ToList();
            if (files.Count == 0)
            {
                continue;
            }

            var open = filter.Length > 0 || !_collapsed.Contains(project.Path);
            rows.Add(new(project.Path, 0, project.Name, null, project.Counts, null, null, true, open));
            foreach (var (file, mutants) in open ? files : [])
            {
                var key = project.Path + "|" + file.Path;
                var openFile = filter.Length > 0 || !_collapsed.Contains(key);
                var folder = Path.GetRelativePath(Path.GetDirectoryName(project.Path)!, Path.GetDirectoryName(file.Path) ?? file.Path);
                rows.Add(new(key, 1, Path.GetFileName(file.Path), folder == "." ? null : folder, file.Counts, null, file.Path, true, openFile));
                if (openFile)
                {
                    rows.AddRange(mutants.Select(m => new MutationRowViewModel(
                        $"{key}|{m.Start.Line}:{m.Start.Character}-{m.End.Line}:{m.End.Character}|{m.Mutator}|{m.Replacement}", 2, Describe(m), Localizer.Format("msg.mutation.line", "line {0} · {1}", m.Start.Line + 1, StatusText(m)), default, m, file.Path, false, false)));
                }
            }
        }

        Rows.Patch(rows, (row, r) => row.Is(r), r => r, (row, r) => row.IsExpanded = r.IsExpanded);
        Selected = selected is null ? null : Rows.FirstOrDefault(r => r.Key == selected);
        var counts = projects.Aggregate(default(MutationCounts), (sum, p) => sum + p.Counts);
        Summary = counts.Total == 0
            ? string.Empty
            : Localizer.Format("msg.mutation.summary", "Score {0}: the tests noticed {1} of {2} changes · {3} survived · {4} in code no test runs · {5} · {6}",
                MutationRowViewModel.Percent(counts.Score), counts.Detected, counts.Total, counts.Survived, counts.NoCoverage, _scope ?? string.Empty,
                _store.RanAt?.ToLocalTime().ToString("t", CultureInfo.CurrentCulture) ?? string.Empty).TrimEnd(' ', '·');
        OnPropertyChanged(nameof(HasRows));
        OnPropertyChanged(nameof(ShowsEmpty));
        OnPropertyChanged(nameof(EmptyText));
        RaiseCommands();
    }

    private List<Mutant> Shown(MutatedFile file, MutatedProject project, string filter) =>
        [.. file.Mutants.Where(m => (m.IsUndetected || (_showAll && m.Status is not MutantStatus.Ignored))
            && (filter.Length == 0 || new[] { project.Name, Path.GetFileName(file.Path), m.Mutator, m.Original, m.Replacement ?? string.Empty }.Any(t => t.Contains(filter, StringComparison.OrdinalIgnoreCase))))];

    /// <summary>A mutant in a line: <c>total &gt; 100 → total &gt;= 100</c>.</summary>
    internal static string Describe(Mutant mutant)
    {
        var original = OneLine(mutant.Original);
        return mutant.Replacement is not { } replacement ? $"{mutant.Mutator}: {original}"
            : OneLine(replacement) is { Length: > 0 } changed ? $"{original} → {changed}"
            : Localizer.Format("msg.mutation.removedCode", "{0} removed", original);
    }

    private static string OneLine(string code)
    {
        var line = string.Join(' ', code.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return line.Length <= 120 ? line : line[..119] + "…";
    }

    /// <summary>Several lines of code without the indentation they share: the first begins at the change, the others at the file's.</summary>
    private static string Unindented(string code, int column)
    {
        var lines = code.ReplaceLineEndings("\n").Split('\n');
        return string.Join('\n', lines.Select((line, i) => i == 0 ? line : line[Math.Min(line.TakeWhile(c => c is ' ' or '\t').Count(), column)..]));
    }

    internal static string StatusText(Mutant mutant) => mutant.Status switch
    {
        MutantStatus.Survived when mutant.OnlyFailingTests => Localizer.Get("msg.mutation.statusOnlyFailing", "only failing tests run it"),
        MutantStatus.Survived => Localizer.Get("msg.mutation.statusSurvived", "survived"),
        MutantStatus.NoCoverage => Localizer.Get("msg.mutation.statusNoCoverage", "no test runs it"),
        MutantStatus.Killed => Localizer.Get("msg.mutation.statusKilled", "noticed"),
        MutantStatus.Timeout => Localizer.Get("msg.mutation.statusTimeout", "noticed (time limit)"),
        _ => Localizer.Get("msg.mutation.statusUntested", "couldn't be tested"),
    };

    private static string Explain(Mutant mutant) => mutant.Status switch
    {
        MutantStatus.Survived when mutant.OnlyFailingTests => Localizer.Get("msg.mutation.explainOnlyFailing", "Every test that runs this code already fails without the change, so none can notice it. Fix those tests, then run the mutation tests again."),
        MutantStatus.Survived => Localizer.Get("msg.mutation.explainSurvived", "Every test still passes with this change. Add an assertion that fails with it, unless the change makes no difference."),
        MutantStatus.NoCoverage => Localizer.Get("msg.mutation.explainNoCoverage", "No test runs this code."),
        MutantStatus.Killed when mutant.KilledBy.Count > 0 => Localizer.Format("msg.mutation.explainKilled", "Noticed by {0}.", string.Join(", ", mutant.KilledBy)),
        MutantStatus.Timeout => Localizer.Get("msg.mutation.explainTimeout", "The tests ran into their time limit with this change, which counts as noticed."),
        MutantStatus.Killed => StatusText(mutant),
        _ => mutant.Reason ?? Localizer.Get("msg.mutation.explainUntested", "This change couldn't be tested."),
    };

    public void SetExpanded(MutationRowViewModel row, bool expanded)
    {
        if (row.HasChildren && (expanded ? _collapsed.Remove(row.Key) : _collapsed.Add(row.Key)))
        {
            Refresh();
        }
    }

    /// <summary>Selects a mutant, with what hides it out of the way: a search, or its project or file collapsed.</summary>
    internal void Reveal(Mutant mutant)
    {
        FilterText = string.Empty;
        foreach (var project in _store.Projects.Where(p => p.Files.Any(f => f.Mutants.Contains(mutant))))
        {
            _collapsed.Remove(project.Path);
            _collapsed.Remove(project.Path + "|" + mutant.Path);
        }

        Refresh();
        Selected = Rows.FirstOrDefault(r => ReferenceEquals(r.Mutant, mutant));
    }

    /// <summary>Goes to the selected mutant's code, or opens the selected file.</summary>
    public Task OpenSelectedAsync() => _selected switch
    {
        { Mutant: { } mutant } => _shell.OpenMutantAsync(mutant),
        { Path: { } path } => _shell.OpenFileAsync(path, preview: true),
        _ => Task.CompletedTask,
    };
}
