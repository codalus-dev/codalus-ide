using System.Collections.ObjectModel;
using System.Xml;
using System.Xml.Linq;
using Codalus.LanguageServices.Protocol;
using Codalus.Projects.Protocol;
using Codalus.Shell.Docking;
using Codalus.Shell.Infrastructure;
using Codalus.Workbench.Localization;
using Codalus.Workbench.Packages;

namespace Codalus.Shell.ViewModels;

/// <summary>A library's API changes in a document tab (M84): one for each project.</summary>
public sealed class ApiChangesDocument : ShellDocument
{
    public ApiChangesDocument(ApiChangesViewModel viewModel)
    {
        Id = IdOf(viewModel.Project);
        Title = Localizer.Format("msg.apiChanges.title", "API Changes: {0}", viewModel.ProjectName);
        ViewModel = viewModel;
    }

    public static string IdOf(string project) => "api:" + project;

    public override string Kind => "apiChanges";

    public ApiChangesViewModel ViewModel { get; }

    public override bool OnClose()
    {
        var closing = base.OnClose();
        if (closing)
        {
            ViewModel.Dispose();
        }

        return closing;
    }
}

/// <summary>What the window needs from the shell besides the comparison itself.</summary>
/// <param name="Symbols">Declarations of the ids on both sides; empty while the language host can't answer.</param>
/// <param name="GoTo">Opens a symbol in the project's source, or as released with an assembly; false when it isn't found.</param>
/// <param name="PickBaseline">Asks for another baseline (null: cancelled). Takes the package's id and the current one.</param>
/// <param name="Compared">The project was compared, or its accepted changes are others now.</param>
public sealed record ApiChangesContext(
    DialogViewModel Dialogs,
    Func<string, string, string[], CancellationToken, Task<ApiSymbol[]>> Symbols,
    Func<string, string?, string, Task<bool>> GoTo,
    Func<ApiBaseline?, Task<ApiBaselineChoice?>> PickBaseline,
    Action<string> ShowOutput,
    Action<IReadOnlyList<ApiChangeRowViewModel>> Compared);

/// <summary>What to compare with: a version, an assembly, or neither for the default.</summary>
public sealed record ApiBaselineChoice(string? Version, string? Assembly);

/// <summary>The window's filters.</summary>
public enum ApiChangeFilter
{
    All,
    Breaking,
    Accepted,
    Added,
}

/// <summary>
/// A library's public API against a released version of its package, or a built assembly (M84, ADR 0155): what was added,
/// removed and changed, which of it breaks, and the breaking changes accepted with a reason.
/// </summary>
public sealed class ApiChangesViewModel : ObservableObject, IDisposable
{
    private readonly PackageService _packages;
    private readonly ApiChangesContext _context;
    private CancellationTokenSource _load = new();
    private ApiBaselineChoice _choice;
    private ApiComparisonResult? _result;
    private List<ApiChangeRowViewModel> _all = [];
    private ApiFilterViewModel _filter;
    private ApiChangeRowViewModel? _selected;
    private string _search = string.Empty;
    private string? _error;
    private (string Rule, string Text)? _reveal;
    private bool _isLoading;
    private bool _isStopped;
    private bool _rebuilding;
    private bool _disposed;

    public ApiChangesViewModel(PackageService packages, string project, string projectName, ApiChangesContext context, ApiBaselineChoice? baseline = null)
    {
        _choice = baseline ?? new ApiBaselineChoice(null, null);
        _packages = packages;
        _context = context;
        Project = project;
        ProjectName = projectName;
        Filters =
        [
            new(ApiChangeFilter.All, Localizer.Get("msg.apiChanges.all", "All"), Select),
            new(ApiChangeFilter.Breaking, Localizer.Get("msg.apiChanges.breaking", "Breaking"), Select),
            new(ApiChangeFilter.Accepted, Localizer.Get("msg.apiChanges.accepted", "Accepted"), Select),
            new(ApiChangeFilter.Added, Localizer.Get("msg.apiChanges.added", "Added"), Select),
        ];
        _filter = Filters[0];
        _filter.SetSelected(true);
        CompareCommand = new RelayCommand(() => _ = CompareAsync(), () => !_isLoading);
        CancelCommand = new RelayCommand(Cancel, () => _isLoading);
        ChangeBaselineCommand = new RelayCommand(() => _ = ChangeBaselineAsync(), () => !_isLoading);
        ShowOutputCommand = new RelayCommand(() => _context.ShowOutput(_result?.Output ?? string.Empty));
        AcceptCommand = new RelayCommand(() => _ = AcceptAsync(_selected is { IsBreaking: true } row ? [row] : []), () => _selected is { IsBreaking: true });
        AcceptCheckedCommand = new RelayCommand(() => _ = AcceptAsync([.. Rows.Where(r => r is { IsChecked: true, IsBreaking: true })]), () => Rows.Any(r => r is { IsChecked: true, IsBreaking: true }));
        UndoAcceptCommand = new RelayCommand(UndoAccept, () => _selected is { IsAccepted: true });
        GoToCurrentCommand = new RelayCommand(() => _ = GoToAsync(released: false), () => _selected is { HasCurrent: true });
        GoToReleasedCommand = new RelayCommand(() => _ = GoToAsync(released: true), () => _selected is { HasReleased: true });
    }

    public string Project { get; }

    public string ProjectName { get; }

    public IReadOnlyList<ApiFilterViewModel> Filters { get; }

    public ObservableCollection<ApiChangeRowViewModel> Rows { get; } = [];

    public RelayCommand CompareCommand { get; }

    public RelayCommand CancelCommand { get; }

    public RelayCommand ChangeBaselineCommand { get; }

    public RelayCommand ShowOutputCommand { get; }

    /// <summary>Accepts the selected breaking change, with a reason.</summary>
    public RelayCommand AcceptCommand { get; }

    /// <summary>Accepts the ticked breaking changes, with one reason for all.</summary>
    public RelayCommand AcceptCheckedCommand { get; }

    public RelayCommand UndoAcceptCommand { get; }

    public RelayCommand GoToCurrentCommand { get; }

    public RelayCommand GoToReleasedCommand { get; }

    public string Search
    {
        get => _search;
        set
        {
            if (SetField(ref _search, value ?? string.Empty))
            {
                ShowRows();
            }
        }
    }

    public ApiChangeRowViewModel? Selected
    {
        get => _selected;
        set
        {
            if (!(_rebuilding && value is null) && SetField(ref _selected, value))
            {
                OnPropertyChanged(nameof(HasSelection));
                OnPropertyChanged(nameof(AsksForSelection));
                RefreshCommands();
            }
        }
    }

    public bool HasSelection => _selected is not null;

    /// <summary>The project is being built and compared.</summary>
    public bool IsLoading
    {
        get => _isLoading;
        private set
        {
            if (SetField(ref _isLoading, value))
            {
                Refresh();
            }
        }
    }

    public bool HasSummary => Summary.Length > 0;

    /// <summary>There are changes to select, and none is.</summary>
    public bool AsksForSelection => Rows.Count > 0 && !HasSelection;

    public string? Error => _error ?? _result?.Error switch
    {
        null => null,
        ApiComparisonErrors.NotPublished => Localizer.Format("msg.apiChanges.notPublished", "No package source has a stable version of {0} to compare with. Choose a version or a built assembly with Change Baseline.", _result.Baseline.PackageId),
        ApiComparisonErrors.VersionNotFound => Localizer.Format("msg.apiChanges.versionNotFound", "No package source has {0} {1}. Choose another version with Change Baseline.", _result.Baseline.PackageId, _result.Baseline.Version ?? string.Empty),
        ApiComparisonErrors.NoAssembly => Localizer.Format("msg.apiChanges.noAssembly", "{0} has no assembly that one of the project's frameworks can be compared with.", BaselineName(_result.Baseline)),
        ApiComparisonErrors.BuildFailed => Localizer.Format("msg.apiChanges.buildFailed", "{0} doesn't build, so it can't be compared. Fix its errors, then compare again.", ProjectName),
        ApiComparisonErrors.SdkTooOld => Localizer.Get("msg.apiChanges.sdkTooOld", "The solution's .NET SDK can't compare APIs. It needs the .NET 8 SDK or later."),
        { } other => other,
    };

    public bool HasError => Error is not null;

    public bool HasOutput => _result is { Error: ApiComparisonErrors.BuildFailed, Output.Length: > 0 };

    /// <summary>What was compared with what.</summary>
    public string Summary
    {
        get
        {
            if (_isLoading)
            {
                return Localizer.Format("msg.apiChanges.comparing", "Building {0} and comparing its public API…", ProjectName);
            }

            if (_result is null && _isStopped)
            {
                return Localizer.Get("msg.apiChanges.cancelled", "Cancelled, so nothing was compared.");
            }

            if (_result is not { Error: null } result)
            {
                return string.Empty;
            }

            var with = Localizer.Format("msg.apiChanges.comparedWith", "Compared with {0}.", BaselineName(result.Baseline));
            return result.Baseline.FromProject ? with + " " + Localizer.Get("msg.apiChanges.fromProject", "The project names this version for package validation.") : with;
        }
    }

    /// <summary>Frameworks that packages users have today and the next one wouldn't serve, and those the release didn't have.</summary>
    public string? Warning
    {
        get
        {
            if (_result is not { Error: null } result)
            {
                return null;
            }

            var lines = new List<string>();
            if (result.DroppedFrameworks.Length > 0)
            {
                lines.Add(Localizer.Format("msg.apiChanges.dropped", "The project no longer supports frameworks of the release, which breaks their users: {0}.", string.Join(", ", result.DroppedFrameworks)));
            }

            if (result.Frameworks.Where(f => f.BaselineAssembly is null).Select(f => f.Framework).ToList() is { Count: > 0 } fresh)
            {
                lines.Add(Localizer.Format("msg.apiChanges.newFrameworks", "Not in the release, so not compared: {0}.", string.Join(", ", fresh)));
            }

            return lines.Count == 0 ? null : string.Join(Environment.NewLine, lines);
        }
    }

    public bool HasWarning => Warning is not null;

    public bool HasBreaking => _all.Any(r => r.IsBreaking);

    public bool IsEmpty => !_isLoading && _result is { Error: null } && _error is null && Rows.Count == 0;

    public string EmptyText =>
        _all.Count == 0 ? Localizer.Get("msg.apiChanges.none", "The public API is the same as the baseline's.")
        : _search.Trim().Length > 0 ? Localizer.Get("msg.apiChanges.noMatch", "No change matches the search.")
        : _filter.Filter switch
        {
            ApiChangeFilter.Breaking => Localizer.Get("msg.apiChanges.noneBreaking", "No change breaks the library's users."),
            ApiChangeFilter.Accepted => Localizer.Get("msg.apiChanges.noneAccepted", "No breaking change is accepted."),
            _ => Localizer.Get("msg.apiChanges.noneAdded", "Nothing was added to the public API."),
        };

    private static string BaselineName(ApiBaseline baseline) => baseline.Assembly ?? $"{baseline.PackageId} {baseline.Version}".TrimEnd();

    public async Task CompareAsync()
    {
        if (_disposed)
        {
            return;
        }

        var load = new CancellationTokenSource();
        var previous = Interlocked.Exchange(ref _load, load);
        await previous.CancelAsync().ConfigureAwait(true);
        previous.Dispose();
        var token = load.Token;
        _error = null;
        _isStopped = false;
        IsLoading = true;
        try
        {
            var result = await _packages.CompareApiAsync(Project, token, _choice.Version, _choice.Assembly).ConfigureAwait(true);
            var suppressions = await LoadSuppressionsAsync(result).ConfigureAwait(true);
            var rows = ApiComparison.Differences(result, suppressions).Select(d => new ApiChangeRowViewModel(d, OnChecked)).ToList();
            await ReadSymbolsAsync(rows, token).ConfigureAwait(true);
            if (!token.IsCancellationRequested)
            {
                (_result, _all) = (result, [.. rows.OrderBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase)]);
                ShowRows();
                RevealChange();
                _context.Compared(_all);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (PackageManagerViewModel.IsExpected(ex) || ex is XmlException or UnauthorizedAccessException)
        {
            if (!token.IsCancellationRequested)
            {
                _error = ex.Message;
            }
        }
        finally
        {
            if (ReferenceEquals(_load, load))
            {
                IsLoading = false;
            }
        }
    }

    /// <summary>The C# projects are loaded: declarations that couldn't be told before can be now.</summary>
    public async Task OnProjectsLoadedAsync()
    {
        if (_disposed || _isLoading || _all.Where(r => r.Symbol is null).ToList() is not { Count: > 0 } unknown)
        {
            return;
        }

        var token = _load.Token;
        try
        {
            await ReadSymbolsAsync(unknown, token).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (!token.IsCancellationRequested && unknown.Any(r => r.Symbol is not null))
        {
            _all = [.. _all.OrderBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase)];
            ShowRows();
            _context.Compared(_all);
        }
    }

    private async Task ReadSymbolsAsync(IReadOnlyList<ApiChangeRowViewModel> rows, CancellationToken token)
    {
        foreach (var group in rows.Where(r => r.Baseline is not null).GroupBy(r => r.Baseline!, StringComparer.Ordinal))
        {
            var symbols = (await _context.Symbols(Project, group.Key, [.. group.Select(r => r.Difference.SymbolId).Distinct(StringComparer.Ordinal)], token).ConfigureAwait(true))
                .DistinctBy(s => s.Id).ToDictionary(s => s.Id, StringComparer.Ordinal);
            foreach (var row in group)
            {
                row.Symbol = symbols.GetValueOrDefault(row.Difference.SymbolId);
            }
        }
    }

    private static Task<XDocument?> LoadSuppressionsAsync(ApiComparisonResult result) =>
        result.SuppressionFile is { } file ? Task.Run(() => ApiSuppressions.Load(file)) : Task.FromResult<XDocument?>(null);

    private void Cancel()
    {
        _isStopped = true;
        _load.Cancel();
    }

    private async Task ChangeBaselineAsync()
    {
        if (await _context.PickBaseline(_result?.Baseline).ConfigureAwait(true) is { } choice)
        {
            _choice = choice;
            await CompareAsync().ConfigureAwait(true);
        }
    }

    private async Task AcceptAsync(IReadOnlyList<ApiChangeRowViewModel> rows)
    {
        if (rows.Count == 0 || _result?.SuppressionFile is not { } file)
        {
            return;
        }

        var accept = Localizer.Get("msg.apiChanges.accept", "Accept");
        var message = rows.Count == 1
            ? Localizer.Format("msg.apiChanges.acceptMessage", "Why may {0} break the library's users? The change and the reason go into {1}, and dotnet pack accepts it too.", rows[0].Name, Path.GetFileName(file))
            : Localizer.Format("msg.apiChanges.acceptManyMessage", "Why may these {0} changes break the library's users? They go into {1} with the reason, and dotnet pack accepts them too.", rows.Count, Path.GetFileName(file));
        var answer = await _context.Dialogs.ShowAsync(new DialogRequest(
            rows.Count == 1 ? Localizer.Get("msg.apiChanges.acceptTitle", "Accept Breaking Change") : Localizer.Get("msg.apiChanges.acceptManyTitle", "Accept Breaking Changes"), message, [accept, Localizer.Get("msg.apiChanges.cancel", "Cancel")])
        {
            Input = string.Empty,
            Validate = text => string.IsNullOrWhiteSpace(text) ? Localizer.Get("msg.apiChanges.reasonNeeded", "Say why, for whoever reads the file next.") : null,
        }).ConfigureAwait(true);
        if (answer.Button == accept && !string.IsNullOrWhiteSpace(answer.Input))
        {
            await WriteAsync(file, () => ApiSuppressions.Accept(file, Changes(rows), answer.Input)).ConfigureAwait(true);
        }
    }

    private void UndoAccept()
    {
        if (_selected is { IsAccepted: true } row && _result?.SuppressionFile is { } file)
        {
            _ = WriteAsync(file, () => ApiSuppressions.Remove(file, Changes([row])));
        }
    }

    private static List<(ApiChange Change, ApiFrameworkComparison Framework)> Changes(IEnumerable<ApiChangeRowViewModel> rows) =>
        [.. rows.SelectMany(r => r.Difference.Frameworks.Select(f => (r.Difference.Change, f)))];

    private async Task WriteAsync(string file, Action write)
    {
        try
        {
            var result = _result!;
            var suppressions = await Task.Run(() =>
            {
                write();
                return ApiSuppressions.Load(file);
            }).ConfigureAwait(true);
            if (!ReferenceEquals(result, _result))
            {
                return; // compared again meanwhile, with the file as it is now
            }

            var symbols = _all.ToDictionary(r => r.Key, r => r.Symbol, StringComparer.Ordinal);
            _error = null;
            _all = [.. ApiComparison.Differences(result, suppressions)
                .Select(d => new ApiChangeRowViewModel(d, OnChecked))
                .Select(r =>
                {
                    r.Symbol = symbols.GetValueOrDefault(r.Key);
                    return r;
                })
                .OrderBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase)];
            ShowRows();
            _context.Compared(_all);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or XmlException)
        {
            _error = Localizer.Format("msg.apiChanges.writeFailed", "{0} couldn't be changed: {1}", Path.GetFileName(file), ex.Message);
            Refresh();
        }
    }

    private async Task GoToAsync(bool released)
    {
        if (_selected is not { } row)
        {
            return;
        }

        if (!await _context.GoTo(Project, released ? row.Baseline : null, row.Difference.SymbolId).ConfigureAwait(true))
        {
            _error = Localizer.Format("msg.apiChanges.notFound", "The declaration of {0} wasn't found.", row.Name);
            Refresh();
        }
    }

    /// <summary>Selects the change that an Error List row is about, once the comparison is there: its rule, and a text with its name.</summary>
    public void Reveal(string rule, string text)
    {
        _reveal = (rule, text);
        if (_result is not null && !_isLoading)
        {
            RevealChange();
        }
    }

    private void RevealChange()
    {
        if (_reveal is not var (rule, text))
        {
            return;
        }

        _reveal = null;
        if (Find(_all, rule, text) is { } row)
        {
            _search = string.Empty;
            OnPropertyChanged(nameof(Search));
            Select(Filters[0]);
            Selected = row;
        }
    }

    /// <summary>
    /// The change that a message is about. Ours has the row's name; the SDK's writes parameters' types with their
    /// namespaces, and an enum member as "field 'Closed' in enum 'OrderState'", so there the member's and its type's names do.
    /// </summary>
    internal static ApiChangeRowViewModel? Find(IEnumerable<ApiChangeRowViewModel> rows, string rule, string text) =>
        rows.Where(r => r.Rule == rule && r.Name.Split('(')[0].Split('.').All(part => text.Contains(part, StringComparison.Ordinal)))
            .MaxBy(r => (text.Contains(r.Name, StringComparison.Ordinal), r.Name.Length));

    private void Select(ApiFilterViewModel filter)
    {
        _filter = filter;
        foreach (var other in Filters)
        {
            other.SetSelected(other == filter);
        }

        ShowRows();
    }

    private void ShowRows()
    {
        foreach (var filter in Filters)
        {
            filter.Count = _result is { Error: null } ? _all.Count(r => Has(filter.Filter, r)) : -1;
        }

        var selected = _selected?.Key;
        var words = _search.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        _rebuilding = true;
        try
        {
            Rows.Clear();
            foreach (var row in _all.Where(r => Has(_filter.Filter, r) && words.All(r.Matches)))
            {
                Rows.Add(row);
            }
        }
        finally
        {
            _rebuilding = false;
        }

        Selected = Rows.FirstOrDefault(r => r.Key == selected);
        Refresh();
    }

    private static bool Has(ApiChangeFilter filter, ApiChangeRowViewModel row) => filter switch
    {
        ApiChangeFilter.Breaking => row.IsBreaking,
        ApiChangeFilter.Accepted => row.IsAccepted,
        ApiChangeFilter.Added => row.Difference.Change.Kind == ApiChange.Added,
        _ => true,
    };

    private void OnChecked() => AcceptCheckedCommand.RaiseCanExecuteChanged();

    private void Refresh()
    {
        foreach (var name in new[] { nameof(Summary), nameof(HasSummary), nameof(AsksForSelection), nameof(Error), nameof(HasError), nameof(HasOutput), nameof(Warning), nameof(HasWarning), nameof(HasBreaking), nameof(IsEmpty), nameof(EmptyText) })
        {
            OnPropertyChanged(name);
        }

        RefreshCommands();
    }

    private void RefreshCommands()
    {
        foreach (var command in new[] { CompareCommand, CancelCommand, ChangeBaselineCommand, AcceptCommand, AcceptCheckedCommand, UndoAcceptCommand, GoToCurrentCommand, GoToReleasedCommand })
        {
            command.RaiseCanExecuteChanged();
        }
    }

    public void Dispose()
    {
        if (!_disposed)
        {
            _disposed = true;
            _load.Cancel();
            _load.Dispose();
            _context.Compared([]);
        }
    }
}

/// <summary>A filter of the API changes, with its count.</summary>
public sealed class ApiFilterViewModel(ApiChangeFilter filter, string name, Action<ApiFilterViewModel> select) : ObservableObject
{
    private int _count = -1;
    private bool _isSelected;

    public ApiChangeFilter Filter { get; } = filter;

    /// <summary>Not known (-1) before the first comparison.</summary>
    public int Count
    {
        get => _count;
        set
        {
            if (SetField(ref _count, value))
            {
                OnPropertyChanged(nameof(Label));
            }
        }
    }

    public string Label => _count < 0 ? name : $"{name} {_count}";

    /// <summary>The filters are tabs: checking one unchecks the others, and the checked one can't be unchecked.</summary>
    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (value)
            {
                select(this);
            }
            else
            {
                Avalonia.Threading.Dispatcher.UIThread.Post(() => OnPropertyChanged());
            }
        }
    }

    internal void SetSelected(bool selected) => SetField(ref _isSelected, selected, nameof(IsSelected));
}

/// <summary>A type or member that differs.</summary>
public sealed class ApiChangeRowViewModel(ApiDifference difference, Action onChecked) : ObservableObject, Controls.ISortableRow
{
    private bool _isChecked;
    private ApiSymbol? _symbol;

    public ApiDifference Difference { get; } = difference;

    /// <summary>Its declarations on both sides; null while the language host can't tell.</summary>
    public ApiSymbol? Symbol
    {
        get => _symbol;
        internal set
        {
            if (SetField(ref _symbol, value))
            {
                OnPropertyChanged(string.Empty); // every text comes from it
            }
        }
    }

    public string Key => Difference.Change.Rule + " " + Difference.Change.Target;

    /// <summary>The first framework that has it is the one declarations are looked up in.</summary>
    public string? Baseline => Difference.Frameworks.Select(f => f.BaselineAssembly).FirstOrDefault(a => a is not null);

    public bool IsChecked
    {
        get => _isChecked;
        set
        {
            if (SetField(ref _isChecked, value))
            {
                onChecked();
            }
        }
    }

    public bool IsBreaking => Difference.IsBreaking;

    public bool IsAccepted => Difference.IsAccepted;

    /// <summary>The name with its type, or the documentation id's own when the symbol isn't known.</summary>
    public string Name => Symbol is { } symbol
        ? symbol.ContainingType is { Length: > 0 } type ? $"{type}.{symbol.Name}" : symbol.Name
        : Difference.SymbolId is [_, ':', .. var id] ? id : Difference.SymbolId;

    public string? Namespace => Symbol?.Namespace;

    public string Icon => SymbolNodeViewModel.IconFor(Symbol?.Kind ?? (Difference.SymbolId.StartsWith("T:", StringComparison.Ordinal) ? SymbolKind.Class : SymbolKind.Method));

    /// <summary>Added, removed or changed. A member that both sides have under one id (another return type) changed.</summary>
    public string Change => Difference.Change.Kind switch
    {
        ApiChange.Added => Localizer.Get("msg.apiChanges.kindAdded", "Added"),
        ApiChange.Removed when !IsOnBothSides => Localizer.Get("msg.apiChanges.kindRemoved", "Removed"),
        _ => Localizer.Get("msg.apiChanges.kindChanged", "Changed"),
    };

    public string Frameworks => string.Join(", ", Difference.Frameworks.Select(f => f.Framework));

    public string? Released => Symbol?.Released;

    public string? Current => Symbol?.Current;

    public bool HasReleased => Released is not null;

    public bool HasCurrent => Current is not null;

    /// <summary>Both sides have a member of this name and parameters: what differs is its type.</summary>
    private bool IsOnBothSides => HasReleased && HasCurrent;

    public string? Reason => Difference.Reason;

    public string ReasonText => string.IsNullOrEmpty(Reason) ? Localizer.Get("msg.apiChanges.noReason", "Accepted without a reason.") : Localizer.Format("msg.apiChanges.reason", "Accepted: {0}", Reason);

    public string Rule => Difference.Change.Rule;

    /// <summary>What the SDK's rule found, and why it matters.</summary>
    public string Explanation => Difference.Change switch
    {
        { Kind: ApiChange.Added, Breaking: false } => Localizer.Get("msg.apiChanges.ruleAdded", "It's new. Code that uses the release isn't affected."),
        { Rule: "CP0001" } => Localizer.Get("msg.apiChanges.ruleType", "The type is gone or no longer public. Code that uses it stops working."),
        { Rule: "CP0002" } when IsOnBothSides => Localizer.Get("msg.apiChanges.ruleReturnType", "The member has another type. Compiled code looks for the released one, and stops working."),
        { Rule: "CP0002" } => Localizer.Get("msg.apiChanges.ruleMember", "No member has this signature any more. Code that uses it stops working, even when a similar one replaced it: compiled code looks for the exact parameters and return type."),
        { Rule: "CP0005" } => Localizer.Get("msg.apiChanges.ruleAbstract", "A new abstract member: classes that derive from the type don't have it, and no longer compile or load."),
        { Rule: "CP0006" } => Localizer.Get("msg.apiChanges.ruleInterfaceMember", "A new interface member: classes that implement the interface don't have it, and no longer compile or load. A default implementation avoids that."),
        { Rule: "CP0007" } => Localizer.Get("msg.apiChanges.ruleBaseType", "The type no longer derives from a class it did, so it can't be used as one."),
        { Rule: "CP0008" } => Localizer.Get("msg.apiChanges.ruleBaseInterface", "The type no longer implements an interface it did, so it can't be used as one."),
        { Rule: "CP0009" } => Localizer.Get("msg.apiChanges.ruleSealed", "The type can't be derived from any more: it's sealed, or has no constructor that others can call."),
        { Rule: "CP0010" } => Localizer.Get("msg.apiChanges.ruleEnumType", "The enum's underlying type is another one, so compiled code that uses it stops working."),
        { Rule: "CP0011" } => Localizer.Get("msg.apiChanges.ruleEnumValue", "The enum member has another value. Compiled code keeps the old one."),
        { Rule: "CP0012" } => Localizer.Get("msg.apiChanges.ruleVirtualRemoved", "The member is no longer virtual, so it can't be overridden."),
        { Rule: "CP0013" } => Localizer.Get("msg.apiChanges.ruleVirtualAdded", "The member is virtual now."),
        { Rule: "CP0014" or "CP0015" or "CP0016" } => Localizer.Get("msg.apiChanges.ruleAttribute", "An attribute was added, removed or given other values."),
        { Rule: "CP0017" } => Localizer.Get("msg.apiChanges.ruleParameterName", "A parameter has another name. Code that names it in the call no longer compiles."),
        { Rule: "CP0018" } => Localizer.Get("msg.apiChanges.ruleInterfaceSealed", "The interface's default member is sealed, so it can't be implemented any more."),
        { Rule: "CP0019" } => Localizer.Get("msg.apiChanges.ruleVisibilityReduced", "Fewer callers can see it than before."),
        { Rule: "CP0020" } => Localizer.Get("msg.apiChanges.ruleVisibilityExpanded", "More callers can see it than before."),
        { Rule: "CP0021" } => Localizer.Get("msg.apiChanges.ruleConstraint", "A type parameter has other constraints."),
        _ => Localizer.Get("msg.apiChanges.ruleOther", "The SDK's comparison reports a difference here."),
    };

    public string AccessibleName => string.Join(", ", new[]
    {
        Name,
        Change,
        IsBreaking ? Localizer.Get("msg.apiChanges.breakingName", "breaking") : null,
        IsAccepted ? Localizer.Get("msg.apiChanges.acceptedName", "breaking, accepted") : null,
    }.Where(s => s is not null));

    public bool Matches(string word) =>
        Name.Contains(word, StringComparison.OrdinalIgnoreCase) || Difference.Change.Target.Contains(word, StringComparison.OrdinalIgnoreCase)
        || Rule.Contains(word, StringComparison.OrdinalIgnoreCase) || Reason?.Contains(word, StringComparison.OrdinalIgnoreCase) == true;

    public object? SortValue(string key) => key switch
    {
        "name" => Name,
        "change" => Change,
        "breaking" => IsBreaking ? 0 : IsAccepted ? 1 : 2,
        "frameworks" => Frameworks,
        _ => null,
    };
}
