using System.Globalization;
using Avalonia;
using Codalus.LanguageServices.Protocol;
using Codalus.Shell.Infrastructure;
using Codalus.Workbench.Localization;
using Codalus.Workbench.Settings;
using Range = Codalus.LanguageServices.Protocol.Range;

namespace Codalus.Shell.ViewModels;

/// <summary>A search as it was asked for, so it can run again: its scope, the document of a project's or a selection's, and what to call that.</summary>
public sealed record DuplicateCodeSearch(DuplicateCodeScope Scope, TextDocumentIdentifier? Document, Range? Range, string? Of);

/// <summary>A line of the preview: its number in the file and its code.</summary>
public sealed record DuplicateCodeLine(string Number, string Text, string? Path);

/// <summary>One visible line of the Duplicate Code tree: a group, or one of its places.</summary>
public sealed class DuplicateRowViewModel(string key, DuplicateCodeGroup group, DuplicateCodePlace? place, bool expanded) : ObservableObject, ITreeRow
{
    private bool _isExpanded = expanded;

    public string Key { get; } = key;

    public DuplicateCodeGroup Group { get; } = group;

    /// <summary>The place of a place's row; null for the group's.</summary>
    public DuplicateCodePlace? Place { get; } = place;

    public int Depth => Place is null ? 0 : 1;

    public Thickness Indent => new(4 + (Depth * TreeMetrics.IndentPerLevel), 0, 0, 0);

    public string Icon => Place is null ? "duplicate" : "method";

    public string Label => Place is { } place
        ? DuplicateCodeViewModel.MemberOf(place)
        : string.Join(", ", Group.Places.Select(DuplicateCodeViewModel.MemberOf).Distinct().Take(4));

    public string Detail => Place is { } place ? $"{DuplicateCodeViewModel.FileOf(place)} · {place.Project}" : string.Empty;

    public string Alike => Place is not null ? string.Empty : DuplicateCodeViewModel.AlikeText(Group);

    public string Lines => (Place?.Lines ?? Group.Places.Max(p => p.Lines)).ToString(CultureInfo.CurrentCulture);

    public string Places => Place is not null ? string.Empty : Group.Places.Length.ToString(CultureInfo.CurrentCulture);

    public bool HasChildren => Place is null;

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

    public string AccessibleName => Place is not null
        ? $"{Label}, {Detail}"
        : Localizer.Format("msg.duplicateCode.rowAccessibleName", "{0}: {1} places, {2} lines, {3}", Label, Places, Lines, Alike);

    internal bool Is(DuplicateRowViewModel other) => Key == other.Key && ReferenceEquals(Group, other.Group) && ReferenceEquals(Place, other.Place);
}

/// <summary>
/// Duplicate Code (M86, ADR 0165): the last search's groups, the most copied code first, each with its places; the selected place's code beside
/// the list, compared with another, opened, or made a method that the group's places call.
/// </summary>
public sealed class DuplicateCodeViewModel : ObservableObject, IDisposable
{
    public const string ToolWindowId = "duplicateCode";
    public const string MinimumStatementsSetting = "duplicateCode.minimumStatements";
    public const string SmallEditsSetting = "duplicateCode.smallEdits";

    /// <summary>The part of the statements that a copy with small edits shares with the others.</summary>
    internal const double SmallEditsSimilarity = 0.8;

    private static readonly int[] s_sizes = [3, 4, 6, 10, 15, 25, 50];

    private readonly ShellHost _shell;
    private readonly HashSet<string> _collapsed = new(StringComparer.Ordinal);
    private DuplicateCodeGroup[] _groups = [];
    private DuplicateCodeSearch? _search;
    private CancellationTokenSource? _cts;
    private DuplicateRowViewModel? _selected;
    private string _filterText = string.Empty;
    private string _summary = string.Empty;
    private string? _progress;
    private string? _message;
    private int _minimumStatements;
    private int _savedMinimum;
    private bool _smallEdits;
    private bool _savedSmallEdits;

    public DuplicateCodeViewModel(ShellHost shell)
    {
        _shell = shell;
        _minimumStatements = _savedMinimum = SavedMinimum;
        _smallEdits = _savedSmallEdits = SavedSmallEdits;
        SolutionCommand = new RelayCommand(() => _ = shell.FindDuplicateCodeAsync(DuplicateCodeScope.Solution));
        ProjectCommand = new RelayCommand(() => _ = shell.FindDuplicateCodeAsync(DuplicateCodeScope.Project));
        StopCommand = new RelayCommand(() => _cts?.Cancel(), () => IsRunning);
        ClearCommand = new RelayCommand(Clear, () => !IsRunning && (_search is not null || HasMessage));
        CollapseAllCommand = new RelayCommand(
            () =>
            {
                _collapsed.UnionWith(_groups.Select(Key));
                Refresh();
            },
            () => HasRows);
        OpenCommand = new RelayCommand(() => _ = OpenSelectedAsync(), () => HasDetails);
        CompareCommand = new RelayCommand(() => _ = CompareAsync(), () => HasDetails);
        ExtractCommand = new RelayCommand(() => _ = ExtractAsync(), () => HasDetails && !IsRunning);
        shell.Workbench.Settings.Changed += OnSettingsChanged;
        shell.Solutions.SolutionChanged += OnSolutionChanged;
    }

    public ResettableCollection<DuplicateRowViewModel> Rows { get; } = [];

    public RelayCommand SolutionCommand { get; }

    public RelayCommand ProjectCommand { get; }

    public RelayCommand StopCommand { get; }

    public RelayCommand ClearCommand { get; }

    public RelayCommand CollapseAllCommand { get; }

    public RelayCommand OpenCommand { get; }

    public RelayCommand CompareCommand { get; }

    public RelayCommand ExtractCommand { get; }

    /// <summary>The sizes the toolbar offers, with the setting's own.</summary>
    public IReadOnlyList<int> Sizes => [.. s_sizes.Append(MinimumStatements).Distinct().Order()];

    public int MinimumStatements
    {
        get => _minimumStatements;
        set
        {
            if (value > 0 && SetField(ref _minimumStatements, value))
            {
                Save(MinimumStatementsSetting, _shell.Workbench.Settings.SetAsync(MinimumStatementsSetting, value, SettingScope.User, CancellationToken.None));
            }
        }
    }

    public bool SmallEdits
    {
        get => _smallEdits;
        set
        {
            if (SetField(ref _smallEdits, value))
            {
                Save(SmallEditsSetting, _shell.Workbench.Settings.SetAsync(SmallEditsSetting, value, SettingScope.User, CancellationToken.None));
            }
        }
    }

    private int SavedMinimum => Math.Clamp(_shell.Workbench.Settings.GetInt32(MinimumStatementsSetting, 6), 3, 1000);

    private bool SavedSmallEdits => _shell.Workbench.Settings.GetBoolean(SmallEditsSetting, true);

    public bool IsRunning => _progress is not null;

    /// <summary>What the search is doing; null when none is running.</summary>
    public string? ProgressText
    {
        get => _progress;
        private set
        {
            if (SetField(ref _progress, value))
            {
                OnPropertyChanged(nameof(IsRunning));
                RaiseState();
            }
        }
    }

    /// <summary>Why the last search has no results.</summary>
    public string? Message
    {
        get => _message;
        private set
        {
            if (SetField(ref _message, value))
            {
                OnPropertyChanged(nameof(HasMessage));
                RaiseState();
            }
        }
    }

    public bool HasMessage => _message is not null;

    public bool HasRows => Rows.Count > 0;

    public bool ShowsEmpty => !HasRows && !IsRunning && !HasMessage;

    public string EmptyText => _search is null
        ? Localizer.Get("msg.duplicateCode.noneYet", "Finds code that was copied, in C# and Visual Basic: the same code, code whose names or values were changed, and copies with small edits. Start with Solution or Project above, or select code in the editor and choose Find Copies of the Selected Code.")
        : _groups.Length > 0
            ? Localizer.Get("msg.duplicateCode.noMatch", "Nothing matches the search.")
            : _search.Scope == DuplicateCodeScope.Selection
                ? Localizer.Format("msg.duplicateCode.noCopies", "No copies of the selected code ({0}). A copy has at least {1} statements.", _search.Of, MinimumStatements)
                : Localizer.Format("msg.duplicateCode.noDuplicates", "No code of {0} statements or more is there twice.", MinimumStatements);

    public string Summary
    {
        get => _summary;
        private set => SetField(ref _summary, value);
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

    public DuplicateRowViewModel? Selected
    {
        get => _selected;
        set
        {
            if (SetField(ref _selected, value))
            {
                foreach (var name in new[] { nameof(HasDetails), nameof(DetailsTitle), nameof(DetailsStatus), nameof(Code) })
                {
                    OnPropertyChanged(name);
                }

                RaiseState();
            }
        }
    }

    /// <summary>The selected place; a group's is its first.</summary>
    public DuplicateCodePlace? SelectedPlace => _selected is null ? null : _selected.Place ?? _selected.Group.Places[0];

    public bool HasDetails => SelectedPlace is not null;

    public string DetailsTitle => SelectedPlace is { } place ? Name(place) : string.Empty;

    public string DetailsStatus => _selected?.Group switch
    {
        null => string.Empty,
        { Kind: DuplicateCodeKinds.Exact } g => Localizer.Format("msg.duplicateCode.explainExact", "The same {0} statements in {1} places.", g.Statements, g.Places.Length),
        { Kind: DuplicateCodeKinds.Renamed } g => Localizer.Format("msg.duplicateCode.explainRenamed", "The same {0} statements in {1} places, with other variable names or values.", g.Statements, g.Places.Length),
        var g => Localizer.Format("msg.duplicateCode.explainSimilar", "{0} of the statements are the same in {1} places. The others were added, removed or changed: compare them for a fix that is missing in one.", Percent(g.Similarity), g.Places.Length),
    };

    public IReadOnlyList<DuplicateCodeLine> Code => SelectedPlace is { } place
        ? [.. Unindented(place).Split('\n').Select((line, i) => new DuplicateCodeLine((place.Location.Range.Start.Line + i + 1).ToString(CultureInfo.InvariantCulture), line, PathOf(place)))]
        : [];

    /// <summary>The group's other places, to compare the selected one with.</summary>
    public IReadOnlyList<DuplicateCodePlace> Others => SelectedPlace is { } place ? [.. _selected!.Group.Places.Where(p => !ReferenceEquals(p, place))] : [];

    public async Task FindAsync(DuplicateCodeSearch search)
    {
        _cts?.Cancel();
        var cts = _cts = new CancellationTokenSource();
        Message = null;
        ProgressText = search.Scope switch
        {
            DuplicateCodeScope.Solution => Localizer.Get("msg.duplicateCode.searchingSolution", "Looking for duplicate code in the solution…"),
            DuplicateCodeScope.Project => Localizer.Format("msg.duplicateCode.searchingProject", "Looking for duplicate code in {0}…", search.Of),
            _ => Localizer.Format("msg.duplicateCode.searchingSelection", "Looking for copies of {0}…", search.Of),
        };
        try
        {
            var result = await _shell.DuplicateCodeAsync(new DuplicateCodeParams(search.Document, search.Range, MinimumStatements, SmallEdits ? SmallEditsSimilarity : 1), cts.Token).ConfigureAwait(true);
            if (cts.IsCancellationRequested)
            {
                return;
            }

            if (result is null)
            {
                Show(null, []);
                Message = Localizer.Get("msg.analysis.languageServiceNotRunning", "The C# language service is not running. Open a solution first.");
                return;
            }

            Show(search, result.Groups);
            Summary = SummaryOf(search, result);
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or InvalidOperationException or Codalus.Rpc.JsonRpcRemoteException or Codalus.Rpc.JsonRpcConnectionLostException)
        {
            if (_cts == cts)
            {
                Message = cts.IsCancellationRequested
                    ? Localizer.Get("msg.duplicateCode.stopped", "Stopped.")
                    : Localizer.Format("msg.duplicateCode.failed", "Could not look for duplicate code: {0}", ex.Message);
            }
        }
        finally
        {
            if (_cts == cts)
            {
                ProgressText = null;
                _cts = null;
            }

            cts.Dispose();
        }
    }

    private static string SummaryOf(DuplicateCodeSearch search, DuplicateCodeResult result)
    {
        if (result.Groups.Length == 0)
        {
            return string.Empty;
        }

        var where = search.Scope == DuplicateCodeScope.Solution ? Localizer.Get("msg.duplicateCode.theSolution", "Solution") : search.Of;
        return Localizer.Format("msg.duplicateCode.summary", "{0} · groups of duplicate code: {1} · places: {2} · files read: {3}", where, result.Groups.Length, result.Groups.Sum(g => g.Places.Length), result.Files);
    }

    private void Show(DuplicateCodeSearch? search, DuplicateCodeGroup[] groups)
    {
        _search = search;
        _groups = groups;
        _collapsed.Clear();
        _collapsed.UnionWith(groups.Skip(20).Select(Key)); // the largest open, the rest one line each
        Summary = string.Empty;
        Refresh();
        Selected ??= Rows.Count > 0 ? Rows[0] : null;
    }

    private void Clear()
    {
        Message = null;
        Show(null, []);
    }

    /// <summary>The option is saved as the search runs again with it: the settings may read it only once their file is reloaded.</summary>
    private void Save(string setting, Task saving)
    {
        _ = SaveAsync();
        if (_search is { } search)
        {
            _ = FindAsync(search);
        }

        async Task SaveAsync()
        {
            try
            {
                await saving.ConfigureAwait(true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Message = Localizer.Format("msg.duplicateCode.notSaved", "Could not save {0}: {1}", setting, ex.Message);
            }
        }
    }

    /// <summary>A setting changed in Options or its file, not by the toolbar (whose value the settings get later).</summary>
    private void OnSettingsChanged(object? sender, EventArgs e) => Ui.Post(() =>
    {
        if (_savedMinimum != SavedMinimum)
        {
            _savedMinimum = _minimumStatements = SavedMinimum;
            OnPropertyChanged(nameof(Sizes));
            OnPropertyChanged(nameof(MinimumStatements));
        }

        if (_savedSmallEdits != SavedSmallEdits)
        {
            _savedSmallEdits = _smallEdits = SavedSmallEdits;
            OnPropertyChanged(nameof(SmallEdits));
        }
    });

    /// <summary>Another solution (or none): what was found isn't its code.</summary>
    private void OnSolutionChanged(object? sender, EventArgs e) => Ui.Post(() =>
    {
        _cts?.Cancel();
        Clear();
    });

    public Task OpenSelectedAsync() => SelectedPlace is { } place ? _shell.OpenDuplicateAsync(place) : Task.CompletedTask;

    /// <summary>The selected place compared with <paramref name="other"/>, or the group's first other one.</summary>
    public Task CompareAsync(DuplicateCodePlace? other = null) =>
        SelectedPlace is { } place && (other ?? (Others is [var first, ..] ? first : null)) is { } right ? _shell.CompareDuplicatesAsync(place, right) : Task.CompletedTask;

    /// <summary>Extract Method for the selected place and the ones that do the same; what was found is searched again once the code changed.</summary>
    public async Task ExtractAsync()
    {
        if (SelectedPlace is { } place && await _shell.ExtractDuplicateAsync(place, Others).ConfigureAwait(true) && _search is { } search)
        {
            // A selection isn't at its place any more: its group is what was just changed.
            await FindAsync(search.Scope == DuplicateCodeScope.Selection ? new(DuplicateCodeScope.Solution, null, null, null) : search).ConfigureAwait(true);
        }
    }

    public void SetExpanded(DuplicateRowViewModel row, bool expanded)
    {
        if (row.HasChildren && (expanded ? _collapsed.Remove(row.Key) : _collapsed.Add(row.Key)))
        {
            Refresh();
        }
    }

    private void Refresh()
    {
        var selected = _selected?.Key;
        var filter = _filterText.Trim();
        var rows = new List<DuplicateRowViewModel>();
        foreach (var group in _groups)
        {
            var places = group.Places.Where(p => filter.Length == 0 || new[] { p.Member, p.Project, PathOf(p) ?? string.Empty, p.Text }.Any(t => t.Contains(filter, StringComparison.OrdinalIgnoreCase))).ToList();
            if (places.Count == 0)
            {
                continue;
            }

            var key = Key(group);
            var open = !_collapsed.Contains(key);
            rows.Add(new(key, group, null, open));
            if (open)
            {
                rows.AddRange(group.Places.Select(p => new DuplicateRowViewModel($"{key}|{p.Location.Uri}:{p.Location.Range.Start.Line}:{p.Location.Range.Start.Character}", group, p, false)));
            }
        }

        Rows.Patch(rows, (row, r) => row.Is(r), r => r, (row, r) => row.IsExpanded = r.IsExpanded);
        Selected = selected is null ? null : Rows.FirstOrDefault(r => r.Key == selected);
        OnPropertyChanged(nameof(HasRows));
        RaiseState();
    }

    private void RaiseState()
    {
        OnPropertyChanged(nameof(ShowsEmpty));
        OnPropertyChanged(nameof(EmptyText));
        foreach (var command in new[] { StopCommand, ClearCommand, CollapseAllCommand, OpenCommand, CompareCommand, ExtractCommand })
        {
            command.RaiseCanExecuteChanged();
        }
    }

    private static string Key(DuplicateCodeGroup group) =>
        string.Create(CultureInfo.InvariantCulture, $"{group.Places[0].Location.Uri}:{group.Places[0].Location.Range.Start.Line}:{group.Places[0].Location.Range.Start.Character}+{group.Statements}/{group.Places.Length}");

    internal static string? PathOf(DuplicateCodePlace place) => DocumentUris.ToPath(place.Location.Uri);

    internal static string FileOf(DuplicateCodePlace place) =>
        string.Create(CultureInfo.InvariantCulture, $"{Path.GetFileName(PathOf(place) ?? place.Location.Uri)}:{place.Location.Range.Start.Line + 1}");

    internal static string MemberOf(DuplicateCodePlace place) => place.Member.Length > 0 ? place.Member : Localizer.Get("msg.duplicateCode.topLevel", "Top-level statements");

    /// <summary>A place in words: <c>Order.Total (Order.cs:12)</c>.</summary>
    internal static string Name(DuplicateCodePlace place) => $"{MemberOf(place)} ({FileOf(place)})";

    internal static string AlikeText(DuplicateCodeGroup group) => group.Kind switch
    {
        DuplicateCodeKinds.Exact => Localizer.Get("msg.duplicateCode.exact", "The same"),
        DuplicateCodeKinds.Renamed => Localizer.Get("msg.duplicateCode.renamed", "Renamed"),
        _ => Percent(group.Similarity),
    };

    /// <summary>In whole percent, never 100: some statements differ.</summary>
    private static string Percent(double value) => Codalus.Workbench.Testing.CoverageCounts.Percent(Math.Floor(Math.Min(value * 100, 99)));

    /// <summary>The code without the indentation its lines share: its first line begins at the code, the others at the file's.</summary>
    internal static string Unindented(DuplicateCodePlace place)
    {
        var lines = place.Text.ReplaceLineEndings("\n").Split('\n');
        var column = place.Location.Range.Start.Character;
        return string.Join('\n', lines.Select((line, i) => i == 0 ? line : line[Math.Min(line.TakeWhile(c => c is ' ' or '\t').Count(), column)..]));
    }

    public void Dispose()
    {
        _shell.Workbench.Settings.Changed -= OnSettingsChanged;
        _shell.Solutions.SolutionChanged -= OnSolutionChanged;
        _cts?.Cancel();
    }
}
