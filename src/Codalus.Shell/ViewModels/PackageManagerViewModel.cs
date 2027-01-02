using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Input;
using Codalus.Projects.Protocol;
using Codalus.Rpc;
using Codalus.Shell.Docking;
using Codalus.Shell.Infrastructure;
using Codalus.Workbench.Notifications;
using Codalus.Workbench.Packages;
using Codalus.Workbench.Projects;
using Codalus.Workbench.Localization;

namespace Codalus.Shell.ViewModels;

/// <summary>The NuGet Package Manager tab of a project, or of the solution (<see cref="PackageManagerViewModel.Project"/> null).</summary>
public sealed class PackageManagerDocument : ShellDocument
{
    public PackageManagerDocument(PackageManagerViewModel viewModel)
    {
        Id = DocumentIdFor(viewModel.Project);
        Title = viewModel.Title;
        ViewModel = viewModel;
    }

    public override string Kind => "packageManager";

    public PackageManagerViewModel ViewModel { get; }

    public static string DocumentIdFor(string? project) => "nuget:" + (project ?? "solution");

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

/// <summary>What the package manager needs from the shell besides the workbench services.</summary>
public sealed record PackageManagerContext(
    DialogViewModel Dialogs,
    NotificationService Notifications,
    Action<string> OpenUrl,
    Action OpenSources,
    Action ShowRestoreOutput)
{
    /// <summary>Signs in to a package source by name (deferred from M9a); true when it did.</summary>
    public Func<string, Task<bool>>? SignIn { get; init; }

    /// <summary>Shows a package of a project in the dependency graph, with every path to it.</summary>
    public Action<string, string>? ShowInDependencyGraph { get; init; }

    /// <summary>Selects a transitive package of a project in Solution Explorer.</summary>
    public Action<string, string>? ShowInSolutionExplorer { get; init; }
}

public enum PackageTab
{
    Browse,
    Installed,
    Updates,
    Consolidate,
}

/// <summary>
/// The classic IDE's NuGet Package Manager (ADR 0012): Browse, Installed, Updates and (for the solution) Consolidate, with
/// a details pane to install, update or uninstall a version. Feeds are queried through the build host; installed data
/// comes from the project evaluations and assets files.
/// </summary>
public sealed class PackageManagerViewModel : ObservableObject, IDisposable
{
    public const int PageSize = 25;
    /// <summary>The Sources choice that searches every source (the translated text, shown and compared).</summary>
    private static string AllSources => Localizer.Get("msg.packageManagerViewModel.allSources", "All sources");

    /// <summary>The installed version shown when projects use different versions (the translated text, shown and compared).</summary>
    internal static string MultipleVersions => Localizer.Get("msg.packageManagerViewModel.multipleVersions", "multiple");

    private readonly PackageService _packages;
    private readonly SolutionService _solutions;
    private readonly PackageManagerContext _context;
    private readonly EventHandler _onPackagesChanged;
    private readonly EventHandler _onSourcesChanged;
    private readonly EventHandler<RestoreStateChangedEventArgs> _onRestoreState;
    private CancellationTokenSource _listLoad = new();
    private CancellationTokenSource _detailsLoad = new();
    private IReadOnlyList<ProjectPackages> _installed = [];
    private IReadOnlyList<ProjectPackages> _solutionInstalled = [];
    private Dictionary<string, PackageStatus> _status = new(StringComparer.OrdinalIgnoreCase);
    private PackageTab _tab = PackageTab.Browse;
    private string _search = string.Empty;
    private bool _includePrerelease;
    private string? _selectedSource = AllSources;
    private PackageRowViewModel? _selected;
    private PackageDetailsViewModel? _details;
    private bool _isLoading;
    private bool _isBusy;
    private string? _error;
    private string? _sourceErrors;
    private string? _restoreStatus;
    private bool _hasMore;
    private int _browseSkip;
    private int _updatesCount;
    private int _consolidateCount;
    private int _installedGeneration;
    private bool _disposed;
    private bool _groupBySource;
    private string? _toSelect; // the installed package to select once it's listed (ShowInstalled)
    private (ProjectInfo Project, IReadOnlyList<(string Framework, PackageOrigins Origins)> Frameworks)? _origins;

    public PackageManagerViewModel(PackageService packages, SolutionService solutions, string? project, PackageManagerContext context)
    {
        _packages = packages;
        _solutions = solutions;
        _context = context;
        Project = project;
        RefreshCommand = new RelayCommand(() => _ = RefreshAsync(refresh: true));
        LoadMoreCommand = new RelayCommand(() => _ = LoadMoreAsync());
        OpenSourcesCommand = new RelayCommand(context.OpenSources);
        UpdateSelectedCommand = new RelayCommand(() => _ = UpdateSelectedAsync());
        ShowRestoreOutputCommand = new RelayCommand(context.ShowRestoreOutput);
        SignInCommand = new RelayCommand(() => _ = SignInAsync());
        Sources.Add(AllSources);

        _onPackagesChanged = (_, _) => Ui.Post(() => _ = ReloadInstalledAsync());
        _onSourcesChanged = (_, _) => Ui.Post(() => _ = LoadSourcesAsync(refreshBrowse: true));
        _onRestoreState = (_, e) => Ui.Post(() => RestoreStatus = e.State switch
        {
            "running" => Localizer.Get("msg.packageManagerViewModel.restoringPackages", "Restoring packages…"),
            "failed" => e.Message is { } message ? Localizer.Format("msg.packageManagerViewModel.restoreFailedMessage", "Restore failed: {0}", message) : Localizer.Get("msg.packageManagerViewModel.restoreFailed", "Restore failed."),
            _ => null,
        });
        packages.PackagesChanged += _onPackagesChanged;
        packages.SourcesChanged += _onSourcesChanged;
        solutions.RestoreStateChanged += _onRestoreState;
    }

    /// <summary>The project path, or null for the solution.</summary>
    public string? Project { get; }

    public bool IsSolution => Project is null;

    /// <summary>
    /// The project's target frameworks (M33): the version picker marks the versions that don't support them and starts
    /// at the newest one that does. Empty for the solution, whose projects can differ.
    /// </summary>
    public IReadOnlyList<string> TargetFrameworks =>
        Project is { } project && _solutions.Projects.TryGetValue(project, out var info) ? info.TargetFrameworks : [];

    public string ProjectName => Project is null ? Localizer.Get("msg.packageManagerViewModel.solution", "Solution") : Path.GetFileNameWithoutExtension(Project);

    public string Title => "NuGet: " + ProjectName;

    public ObservableCollection<PackageRowViewModel> Rows { get; } = [];

    public ObservableCollection<string> Sources { get; } = [];

    public ICommand RefreshCommand { get; }

    public ICommand LoadMoreCommand { get; }

    public ICommand OpenSourcesCommand { get; }

    public ICommand UpdateSelectedCommand { get; }

    public ICommand ShowRestoreOutputCommand { get; }

    /// <summary>Signs in to <see cref="SignInSource"/>, then searches again.</summary>
    public ICommand SignInCommand { get; }

    private string? _signInSource;

    /// <summary>The first source of the last request that refused for want of a sign-in, or null.</summary>
    public string? SignInSource
    {
        get => _signInSource;
        private set
        {
            if (SetField(ref _signInSource, value))
            {
                OnPropertyChanged(nameof(CanSignIn));
            }
        }
    }

    public bool CanSignIn => _signInSource is not null && _context.SignIn is not null;

    private async Task SignInAsync()
    {
        if (_signInSource is { } source && _context.SignIn is { } signIn && await signIn(source).ConfigureAwait(true))
        {
            // A successful sign-in raises SourcesChanged, which refreshes Browse after restoring the selection.
            await ReloadInstalledAsync(listAfterwards: false).ConfigureAwait(true);
            if (_tab != PackageTab.Browse)
            {
                await LoadListAsync(refresh: true).ConfigureAwait(true);
            }
        }
    }

    private void ShowSourceErrors(PackageSourceError[] errors)
    {
        SourceErrors = Describe(errors);
        SignInSource = errors.FirstOrDefault(e => PackageService.NeedsSignIn(e.Message))?.Source;
    }

    /// <summary>A Browse page arrived from the host and its rows were added (benchmarks measure from here to the frame).</summary>
    public event EventHandler? PageLoaded;

    /// <summary>Searches now, without the typing debounce (Enter in the search box).</summary>
    public Task SearchNowAsync() => LoadListAsync(refresh: false);

    public PackageTab Tab
    {
        get => _tab;
        set
        {
            if (value == PackageTab.Consolidate && !IsSolution)
            {
                value = PackageTab.Installed;
            }

            if (SetField(ref _tab, value))
            {
                OnPropertyChanged(nameof(IsBrowseTab));
                OnPropertyChanged(nameof(IsInstalledTab));
                OnPropertyChanged(nameof(IsUpdatesTab));
                OnPropertyChanged(nameof(IsConsolidateTab));
                OnPropertyChanged(nameof(CanGroupBySource));
                OnPropertyChanged(nameof(SearchPlaceholder));
                Selected = null;
                _ = LoadListAsync(refresh: false);
            }
        }
    }

    public bool IsBrowseTab
    {
        get => _tab == PackageTab.Browse;
        set
        {
            if (value)
            {
                Tab = PackageTab.Browse;
            }
        }
    }

    public bool IsInstalledTab
    {
        get => _tab == PackageTab.Installed;
        set
        {
            if (value)
            {
                Tab = PackageTab.Installed;
            }
        }
    }

    public bool IsUpdatesTab
    {
        get => _tab == PackageTab.Updates;
        set
        {
            if (value)
            {
                Tab = PackageTab.Updates;
            }
        }
    }

    public bool IsConsolidateTab
    {
        get => _tab == PackageTab.Consolidate;
        set
        {
            if (value)
            {
                Tab = PackageTab.Consolidate;
            }
        }
    }

    public string UpdatesLabel => _updatesCount > 0 ? Localizer.Format("msg.packageManagerViewModel.updatesCount", "Updates {0}", _updatesCount) : Localizer.Get("msg.packageManagerViewModel.updates", "Updates");

    public string ConsolidateLabel => _consolidateCount > 0 ? Localizer.Format("msg.packageManagerViewModel.consolidateCount", "Consolidate {0}", _consolidateCount) : Localizer.Get("msg.packageManagerViewModel.consolidate", "Consolidate");

    public string SearchPlaceholder => _tab == PackageTab.Browse ? Localizer.Get("msg.packageManagerViewModel.searchPackages", "Search packages (Enter)")
        : CanGroupBySource ? Localizer.Get("msg.packageManagerViewModel.filterPackagesOrSources", "Filter packages, or what they come from")
        : Localizer.Get("msg.packageManagerViewModel.filterPackages", "Filter packages");

    /// <summary>Whether the list has transitive packages, which can be grouped by what brings them in: a project's Installed.</summary>
    public bool CanGroupBySource => _tab == PackageTab.Installed && !IsSolution;

    /// <summary>How Installed groups the transitive packages: 0 in one list, 1 by source, a package under each of its own.</summary>
    public int GroupIndex
    {
        get => _groupBySource ? 1 : 0;
        set
        {
            if (value is 0 or 1 && SetField(ref _groupBySource, value == 1))
            {
                BuildLocalRows();
            }
        }
    }

    public string Search
    {
        get => _search;
        set
        {
            if (SetField(ref _search, value ?? string.Empty))
            {
                if (_tab == PackageTab.Browse)
                {
                    _ = DebouncedBrowseAsync();
                }
                else
                {
                    BuildLocalRows();
                }
            }
        }
    }

    public bool IncludePrerelease
    {
        get => _includePrerelease;
        set
        {
            if (SetField(ref _includePrerelease, value))
            {
                _ = RefreshAsync(refresh: false);
            }
        }
    }

    public string? SelectedSource
    {
        get => _selectedSource;
        set
        {
            // Let the binding see the temporary null when Sources.Clear() deselects the item.
            // Searching now would query all feeds before the saved selection is restored.
            if (SetField(ref _selectedSource, value) && value is not null && _tab == PackageTab.Browse)
            {
                _ = LoadListAsync(refresh: false);
            }
        }
    }

    private string? SourceFilter => _selectedSource == AllSources ? null : _selectedSource;

    /// <summary>True while the list is rebuilt: the list control clears its selection, which must not clear the details.</summary>
    private bool _rebuildingRows;

    public PackageRowViewModel? Selected
    {
        get => _selected;
        set
        {
            if (value is { IsHeader: true } || (value is null && _rebuildingRows))
            {
                return;
            }

            if (SetField(ref _selected, value))
            {
                _ = LoadDetailsAsync(value, version: null);
            }
        }
    }

    public PackageDetailsViewModel? Details
    {
        get => _details;
        private set
        {
            if (SetField(ref _details, value))
            {
                OnPropertyChanged(nameof(HasDetails));
            }
        }
    }

    public bool HasDetails => _details is not null;

    public bool IsLoading
    {
        get => _isLoading;
        private set => SetField(ref _isLoading, value);
    }

    /// <summary>An install, update or uninstall is running.</summary>
    public bool IsBusy
    {
        get => _isBusy;
        private set => SetField(ref _isBusy, value);
    }

    public string? Error
    {
        get => _error;
        private set
        {
            if (SetField(ref _error, value))
            {
                OnPropertyChanged(nameof(HasError));
            }
        }
    }

    public bool HasError => _error is not null;

    /// <summary>Sources that failed in the last request (the others still answered).</summary>
    public string? SourceErrors
    {
        get => _sourceErrors;
        private set
        {
            if (SetField(ref _sourceErrors, value))
            {
                OnPropertyChanged(nameof(HasSourceErrors));
            }
        }
    }

    public bool HasSourceErrors => _sourceErrors is not null;

    public string? RestoreStatus
    {
        get => _restoreStatus;
        private set
        {
            if (SetField(ref _restoreStatus, value))
            {
                OnPropertyChanged(nameof(HasRestoreStatus));
            }
        }
    }

    public bool HasRestoreStatus => _restoreStatus is not null;

    public bool HasMore
    {
        get => _hasMore;
        private set => SetField(ref _hasMore, value);
    }

    public bool IsEmpty => !_isLoading && Rows.Count == 0;

    public string EmptyText => _tab switch
    {
        _ when _search.Trim().Length > 0 => Localizer.Get("msg.packageManagerViewModel.noPackagesMatch", "No packages match your search."),
        PackageTab.Browse => Localizer.Get("msg.packageManagerViewModel.searchOrBrowse", "Search for packages, or browse the most popular ones."),
        PackageTab.Installed => Localizer.Get("msg.packageManagerViewModel.noPackagesInstalled", "No packages are installed."),
        PackageTab.Updates => Localizer.Get("msg.packageManagerViewModel.allUpToDate", "All packages are up to date."),
        _ => Localizer.Get("msg.packageManagerViewModel.allConsolidated", "Every package uses the same version in all projects."),
    };

    public bool SelectAllUpdates
    {
        get => Rows.Count > 0 && Rows.Where(r => !r.IsHeader).All(r => r.IsChecked);
        set
        {
            foreach (var row in Rows.Where(r => !r.IsHeader))
            {
                row.IsChecked = value;
            }

            OnPropertyChanged();
        }
    }

    /// <summary>Loads sources and the first page (called when the document first shows).</summary>
    public async Task ActivateAsync()
    {
        await LoadSourcesAsync(refreshBrowse: false).ConfigureAwait(true);
        await RefreshAsync(refresh: false).ConfigureAwait(true);
    }

    private async Task LoadSourcesAsync(bool refreshBrowse)
    {
        try
        {
            var sources = await _packages.SourcesAsync(CancellationToken.None).ConfigureAwait(true);
            var selected = _selectedSource ?? AllSources;
            Sources.Clear();
            Sources.Add(AllSources);
            foreach (var source in sources.Sources.Where(s => s.Enabled))
            {
                Sources.Add(source.Name);
            }

            _selectedSource = Sources.Contains(selected) ? selected : AllSources;
            OnPropertyChanged(nameof(SelectedSource));
            if (refreshBrowse && _tab == PackageTab.Browse)
            {
                await LoadListAsync(refresh: true).ConfigureAwait(true);
            }
        }
        catch (Exception ex) when (IsExpected(ex))
        {
            Error = ex.Message;
        }
    }

    public async Task RefreshAsync(bool refresh)
    {
        await ReloadInstalledAsync(listAfterwards: false).ConfigureAwait(true);
        await LoadListAsync(refresh).ConfigureAwait(true);
    }

    // ------------------------------------------------------------------ installed packages and status

    private async Task ReloadInstalledAsync(bool listAfterwards = true)
    {
        if (_disposed)
        {
            return;
        }

        // Reloads overlap (an edit, then its restore): only the latest one's result counts.
        var generation = ++_installedGeneration;
        try
        {
            IReadOnlyList<ProjectPackages> installed;
            try
            {
                installed = await _packages.InstalledAsync(null, CancellationToken.None).ConfigureAwait(true);
            }
            catch (Exception ex) when (IsExpected(ex) && generation == _installedGeneration)
            {
                // Once more after a moment: a project file read while a restore or an edit writes it can fail.
                await Task.Delay(TimeSpan.FromSeconds(1)).ConfigureAwait(true);
                installed = await _packages.InstalledAsync(null, CancellationToken.None).ConfigureAwait(true);
            }

            if (generation != _installedGeneration)
            {
                return;
            }

            _solutionInstalled = installed;
            _installed = Project is null ? _solutionInstalled : [.. _solutionInstalled.Where(p => SolutionService.PathComparer.Equals(p.Project, Project))];
            await LoadStatusAsync(refresh: false).ConfigureAwait(true);
            if (generation != _installedGeneration)
            {
                return;
            }
        }
        catch (Exception ex) when (IsExpected(ex))
        {
            Error = ex.Message;
        }

        if (listAfterwards && _tab != PackageTab.Browse)
        {
            BuildLocalRows();
        }
        else
        {
            MarkInstalled();
        }

        if (_details is { } details)
        {
            UpdateDetailsInstallState(details);
        }
    }

    /// <summary>The latest version of every installed package and the badges of the installed versions.</summary>
    private async Task LoadStatusAsync(bool refresh)
    {
        var queries = _installed
            .SelectMany(p => p.Packages.Where(i => i.Kind != InstalledPackageKinds.Implicit))
            .GroupBy(i => i.Id, StringComparer.OrdinalIgnoreCase)
            .Select(g => new PackageStatusQuery(g.Key, g.Select(i => i.Resolved ?? i.Requested).FirstOrDefault(v => v is not null), Ranges(g)))
            .ToList();
        if (queries.Count == 0)
        {
            _status = new(StringComparer.OrdinalIgnoreCase);
        }
        else
        {
            var result = await _packages.StatusAsync(queries, _includePrerelease, CancellationToken.None, refresh).ConfigureAwait(true);
            _status = result.Packages.ToDictionary(s => s.Id, StringComparer.OrdinalIgnoreCase);
            ShowSourceErrors(result.Errors);
        }

        _updatesCount = InstalledGroups().Count(g => HasUpdate(g.Key, g.Value));
        _consolidateCount = IsSolution ? InstalledGroups().Count(g => Versions(g.Value).Count > 1) : 0;
        OnPropertyChanged(nameof(UpdatesLabel));
        OnPropertyChanged(nameof(ConsolidateLabel));
    }

    /// <summary>Direct packages by id, with the projects that reference them.</summary>
    private Dictionary<string, List<(ProjectPackages Project, InstalledPackage Package)>> InstalledGroups()
    {
        var groups = new Dictionary<string, List<(ProjectPackages, InstalledPackage)>>(StringComparer.OrdinalIgnoreCase);
        foreach (var project in _installed)
        {
            foreach (var package in project.Packages.Where(p => p.Kind != InstalledPackageKinds.Implicit))
            {
                if (!groups.TryGetValue(package.Id, out var list))
                {
                    groups[package.Id] = list = [];
                }

                list.Add((project, package));
            }
        }

        return groups;
    }

    private static List<string> Versions(List<(ProjectPackages Project, InstalledPackage Package)> uses) =>
        [.. uses.Select(u => u.Package.Resolved ?? u.Package.Requested ?? "?").Distinct(StringComparer.OrdinalIgnoreCase)];

    /// <summary>The version ranges among what projects ask for: <c>[1.7.0]</c>, <c>[1.0, 2.0)</c>.</summary>
    internal static string[]? Ranges(IEnumerable<InstalledPackage> uses) =>
        uses.Select(u => u.Requested?.Trim()).OfType<string>().Where(r => r is ['[' or '(', ..]).Distinct(StringComparer.Ordinal).ToArray() is { Length: > 0 } ranges ? ranges : null;

    private bool HasUpdate(string id, List<(ProjectPackages Project, InstalledPackage Package)> uses) => Updates(id, uses).Any();

    /// <summary>
    /// The projects with an older version than they can have, each with the newest its version range lets in: a version
    /// pinned with <c>[1.7.0]</c> has no update (#1033).
    /// </summary>
    private IEnumerable<(ProjectPackages Project, string Version)> Updates(string id, List<(ProjectPackages Project, InstalledPackage Package)> uses) =>
        _status.TryGetValue(id, out var status)
            ? uses.Where(u => u.Package.Kind == InstalledPackageKinds.Direct)
                .Select(u => (u.Project, u.Package, Latest: status.LatestFor(u.Package.Requested)))
                .Where(u => u.Latest is not null && Compare(u.Package.Resolved ?? u.Package.Requested, u.Latest) < 0)
                .Select(u => (u.Project, u.Latest!))
            : [];

    /// <summary>The newest version any of the projects can be updated to; without an update, the package's latest.</summary>
    private string? LatestUpdate(string id, List<(ProjectPackages Project, InstalledPackage Package)> uses) =>
        Updates(id, uses).Select(u => u.Version).Aggregate((string?)null, (a, b) => Compare(a, b) >= 0 ? a : b) ?? _status.GetValueOrDefault(id)?.Latest;

    // ------------------------------------------------------------------ the list

    private async Task DebouncedBrowseAsync()
    {
        var token = RestartListLoad();
        try
        {
            await Task.Delay(300, token).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        await LoadListAsync(refresh: false).ConfigureAwait(true);
    }

    private CancellationToken RestartListLoad()
    {
        // A load that finishes after the document closed: nothing to restart (Dispose disposed the source).
        if (_disposed)
        {
            return new CancellationToken(canceled: true);
        }

        _listLoad.Cancel();
        _listLoad.Dispose();
        _listLoad = new CancellationTokenSource();
        return _listLoad.Token;
    }

    private async Task LoadListAsync(bool refresh)
    {
        if (_disposed)
        {
            return; // the document closed while a load (or the first one) was on its way
        }

        Error = null;
        if (_tab != PackageTab.Browse)
        {
            RestartListLoad();
            if (refresh)
            {
                await LoadStatusAsync(refresh: true).ConfigureAwait(true);
            }

            BuildLocalRows();
            return;
        }

        var token = RestartListLoad();
        IsLoading = true;
        try
        {
            var result = await _packages.SearchAsync(_search, _includePrerelease, 0, PageSize, SourceFilter, token, refresh).ConfigureAwait(true);
            token.ThrowIfCancellationRequested();
            var selectedId = _selected?.Id;
            _rebuildingRows = true;
            try
            {
                Rows.Clear();
                _browseSkip = PageSize;
                AddBrowseRows(result);
            }
            finally
            {
                _rebuildingRows = false;
            }

            Reselect(selectedId);
            PageLoaded?.Invoke(this, EventArgs.Empty);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (IsExpected(ex))
        {
            Rows.Clear();
            Error = ex.Message;
        }
        finally
        {
            if (!token.IsCancellationRequested)
            {
                IsLoading = false;
                OnPropertyChanged(nameof(IsEmpty));
                OnPropertyChanged(nameof(EmptyText));
            }
        }
    }

    private async Task LoadMoreAsync()
    {
        if (_disposed || _tab != PackageTab.Browse || !_hasMore || _isLoading)
        {
            return;
        }

        var token = _listLoad.Token;
        IsLoading = true;
        try
        {
            var result = await _packages.SearchAsync(_search, _includePrerelease, _browseSkip, PageSize, SourceFilter, token).ConfigureAwait(true);
            _browseSkip += PageSize;
            AddBrowseRows(result);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (IsExpected(ex))
        {
            Error = ex.Message;
        }
        finally
        {
            IsLoading = false;
        }
    }

    private void AddBrowseRows(PackageSearchResult result)
    {
        var existing = Rows.Select(r => r.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var package in result.Packages.Where(p => !existing.Contains(p.Id)))
        {
            Rows.Add(new PackageRowViewModel(package.Id)
            {
                Version = package.Version,
                Description = package.Description,
                Authors = package.Authors,
                Downloads = package.Downloads,
                IsDeprecated = package.Deprecated,
                VulnerabilitySeverity = package.VulnerabilitySeverity,
                Source = package.Source,
                IsVerified = package.Verified,
            });
        }

        HasMore = result.HasMore;
        ShowSourceErrors(result.Errors);
        MarkInstalled();
        OnPropertyChanged(nameof(IsEmpty));
    }

    /// <summary>Shows the installed version next to browse results.</summary>
    private void MarkInstalled()
    {
        var groups = InstalledGroups();
        foreach (var row in Rows)
        {
            row.InstalledVersion = groups.TryGetValue(row.Id, out var uses) ? VersionText(uses) : null;
            row.IsHeld = uses is not null && _status.ContainsKey(row.Id) && uses.Exists(u => Ranges([u.Package]) is not null) && !HasUpdate(row.Id, uses);
        }
    }

    /// <summary>Installed, Updates and Consolidate are built from the installed data, filtered by the search text.</summary>
    private void BuildLocalRows()
    {
        var selectedId = _selected?.Id;
        _rebuildingRows = true;
        try
        {
            BuildLocalRowsCore();
        }
        finally
        {
            _rebuildingRows = false;
        }

        Reselect(selectedId);
    }

    /// <summary>After a rebuild: the row of the package that was selected (its details stay), or none.</summary>
    private void Reselect(string? selectedId)
    {
        if (_toSelect is { } wanted && _tab == PackageTab.Installed && RowOf(wanted) is { } found)
        {
            _toSelect = null;
            Selected = found;
        }
        else if (selectedId is not null && RowOf(selectedId, _selected?.Group) is { } again)
        {
            _selected = again;
            OnPropertyChanged(nameof(Selected));
        }
        else if (selectedId is not null)
        {
            Selected = null;
        }
    }

    /// <summary>The row of a package, in <paramref name="group"/> when it's there too: grouped by source, it can be in several.</summary>
    private PackageRowViewModel? RowOf(string id, string? group = null)
    {
        var rows = Rows.Where(r => !r.IsHeader && r.Id.Equals(id, StringComparison.OrdinalIgnoreCase)).ToList();
        return rows.FirstOrDefault(r => r.Group == group) ?? rows.FirstOrDefault();
    }

    /// <summary>Shows a package in Installed and selects it, once the installed packages are read.</summary>
    public void ShowInstalled(string id)
    {
        _toSelect = id;
        _search = string.Empty;
        OnPropertyChanged(nameof(Search));
        if (_tab == PackageTab.Installed)
        {
            BuildLocalRows();
        }
        else
        {
            Tab = PackageTab.Installed;
        }
    }

    // ------------------------------------------------------------------ where the transitive packages come from

    /// <summary>Where the project's packages come from, for each target framework; read again when the project was evaluated.</summary>
    private IReadOnlyList<(string Framework, PackageOrigins Origins)> Origins()
    {
        if (Project is null || !_solutions.Projects.TryGetValue(Project, out var info))
        {
            return [];
        }

        if (_origins is not { } known || !ReferenceEquals(known.Project, info))
        {
            _origins = known = (info, [.. info.TargetFrameworks.Select(f => (f, PackageOrigins.Of(info, f)))]);
        }

        return known.Frameworks;
    }

    /// <summary>What brings a package in, in any of the project's frameworks: packages first, by name.</summary>
    private static IReadOnlyList<PackageOrigin> OriginsOf(IReadOnlyList<(string Framework, PackageOrigins Origins)> frameworks, string id) =>
    [
        .. frameworks.SelectMany(f => f.Origins.Find(id)?.Origins ?? []).Distinct()
            .OrderBy(o => o.ProjectPath is not null).ThenBy(o => o.Name, StringComparer.OrdinalIgnoreCase),
    ];

    /// <summary>Every way from the project's references to a package, or null when nothing it references leads to it.</summary>
    private PackagePathTreeViewModel? PathsTo(string id)
    {
        var frameworks = Origins();
        var paths = frameworks.Select(f => (f.Framework, Steps: f.Origins.PathsTo(id))).Where(f => f.Steps.Count > 0).ToList();
        return paths.Count == 0 ? null : new PackagePathTreeViewModel(paths, nameFrameworks: frameworks.Count > 1);
    }

    internal void ShowInDependencyGraph(string id) => _context.ShowInDependencyGraph?.Invoke(Project!, id);

    internal void ShowInSolutionExplorer(string id) => _context.ShowInSolutionExplorer?.Invoke(Project!, id);

    private void AddTransitiveRows()
    {
        var frameworks = Origins();
        var search = _search.Trim();
        var shown = _installed.SelectMany(p => p.Transitive)
            .Select(t => (Package: t, Origins: OriginsOf(frameworks, t.Id)))
            .Where(t => t.Package.Id.Contains(search, StringComparison.OrdinalIgnoreCase) || t.Origins.Any(o => o.Name.Contains(search, StringComparison.OrdinalIgnoreCase)))
            .OrderBy(t => t.Package.Id, StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (_groupBySource)
        {
            // Under each source that matches the search, or every one of a package that matches it itself.
            foreach (var group in shown
                .SelectMany(t => t.Origins.Where(o => t.Package.Id.Contains(search, StringComparison.OrdinalIgnoreCase) || o.Name.Contains(search, StringComparison.OrdinalIgnoreCase)), (t, o) => (t.Package, t.Origins, Origin: o))
                .GroupBy(t => t.Origin)
                .OrderBy(g => g.Key.ProjectPath is not null).ThenBy(g => g.Key.Name, StringComparer.OrdinalIgnoreCase))
            {
                Add(Localizer.Format("msg.packageManagerViewModel.transitiveFrom", "Transitive, from {0} ({1})", group.Key.Name, group.Count()), group.Key.ProjectPath ?? group.Key.Name, group.Select(t => (t.Package, t.Origins)));
            }

            shown.RemoveAll(t => t.Origins.Count > 0);
        }

        Add(Localizer.Format("msg.packageManagerViewModel.transitivePackagesCount", "Transitive packages ({0})", shown.Count), null, shown);

        void Add(string header, string? group, IEnumerable<(TransitivePackage Package, IReadOnlyList<PackageOrigin> Origins)> packages)
        {
            var rows = packages.Select(p => new PackageRowViewModel(p.Package.Id)
            {
                Version = p.Package.Resolved,
                InstalledVersion = p.Package.Resolved,
                IsTransitive = true,
                From = group is not null && p.Origins.Count == 1 ? null : PackageOriginText.From(p.Origins), // its group says it
                Group = group,
            }).ToList();
            if (rows.Count > 0)
            {
                Rows.Add(PackageRowViewModel.Header(header));
                rows.ForEach(Rows.Add);
            }
        }
    }

    private void BuildLocalRowsCore()
    {
        Rows.Clear();
        var groups = InstalledGroups();
        bool Matches(string id) => _search.Length == 0 || id.Contains(_search.Trim(), StringComparison.OrdinalIgnoreCase);
        IEnumerable<KeyValuePair<string, List<(ProjectPackages Project, InstalledPackage Package)>>> chosen = _tab switch
        {
            PackageTab.Updates => groups.Where(g => HasUpdate(g.Key, g.Value)),
            PackageTab.Consolidate => groups.Where(g => Versions(g.Value).Count > 1),
            _ => groups,
        };

        var top = chosen.Where(g => Matches(g.Key)).OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase).ToList();
        if (_tab == PackageTab.Installed && top.Count > 0)
        {
            Rows.Add(PackageRowViewModel.Header(Localizer.Get("msg.packageManagerViewModel.topLevelPackages", "Top-level packages")));
        }

        foreach (var (id, uses) in top)
        {
            _status.TryGetValue(id, out var status);
            var latest = LatestUpdate(id, uses);
            var first = uses[0].Package;
            Rows.Add(new PackageRowViewModel(id)
            {
                Version = _tab == PackageTab.Updates ? latest : VersionText(uses),
                InstalledVersion = VersionText(uses),
                LatestVersion = latest,
                IsDeprecated = status?.Deprecated == true,
                VulnerabilitySeverity = status?.VulnerabilitySeverity ?? -1,
                Note = first.Kind switch
                {
                    InstalledPackageKinds.Global => Localizer.Get("msg.packageManagerViewModel.noteGlobal", "global"),
                    _ when uses.Any(u => u.Package.VersionOverride is not null) => Localizer.Get("msg.packageManagerViewModel.noteOverride", "override"),
                    _ when uses.Any(u => u.Package.CentralVersion is not null) => Localizer.Get("msg.packageManagerViewModel.noteCentral", "central"),
                    _ => null,
                },
                IsChecked = _tab == PackageTab.Updates,
                HasCheckBox = _tab == PackageTab.Updates,
            });
        }

        if (CanGroupBySource)
        {
            AddTransitiveRows();
        }

        HasMore = false;
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(EmptyText));
        OnPropertyChanged(nameof(SelectAllUpdates));
    }

    private static string VersionText(List<(ProjectPackages Project, InstalledPackage Package)> uses)
    {
        var versions = Versions(uses);
        return versions.Count == 1 ? versions[0] : MultipleVersions;
    }

    // ------------------------------------------------------------------ details

    private async Task LoadDetailsAsync(PackageRowViewModel? row, string? version)
    {
        if (_disposed)
        {
            return;
        }

        _detailsLoad.Cancel();
        _detailsLoad.Dispose();
        _detailsLoad = new CancellationTokenSource();
        var token = _detailsLoad.Token;
        if (row is null)
        {
            Details = null;
            return;
        }

        var details = _details?.Id.Equals(row.Id, StringComparison.OrdinalIgnoreCase) == true && version is not null
            ? _details
            : new PackageDetailsViewModel(row.Id, this);
        details.IsLoading = true;
        details.Error = null;
        Details = details;
        UpdateDetailsInstallState(details);
        try
        {
            // The installed version first (Installed/Updates show what you have), else the latest.
            var wanted = version ?? _tab switch
            {
                PackageTab.Browse => null,
                PackageTab.Updates => row.LatestVersion,
                _ => row.InstalledVersion is { } installed && installed != MultipleVersions ? installed : null,
            };
            // D39: a Browse row's verified owner is what its search said; elsewhere the host asks nuget.org beside the details.
            var browse = _tab == PackageTab.Browse;
            var result = await _packages.DetailsAsync(row.Id, _includePrerelease, wanted, browse ? SourceFilter : null, token, TargetFrameworks, browse ? row.IsVerified : null).ConfigureAwait(true);
            token.ThrowIfCancellationRequested();
            details.Apply(result);
            UpdateDetailsInstallState(details);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (IsExpected(ex))
        {
            details.Error = ex.Message;
        }
        finally
        {
            if (!token.IsCancellationRequested)
            {
                details.IsLoading = false;
            }
        }
    }

    internal Task SelectVersionAsync(string version) => _selected is { } row ? LoadDetailsAsync(row, version) : Task.CompletedTask;

    /// <summary>Installed version, project choices (solution level) and what the buttons do.</summary>
    private void UpdateDetailsInstallState(PackageDetailsViewModel details)
    {
        var uses = InstalledGroups().GetValueOrDefault(details.Id) ?? [];
        details.InstalledVersion = uses.Count == 0 ? null : VersionText(uses);
        var package = uses.FirstOrDefault().Package;
        details.IsGlobal = package?.Kind == InstalledPackageKinds.Global;
        details.TransitiveVersion = uses.Count == 0 && !IsSolution
            ? _installed.SelectMany(p => p.Transitive).FirstOrDefault(t => t.Id.Equals(details.Id, StringComparison.OrdinalIgnoreCase))?.Resolved
            : null;
        details.Why = details.TransitiveVersion is null ? null : PathsTo(details.Id);
        var central = _installed.FirstOrDefault(p => p.CentralPackageManagement);
        details.IsCentral = !IsSolution && central is not null;
        details.CentralNote = details.IsCentral
            ? package?.VersionOverride is not null
                ? Localizer.Format("msg.packageManagerViewModel.overridesCentralVersion", "This project overrides the central version ({0}) with VersionOverride.", package.CentralVersion)
                : Localizer.Format("msg.packageManagerViewModel.managedCentrallyIn", "Versions are managed centrally in {0}.", Path.GetFileName(central!.CentralPackagesFile) ?? "Directory.Packages.props")
            : null;
        if (IsSolution)
        {
            var checkedPaths = details.Projects.Where(p => p.IsChecked).Select(p => p.Path).ToHashSet(SolutionService.PathComparer);
            details.Projects.Clear();
            foreach (var project in _solutionInstalled.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase))
            {
                var installed = project.Packages.FirstOrDefault(p => p.Id.Equals(details.Id, StringComparison.OrdinalIgnoreCase));
                details.Projects.Add(new ProjectChoiceViewModel(project.Project, project.Name, installed?.Resolved ?? installed?.Requested, details.RefreshCommands)
                {
                    IsChecked = checkedPaths.Contains(project.Project),
                });
            }
        }

        details.RefreshCommands();
    }

    // ------------------------------------------------------------------ install, update, uninstall

    internal async Task InstallAsync(PackageDetailsViewModel details)
    {
        if (details.SelectedVersion is not { } version)
        {
            return;
        }

        var targets = IsSolution
            ? details.Projects.Where(p => p.IsChecked).Select(p => p.Path).ToList()
            : [Project!];
        if (targets.Count == 0)
        {
            _context.Notifications.Info(Localizer.Get("msg.packageManagerViewModel.chooseTheProjectsToInstallThe", "Choose the projects to install the package into."));
            return;
        }

        if (details.RequireLicenseAcceptance && !await AcceptLicenseAsync(details, version.Version).ConfigureAwait(true))
        {
            return;
        }

        var versionOverride = details.UseVersionOverride;
        if (!versionOverride)
        {
            if (await CentralChangeAsync(details.Id, version.Version, targets).ConfigureAwait(true) is not { } choice)
            {
                return;
            }

            versionOverride = choice == CentralChoice.Override;
        }

        await RunEditAsync(
            Localizer.Format("msg.packageManagerViewModel.installing", "Installing {0} {1}…", details.Id, version.Version),
            () => _packages.InstallAsync([.. targets.Select(t => new PackageEditTarget(t))], details.Id, version.Version, versionOverride, CancellationToken.None)).ConfigureAwait(true);
    }

    internal async Task UninstallAsync(PackageDetailsViewModel details)
    {
        var targets = IsSolution
            ? details.Projects.Where(p => p.IsChecked && p.InstalledVersion is not null).Select(p => p.Path).ToList()
            : [Project!];
        if (targets.Count == 0)
        {
            _context.Notifications.Info(Localizer.Get("msg.packageManagerViewModel.chooseTheProjectsToUninstallThe", "Choose the projects to uninstall the package from."));
            return;
        }

        var uninstall = Localizer.Get("msg.packageManagerViewModel.uninstall", "Uninstall");
        var answer = await _context.Dialogs.ShowAsync(new DialogRequest(
            Localizer.Format("msg.packageManagerViewModel.uninstallPackage", "Uninstall {0}?", details.Id),
            Localizer.Format("msg.packageManagerViewModel.willBeRemovedFrom", "{0} will be removed from {1}.", details.Id, string.Join(", ", targets.Select(Path.GetFileNameWithoutExtension))),
            [uninstall, Localizer.Get("msg.packageManagerViewModel.cancel", "Cancel")]) { IsDanger = true }).ConfigureAwait(true);
        if (answer.Button != uninstall)
        {
            return;
        }

        await RunEditAsync(Localizer.Format("msg.packageManagerViewModel.uninstalling", "Uninstalling {0}…", details.Id), () => _packages.UninstallAsync(targets, details.Id, CancellationToken.None)).ConfigureAwait(true);
    }

    /// <summary>Updates the checked packages (Updates tab) to their latest versions in every project that uses them.</summary>
    private async Task UpdateSelectedAsync()
    {
        var rows = Rows.Where(r => r is { IsHeader: false, IsChecked: true, LatestVersion: not null }).ToList();
        if (rows.Count == 0)
        {
            return;
        }

        var groups = InstalledGroups();
        await RunEditAsync(Localizer.Format("msg.packageManagerViewModel.updatingPackages", "Updating {0} package(s)…", rows.Count), async () =>
        {
            var changed = new List<string>();
            foreach (var row in rows)
            {
                foreach (var update in Updates(row.Id, groups.GetValueOrDefault(row.Id) ?? []).GroupBy(u => u.Version, u => new PackageEditTarget(u.Project.Project)).ToList())
                {
                    changed.AddRange(await _packages.InstallAsync([.. update], row.Id, update.Key, versionOverride: false, CancellationToken.None).ConfigureAwait(true));
                }
            }

            return changed;
        }).ConfigureAwait(true);
    }

    private async Task RunEditAsync(string status, Func<Task<IReadOnlyList<string>>> edit)
    {
        IsBusy = true;
        Error = null;
        RestoreStatus = status;
        try
        {
            var changed = await edit().ConfigureAwait(true);
            RestoreStatus = changed.Count == 0 ? null : Localizer.Get("msg.packageManagerViewModel.restoringPackages", "Restoring packages…");
            if (changed.Count == 0)
            {
                _context.Notifications.Info(Localizer.Get("msg.packageManagerViewModel.nothingChanged", "Nothing changed."));
            }
        }
        catch (Exception ex) when (IsExpected(ex))
        {
            RestoreStatus = null;
            Error = ex.Message;
            _context.Notifications.Error(ex.Message);
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task<bool> AcceptLicenseAsync(PackageDetailsViewModel details, string version)
    {
        var licence = details.LicenseText ?? details.LicenseUrl ?? Localizer.Get("msg.packageManagerViewModel.seeThePackagesLicence", "(see the package's licence)");
        var accept = Localizer.Get("msg.packageManagerViewModel.iAccept", "I Accept");
        var decline = Localizer.Get("msg.packageManagerViewModel.iDecline", "I Decline");
        var answer = await _context.Dialogs.ShowAsync(new DialogRequest(
            Localizer.Get("msg.packageManagerViewModel.licenseAcceptance", "License Acceptance"),
            Localizer.Format("msg.packageManagerViewModel.requiresYouToAcceptItsLicence", "{0} {1} requires you to accept its licence terms before installing it.\n\nLicence: {2}\n\nBy clicking \"{3}\", you agree to the licence terms of the package. Codalus IDE does not grant licences to third-party packages.", details.Id, version, licence, accept),
            [accept, decline]) { DefaultButton = decline }).ConfigureAwait(true);
        return answer.Button == accept;
    }

    private enum CentralChoice
    {
        Change,
        Override,
    }

    /// <summary>
    /// Under CPM, changing an existing central version affects every project that uses it: say so, and offer an
    /// override in the target project instead. Null: cancelled.
    /// </summary>
    private async Task<CentralChoice?> CentralChangeAsync(string id, string version, List<string> targets)
    {
        var central = _solutionInstalled.Where(p => p.CentralPackageManagement).ToList();
        var targetProjects = central.Where(p => targets.Contains(p.Project, SolutionService.PathComparer)).ToList();
        var existing = targetProjects.SelectMany(p => p.Packages)
            .FirstOrDefault(p => p.Id.Equals(id, StringComparison.OrdinalIgnoreCase) && p.CentralVersion is not null);
        if (existing is null || string.Equals(existing.CentralVersion, version, StringComparison.OrdinalIgnoreCase))
        {
            return CentralChoice.Change;
        }

        var files = targetProjects.Select(p => p.CentralPackagesFile).Where(f => f is not null).ToHashSet(SolutionService.PathComparer);
        var affected = central
            .Where(p => p.CentralPackagesFile is { } file && files.Contains(file)
                        && p.Packages.Any(i => i.Id.Equals(id, StringComparison.OrdinalIgnoreCase) && i.VersionOverride is null))
            .Select(p => p.Name)
            .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
            .ToList();
        var change = Localizer.Get("msg.packageManagerViewModel.changeCentralVersion", "Change Central Version");
        var overrideHere = Localizer.Get("msg.packageManagerViewModel.overrideInThisProject", "Override in This Project");
        var cancel = Localizer.Get("msg.packageManagerViewModel.cancel", "Cancel");
        var buttons = targets.Count == 1 ? new[] { change, overrideHere, cancel } : [change, cancel];
        var answer = await _context.Dialogs.ShowAsync(new DialogRequest(
            Localizer.Get("msg.packageManagerViewModel.changeTheCentralVersion", "Change the central version?"),
            Localizer.Format("msg.packageManagerViewModel.isSetInChangingItAffects", "{0} {1} is set in {2}. Changing it to {3} affects {4} project(s): {5}.", id, existing.CentralVersion, string.Join(", ", files.Select(Path.GetFileName)), version, affected.Count, string.Join(", ", affected)),
            buttons)).ConfigureAwait(true);
        return answer.Button == change ? CentralChoice.Change
            : answer.Button == overrideHere ? CentralChoice.Override
            : (CentralChoice?)null;
    }

    // ------------------------------------------------------------------ helpers

    internal void OpenUrl(string url) => _context.OpenUrl(url);

    private static string? Describe(PackageSourceError[] errors) =>
        errors.Length == 0 ? null : string.Join("\n", errors.Select(e => $"{e.Source}: {e.Message}"));

    internal static bool IsExpected(Exception ex) =>
        ex is JsonRpcRemoteException or JsonRpcConnectionLostException or InvalidOperationException or TimeoutException or IOException;

    /// <summary>Compares NuGet versions well enough for "is there an update" (numeric parts, then prerelease labels).</summary>
    internal static int Compare(string? a, string? b)
    {
        if (a is null || b is null)
        {
            return a is null ? (b is null ? 0 : -1) : 1;
        }

        static (Version Number, string Label) Parse(string text)
        {
            var plus = text.IndexOf('+', StringComparison.Ordinal);
            if (plus >= 0)
            {
                text = text[..plus];
            }

            var dash = text.IndexOf('-', StringComparison.Ordinal);
            var number = dash >= 0 ? text[..dash] : text;
            var label = dash >= 0 ? text[(dash + 1)..] : string.Empty;
            var parts = number.Split('.').Select(p => int.TryParse(p, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : 0).ToList();
            while (parts.Count < 4)
            {
                parts.Add(0);
            }

            return (new Version(parts[0], parts[1], parts[2], parts[3]), label);
        }

        var (numberA, labelA) = Parse(a);
        var (numberB, labelB) = Parse(b);
        var byNumber = numberA.CompareTo(numberB);
        if (byNumber != 0)
        {
            return byNumber;
        }

        // A release is newer than its prereleases.
        return labelA.Length == 0 ? (labelB.Length == 0 ? 0 : 1) : labelB.Length == 0 ? -1 : string.Compare(labelA, labelB, StringComparison.OrdinalIgnoreCase);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _packages.PackagesChanged -= _onPackagesChanged;
        _packages.SourcesChanged -= _onSourcesChanged;
        _solutions.RestoreStateChanged -= _onRestoreState;
        _listLoad.Cancel();
        _listLoad.Dispose();
        _detailsLoad.Cancel();
        _detailsLoad.Dispose();
    }
}

/// <summary>A package in the list (or a section header).</summary>
public sealed class PackageRowViewModel(string id) : ObservableObject
{
    private string? _installedVersion;
    private bool _isChecked;
    private bool _isHeld;

    public string Id { get; } = id;

    public bool IsHeader { get; private init; }

    public static PackageRowViewModel Header(string title) => new(title) { IsHeader = true };

    public string? Version { get; init; }

    public string? LatestVersion { get; init; }

    public string? Description { get; init; }

    public string? Authors { get; init; }

    public long? Downloads { get; init; }

    public string? Source { get; init; }

    /// <summary>
    /// nuget.org reserved the ID's prefix for one of the package's owners (D39): a badge after the ID. Only Browse rows
    /// have it, from the search; the installed data has no such field.
    /// </summary>
    public bool IsVerified { get; init; }

    public bool IsDeprecated { get; init; }

    public int VulnerabilitySeverity { get; init; } = -1;

    public bool IsVulnerable => VulnerabilitySeverity >= 0;

    public bool IsTransitive { get; init; }

    /// <summary>"from Contoso.Data, Serilog": what brings a transitive package in.</summary>
    public string? From { get; init; }

    public bool HasFrom => From is not null;

    /// <summary>The source it's listed under, when the list is grouped by source: a package can be under several.</summary>
    public string? Group { get; init; }

    /// <summary><c>central</c>, <c>override</c> or <c>global</c> (CPM), shown as a tag.</summary>
    public string? Note { get; init; }

    public bool HasNote => Note is not null;

    public bool HasCheckBox { get; init; }

    public bool IsChecked
    {
        get => _isChecked;
        set => SetField(ref _isChecked, value);
    }

    public string? InstalledVersion
    {
        get => _installedVersion;
        set
        {
            if (SetField(ref _installedVersion, value))
            {
                OnPropertyChanged(nameof(IsInstalled));
                OnPropertyChanged(nameof(VersionLine));
                OnPropertyChanged(nameof(IsUpToDate));
                OnPropertyChanged(nameof(IsUpdatable));
                OnPropertyChanged(nameof(IsAvailable));
                OnPropertyChanged(nameof(AccessibleName));
            }
        }
    }

    /// <summary>The installed version is the one listed (M34h: a green badge with a check).</summary>
    public bool IsUpToDate => IsInstalled && _installedVersion == Version;

    /// <summary>An older version is installed than the one listed (M34h: the installed badge, then the update's in the accent).</summary>
    public bool IsUpdatable => IsInstalled && !_isHeld && _installedVersion != Version && Version is not null;

    /// <summary>The projects' version range leaves out the newer version listed (<c>[1.7.0]</c>, #1033): it isn't offered as an update.</summary>
    public bool IsHeld
    {
        get => _isHeld;
        set
        {
            if (SetField(ref _isHeld, value))
            {
                OnPropertyChanged(nameof(VersionLine));
                OnPropertyChanged(nameof(IsUpdatable));
                OnPropertyChanged(nameof(AccessibleName));
            }
        }
    }

    /// <summary>Not installed (or only transitively): the listed version in a plain badge.</summary>
    public bool IsAvailable => !IsInstalled && Version is not null;

    /// <summary>The listed version is a prerelease (<c>1.0.0-beta.1</c>): a badge in the warning color.</summary>
    public bool IsPrerelease => Version?.Contains('-', StringComparison.Ordinal) == true;

    /// <summary>The update's badge text: "↑ 1.1.0".</summary>
    public string UpdateLabel => "↑ " + Version;

    /// <summary>
    /// The initial's color (M34h): one of the icon palette's colors (blue, green, purple, orange, tan), the same for a
    /// package on every run (a sum of its id's characters, not the per-process string hash).
    /// </summary>
    public int AvatarColor => IsHeader ? 0 : Id.Sum(c => char.ToLowerInvariant(c)) % 5;

    public bool AvatarBlue => AvatarColor == 0;

    public bool AvatarGreen => AvatarColor == 1;

    public bool AvatarPurple => AvatarColor == 2;

    public bool AvatarOrange => AvatarColor == 3;

    public bool AvatarTan => AvatarColor == 4;

    public bool IsInstalled => _installedVersion is not null && !IsTransitive;

    public bool HasUpdate => LatestVersion is not null && PackageManagerViewModel.Compare(_installedVersion, LatestVersion) < 0 && _installedVersion != PackageManagerViewModel.MultipleVersions;

    /// <summary>"by Authors, 1.2M downloads".</summary>
    public string? Byline
    {
        get
        {
            var parts = new List<string>();
            if (Authors is { Length: > 0 })
            {
                parts.Add(Localizer.Format("msg.packageManagerViewModel.byAuthors", "by {0}", Authors));
            }

            if (Downloads is { } downloads)
            {
                parts.Add(Localizer.Format("msg.packageManagerViewModel.downloads", "{0} downloads", FormatDownloads(downloads)));
            }

            return parts.Count == 0 ? null : string.Join(", ", parts);
        }
    }

    public string VersionLine => IsHeld ? _installedVersion ?? string.Empty : IsInstalled && _installedVersion != Version
        ? $"{_installedVersion} → {Version}"
        : Version ?? string.Empty;

    public string Initial => IsHeader || Id.Length == 0 ? string.Empty : Id[..1].ToUpperInvariant();

    public string AccessibleName => IsHeader ? Id : string.Join(", ", new[]
    {
        $"{Id} {VersionLine}",
        IsPrerelease ? Localizer.Get("msg.packageManagerViewModel.namePrerelease", "prerelease") : null,
        IsDeprecated ? Localizer.Get("msg.packageManagerViewModel.nameDeprecated", "deprecated") : null,
        IsVulnerable ? Localizer.Get("msg.packageManagerViewModel.nameVulnerable", "vulnerable") : null,
        IsInstalled ? Localizer.Get("msg.packageManagerViewModel.nameInstalled", "installed") : null,
        IsUpdatable ? Localizer.Get("msg.packageManagerViewModel.nameUpdateAvailable", "update available") : null,
        IsVerified ? Localizer.Get("msg.packageManagerViewModel.nameVerifiedOwner", "verified owner") : null,
    }.OfType<string>());

    internal static string FormatDownloads(long downloads) => downloads switch
    {
        >= 1_000_000_000 => (downloads / 1_000_000_000d).ToString("0.#", CultureInfo.InvariantCulture) + "B",
        >= 1_000_000 => (downloads / 1_000_000d).ToString("0.#", CultureInfo.InvariantCulture) + "M",
        >= 1_000 => (downloads / 1_000d).ToString("0.#", CultureInfo.InvariantCulture) + "K",
        _ => downloads.ToString(CultureInfo.InvariantCulture),
    };
}

/// <summary>A version in the details' version picker.</summary>
public sealed record PackageVersionChoice(string Version, string Label);

/// <summary>A project in the solution-level details: install into it (checked) and its installed version.</summary>
public sealed class ProjectChoiceViewModel(string path, string name, string? installedVersion, Action changed) : ObservableObject
{
    private bool _isChecked;

    public string Path { get; } = path;

    public string Name { get; } = name;

    public string? InstalledVersion { get; } = installedVersion;

    public string InstalledText => InstalledVersion ?? "—";

    public bool IsChecked
    {
        get => _isChecked;
        set
        {
            if (SetField(ref _isChecked, value))
            {
                changed();
            }
        }
    }
}

/// <summary>The details pane: one package, a version picker and the install, update and uninstall actions.</summary>
public sealed class PackageDetailsViewModel : ObservableObject
{
    private readonly PackageManagerViewModel _owner;
    private PackageVersionChoice? _selectedVersion;
    private bool _isLoading;
    private string? _error;
    private string? _installedVersion;
    private PackagePathTreeViewModel? _why;
    private string? _transitiveVersion;
    private bool _useVersionOverride;
    private bool _applying;

    public PackageDetailsViewModel(string id, PackageManagerViewModel owner)
    {
        Id = id;
        _owner = owner;
        InstallCommand = new RelayCommand(() => _ = owner.InstallAsync(this), () => CanInstall);
        UninstallCommand = new RelayCommand(() => _ = owner.UninstallAsync(this), () => CanUninstall);
        OpenLinkCommand = new RelayCommand(url => owner.OpenUrl((string)url!), url => url is string { Length: > 0 });
        ShowInDependencyGraphCommand = new RelayCommand(() => owner.ShowInDependencyGraph(id));
        ShowInSolutionExplorerCommand = new RelayCommand(() => owner.ShowInSolutionExplorer(id));
    }

    public string Id { get; }

    public PackageDetails? Package { get; private set; }

    public ObservableCollection<PackageVersionChoice> Versions { get; } = [];

    public ObservableCollection<ProjectChoiceViewModel> Projects { get; } = [];

    public bool HasProjects => Projects.Count > 0;

    public ICommand InstallCommand { get; }

    public ICommand UninstallCommand { get; }

    public ICommand OpenLinkCommand { get; }

    public ICommand ShowInDependencyGraphCommand { get; }

    public ICommand ShowInSolutionExplorerCommand { get; }

    public PackageVersionChoice? SelectedVersion
    {
        get => _selectedVersion;
        set
        {
            if (SetField(ref _selectedVersion, value))
            {
                RefreshCommands();
                if (!_applying && value is not null && Package?.Version != value.Version)
                {
                    _ = _owner.SelectVersionAsync(value.Version);
                }
            }
        }
    }

    public bool IsLoading
    {
        get => _isLoading;
        set => SetField(ref _isLoading, value);
    }

    public string? Error
    {
        get => _error;
        set
        {
            if (SetField(ref _error, value))
            {
                OnPropertyChanged(nameof(HasError));
            }
        }
    }

    public bool HasError => _error is not null;

    public string? InstalledVersion
    {
        get => _installedVersion;
        set
        {
            if (SetField(ref _installedVersion, value))
            {
                OnPropertyChanged(nameof(InstalledText));
                OnPropertyChanged(nameof(IsInstalled));
                RefreshCommands();
            }
        }
    }

    public bool IsInstalled => _installedVersion is not null;

    public string InstalledText => _transitiveVersion is not null ? Localizer.Format("msg.packageManagerViewModel.transitiveVersion", "Transitive: {0}, not referenced by the project itself", _transitiveVersion)
        : _installedVersion is null ? Localizer.Get("msg.packageManagerViewModel.notInstalled", "Not installed") : Localizer.Format("msg.packageManagerViewModel.installedVersion", "Installed: {0}", _installedVersion);

    public bool IsGlobal { get; set; }

    /// <summary>The restored version of a package the project gets without referencing it; null for any other.</summary>
    public string? TransitiveVersion
    {
        get => _transitiveVersion;
        set
        {
            if (SetField(ref _transitiveVersion, value))
            {
                OnPropertyChanged(nameof(InstalledText));
            }
        }
    }

    public bool IsCentral { get; set; }

    public string? CentralNote { get; set; }

    public bool HasCentralNote => CentralNote is not null;

    /// <summary>Under CPM, install with <c>VersionOverride</c> in this project instead of changing the central version.</summary>
    public bool UseVersionOverride
    {
        get => _useVersionOverride;
        set => SetField(ref _useVersionOverride, value);
    }

    /// <summary>"Why is this package here": the ways from the project's references to a transitive package.</summary>
    public PackagePathTreeViewModel? Why
    {
        get => _why;
        set
        {
            if (SetField(ref _why, value))
            {
                OnPropertyChanged(nameof(HasWhy));
            }
        }
    }

    public bool HasWhy => _why is not null;

    public bool CanInstall =>
        !IsGlobal && _selectedVersion is not null
        && (Projects.Count == 0 ? !string.Equals(_installedVersion, _selectedVersion.Version, StringComparison.OrdinalIgnoreCase) : Projects.Any(p => p.IsChecked));

    public bool CanUninstall => !IsGlobal && (Projects.Count == 0 ? IsInstalled : Projects.Any(p => p.IsChecked && p.InstalledVersion is not null));

    public string InstallLabel => _installedVersion is null || Projects.Count > 0 ? Localizer.Get("msg.packageManagerViewModel.install", "Install") : Localizer.Get("msg.packageManagerViewModel.update", "Update");

    public void RefreshCommands()
    {
        ((RelayCommand)InstallCommand).RaiseCanExecuteChanged();
        ((RelayCommand)UninstallCommand).RaiseCanExecuteChanged();
        OnPropertyChanged(nameof(CanInstall));
        OnPropertyChanged(nameof(CanUninstall));
        OnPropertyChanged(nameof(InstallLabel));
        OnPropertyChanged(nameof(HasProjects));
        OnPropertyChanged(nameof(IsGlobal));
        OnPropertyChanged(nameof(IsCentral));
        OnPropertyChanged(nameof(CentralNote));
        OnPropertyChanged(nameof(HasCentralNote));
    }

    // ------------------------------------------------------------------ the package's metadata

    public string? Title => Package?.Title is { } title && title != Id ? title : null;

    public string? Description => Package?.Description;

    public string? Authors => Package?.Authors;

    public string? LicenseText => Package?.LicenseExpression;

    public string? LicenseUrl => Package?.LicenseUrl;

    public bool HasLicenseUrl => LicenseUrl is not null;

    public string? ProjectUrl => Package?.ProjectUrl;

    public bool HasProjectUrl => ProjectUrl is not null;

    public string? Published => Package?.Published;

    public string? DownloadsText => Package?.Downloads is { } downloads ? PackageRowViewModel.FormatDownloads(downloads) : null;

    public string? Tags => Package?.Tags;

    public string? Source => Package?.Source;

    /// <summary>The heading's verified-owner badge (D39 question 11): the details' Source is nuget.org and nuget.org says verified.</summary>
    public bool IsVerified => Package?.Verified == true;

    public string? Readme => Package?.Readme;

    public bool HasReadme => Readme is not null;

    public bool RequireLicenseAcceptance => Package?.RequireLicenseAcceptance == true;

    public string Dependencies
    {
        get
        {
            if (Package is not { } package || package.DependencyGroups.Length == 0)
            {
                return Localizer.Get("msg.packageManagerViewModel.noDependencies", "No dependencies");
            }

            return string.Join("\n", package.DependencyGroups.Select(g =>
                g.TargetFramework + (g.Dependencies.Length == 0
                    ? "\n    " + Localizer.Get("msg.packageManagerViewModel.noDependencies", "No dependencies")
                    : string.Concat(g.Dependencies.Select(d => $"\n    {d.Id} ({d.Range})")))));
        }
    }

    public string? DeprecationText => Describe(Package?.Deprecation);

    internal static string? Describe(PackageDeprecation? deprecation) => deprecation is null ? null
        : (deprecation.Reasons.Length > 0 ? Localizer.Format("msg.packageManagerViewModel.deprecatedReasons", "This version is deprecated ({0}).", string.Join(", ", deprecation.Reasons)) : Localizer.Get("msg.packageManagerViewModel.deprecated", "This version is deprecated."))
          + (deprecation.Message is { } message ? " " + message : string.Empty)
          + (deprecation.AlternateId is { } alternate ? " " + Localizer.Format("msg.packageManagerViewModel.alternative", "Alternative: {0}.", deprecation.AlternateRange is { } range ? alternate + " " + range : alternate) : string.Empty);

    public bool IsDeprecated => DeprecationText is not null;

    public string? VulnerabilityText => Package is { Vulnerabilities.Length: > 0 } package
        ? package.Vulnerabilities.Length == 1
            ? Localizer.Format("msg.packageManagerViewModel.oneVulnerability", "This version has 1 known vulnerability ({0}).", string.Join(", ", package.Vulnerabilities.Select(v => Severity(v.Severity)).Distinct()))
            : Localizer.Format("msg.packageManagerViewModel.vulnerabilities", "This version has {0} known vulnerabilities ({1}).", package.Vulnerabilities.Length, string.Join(", ", package.Vulnerabilities.Select(v => Severity(v.Severity)).Distinct()))
        : null;

    public bool IsVulnerable => VulnerabilityText is not null;

    public IReadOnlyList<string> AdvisoryUrls => Package?.Vulnerabilities.Select(v => v.AdvisoryUrl).ToList() ?? [];

    internal static string Severity(int severity) => severity switch
    {
        0 => Localizer.Get("msg.packageManagerViewModel.severityLow", "low"),
        1 => Localizer.Get("msg.packageManagerViewModel.severityModerate", "moderate"),
        2 => Localizer.Get("msg.packageManagerViewModel.severityHigh", "high"),
        3 => Localizer.Get("msg.packageManagerViewModel.severityCritical", "critical"),
        _ => Localizer.Get("msg.packageManagerViewModel.severityUnknown", "unknown severity"),
    };

    public void Apply(PackageDetails package)
    {
        _applying = true;
        try
        {
            Package = package;
            Versions.Clear();
            foreach (var version in package.Versions)
            {
                var notes = new List<string>();
                if (string.Equals(version.Version, _installedVersion, StringComparison.OrdinalIgnoreCase))
                {
                    notes.Add(Localizer.Get("msg.packageManagerViewModel.versionInstalled", "installed"));
                }

                if (version == package.Versions[0])
                {
                    notes.Add(version.Version.Contains('-', StringComparison.Ordinal) ? Localizer.Get("msg.packageManagerViewModel.versionLatestPrerelease", "latest prerelease") : Localizer.Get("msg.packageManagerViewModel.versionLatest", "latest"));
                }
                else if (version.Compatible == true && package.Versions.TakeWhile(v => v != version).All(v => v.Compatible == false))
                {
                    notes.Add(Localizer.Get("msg.packageManagerViewModel.versionLatestCompatible", "latest compatible"));
                }

                if (version.Compatible == false)
                {
                    notes.Add(Localizer.Format("msg.packageManagerViewModel.versionNotFor", "not for {0}", string.Join(", ", _owner.TargetFrameworks)));
                }

                if (version.Deprecated)
                {
                    notes.Add(Localizer.Get("msg.packageManagerViewModel.versionDeprecated", "deprecated"));
                }

                if (version.VulnerabilitySeverity >= 0)
                {
                    notes.Add(Localizer.Get("msg.packageManagerViewModel.versionVulnerable", "vulnerable"));
                }

                Versions.Add(new PackageVersionChoice(version.Version, notes.Count == 0 ? version.Version : $"{version.Version} ({string.Join(", ", notes)})"));
            }

            SelectedVersion = Versions.FirstOrDefault(v => v.Version == package.Version);
        }
        finally
        {
            _applying = false;
        }

        foreach (var name in new[]
                 {
                     nameof(Package), nameof(Title), nameof(Description), nameof(Authors), nameof(LicenseText), nameof(LicenseUrl), nameof(HasLicenseUrl),
                     nameof(ProjectUrl), nameof(HasProjectUrl), nameof(Published), nameof(DownloadsText), nameof(Tags), nameof(Source), nameof(IsVerified), nameof(Readme),
                     nameof(HasReadme), nameof(Dependencies), nameof(DeprecationText), nameof(IsDeprecated), nameof(VulnerabilityText), nameof(IsVulnerable),
                     nameof(AdvisoryUrls), nameof(RequireLicenseAcceptance),
                 })
        {
            OnPropertyChanged(name);
        }

        RefreshCommands();
    }
}
