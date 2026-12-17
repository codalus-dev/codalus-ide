using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Codalus.Projects.Protocol;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Codalus.Shell.Theming;
using Codalus.Shell.ViewModels;
using Codalus.Shell.Views;

namespace Codalus.Shell.Tests;

/// <summary>
/// D39's gaps in the package manager. The status badges (prerelease, deprecated, vulnerable) are outlined, their words in
/// the warning and error text colors on the row, and on a selected row their words and every badge's outline are the
/// selection's text, so they stay readable in every theme: the status words fell under 4.5:1 (7:1 in High contrast) on
/// several themes' selection and Classic Dark's error at 4.25:1 on the quiet badge fill, the version badge's outline
/// vanished in Classic Dark and the installed badge's was faint on Harbor High contrast's accent. With and without the
/// list's focus. A long Project URL in a narrow details pane ends in an ellipsis, with the whole URL in its tooltip.
/// </summary>
public sealed class PackageManagerReadabilityTests
{
    public static TheoryData<string> Themes() => [.. ThemeService.Themes.Select(t => t.Id)];

    [AvaloniaTheory]
    [MemberData(nameof(Themes))]
    public async Task A_selected_rows_badges_take_the_selections_text(string theme)
    {
        await using var f = ShellFixture.Create();
        var variant = ThemeService.VariantOf(theme);
        var vm = new PackageManagerViewModel(f.Shell.Packages, f.Shell.Solutions, project: null, new PackageManagerContext(f.Shell.Dialogs, f.Shell.Workbench.Notifications, _ => { }, () => { }, () => { }));
        await vm.ActivateAsync(); // fails without a solution; the rows below are the test's own
        var view = new PackageManagerView();
        var window = new Window { Width = 1100, Height = 600, Content = view, RequestedThemeVariant = variant };
        window.Show();
        try
        {
            view.DataContext = vm;
            vm.Rows.Clear();
            var flagged = new PackageRowViewModel("Contoso.Flagged") { Version = "2.0.0-beta.1", Authors = "Contoso", IsDeprecated = true, VulnerabilitySeverity = 2, Note = "Legacy", Source = "nuget.org" };
            var installed = new PackageRowViewModel("Contoso.Installed") { Version = "1.1.0", Authors = "Contoso", Source = "nuget.org" };
            var current = new PackageRowViewModel("Contoso.Current") { Version = "1.0.0", Authors = "Contoso", Source = "nuget.org" };
            vm.Rows.Add(flagged);
            vm.Rows.Add(installed);
            vm.Rows.Add(current);
            installed.InstalledVersion = "1.0.0"; // an update badge as well
            current.InstalledVersion = "1.0.0";
            ShellFixture.Pump();

            var list = window.GetVisualDescendants().OfType<ListBox>().Single(l => l.Name == "List");
            var problems = new List<string>();
            // Without the focus first (the inactive selection), then with it on a row.
            PackageRowViewModel[] rows = [flagged, installed, current];
            foreach (var row in rows)
            {
                vm.Selected = row;
                ShellFixture.Pump();
                Check(row, focused: false);
            }

            Assert.True(window.GetVisualDescendants().OfType<ListBoxItem>().Single(i => i.DataContext == current).Focus(), "the selected row takes the focus");
            foreach (var row in rows)
            {
                vm.Selected = row;
                ShellFixture.Pump();
                Check(row, focused: true);
            }

            // A row that isn't selected: the status words in the warning and error text colors, on the list's background.
            var plain = window.GetVisualDescendants().OfType<ListBoxItem>().Single(i => i.DataContext == flagged);
            foreach (var status in plain.GetVisualDescendants().OfType<Border>().Where(b => b.IsEffectivelyVisible && (b.Classes.Contains("warning") || b.Classes.Contains("error"))))
            {
                var word = Assert.Single(status.GetVisualDescendants().OfType<TextBlock>());
                var expected = ControlSetTests.Token(status.Classes.Contains("error") ? "Shell.Error.Foreground" : "Shell.Warning.Foreground", variant);
                Assert.Equal(expected, ControlSetTests.BrushColor(word.Foreground));
            }

            Assert.True(problems.Count == 0, string.Join('\n', problems));

            void Check(PackageRowViewModel row, bool focused)
            {
                var item = window.GetVisualDescendants().OfType<ListBoxItem>().Single(i => i.DataContext == row);
                Assert.True(item.IsSelected);
                Assert.Equal(focused, list.IsKeyboardFocusWithin);
                var background = ControlSetTests.Token(focused ? "Shell.Selection" : "Shell.Selection.Inactive", variant);
                var text = ControlSetTests.Token(focused ? "Shell.Selection.Foreground" : "Shell.Selection.Inactive.Foreground", variant);
                var required = ThemeService.IsHighContrast(variant) ? 7.0 : 4.5;
                var badges = item.GetVisualDescendants().OfType<Border>().Where(b => b.Classes.Contains("badge") && b.IsEffectivelyVisible).ToList();
                Assert.NotEmpty(badges);
                var where = $"{theme}, {row.Id}, {(focused ? "focused" : "without the focus")}";
                foreach (var badge in badges)
                {
                    var kind = string.Join('.', badge.Classes.Where(c => c != "badge"));
                    if (ControlSetTests.BrushColor(badge.BorderBrush) != text)
                        problems.Add($"{where}: the {kind} badge's outline is {ControlSetTests.BrushColor(badge.BorderBrush)}, not the selection's text {text}");
                    // The text on what is under it: the badge's own fill (the quiet badge fill, an update's accent) or, for
                    // the outlined status badges, the selection.
                    var fill = ControlSetTests.BrushColor(badge.Background) is { A: 255 } own ? own : background;
                    if ((badge.Classes.Contains("warning") || badge.Classes.Contains("error")) && ControlSetTests.BrushColor(badge.Background) is not { A: 0 })
                        problems.Add($"{where}: the {kind} badge is filled ({badge.Background}), not outlined");
                    foreach (var block in badge.GetVisualDescendants().OfType<TextBlock>())
                    {
                        if (ControlSetTests.BrushColor(block.Foreground) is not { } color)
                            problems.Add($"{where}: the {kind} badge's '{block.Text}' has no solid color");
                        else if (PolishTests.Contrast(color, fill) < required - 0.005)
                            problems.Add($"{where}: the {kind} badge's '{block.Text}' is {PolishTests.Contrast(color, fill):0.00}:1 ({color} on {fill})");
                    }
                }

                foreach (var status in badges.Where(b => b.Classes.Contains("warning") || b.Classes.Contains("error")))
                    Assert.Equal(text, ControlSetTests.BrushColor(Assert.Single(status.GetVisualDescendants().OfType<TextBlock>()).Foreground));
            }
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task A_long_project_URL_ends_in_an_ellipsis_with_the_whole_URL_in_its_tooltip()
    {
        const string Url = "https://github.com/contoso/contoso-extensions-dependency-injection-abstractions/tree/main/src/Generators/README.md";
        await using var f = ShellFixture.Create();
        var vm = new PackageManagerViewModel(f.Shell.Packages, f.Shell.Solutions, project: null, new PackageManagerContext(f.Shell.Dialogs, f.Shell.Workbench.Notifications, _ => { }, () => { }, () => { }));
        await vm.ActivateAsync();
        var view = new PackageManagerView();
        var window = new Window { Width = 760, Height = 600, Content = view };
        window.Show();
        try
        {
            view.DataContext = vm;
            vm.Rows.Clear();
            vm.Rows.Add(new PackageRowViewModel("Contoso.Generators") { Version = "1.0.0", Authors = "Contoso", Source = "nuget.org" });
            ShellFixture.Pump();
            vm.Selected = vm.Rows[0];
            await ShellFixture.PumpUntil(() => vm.Details is { IsLoading: false });
            vm.Details!.Apply(new PackageDetails("Contoso.Generators", "1.0.0", [new PackageVersionInfo("1.0.0", 10, false, -1)], null, "Generators.", "Contoso",
                "MIT", null, Url, null, false, "2026-10-01", 10, null, [], null, [], "nuget.org"));
            ShellFixture.Pump();
            ShellFixture.Pump();

            var link = window.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "ProjectUrlLink");
            Assert.True(link.IsEffectivelyVisible);
            Assert.Equal(Url, ToolTip.GetTip(link));
            var presenter = link.GetVisualDescendants().OfType<ContentPresenter>().Single(p => p.Name == "PART_ContentPresenter");
            var text = Assert.IsAssignableFrom<TextBlock>(presenter.Child);
            Assert.Equal(Url, text.Text);
            Assert.True(text.TextLayout.TextLines[0].HasCollapsed, $"the URL trims: {link.Bounds.Width} px wide, the text {text.DesiredSize}");
            var grid = (Visual)link.GetVisualParent()!;
            var right = link.TranslatePoint(new Point(link.Bounds.Width, 0), grid)!.Value.X;
            Assert.True(right <= grid.Bounds.Width + 1, $"the link stays in the details: its right edge {right}, the grid {grid.Bounds.Width}");
        }
        finally
        {
            window.Close();
        }
    }
}
