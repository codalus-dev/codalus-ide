using System.Collections.ObjectModel;
using Codalus.Platform;
using Codalus.Projects.Protocol;
using Codalus.Shell.Docking;
using Codalus.Shell.Infrastructure;
using Codalus.Workbench.Localization;
using Codalus.Workbench.Notifications;
using Codalus.Workbench.Packages;
using Codalus.Workbench.Projects;
using Codalus.Workbench.Settings;

namespace Codalus.Shell.ViewModels;

/// <summary>The dependency audit in a document tab (M82): one for the solution.</summary>
public sealed class DependencyAuditDocument : ShellDocument
{
    public const string DocumentId = "nuget:audit";

    public DependencyAuditDocument(DependencyAuditViewModel viewModel)
    {
        Id = DocumentId;
        Title = Localizer.Get("msg.dependencyAudit.title", "Dependency Audit");
        ViewModel = viewModel;
    }

    public override string Kind => "dependencyAudit";

    public DependencyAuditViewModel ViewModel { get; }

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

/// <summary>What the audit needs from the shell besides the workbench services.</summary>
public sealed record DependencyAuditContext(
    DialogViewModel Dialogs,
    NotificationService Notifications,
    Action<string> OpenUrl,
    Action ShowRestoreOutput,
    Func<string, Task<(string Path, int Type)?>> PickExportFile,
    Action<string> OpenFile);

/// <summary>
/// Every package of the solution, those that others bring in too, with what's wrong with each (M82, ADR 0154): filters by
/// finding, a selected package's details, fixes with a preview of what changes, and the bill of materials.
/// </summary>
public sealed class DependencyAuditViewModel : ObservableObject, IDisposable
{
    private readonly PackageService _packages;
    private readonly SolutionService _solutions;
    private readonly SettingsService _settings;
    private readonly DependencyAuditContext _context;
    private readonly EventHandler<RestoreStateChangedEventArgs> _onRestoreState;
    private CancellationTokenSource _load = new();
    private DependencyAudit? _audit;
    private List<AuditRowViewModel> _all = [];
    private AuditFilterViewModel _filter;
    private AuditRowViewModel? _selected;
    private string _search = string.Empty;
    private bool _includePrerelease;
    private bool _isLoading;
    private bool _isBusy;
    private bool _rebuilding;
    private string? _error;
    private string? _restoreStatus;
    private string? _reveal;
    private bool _disposed;

    public DependencyAuditViewModel(PackageService packages, SolutionService solutions, SettingsService settings, DependencyAuditContext context)
    {
        _settings = settings;
        _packages = packages;
        _solutions = solutions;
        _context = context;
        Filters =
        [
            new(AuditFindings.None, Localizer.Get("msg.dependencyAudit.all", "All"), Select),
            new(AuditFindings.Vulnerable, Localizer.Get("msg.dependencyAudit.vulnerable", "Vulnerable"), Select),
            new(AuditFindings.Deprecated, Localizer.Get("msg.dependencyAudit.deprecated", "Deprecated"), Select),
            new(AuditFindings.Outdated, Localizer.Get("msg.dependencyAudit.outdated", "Outdated"), Select),
            new(AuditFindings.Inconsistent, Localizer.Get("msg.dependencyAudit.inconsistent", "Different versions"), Select),
            new(AuditFindings.License, Localizer.Get("msg.dependencyAudit.license", "License"), Select),
        ];
        _filter = Filters[0];
        _filter.SetSelected(true);
        RefreshCommand = new RelayCommand(() => _ = LoadAsync(refresh: true));
        FixVulnerableCommand = new RelayCommand(() => _ = FixAsync([.. _all.Where(r => r.IsVulnerable)], latest: false), () => !IsBusy);
        UpdateSelectedCommand = new RelayCommand(() => _ = FixAsync(Checked, latest: true), () => !IsBusy && Checked.Count > 0);
        FixSelectedCommand = new RelayCommand(() => _ = FixAsync([.. Checked.Where(r => r.IsVulnerable)], latest: false), () => !IsBusy && Checked.Any(r => r.IsVulnerable));
        ExportCommand = new RelayCommand(() => _ = ExportAsync(), () => _audit is { Entries.Count: > 0 });
        RestoreCommand = new RelayCommand(() => _ = _solutions.RestoreAsync(null, CancellationToken.None));
        ShowRestoreOutputCommand = new RelayCommand(context.ShowRestoreOutput);
        OpenLinkCommand = new RelayCommand(url =>
        {
            if (url is string { Length: > 0 } link)
            {
                context.OpenUrl(link);
            }
        });
        _onRestoreState = (_, e) => Ui.Post(() => OnRestoreState(e));
        solutions.RestoreStateChanged += _onRestoreState;
        AllowedLicensesCommand = new RelayCommand(() => _ = ChooseLicensesAsync(), () => _audit is not null);
        AcceptLicenseCommand = new RelayCommand(() => _ = AcceptLicensesAsync(_selected is { } row ? [row] : []));
        AcceptCheckedCommand = new RelayCommand(() => _ = AcceptLicensesAsync(Checked), () => Checked.Any(r => r.IsLicenseNotAllowed));
        settings.Changed += OnSettingsChanged;
    }

    public IReadOnlyList<AuditFilterViewModel> Filters { get; }

    public ObservableCollection<AuditRowViewModel> Rows { get; } = [];

    public RelayCommand RefreshCommand { get; }

    public RelayCommand FixVulnerableCommand { get; }

    public RelayCommand UpdateSelectedCommand { get; }

    public RelayCommand FixSelectedCommand { get; }

    public RelayCommand ExportCommand { get; }

    public RelayCommand RestoreCommand { get; }

    /// <summary>Asks which of the packages' licences are allowed, and keeps them in the solution's settings.</summary>
    public RelayCommand AllowedLicensesCommand { get; }

    /// <summary>Accepts the selected package's licence, for its version only.</summary>
    public RelayCommand AcceptLicenseCommand { get; }

    /// <summary>Accepts the ticked packages' licences, each for its version only.</summary>
    public RelayCommand AcceptCheckedCommand { get; }

    /// <summary>The licences are looked at: the list of allowed ones can be changed there.</summary>
    public bool IsLicenseFilter => _filter.Finding == AuditFindings.License;

    public RelayCommand ShowRestoreOutputCommand { get; }

    public RelayCommand OpenLinkCommand { get; }

    private List<AuditRowViewModel> Checked => [.. Rows.Where(r => r.IsChecked)];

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

    public bool IncludePrerelease
    {
        get => _includePrerelease;
        set
        {
            if (SetField(ref _includePrerelease, value))
            {
                _ = LoadAsync(refresh: false);
            }
        }
    }

    public AuditRowViewModel? Selected
    {
        get => _selected;
        set
        {
            if (!(_rebuilding && value is null) && SetField(ref _selected, value))
            {
                OnPropertyChanged(nameof(HasSelection));
            }
        }
    }

    public bool HasSelection => _selected is not null;

    /// <summary>All the rows shown are checked (null: some).</summary>
    public bool? AllChecked
    {
        get => Rows.Count > 0 && Rows.All(r => r.IsChecked) ? true : Rows.Any(r => r.IsChecked) ? null : false;
        set
        {
            foreach (var row in Rows)
            {
                row.IsChecked = value == true;
            }
        }
    }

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

    /// <summary>Fixes are being planned or written.</summary>
    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetField(ref _isBusy, value))
            {
                Refresh();
            }
        }
    }

    public bool IsWorking => _isLoading || _isBusy;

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

    public bool HasVulnerable => _audit?.Count(AuditFindings.Vulnerable) > 0;

    /// <summary>What was looked at: the packages, the projects, and who was asked for known vulnerabilities.</summary>
    public string Summary
    {
        get
        {
            if (_audit is not { } audit)
            {
                return _isLoading ? Localizer.Get("msg.dependencyAudit.reading", "Reading the solution's packages and asking the package sources about them…") : string.Empty;
            }

            var counts = Localizer.Format("msg.dependencyAudit.summary", "Packages: {0}. Projects: {1}.", audit.Entries.Count, audit.Result.Projects.Count(p => p is { Restored: true, PackagesConfig: false }));
            return audit.Result.AdvisorySources.Length > 0
                ? counts + " " + Localizer.Format("msg.dependencyAudit.advisoriesFrom", "Known vulnerabilities from {0}.", string.Join(", ", audit.Result.AdvisorySources))
                : counts;
        }
    }

    /// <summary>Why a clean audit may not be one: nobody to ask for vulnerabilities, or a source that failed.</summary>
    public string? Warning
    {
        get
        {
            if (_audit is not { } audit)
            {
                return null;
            }

            var warnings = new List<string>();
            if (_packages.Offline)
            {
                warnings.Add(Localizer.Get("msg.dependencyAudit.offline", "The NuGet windows are offline (Options → NuGet), so known vulnerabilities and newer versions weren't looked up."));
            }
            else if (audit.Result.AdvisorySources.Length == 0)
            {
                warnings.Add(Localizer.Get("msg.dependencyAudit.noAdvisories", "No package source publishes known vulnerabilities, so they weren't checked. Add one, such as nuget.org, to auditSources in NuGet.Config."));
            }

            if (audit.Result.Projects.Where(p => p.PackagesConfig).Select(p => p.Name).ToList() is { Count: > 0 } old)
            {
                warnings.Add(Localizer.Format("msg.dependencyAudit.packagesConfig", "Projects with a packages.config aren't checked: {0}. Convert to SDK-Style, in a project's context menu, moves its packages into the project file, and they're checked from there.", string.Join(", ", old)));
            }

            warnings.AddRange(audit.Result.Errors.Select(e => $"{e.Source}: {e.Message}"));
            return warnings.Count == 0 ? null : string.Join(Environment.NewLine, warnings);
        }
    }

    public bool HasWarning => Warning is not null;

    /// <summary>The projects whose packages aren't in the audit, since they have never been restored, or not all of them were.</summary>
    public string? Unrestored
    {
        get
        {
            var lines = new List<string>();
            if (_audit?.Result.Projects.Where(p => !p.Restored).Select(p => p.Name).ToList() is { Count: > 0 } names)
            {
                lines.Add(Localizer.Format("msg.dependencyAudit.notRestored", "Not restored, so their packages aren't listed: {0}.", string.Join(", ", names)));
            }

            if (_audit?.Result.Projects.Where(p => p.Missing.Length > 0).Select(p => $"{string.Join(", ", p.Missing)} ({p.Name})").ToList() is { Count: > 0 } missing)
            {
                lines.Add(Localizer.Format("msg.dependencyAudit.missing", "Asked for but not restored, so not checked: {0}.", string.Join(", ", missing)));
            }

            return lines.Count == 0 ? null : string.Join(Environment.NewLine, lines);
        }
    }

    public bool HasUnrestored => Unrestored is not null;

    public bool IsEmpty => !_isLoading && Rows.Count == 0 && _error is null;

    public string EmptyText =>
        _audit is null ? string.Empty
        : _all.Count == 0 ? Localizer.Get("msg.dependencyAudit.noPackages", "The solution's projects use no packages.")
        : _search.Trim().Length > 0 ? Localizer.Get("msg.dependencyAudit.noMatch", "No package matches the search.")
        : _filter.Finding switch
        {
            AuditFindings.Vulnerable when _audit.Result.AdvisorySources.Length == 0 => Localizer.Get("msg.dependencyAudit.vulnerableUnknown", "Known vulnerabilities weren't checked."),
            AuditFindings.Vulnerable => Localizer.Get("msg.dependencyAudit.noneVulnerable", "No package has a known vulnerability."),
            AuditFindings.Deprecated when _packages.Offline => Localizer.Get("msg.dependencyAudit.deprecatedUnknown", "Deprecated versions weren't looked up."),
            AuditFindings.Deprecated => Localizer.Get("msg.dependencyAudit.noneDeprecated", "No package is deprecated."),
            AuditFindings.Outdated => Localizer.Get("msg.dependencyAudit.noneOutdated", "Every package the projects ask for is at its latest version."),
            AuditFindings.License when _audit.Licenses is null => Localizer.Get("msg.dependencyAudit.licensesUnchecked", "Licenses aren't checked until you choose the allowed ones. The list is kept with the solution, for everyone who works on it."),
            AuditFindings.License => Localizer.Get("msg.dependencyAudit.licensesAllowed", "Every package has a license you allowed."),
            _ => Localizer.Get("msg.dependencyAudit.noneInconsistent", "Every project uses the same version of each package."),
        };

    /// <summary>
    /// Selects the package that NuGet's audit warning names (<c>Package 'Contoso.Json' 1.0.0 has a known high severity
    /// vulnerability, …</c>; translated SDKs keep the name in quotes), once the audit is there.
    /// </summary>
    public void Reveal(string warning)
    {
        _reveal = warning;
        if (_audit is not null)
        {
            RevealPackage();
        }
    }

    private void RevealPackage()
    {
        if (_reveal is not { } warning)
        {
            return;
        }

        _reveal = null;
        if (_all.Where(r => warning.Contains(r.Id, StringComparison.OrdinalIgnoreCase) && warning.Contains(r.Version, StringComparison.OrdinalIgnoreCase))
                .MaxBy(r => (r.IsVulnerable, r.Id.Length)) is not { } row)
        {
            return;
        }

        _search = string.Empty;
        OnPropertyChanged(nameof(Search));
        Select(row.IsVulnerable ? Filters.Single(f => f.Finding == AuditFindings.Vulnerable) : Filters[0]);
        Selected = row;
    }

    public async Task LoadAsync(bool refresh = false)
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
        Error = null;
        IsLoading = true;
        try
        {
            var result = await _packages.AuditAsync(_includePrerelease, token, refresh).ConfigureAwait(true);
            if (!token.IsCancellationRequested)
            {
                Show(DependencyAudit.Create(result, LicenseRules.From(_settings)));
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (PackageManagerViewModel.IsExpected(ex))
        {
            if (!token.IsCancellationRequested)
            {
                Error = ex.Message;
            }
        }
        finally
        {
            if (!token.IsCancellationRequested && ReferenceEquals(_load, load))
            {
                IsLoading = false;
            }
        }
    }

    private void Show(DependencyAudit audit)
    {
        var isChecked = _all.Where(r => r.IsChecked).Select(r => r.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var names = audit.Result.Projects.ToDictionary(p => p.Project, p => p.Name, StringComparer.OrdinalIgnoreCase);
        _audit = audit;
        _all = [.. audit.Entries.Select(e => new AuditRowViewModel(e, names, OnChecked) { IsChecked = isChecked.Contains(DependencyAudit.Key(e.Package)) })];
        foreach (var filter in Filters)
        {
            filter.Count = filter.Finding switch
            {
                AuditFindings.None => audit.Entries.Count,

                // Nobody was asked: no number, since 0 would say there are none.
                AuditFindings.Vulnerable when audit.Result.AdvisorySources.Length == 0 => -1,
                AuditFindings.Deprecated when _packages.Offline => -1,
                AuditFindings.License when audit.Licenses is null => -1,
                _ => audit.Count(filter.Finding),
            };
        }

        ShowRows();
        RevealPackage();
    }

    private void Select(AuditFilterViewModel filter)
    {
        _filter = filter;
        foreach (var other in Filters)
        {
            other.SetSelected(other == filter);
        }

        OnPropertyChanged(nameof(IsLicenseFilter));

        ShowRows();
    }

    private void ShowRows()
    {
        var selected = _selected?.Key;
        var words = _search.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        _rebuilding = true;
        try
        {
            Rows.Clear();
            foreach (var row in _all.Where(r => (_filter.Finding == AuditFindings.None || r.Entry.Findings.HasFlag(_filter.Finding)) && words.All(r.Matches)))
            {
                Rows.Add(row);
            }
        }
        finally
        {
            _rebuilding = false;
        }

        Selected = Rows.FirstOrDefault(r => r.Key == selected) ?? (selected is null ? null : Rows.FirstOrDefault(r => r.Id == selected.Split('/')[0]));
        Refresh();
    }

    private void OnChecked()
    {
        OnPropertyChanged(nameof(AllChecked));
        UpdateSelectedCommand.RaiseCanExecuteChanged();
        FixSelectedCommand.RaiseCanExecuteChanged();
        AcceptCheckedCommand.RaiseCanExecuteChanged();
    }

    private void Refresh()
    {
        foreach (var name in new[] { nameof(IsWorking), nameof(HasVulnerable), nameof(Summary), nameof(Warning), nameof(HasWarning), nameof(Unrestored), nameof(HasUnrestored), nameof(IsEmpty), nameof(EmptyText) })
        {
            OnPropertyChanged(name);
        }

        OnChecked();
        FixVulnerableCommand.RaiseCanExecuteChanged();
        ExportCommand.RaiseCanExecuteChanged();
        AllowedLicensesCommand.RaiseCanExecuteChanged();
    }

    private void OnRestoreState(RestoreStateChangedEventArgs e)
    {
        if (_disposed)
        {
            return;
        }

        RestoreStatus = e.State switch
        {
            "running" => Localizer.Get("msg.packageManagerViewModel.restoringPackages", "Restoring packages…"),
            "failed" => e.Message is { } message ? Localizer.Format("msg.packageManagerViewModel.restoreFailedMessage", "Restore failed: {0}", message) : Localizer.Get("msg.packageManagerViewModel.restoreFailed", "Restore failed."),
            _ => null,
        };
        if (e.State != "running")
        {
            _ = LoadAsync(); // the packages may be others now
        }
    }

    /// <summary>Plans what moves the packages to a safe or their latest version, shows it, and writes what stays checked.</summary>
    internal async Task FixAsync(IReadOnlyList<AuditRowViewModel> rows, bool latest)
    {
        if (rows.Count == 0 || IsBusy)
        {
            return;
        }

        IsBusy = true;
        try
        {
            var plan = await _packages.PlanFixesAsync(
                [.. rows.Select(r => new PackageFixRequest(r.Id, r.Version, latest))], _includePrerelease, pinTransitive: false, _load.Token).ConfigureAwait(true);
            if (await PreviewAsync(plan).ConfigureAwait(true) is { Count: > 0 } fixes)
            {
                await _packages.ApplyFixesAsync(fixes, CancellationToken.None).ConfigureAwait(true);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (PackageManagerViewModel.IsExpected(ex))
        {
            _context.Notifications.Error(Localizer.Format("msg.dependencyAudit.fixFailed", "Couldn't update the packages: {0}", ex.Message));
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task<IReadOnlyList<PackageFix>> PreviewAsync(PackageFixPlan plan)
    {
        var blocked = string.Join(Environment.NewLine, plan.Blocked.Select(b => $"{b.Id} {b.Version}: {Reason(b.Reason)}"));
        if (plan.Fixes.Length == 0)
        {
            var close = Localizer.Get("msg.dependencyAudit.close", "Close");
            await _context.Dialogs.ShowAsync(new DialogRequest(
                Localizer.Get("msg.dependencyAudit.nothingToUpdate", "Nothing to Update"),
                blocked.Length > 0 ? blocked : Localizer.Get("msg.dependencyAudit.alreadyThere", "These packages are at that version already."),
                [close])).ConfigureAwait(true);
            return [];
        }

        var update = Localizer.Get("msg.dependencyAudit.updatePackages", "Update Packages");
        var cancel = Localizer.Get("msg.dependencyAudit.cancel", "Cancel");
        var message = Localizer.Get("msg.dependencyAudit.previewMessage", "These versions are written to the files named, then the solution is restored.");
        var result = await _context.Dialogs.ShowAsync(new DialogRequest(update, blocked.Length > 0 ? message + Environment.NewLine + Environment.NewLine + Localizer.Get("msg.dependencyAudit.notUpdated", "Not updated:") + Environment.NewLine + blocked : message, [update, cancel])
        {
            Icon = "package",
            Choices = [.. plan.Fixes.Select((fix, index) => new DialogChoice(index.ToString(System.Globalization.CultureInfo.InvariantCulture), Label(fix), Checked: true, Detail(fix)) { IsCode = false })],
        }).ConfigureAwait(true);
        return result.Button == update ? [.. plan.Fixes.Where((_, index) => result.Checked.Contains(index.ToString(System.Globalization.CultureInfo.InvariantCulture)))] : [];
    }

    private static string Label(PackageFix fix)
    {
        var from = string.Join(", ", fix.Projects.Select(p => p.From).Distinct(StringComparer.OrdinalIgnoreCase));
        return fix.Kind == PackageFixKinds.Pin
            ? Localizer.Format("msg.dependencyAudit.pin", "{0} {1} → {2}, as a reference of its own", fix.Id, from, fix.To)
            : $"{fix.Id} {from} → {fix.To}";
    }

    /// <summary>The files it changes, and the package it's done for when that's another one.</summary>
    private static string Detail(PackageFix fix)
    {
        var files = string.Join(", ", fix.Projects.Select(p => Path.GetFileName(p.File)).Distinct(StringComparer.OrdinalIgnoreCase));
        var others = fix.Resolves.Where(r => !r.StartsWith(fix.Id + "/", StringComparison.OrdinalIgnoreCase)).Select(r => r.Replace('/', ' ')).ToList();
        return others.Count switch
        {
            0 => files,
            1 => Localizer.Format("msg.dependencyAudit.bringsIn", "{0}; brings in {1}", files, others[0]),
            _ => Localizer.Format("msg.dependencyAudit.bringsInMore", "{0}; brings in {1} and {2} more", files, others[0], others.Count - 1),
        };
    }

    private static string Reason(string reason) => reason switch
    {
        PackageFixBlocks.Sdk => Localizer.Get("msg.dependencyAudit.blockedSdk", "the .NET SDK adds it at the version it chooses; a newer SDK can bring a newer one."),
        PackageFixBlocks.ProjectReference => Localizer.Get("msg.dependencyAudit.blockedProject", "it comes from a referenced project; update it there."),
        _ => Localizer.Get("msg.dependencyAudit.blockedNoVersion", "the package sources have no newer version that fits the projects' frameworks."),
    };

    private void OnSettingsChanged(object? sender, SettingsChangedEventArgs e)
    {
        if (e.Affects(LicenseRules.AllowedSetting) || e.Affects(LicenseRules.AcceptedPackagesSetting))
        {
            Ui.Post(() =>
            {
                if (!_disposed && _audit is { } audit)
                {
                    Show(DependencyAudit.Create(audit.Result, LicenseRules.From(_settings)));
                }
            });
        }
    }

    /// <summary>A checklist of the licences the packages have, with the allowed ones ticked.</summary>
    internal async Task ChooseLicensesAsync()
    {
        if (_audit is not { } audit)
        {
            return;
        }

        var allowed = audit.Licenses?.Allowed ?? [];
        var used = audit.Result.Packages
            .SelectMany(p => p.License.Expression is { } expression ? LicenseExpression.Licenses(expression).Distinct(StringComparer.OrdinalIgnoreCase) : [])
            .GroupBy(l => l, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);
        var licenses = used.Keys.Concat(allowed).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToList();
        var save = Localizer.Get("msg.dependencyAudit.allowLicenses", "Allow Checked Licenses");
        var cancel = Localizer.Get("msg.dependencyAudit.cancel", "Cancel");
        var result = await _context.Dialogs.ShowAsync(new DialogRequest(
            Localizer.Get("msg.dependencyAudit.allowedLicenses", "Allowed Licenses"),
            Localizer.Get("msg.dependencyAudit.allowedLicensesMessage", "Packages with any other license, or an unknown one, are marked. The list is kept in the solution's settings (.codalus/settings.json). Without any, licenses aren't looked at."),
            [save, cancel])
        {
            Choices = [.. licenses.Select(l => new DialogChoice(l, l, allowed.Contains(l, StringComparer.OrdinalIgnoreCase), Localizer.Format("msg.dependencyAudit.licensePackages", "packages: {0}", used.GetValueOrDefault(l))) { IsCode = false })],
        }).ConfigureAwait(true);
        if (result.Button == save)
        {
            await SaveAsync(LicenseRules.AllowedSetting, [.. licenses.Where(l => result.Checked.Contains(l))]).ConfigureAwait(true);
        }
    }

    private Task AcceptLicensesAsync(IReadOnlyList<AuditRowViewModel> rows) =>
        rows.Where(r => r.IsLicenseNotAllowed).Select(r => r.Key).ToList() is { Count: > 0 } accepted
            ? SaveAsync(LicenseRules.AcceptedPackagesSetting, [.. _settings.GetStrings(LicenseRules.AcceptedPackagesSetting).Concat(accepted).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase)])
            : Task.CompletedTask;

    private async Task SaveAsync(string setting, string[] values)
    {
        try
        {
            await _settings.SetAsync(
                setting,
                values.Length == 0 ? null : System.Text.Json.JsonSerializer.SerializeToElement(values, ShellJsonContext.Default.StringArray),
                SettingScope.Workspace,
                CancellationToken.None).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            _context.Notifications.Error(Localizer.Format("msg.dependencyAudit.settingsFailed", "Couldn't save the solution's settings: {0}", ex.Message));
        }
    }

    private async Task ExportAsync()
    {
        if (_audit is not { } audit || _solutions.Solution is not { } solution)
        {
            return;
        }

        var name = Path.GetFileNameWithoutExtension(solution.Path);
        if (await _context.PickExportFile(name + ".cdx.json").ConfigureAwait(true) is not { } picked)
        {
            return;
        }

        var (path, spdx) = ExportTarget(picked.Path, picked.Type);
        if (path != picked.Path && File.Exists(path))
        {
            var replace = Localizer.Get("msg.dependencyAudit.replace", "Replace");
            var answer = await _context.Dialogs.ShowAsync(new DialogRequest(
                Localizer.Get("msg.dependencyAudit.replaceTitle", "Replace the File?"),
                Localizer.Format("msg.dependencyAudit.replaceMessage", "{0} is there already.", Path.GetFileName(path)),
                [replace, Localizer.Get("msg.dependencyAudit.cancel", "Cancel")])).ConfigureAwait(true);
            if (answer.Button != replace)
            {
                return;
            }
        }

        try
        {
            await Task.Run(() =>
            {
                using var stream = File.Create(path);
                if (spdx)
                {
                    SpdxWriter.Write(stream, audit.Result, name, ShellInfo.Version, DateTimeOffset.UtcNow, Guid.NewGuid());
                }
                else
                {
                    CycloneDxWriter.Write(stream, audit.Result, name, ShellInfo.Version, DateTimeOffset.UtcNow, Guid.NewGuid());
                }
            }).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _context.Notifications.Error(Localizer.Format("msg.dependencyAudit.exportFailed", "Couldn't write the bill of materials: {0}", ex.Message));
            return;
        }

        var open = Localizer.Get("msg.dependencyAudit.openFile", "Open File");
        var notification = _context.Notifications.Info(Localizer.Format("msg.dependencyAudit.exported", "Wrote the bill of materials to {0}.", Path.GetFileName(path)), open);
        if (await notification.Result.ConfigureAwait(true) == open)
        {
            _context.OpenFile(path);
        }
    }

    /// <summary>
    /// The file and the format, from what the Save dialog said: a name that ends in <c>.spdx.json</c> is SPDX, and with
    /// SPDX picked, the suggested <c>.cdx.json</c>, which not every OS's dialog changes, becomes <c>.spdx.json</c>.
    /// </summary>
    internal static (string Path, bool Spdx) ExportTarget(string path, int type)
    {
        const string cycloneDx = ".cdx.json";
        const string spdx = ".spdx.json";
        return path.EndsWith(spdx, StringComparison.OrdinalIgnoreCase) ? (path, true)
            : type != 1 ? (path, false)
            : (path.EndsWith(cycloneDx, StringComparison.OrdinalIgnoreCase) ? path[..^cycloneDx.Length] + spdx : path, true);
    }

    public void Dispose()
    {
        _disposed = true;
        _solutions.RestoreStateChanged -= _onRestoreState;
        _settings.Changed -= OnSettingsChanged;
        _load.Cancel();
    }
}

/// <summary>One of the audit's filters: a finding, or everything, and how many packages it shows.</summary>
public sealed class AuditFilterViewModel(AuditFindings finding, string name, Action<AuditFilterViewModel> select) : ObservableObject
{
    private int _count = -1;
    private bool _isSelected;

    public AuditFindings Finding { get; } = finding;

    /// <summary>Not known (-1) before the first audit, or when no source could be asked.</summary>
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

/// <summary>A package of the audit's list, and its details when it's selected.</summary>
public sealed class AuditRowViewModel : ObservableObject, Codalus.Shell.Controls.ISortableRow
{
    private readonly Action _onChecked;
    private readonly IReadOnlyDictionary<string, string> _names;
    private bool _isChecked;

    public AuditRowViewModel(AuditEntry entry, IReadOnlyDictionary<string, string> projectNames, Action onChecked)
    {
        Entry = entry;
        _names = projectNames;
        _onChecked = onChecked;
    }

    public AuditEntry Entry { get; }

    private AuditedPackage Package => Entry.Package;

    public string Key => DependencyAudit.Key(Package);

    public string Id => Package.Id;

    public string Version => Package.Version;

    public bool IsChecked
    {
        get => _isChecked;
        set
        {
            if (SetField(ref _isChecked, value))
            {
                _onChecked();
            }
        }
    }

    /// <summary>The latest version, when it's another one.</summary>
    public string? Latest => string.Equals(Package.Latest, Package.Version, StringComparison.OrdinalIgnoreCase) ? null : Package.Latest;

    public bool IsVulnerable => Entry.Findings.HasFlag(AuditFindings.Vulnerable);

    public string SeverityLabel => PackageDetailsViewModel.Severity(Entry.Severity);

    public bool IsDeprecated => Entry.Findings.HasFlag(AuditFindings.Deprecated);

    public bool IsInconsistent => Entry.Findings.HasFlag(AuditFindings.Inconsistent);

    public bool IsLicenseNotAllowed => Entry.Findings.HasFlag(AuditFindings.License);

    /// <summary>Why the licence is marked: it's another one, or somebody has to read it.</summary>
    public string? LicenseText => !IsLicenseNotAllowed ? null
        : Package.License.Expression is { } expression ? Localizer.Format("msg.dependencyAudit.licenseNotAllowed", "Its license, {0}, isn't one of the allowed ones.", expression)
        : Package.License.File is { } file ? Localizer.Format("msg.dependencyAudit.licenseFile", "Its license is a file in the package, {0}: read it, then accept it for this version.", file)
        : Package.License.Url is not null ? Localizer.Get("msg.dependencyAudit.licenseOnPage", "Its license is only on a web page: read it, then accept it for this version.")
        : Localizer.Get("msg.dependencyAudit.licenseMissing", "The package doesn't say what its license is.");

    public string License =>
        Package.License.Expression ?? Package.License.File
        ?? (Package.License.Url is not null ? Localizer.Get("msg.dependencyAudit.licensePage", "See its page") : Localizer.Get("msg.dependencyAudit.licenseUnknown", "Unknown"));

    public string? LicenseUrl => Package.License.Url ?? (Package.License.Expression is { } expression && !expression.Contains(' ', StringComparison.Ordinal) ? "https://licenses.nuget.org/" + Uri.EscapeDataString(expression) : null);

    public bool HasLicenseUrl => LicenseUrl is not null;

    public string? ProjectUrl => Package.ProjectUrl;

    public bool HasProjectUrl => ProjectUrl is not null;

    public string? Authors => Package.Authors;

    public string? Description => Package.Description;

    /// <summary>What brings it in, or the projects that ask for it.</summary>
    public string UsedBy => Entry.IsDirect || Entry.BroughtBy.Count == 0
        ? string.Join(", ", Entry.Projects.Select(Name))
        : Localizer.Format("msg.dependencyAudit.via", "through {0}", string.Join(", ", Entry.BroughtBy.Select(b => b.Split('/')[0]).Distinct(StringComparer.OrdinalIgnoreCase)));

    public IReadOnlyList<PackageVulnerability> Vulnerabilities => Package.Vulnerabilities;

    public IReadOnlyList<AdvisoryViewModel> Advisories => [.. Package.Vulnerabilities.Select(v => new AdvisoryViewModel(PackageDetailsViewModel.Severity(v.Severity), v.AdvisoryUrl))];

    public string? SafeVersionText => !IsVulnerable ? null
        : Package.SafeVersion is { } safe ? Localizer.Format("msg.dependencyAudit.safeFrom", "The lowest newer version without a known vulnerability is {0}.", safe)
        : Localizer.Get("msg.dependencyAudit.noSafe", "No newer version without a known vulnerability fits the projects' frameworks.");

    public string? DeprecationText => PackageDetailsViewModel.Describe(Package.Deprecation);

    public string LatestText => Latest ?? Version;

    /// <summary>Each project that uses it: in which frameworks, and what it asks for or gets it through.</summary>
    public IReadOnlyList<AuditUseViewModel> Uses =>
        [.. Package.Uses.GroupBy(u => u.Project, StringComparer.OrdinalIgnoreCase)
            .Select(g => new AuditUseViewModel(
                Name(g.Key),
                g.FirstOrDefault(u => u.Kind != PackageUse.Transitive) switch
                {
                    { Kind: InstalledPackageKinds.Implicit } => Localizer.Get("msg.dependencyAudit.useSdk", "added by the .NET SDK"),
                    { } use => Localizer.Format("msg.dependencyAudit.useDirect", "asks for {0}", use.Requested ?? Version),
                    null => Localizer.Get("msg.dependencyAudit.useTransitive", "brought in"),
                } + $" ({string.Join(", ", g.Select(u => u.Framework).Distinct(StringComparer.OrdinalIgnoreCase))})"))
            .OrderBy(u => u.Project, StringComparer.OrdinalIgnoreCase)];

    public string? BroughtByText => Entry.BroughtBy.Count == 0 ? null : string.Join(Environment.NewLine, Entry.BroughtBy.Select(b => b.Replace('/', ' ')));

    public bool HasBroughtBy => Entry.BroughtBy.Count > 0;

    public string AccessibleName => string.Join(", ", new[]
    {
        $"{Id} {Version}",
        IsVulnerable ? Localizer.Format("msg.dependencyAudit.vulnerableName", "vulnerable, {0}", SeverityLabel) : null,
        IsDeprecated ? Localizer.Get("packageManager.deprecated", "deprecated") : null,
        IsLicenseNotAllowed ? Localizer.Get("msg.dependencyAudit.licenseNotAllowedName", "license not allowed") : null,
        Latest is { } latest ? Localizer.Format("msg.dependencyAudit.latestName", "latest {0}", latest) : null,
        UsedBy,
    }.OfType<string>());

    public object? SortValue(string key) => key switch
    {
        "package" => Id,
        "version" => new PackageVersion(Version),
        "latest" => Latest is { } latest ? new PackageVersion(latest) : null,

        // The worst first: a vulnerability by its severity, then the other findings.
        "findings" => Entry.Findings is AuditFindings.None or AuditFindings.Outdated ? null : -(((Entry.Severity + 1) * 8) + (IsLicenseNotAllowed ? 4 : 0) + (IsDeprecated ? 2 : 0) + (IsInconsistent ? 1 : 0)),
        "license" => License,
        "usedBy" => UsedBy,
        _ => null,
    };

    /// <summary>Orders versions by their numbers: 10.0.0 after 9.0.0.</summary>
    private sealed record PackageVersion(string Text) : IComparable
    {
        public int CompareTo(object? obj) => obj is PackageVersion other ? PackageManagerViewModel.Compare(Text, other.Text) : 1;
    }

    public bool Matches(string word) =>
        Id.Contains(word, StringComparison.OrdinalIgnoreCase) || License.Contains(word, StringComparison.OrdinalIgnoreCase)
        || Entry.Projects.Any(p => Name(p).Contains(word, StringComparison.OrdinalIgnoreCase));

    private string Name(string project) => _names.GetValueOrDefault(project) ?? Path.GetFileNameWithoutExtension(project);
}

/// <summary>A known vulnerability of the selected package.</summary>
public sealed record AdvisoryViewModel(string Severity, string Url);

/// <summary>A project's use of the selected package: what it asks for, or that it's brought in, and in which frameworks.</summary>
public sealed record AuditUseViewModel(string Project, string How);
