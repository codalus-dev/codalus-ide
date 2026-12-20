using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using Codalus.Shell.Infrastructure;
using Codalus.Shell.ViewModels;
using Codalus.Shell.Views;
using Codalus.Workbench.Localization;
using Xunit;

namespace Codalus.Shell.Tests;

/// <summary>
/// The Start page (1.5, docs/design/controls.md#the-start-page-15): a document in the editor area, the home of an empty
/// IDE. It replaced the tree tool window (M66, <c>welcome.view</c>) and keeps its commands and settings.
/// </summary>
public sealed class StartPageTests
{
    [AvaloniaFact]
    public async Task The_start_page_is_a_document_with_the_recent_list_get_started_customize_and_learn()
    {
        await using var f = ShellFixture.Create();
        var solution = Path.Combine(f.UserData, "Contoso.Web", "Contoso.Web.slnx");
        Directory.CreateDirectory(Path.GetDirectoryName(solution)!);
        await File.WriteAllTextAsync(solution, "<Solution />");
        f.Shell.Recent.Add(solution);

        // Nothing opens it in a test (no start window): Help → Start Page does, and the status bar's Start item runs it.
        Assert.Null(f.Shell.StartPage);
        Assert.Null(f.Shell.Workbench.ToolWindows.Find("welcome.view")); // the tree tool window is gone
        Assert.Contains(f.Shell.StatusBar.Left, i => i.Text == "Start" && i.Icon == "home" && i.Item.Command == "welcome.show");
        Assert.Contains("welcome.show", f.Shell.Workbench.Menus.GetItems("menuBar/help").Select(i => i.Command));
        await f.RunAsync("welcome.show");
        var document = f.Shell.StartPage;
        Assert.NotNull(document);
        Assert.Same(document, f.Shell.Layout.ActiveDocument);
        Assert.Equal("Start", document.Title);
        var page = document.ViewModel;

        Assert.Equal(["Contoso.Web.slnx"], page.Recent.Rows.OfType<StartEntryRowViewModel>().Select(r => r.Name));
        Assert.True(page.HasRecent);
        Assert.Equal("1 entry", page.Recent.CountText);
        Assert.Equal(["Create a new project", "Open a project or solution", "Open a folder", "Clone a repository"], page.Tiles.Select(t => t.Title));
        Assert.Equal(["Color theme", "Keyboard scheme", "Display language", "Import settings", "Plugins", "All settings"], page.Customize.Select(c => c.Title));
        Assert.Equal("English", page.Customize.Single(c => c.Title == "Display language").Value);
        Assert.Equal("None installed", page.Customize.Single(c => c.Title == "Plugins").Value);
        Assert.Equal(["Documentation", "Keyboard Shortcuts", "Writing Plugins", "Report a Problem"], page.Learn.Select(l => l.Title));

        // The page is drawn, with the recent entry in its list.
        await ShellFixture.PumpUntil(() => f.Window.GetVisualDescendants().OfType<StartPageView>().Any(v => v.IsEffectivelyVisible));
        var view = f.Window.GetVisualDescendants().OfType<StartPageView>().Single();
        await ShellFixture.PumpUntil(() => view.RecentList.Entries.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == "Contoso.Web.slnx"));

        // Help → Start Page again brings the same one forward.
        await f.RunAsync("welcome.show");
        Assert.Single(f.Shell.Layout.Documents.OfType<StartPageDocument>());

        // Get Started is the first-run setup (M46). It's off the Help menu since M50, which keeps Set Up Codalus IDE for
        // it beside the Start page; the command still opens it.
        var help = f.Shell.Workbench.Menus.GetItems("menuBar/help").Select(i => i.Command).ToList();
        Assert.Contains("help.setUp", help);
        Assert.DoesNotContain("welcome.showOnboarding", help);
        await f.RunAsync("welcome.showOnboarding");
        await ShellFixture.PumpUntil(() => f.Shell.IsSetupOpen, seconds: 30);
        await f.Shell.SetupModel!.FinishAsync(done: false);
        await ShellFixture.PumpUntil(() => !f.Shell.IsSetupOpen);
    }

    [AvaloniaFact]
    public async Task Customize_shows_each_settings_current_value_and_changes_it()
    {
        await using var f = ShellFixture.Create();
        var page = f.Shell.ShowStartPage().ViewModel;
        StartPageSettingViewModel Row(string title) => page.Customize.Single(c => c.Title == title);

        // Shown, the page has the keyboard focus, as a user who then clicks a row finds it.
        await ShellFixture.PumpUntil(() => (f.Window.FocusManager?.GetFocusedElement() as Visual)?.FindAncestorOfType<StartPageView>() is not null, seconds: 30);
        Assert.Equal("Default", Row("Keyboard scheme").Value);

        // Choose Keyboard Scheme, from its row: the value follows the setting.
        Row("Keyboard scheme").Command.Execute(null);
        await ShellFixture.PumpUntil(() => f.Shell.Palette.IsOpen, seconds: 30);
        f.Type("Emacs");
        f.Press(Key.Enter);
        await ShellFixture.PumpUntil(() => Row("Keyboard scheme").Value == "Emacs", seconds: 30);
        Assert.Equal("emacs", f.Shell.Workbench.Settings.GetString(BuiltIns.KeyboardSchemeSetting));

        // The color theme's title, whichever way it's set.
        await f.Shell.Workbench.Settings.SetAsync(Theming.ThemeService.SettingKey, "harbor.dark", Codalus.Workbench.Settings.SettingScope.User, CancellationToken.None);
        await ShellFixture.PumpUntil(() => Row("Color theme").Value == "Harbor Dark");

        // Choose Display Language (new in 1.5): each language in its own name; the choice applies at the next start.
        Row("Display language").Command.Execute(null);
        await ShellFixture.PumpUntil(() => f.Shell.Palette.IsOpen, seconds: 30);
        f.Type("Deutsch");
        f.Press(Key.Enter);
        await ShellFixture.PumpUntil(() => f.Shell.Workbench.Settings.GetString(ShellHost.LocaleSetting) == "de", seconds: 30);
        await ShellFixture.PumpUntil(() => Row("Display language").Value == "Deutsch");
    }

    [AvaloniaFact]
    public async Task The_tip_runs_what_it_describes_and_next_tip_moves_on()
    {
        await using var f = ShellFixture.Create();
        var page = f.Shell.ShowStartPage().ViewModel;
        var first = page.TipText;
        Assert.False(string.IsNullOrEmpty(page.TipActionTitle));
        Assert.DoesNotContain("…", page.TipActionTitle, StringComparison.Ordinal);
        await f.RunAsync("welcome.nextTip");
        Assert.NotEqual(first, page.TipText);
        page.NextTipCommand.Execute(null);
        Assert.Equal(ShellHost.StartPageTips.Count, ShellHost.StartPageTips.Select(t => t.Command).Distinct().Count());
        Assert.All(ShellHost.StartPageTips, t => Assert.NotNull(f.Shell.Workbench.Commands.Find(t.Command)));
    }

    [AvaloniaFact]
    public async Task What_s_new_shows_the_headlines_of_this_version_from_the_compiled_in_notes()
    {
        await using var f = ShellFixture.Create();
        var page = f.Shell.ShowStartPage().ViewModel;
        await ShellFixture.PumpUntil(() => page.HasNotes, seconds: 30);
        var notes = ReleaseNotes.ForVersion(ShellInfo.Version)!;
        Assert.Equal($"What's new in {notes.ShortVersion}", page.NotesTitle);
        Assert.Equal(notes.Headlines.Take(4), page.Headlines);
        Assert.Equal(4, page.Headlines.Count);
        Assert.All(page.Headlines, h => Assert.DoesNotContain("](", h.Summary, StringComparison.Ordinal));
        Assert.Equal($"{notes.Headlines.Count - 4} more in {notes.ShortVersion}", page.MoreText);

        // All release notes: Help → What's New, which shows them before any update has brought notes.
        page.AllReleaseNotesCommand.Execute(null);
        await ShellFixture.PumpUntil(() => f.Shell.Layout.ActiveDocument is MarkdownPreviewDocument, seconds: 30);
        var text = ((MarkdownPreviewDocument)f.Shell.Layout.ActiveDocument!).Source.Text.Text;
        Assert.StartsWith($"# What's new in Codalus IDE {notes.Version}", text, StringComparison.Ordinal);
        Assert.DoesNotContain("](docs/", text, StringComparison.Ordinal); // the repository's links lead to GitHub
    }

    [AvaloniaFact]
    public async Task It_shows_when_the_start_window_closes_without_opening_anything_unless_turned_off()
    {
        await using var f = ShellFixture.Create();
        f.Shell.ShowStartWindow();
        f.Shell.StartWindowModel!.ContinueCommand.Execute(null);
        await ShellFixture.PumpUntil(() => f.Shell.StartPage is not null);
        Assert.False(f.Shell.IsStartWindowOpen);

        // The footer's check box is the setting; off, Continue without code leaves the IDE empty.
        var page = f.Shell.StartPage!.ViewModel;
        Assert.True(page.ShowWhenEmpty);
        page.ShowWhenEmpty = false;
        await ShellFixture.PumpUntil(() => !f.Shell.Workbench.Settings.GetBoolean(ShellHost.StartPageShowOnStartupSetting, true));
        f.Shell.Layout.CloseDocument(f.Shell.StartPage!);
        await ShellFixture.PumpUntil(() => f.Shell.StartPage is null);
        f.Shell.ShowStartWindow();
        f.Shell.StartWindowModel!.ContinueCommand.Execute(null);
        await ShellFixture.PumpUntil(() => !f.Shell.IsStartWindowOpen);
        ShellFixture.Pump();
        ShellFixture.Pump();
        Assert.Null(f.Shell.StartPage);
    }

    [AvaloniaFact]
    public async Task Close_solution_shows_the_start_page_when_nothing_is_left_open()
    {
        await using var f = ShellFixture.Create();
        var folder = Path.Combine(f.UserData, "App");
        Directory.CreateDirectory(folder);
        f.Shell.Trust.Trust(folder);
        await f.Shell.OpenFolderAsync(folder);
        Assert.True(f.Shell.Solutions.IsOpen);
        Assert.Null(f.Shell.StartPage);

        await f.RunAsync("workbench.closeSolution");
        await ShellFixture.PumpUntil(() => !f.Shell.Solutions.IsOpen && f.Shell.StartPage is not null);

        // With the keyboard in the recent list's search, which now has the folder: Alt+S, typing and Enter work at once
        // (QA: after Close Solution the focus was nowhere, so they did nothing).
        await ShellFixture.PumpUntil(() => f.Window.FocusManager?.GetFocusedElement() is TextBox box && box.FindAncestorOfType<RecentListView>() is not null,
            seconds: 30, describe: () => $"focus on {f.Window.FocusManager?.GetFocusedElement()}");

        // Found and opened from the search, the folder opens and the page, which stays, shows the whole list again.
        var recent = f.Shell.StartPage!.ViewModel.Recent;
        recent.Search = "app";
        Assert.Equal("1 of 1", recent.CountText);
        recent.Open(recent.FirstEntry!);
        await ShellFixture.PumpUntil(() => f.Shell.Solutions.IsOpen, seconds: 30);
        Assert.Equal(string.Empty, recent.Search);
        Assert.NotNull(f.Shell.StartPage);
        await f.Shell.CloseSolutionToStartPageAsync();
        Assert.False(f.Shell.Solutions.IsOpen);

        // A file left open (one outside the folder) keeps the IDE from being empty: no Start page.
        f.Shell.Layout.CloseDocument(f.Shell.StartPage!);
        await f.Shell.OpenFolderAsync(folder);
        var outside = Path.Combine(f.UserData, "notes.txt");
        await File.WriteAllTextAsync(outside, "notes");
        Assert.NotNull(await f.Shell.OpenFileAsync(outside, preview: false));
        await f.Shell.CloseSolutionToStartPageAsync();
        ShellFixture.Pump();
        Assert.False(f.Shell.Solutions.IsOpen);
        if (f.Shell.Layout.Documents.Any(d => d is not StartPageDocument))
        {
            Assert.Null(f.Shell.StartPage);
        }
    }

    [AvaloniaFact]
    public async Task The_list_works_from_the_keyboard_and_its_last_entry_removed_leaves_the_focus_on_a_tile()
    {
        await using var f = ShellFixture.Create();
        f.Shell.Recent.Add(Path.Combine(f.UserData, "Contoso.Web.slnx"));
        f.Shell.ShowStartPage();
        StartPageView? view = null;
        await ShellFixture.PumpUntil(() => (view = f.Window.GetVisualDescendants().OfType<StartPageView>().FirstOrDefault()) is not null, seconds: 30);
        await ShellFixture.PumpUntil(() => view!.RecentList.Search.IsFocused, seconds: 30);

        // Down from the search into the list; Delete takes the entry off it.
        f.Press(Key.Down);
        await ShellFixture.PumpUntil(() => view!.RecentList.Entries.IsKeyboardFocusWithin);
        f.Press(Key.Delete);
        await ShellFixture.PumpUntil(() => f.Shell.Recent.Entries.Count == 0);

        // The list is gone: the keyboard is on Create a new project, not nowhere (QA).
        await ShellFixture.PumpUntil(() => f.Window.FocusManager?.GetFocusedElement() is Button { DataContext: StartPageTileViewModel },
            seconds: 30, describe: () => $"focus on {f.Window.FocusManager?.GetFocusedElement()}");
    }

    [AvaloniaFact]
    public async Task The_page_lays_out_in_three_two_or_one_columns_with_nothing_cut_off()
    {
        await using var f = ShellFixture.Create();
        await AssertLaysOutAsync(f);
    }

    /// <summary>At each width the columns it should have, with no text cut off (trimmed without a tooltip, or clipped).</summary>
    internal static async Task AssertLaysOutAsync(ShellFixture f)
    {
        var model = new StartPageViewModel(f.Shell);
        foreach (var name in new[] { "Contoso.Web.slnx", "Woodgrove.Bank.Services.Payments.Integration.Tests.slnx", "App.Core.sln" })
        {
            f.Shell.Recent.Add(Path.Combine(f.UserData, name));
        }

        var view = new StartPageView { DataContext = model };
        var window = new Window { Width = 1400, Height = 820, Content = view };
        window.Show();
        try
        {
            await ShellFixture.PumpUntil(() => model.HasNotes, seconds: 30);

            // The cards are on the page's own surface, whose text and links every theme's tokens are checked on
            // (QA: the document well's strip fill made them dark blue in Classic Blue, their text unreadable).
            var cards = view.GetVisualDescendants().OfType<Border>().Where(b => b.Classes.Contains("card")).ToList();
            Assert.Equal(3, cards.Count);
            Assert.True(view.TryFindResource("Shell.Panel", view.ActualThemeVariant, out var panel));
            Assert.All(cards, card => Assert.Same(panel, card.Background));
            foreach (var (width, mode) in new[] { (1400.0, StartPageView.Mode.Wide), (1000.0, StartPageView.Mode.Medium), (700.0, StartPageView.Mode.Narrow), (1300.0, StartPageView.Mode.Wide) })
            {
                window.Width = width;
                await ShellFixture.PumpUntil(() => view.Layout == mode, describe: () => $"{view.Layout} at {width}");
                ShellFixture.Pump();
                ShellFixture.Pump();
                var problems = PolishTests.Clipped(view).ToList();

                // Nothing runs past its card's edge, whichever tip shows (QA: Next tip and the Learn links did, in the
                // longer languages).
                for (var tip = 0; tip < ShellHost.StartPageTips.Count; tip++)
                {
                    model.NextTipCommand.Execute(null);
                    ShellFixture.Pump();
                    problems.AddRange(PastTheirCards(view));
                }

                Assert.True(problems.Count == 0, $"Text cut off at {width} px:\n" + string.Join('\n', problems));
            }
        }
        finally
        {
            window.Close();
            model.Dispose();
        }
    }

    private static IEnumerable<string> PastTheirCards(StartPageView view)
    {
        foreach (var card in view.GetVisualDescendants().OfType<Border>().Where(b => b.Classes.Contains("card") && b.IsEffectivelyVisible))
        {
            var inside = new Rect(card.Bounds.Size).Inflate(0.5);
            foreach (var control in card.GetVisualDescendants().OfType<Control>().Where(c => c.IsEffectivelyVisible && c is TextBlock or Button))
            {
                if (control.TranslatePoint(default, card) is { } at && !inside.Contains(new Rect(at, control.Bounds.Size)))
                {
                    yield return $"{control.GetType().Name} '{(control as TextBlock)?.Text ?? (control as Button)?.Content}' runs past its card ({new Rect(at, control.Bounds.Size)} in {inside})";
                }
            }
        }
    }

    [AvaloniaFact]
    public async Task Closing_the_page_stops_it_following_the_recent_list_and_the_settings()
    {
        await using var f = ShellFixture.Create();
        var document = f.Shell.ShowStartPage();
        var recent = document.ViewModel.Recent;
        f.Shell.Layout.CloseDocument(document);
        await ShellFixture.PumpUntil(() => f.Shell.StartPage is null);
        f.Shell.Recent.Add(Path.Combine(f.UserData, "Later.sln"));
        ShellFixture.Pump();
        ShellFixture.Pump();
        Assert.Empty(recent.Rows);

        // The start window's list stops too, once the window has closed (it followed the list for the rest of the session).
        f.Shell.ShowStartWindow();
        var start = f.Shell.StartWindowModel!;
        start.ContinueCommand.Execute(null);
        await ShellFixture.PumpUntil(() => !f.Shell.IsStartWindowOpen);
        var rows = start.Rows.Count;
        f.Shell.Recent.Add(Path.Combine(f.UserData, "Latest.sln"));
        ShellFixture.Pump();
        ShellFixture.Pump();
        Assert.Equal(rows, start.Rows.Count);
    }
}

/// <summary>The Start page in the pseudo-language, whose strings are a third longer (QA: Next tip and the Learn links were cut off).</summary>
[Collection(DisplayLanguageTests.Name)]
public sealed class StartPageLanguageTests
{
    [AvaloniaFact]
    public async Task The_page_lays_out_with_nothing_cut_off_in_a_longer_language()
    {
        await using var f = ShellFixture.Create();
        try
        {
            Localizer.Load(Localizer.PseudoLocale, ShellHost.Catalog);
            await StartPageTests.AssertLaysOutAsync(f);
        }
        finally
        {
            Localizer.Load("en", ShellHost.Catalog);
        }
    }
}
