using Codalus.Shell.ViewModels;
using Codalus.Workbench.Commands;
using Codalus.Workbench.Localization;
using Codalus.Workbench.Menus;
using Codalus.Workbench.Settings;
using Codalus.Workbench.StatusBar;

namespace Codalus.Shell;

/// <summary>
/// The Start page (1.5, docs/design/controls.md#the-start-page-15): a document in the editor area, the home of an empty
/// IDE, with the recent list, the ways to start, Customize, this version's headlines, a tip and Learn
/// (<see cref="StartPageViewModel"/>). It opens when nothing is open (Continue without code in the start window, a start
/// set to an empty window, Close Solution with no document left) unless <see cref="StartPageShowOnStartupSetting"/> is
/// off, and from Help → Start Page and the status bar's Start item. Until 1.5 it was a tree tool window (M66,
/// <c>welcome.view</c>); the commands and settings keep their ids.
/// </summary>
public sealed partial class ShellHost
{
    internal const string StartPageShowOnStartupSetting = "welcome.showOnStartup";
    internal const string StartPageOnboardedSetting = "welcome.onboarded";
    internal const string StartPageGuide = "https://codalus.dev/docs/";
    internal const string StartPagePluginsGuide = "https://github.com/codalus-dev/codalus-ide/blob/master/docs/plugins.md";

    /// <summary>The keyboard schemes Choose Keyboard Scheme offers, translated by id (<c>startPage.scheme.&lt;id&gt;</c>).</summary>
    internal static readonly (string Id, string Title, string Description)[] StartPageKeyboardSchemes =
    [
        ("default", "Default", "The classic IDE's keys: F5 debugs, F6 builds, Ctrl+Q searches"),
        ("vscode", "VS Code", "F1 is the command palette, Ctrl+, opens Settings, Ctrl+W closes"),
        ("resharper", "ReSharper", "The default with ReSharper's: Ctrl+Shift+R refactors, Ctrl+W expands the selection"),
        ("emacs", "Emacs", "The default with Emacs's editing keys and Ctrl+X chords"),
    ];

    /// <summary>Tips: each runs what it describes, and is translated by that command's id (<c>startPage.tip.&lt;command&gt;</c>).</summary>
    internal static readonly IReadOnlyList<(string Text, string Command)> StartPageTips =
    [
        ("Search commands, settings, files and symbols from the box in the title bar", "workbench.action.featureSearch"),
        ("Go To All finds any file, type or member by name", "workbench.action.gotoAll"),
        ("Every shortcut can be changed, and four keyboard schemes are built in", "workbench.openKeyboardShortcuts"),
        ("Fonts and Colors overrides any syntax, editor or window color over the theme", "workbench.openFontsAndColors"),
        ("Save window layouts and switch between them from the Window menu", "workbench.saveWindowLayout"),
        ("Distraction-free mode hides everything but your documents", "workbench.toggleDistractionFree"),
        ("Bring your VS Code settings and shortcuts over in one step", "workbench.importVsCodeSettings"),
        ("Export your settings, shortcuts and layouts to one file for another machine", "workbench.exportSettings"),
        ("The integrated terminal runs your own shell next to your code", "workbench.view.terminal"),
        ("C# Interactive evaluates C# as you type it", "workbench.view.interactive"),
    ];

    internal static IReadOnlyList<SettingDescriptor> StartPageSettings() =>
    [
        SettingDescriptor.Create(StartPageShowOnStartupSetting, "true", SettingType.Boolean, ContributionSource.Shell) with
        {
            Title = "Show the Start Page When Nothing Is Open",
            Category = "Welcome",
            Description = "Show the Start page when nothing is open: after Continue without code in the start window, at a start set to an empty window, and after Close Solution.",
            Scope = SettingScope.User,
        },
        SettingDescriptor.Create(StartPageOnboardedSetting, "false", SettingType.Boolean, ContributionSource.Shell) with
        {
            Title = "Onboarded",
            Category = "Welcome",
            Description = "Whether Get Started has been completed or skipped.",
            Scope = SettingScope.User,
        },
    ];

    /// <summary>The open Start page, or null.</summary>
    internal StartPageDocument? StartPage => Layout.FindDocument<StartPageDocument>(StartPageDocument.DocumentId);

    /// <summary>The Start page's commands, menu entry and status item.</summary>
    private void InitializeStartPage()
    {
        var commands = Workbench.Commands;
        void Add(string id, string title, string category, Func<Task> run, bool palette = true) =>
            commands.Register(new CommandDescriptor(id, title, ContributionSource.Shell) { Category = category, ShowInPalette = palette }, async (_, _) =>
            {
                await Infrastructure.Ui.RunAsync(run).ConfigureAwait(false);
                return null;
            });

        Add("welcome.show", "Start Page", "Welcome", () =>
        {
            ShowStartPage();
            return Task.CompletedTask;
        });
        Add("welcome.showOnboarding", "Get Started", "Welcome", () => RunAsync("help.setUp", []));
        Add("welcome.chooseKeyboardScheme", "Choose Keyboard Scheme", "Preferences", ChooseKeyboardSchemeAsync);
        Add("welcome.chooseDisplayLanguage", "Choose Display Language", "Preferences", ChooseDisplayLanguageAsync);
        Add("welcome.toggleShowOnStartup", "Toggle Show the Start Page When Nothing Is Open", "Welcome", () =>
            Workbench.Settings.SetAsync(StartPageShowOnStartupSetting, !Workbench.Settings.GetBoolean(StartPageShowOnStartupSetting, true), SettingScope.User, CancellationToken.None));
        Add("welcome.nextTip", "Next Tip", "Welcome", () =>
        {
            StartPage?.ViewModel.NextTipCommand.Execute(null);
            return Task.CompletedTask;
        }, palette: false);

        Workbench.Menus.Add(
        [
            new MenuItemRule(MenuLocations.MenuBar("help"), "welcome.show", ContributionSource.Shell) { Group = "navigation", Order = 1 },
        ]);

        Workbench.StatusBar.Set(new StatusBarItem("start", "$(home) " + Localizer.Get("startPage.start", "Start"), StatusBarAlignment.Left, -100, ContributionSource.Shell.Id)
        {
            Tooltip = Localizer.Get("startPage.showTheStartPage", "Show the Start page"),
            Command = "welcome.show",
        });

        Layout.DocumentClosed += (_, document) =>
        {
            if (document is StartPageDocument start)
            {
                start.ViewModel.Dispose();
            }
        };
    }

    /// <summary>Help → Start Page: opens the Start page, or brings it forward.</summary>
    public StartPageDocument ShowStartPage(bool focus = true)
    {
        var document = StartPage ?? new StartPageDocument(new StartPageViewModel(this));
        Layout.OpenDocument(document, focus: focus);
        return document;
    }

    /// <summary>
    /// When the IDE has just become empty (the start window closed without opening anything, a start set to an empty
    /// window, Close Solution): the Start page, unless it's turned off or a document is open.
    /// </summary>
    internal void ShowStartPageWhenEmpty()
    {
        if (Workbench.Settings.GetBoolean(StartPageShowOnStartupSetting, true) && !Solutions.IsOpen && !Layout.Documents.Any(d => d is not StartPageDocument))
        {
            ShowStartPage(); // with the keyboard: it's all there is (Alt+S, Tab, Enter work at once)
        }
    }

    /// <summary>File → Close Solution: closes it, then shows the Start page if nothing is left open.</summary>
    internal async Task CloseSolutionToStartPageAsync()
    {
        if (await CloseSolutionAsync().ConfigureAwait(true))
        {
            ShowStartPageWhenEmpty();
        }
    }

    private async Task ChooseKeyboardSchemeAsync()
    {
        var current = Workbench.Settings.GetString(BuiltIns.KeyboardSchemeSetting, "default");
        var items = StartPageKeyboardSchemes.Select(s => new QuickPickItem(Localizer.Get($"startPage.scheme.{s.Id}", s.Title))
        {
            Detail = (s.Id == current ? Localizer.Get("startPage.current", "current") + " · " : string.Empty) + Localizer.Get($"startPage.scheme.{s.Id}.description", s.Description),
            Tag = s.Id,
        }).ToList();
        if (await Palette.ShowAsync(items, Localizer.Get("startPage.chooseAKeyboardScheme", "Choose a keyboard scheme"), Math.Max(0, Array.FindIndex(StartPageKeyboardSchemes, s => s.Id == current))).ConfigureAwait(true) is { Tag: string id })
        {
            await Workbench.Settings.SetAsync(BuiltIns.KeyboardSchemeSetting, id, SettingScope.User, CancellationToken.None).ConfigureAwait(true);
        }
    }

    /// <summary>Choose Display Language: each offered language named in itself; the change applies at the next start.</summary>
    private async Task ChooseDisplayLanguageAsync()
    {
        var current = ChosenLocale;
        var languages = DisplayLanguages;
        var items = languages.Select(l => new QuickPickItem(l.Name)
        {
            Detail = l.Locale == current ? Localizer.Get("startPage.current", "current") : null,
            Tag = l.Locale,
        }).ToList();
        var active = Math.Max(0, languages.ToList().FindIndex(l => l.Locale == current));
        if (await Palette.ShowAsync(items, Localizer.Get("startPage.chooseADisplayLanguage", "Choose a display language (applies at the next start)"), active).ConfigureAwait(true) is { Tag: string locale } && locale != current)
        {
            await Workbench.Settings.SetAsync(LocaleSetting, locale, SettingScope.User, CancellationToken.None).ConfigureAwait(true);
        }
    }
}
