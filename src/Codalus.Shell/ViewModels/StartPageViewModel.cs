using System.Collections.ObjectModel;
using System.Text.Json;
using System.Windows.Input;
using Codalus.Shell.Docking;
using Codalus.Shell.Infrastructure;
using Codalus.Shell.Theming;
using Codalus.Workbench.Localization;
using Codalus.Workbench.Settings;

namespace Codalus.Shell.ViewModels;

/// <summary>The Start page (1.5) as a document in the editor area: the home of an empty IDE.</summary>
public sealed class StartPageDocument : ShellDocument
{
    public const string DocumentId = "welcome.page";

    public StartPageDocument(StartPageViewModel viewModel)
    {
        Id = DocumentId;
        Title = Localizer.Get("startPage.start", "Start");
        ViewModel = viewModel;
    }

    public override string Kind => "startPage";

    public override string? TabIcon => "home";

    public StartPageViewModel ViewModel { get; }
}

/// <summary>A Get started tile: the start window's ways in, each a command.</summary>
public sealed class StartPageTileViewModel(string title, string description, string icon, ICommand command)
{
    public string Title { get; } = title;

    public string Description { get; } = description;

    public string Icon { get; } = icon;

    public ICommand Command { get; } = command;
}

/// <summary>A Customize row: a setting's name, its current value, and the command that changes it.</summary>
public sealed class StartPageSettingViewModel(string title, string icon, ICommand command) : ObservableObject
{
    private string _value = string.Empty;

    public string Title { get; } = title;

    public string Icon { get; } = icon;

    public ICommand Command { get; } = command;

    public string Value
    {
        get => _value;
        set
        {
            if (SetField(ref _value, value))
            {
                OnPropertyChanged(nameof(AccessibleName));
            }
        }
    }

    public string AccessibleName => Value.Length > 0 ? $"{Title}, {Value}" : Title;
}

/// <summary>A Learn link.</summary>
public sealed class StartPageLinkViewModel(string title, string icon, ICommand command)
{
    public string Title { get; } = title;

    public string Icon { get; } = icon;

    public ICommand Command { get; } = command;
}

/// <summary>
/// The Start page's content (docs/design/controls.md#the-start-page-15): the recent list (the start window's), Get
/// started, Customize with each setting's current value, this version's headlines, today's tip and Learn. Nothing on it
/// reaches the network.
/// </summary>
public sealed class StartPageViewModel : ObservableObject, IDisposable
{
    private readonly ShellHost _shell;
    private readonly StartPageSettingViewModel _theme;
    private readonly StartPageSettingViewModel _scheme;
    private readonly StartPageSettingViewModel _language;
    private readonly StartPageSettingViewModel _plugins;
    private readonly StartPageSettingViewModel _allSettings;
    private ReleaseNotesSection? _notes;
    private int _tipOffset;
    private bool _disposed;

    public StartPageViewModel(ShellHost shell, Func<DateTimeOffset>? clock = null)
    {
        _shell = shell;
        // TODO(issue): M85's scratches in the recent list (the roadmap's scope), beside the solutions.
        Recent = new RecentListViewModel(shell, clock);
        Recent.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(RecentListViewModel.HasNoRecent))
            {
                OnPropertyChanged(nameof(Lead));
                OnPropertyChanged(nameof(HasRecent));
            }
        };

        Tiles =
        [
            new(Localizer.Get("start.createANewProject", "Create a new project"), Localizer.Get("start.chooseATemplateWithItsOptions", "Choose a template, with its options"), "add", Run("templates.newProject")),
            new(Localizer.Get("start.openAProjectOrSolution", "Open a project or solution"), Localizer.Get("start.aSlnSlnxOrProjectFile", "A .sln, .slnx or project file"), "folder-open", Run("workbench.openSolution")),
            new(Localizer.Get("start.openAFolder", "Open a folder"), Localizer.Get("start.anyFolderWithOrWithoutA", "Any folder, with or without a solution"), "folder", Run("workbench.openFolder")),
            new(Localizer.Get("start.cloneARepository", "Clone a repository"), Localizer.Get("start.fromGithubAzureDevopsGitlabOr", "From GitHub, Azure DevOps, GitLab or any URL"), "fork", Run("git.clone")),
        ];

        _theme = new(Localizer.Get("startPage.colorTheme", "Color theme"), "color", Run("workbench.selectTheme"));
        _scheme = new(Localizer.Get("startPage.keyboardScheme", "Keyboard scheme"), "keyboard", Run("welcome.chooseKeyboardScheme"));
        _language = new(Localizer.Get("startPage.displayLanguage", "Display language"), "globe", Run("welcome.chooseDisplayLanguage"));
        _plugins = new(Localizer.Get("startPage.plugins", "Plugins"), "extensions", Run("workbench.view.plugins"));
        _allSettings = new(Localizer.Get("startPage.allSettings", "All settings"), "gear", Run("workbench.openSettings"));
        Customize =
        [
            _theme,
            _scheme,
            _language,
            new(Localizer.Get("startPage.importSettings", "Import settings"), "import", Run("workbench.importSettings")) { Value = Localizer.Get("startPage.importSources", "VS Code, .vssettings") },
            _plugins,
            _allSettings,
        ];

        Learn =
        [
            new(Localizer.Get("startPage.documentation", "Documentation"), "book", Run("workbench.openExternal", ShellHost.StartPageGuide)),
            new(Localizer.Get("startPage.keyboardShortcuts", "Keyboard Shortcuts"), "keyboard", Run("workbench.openKeyboardShortcuts")),
            new(Localizer.Get("startPage.writingPlugins", "Writing Plugins"), "extensions", Run("workbench.openExternal", ShellHost.StartPagePluginsGuide)),
            new(Localizer.Get("startPage.reportAProblem", "Report a Problem"), "issue", Run("help.reportProblem")),
        ];

        NextTipCommand = new RelayCommand(() =>
        {
            _tipOffset++;
            OnPropertyChanged(nameof(TipText));
            OnPropertyChanged(nameof(TipActionTitle));
        });
        TryTipCommand = new RelayCommand(() => _shell.Run(Tip.Command, []));
        AllReleaseNotesCommand = Run("update.whatsNew");
        Version = ShellInfo.Version.Split('-')[0];

        _shell.Workbench.Settings.Changed += OnSettingsChanged;
        _shell.Plugins.PluginsChanged += OnPluginsChanged;
        _shell.Workbench.Keybindings.Changed += OnPluginsChanged;
        UpdateValues();
        _ = LoadNotesAsync();
    }

    public RecentListViewModel Recent { get; }

    /// <summary>The running version, without its prerelease (the header's chip).</summary>
    public string Version { get; }

    public bool HasRecent => !Recent.HasNoRecent;

    /// <summary>The line under the product's name.</summary>
    public string Lead => Recent.HasNoRecent
        ? Localizer.Get("startPage.welcomeOpenSomethingToWork", "Welcome. Open something to work on, or start a new project.")
        : Localizer.Get("startPage.pickUpWhereYouLeft", "Pick up where you left off, or start something new.");

    public IReadOnlyList<StartPageTileViewModel> Tiles { get; }

    public IReadOnlyList<StartPageSettingViewModel> Customize { get; }

    public IReadOnlyList<StartPageLinkViewModel> Learn { get; }

    // ------------------------------------------------------------------ What's new

    public bool HasNotes => _notes is not null;

    public string NotesTitle => _notes is { } notes ? Localizer.Format("startPage.whatsNewIn", "What's new in {0}", notes.ShortVersion) : string.Empty;

    /// <summary>The first four headlines of this version's notes.</summary>
    public ObservableCollection<ReleaseHeadline> Headlines { get; } = [];

    /// <summary>"22 more in 1.4", or nothing when the four are all.</summary>
    public string MoreText => _notes is { } notes && notes.Headlines.Count > Headlines.Count
        ? Localizer.Format("startPage.moreIn", "{0} more in {1}", notes.Headlines.Count - Headlines.Count, notes.ShortVersion)
        : string.Empty;

    public ICommand AllReleaseNotesCommand { get; }

    // ------------------------------------------------------------------ Tip

    private (string Text, string Command) Tip => ShellHost.StartPageTips[(DateTime.Today.DayOfYear + _tipOffset) % ShellHost.StartPageTips.Count];

    public string TipText => Localizer.Get($"startPage.tip.{Tip.Command}", Tip.Text);

    /// <summary>The tip's command, which the button runs: its title, without the dots of one that asks more.</summary>
    public string TipActionTitle => (_shell.Workbench.Commands.Find(Tip.Command)?.Title ?? Tip.Command).TrimEnd('…', '.');

    public ICommand TryTipCommand { get; }

    public ICommand NextTipCommand { get; }

    // ------------------------------------------------------------------ Show when empty

    /// <summary>The footer's check box: <c>welcome.showOnStartup</c>.</summary>
    public bool ShowWhenEmpty
    {
        get => _shell.Workbench.Settings.GetBoolean(ShellHost.StartPageShowOnStartupSetting, true);
        set
        {
            if (value != ShowWhenEmpty)
            {
                _ = _shell.Workbench.Settings.SetAsync(ShellHost.StartPageShowOnStartupSetting, value, SettingScope.User, CancellationToken.None);
            }
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _shell.Workbench.Settings.Changed -= OnSettingsChanged;
        _shell.Plugins.PluginsChanged -= OnPluginsChanged;
        _shell.Workbench.Keybindings.Changed -= OnPluginsChanged;
        Recent.Dispose();
    }

    private async Task LoadNotesAsync()
    {
        // The changelog is read and parsed once, off the UI thread.
        var notes = await Task.Run(() => ReleaseNotes.ForVersion(ShellInfo.Version)).ConfigureAwait(true);
        if (_disposed || notes is null)
        {
            return;
        }

        _notes = notes;
        foreach (var headline in notes.Headlines.Take(4))
        {
            Headlines.Add(headline);
        }

        OnPropertyChanged(nameof(HasNotes));
        OnPropertyChanged(nameof(NotesTitle));
        OnPropertyChanged(nameof(MoreText));
    }

    private void OnSettingsChanged(object? sender, SettingsChangedEventArgs e)
    {
        if (e.Affects(ThemeService.SettingKey) || e.Affects(BuiltIns.KeyboardSchemeSetting) || e.Affects(ShellHost.LocaleSetting)
            || e.Affects(ShellHost.StartPageShowOnStartupSetting))
        {
            Ui.Post(() =>
            {
                UpdateValues();
                OnPropertyChanged(nameof(ShowWhenEmpty));
            });
        }
    }

    /// <summary>Plugins installed or removed, or the key bindings changed (a scheme): the values again.</summary>
    private void OnPluginsChanged(object? sender, EventArgs e) => Ui.Post(UpdateValues);

    /// <summary>The current values of the Customize rows.</summary>
    private void UpdateValues()
    {
        var settings = _shell.Workbench.Settings;
        var theme = ThemeService.Normalize(settings.GetString(ThemeService.SettingKey, ThemeService.DefaultSetting));
        _theme.Value = _shell.Theme?.AllChoices.FirstOrDefault(c => c.Id == theme)?.Title ?? ThemeService.Title(theme);
        var scheme = settings.GetString(BuiltIns.KeyboardSchemeSetting, "default");
        _scheme.Value = ShellHost.StartPageKeyboardSchemes.FirstOrDefault(s => s.Id == scheme) is { Id: not null } known
            ? Localizer.Get($"startPage.scheme.{known.Id}", known.Title)
            : scheme;
        _language.Value = _shell.DisplayLanguages.FirstOrDefault(l => l.Locale == _shell.ChosenLocale)?.Name ?? _shell.ChosenLocale;
        var installed = _shell.Plugins.Plugins.Count(p => !p.IsBuiltIn);
        _plugins.Value = installed switch
        {
            0 => Localizer.Get("startPage.noneInstalled", "None installed"),
            1 => Localizer.Get("startPage.oneInstalled", "1 installed"),
            _ => Localizer.Format("startPage.installedCount", "{0} installed", installed),
        };
        _allSettings.Value = _shell.Workbench.Keybindings.GetBinding("workbench.openSettings")?.ToLabel(_shell.Workbench.Platform) ?? string.Empty;
    }

    private RelayCommand Run(string command, params string[] args) =>
        new(() => _shell.Run(command, [.. args.Select(a => JsonSerializer.SerializeToElement(a, Docking.ShellJsonContext.Default.String))]));
}
