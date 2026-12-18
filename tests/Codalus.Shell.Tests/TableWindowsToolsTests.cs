using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Codalus.Projects.Protocol;
using Codalus.Shell.Controls;
using Codalus.Shell.ViewModels;
using Codalus.Shell.Views;
using Codalus.Workbench.Previewer;

namespace Codalus.Shell.Tests;

/// <summary>
/// The settings and tools windows' tables on the shared header (1.4): Keyboard Shortcuts, Exception Settings, .NET
/// Tools, Configuration Manager, Batch Build, Startup Projects and Live Properties. Each lays its rows out in the
/// header's columns; those whose order isn't the window's own sort by a title, and the other way on a second click.
/// </summary>
[Collection(TableStatesSerial.Name)]
public sealed class TableWindowsToolsTests
{
    /// <summary>
    /// Shows <paramref name="view"/> in a window and gives its table's header and list once its rows are realized. A
    /// window that loads when shown (Startup Projects, Configuration Manager) has loaded when <paramref name="loaded"/>
    /// says so; <paramref name="fill"/> then adds the test's rows.
    /// </summary>
    private static async Task<(Window Window, TableHeader Header, ListBox List)> ShowAsync(Control view, int rows, Func<bool>? loaded = null, Action? fill = null)
    {
        var window = new Window { Width = 1000, Height = 700, Content = view };
        window.Show();
        await ShellFixture.PumpUntil(() => view.GetVisualDescendants().OfType<TableHeader>().Any());
        if (loaded is not null)
        {
            await ShellFixture.PumpUntil(loaded);
        }

        fill?.Invoke();
        var header = view.GetVisualDescendants().OfType<TableHeader>().Single();
        var list = Assert.IsType<ListBox>(header.Target);
        await ShellFixture.PumpUntil(() => list.GetVisualDescendants().OfType<ListBoxItem>().Count() >= rows);
        return (window, header, list);
    }

    /// <summary>Every row's cells are in the header's columns, at the header's widths, and the header lines up with them.</summary>
    private static void AssertColumnsMatch(TableHeader header, ListBox list)
    {
        var panels = list.GetVisualDescendants().OfType<ListBoxItem>().Select(i => i.GetVisualDescendants().OfType<ColumnsPanel>().First()).ToList();
        Assert.NotEmpty(panels);
        Assert.Single(header.Columns, c => double.IsNaN(c.Width)); // one fill column
        foreach (var panel in panels)
        {
            Assert.Equal(header.Widths, ColumnsPanel.GetWidths(panel));
            Assert.All(panel.Children, c => Assert.InRange(ColumnsPanel.GetColumn(c), 0, header.Columns.Count - 1));
        }

        // The header's title cells start where the rows' cells do.
        ShellFixture.Pump();
        var row = panels[0];
        var headerPanel = header.GetVisualDescendants().OfType<ColumnsPanel>().First();
        Assert.Equal(row.Bounds.Width, headerPanel.Bounds.Width, 1);
        Assert.Equal(row.TranslatePoint(default, header)!.Value.X, headerPanel.TranslatePoint(default, header)!.Value.X, 1);
    }

    /// <summary>Clicks a title: the rows are in <paramref name="ascending"/>'s order, then the other way on a second click.</summary>
    private static void AssertSorts<T>(TableHeader header, ListBox list, string title, Func<T, string> name, IReadOnlyList<string> ascending)
    {
        var button = header.GetVisualDescendants().OfType<Button>().Single(b => Avalonia.Automation.AutomationProperties.GetName(b) == title);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(ascending, list.ItemsSource!.Cast<T>().Select(name));
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(ascending.Reverse(), list.ItemsSource!.Cast<T>().Select(name));
        Assert.True(header.SortDescending);
    }

    [AvaloniaFact]
    public async Task Keyboard_shortcuts_sort_by_command_and_the_search_box_selects_the_first_row_shown()
    {
        TableStates.Restore(null);
        await using var f = ShellFixture.Create();
        f.Shell.OpenKeyboardShortcuts();
        var vm = ((KeyboardShortcutsDocument)f.Shell.Layout.ActiveDocument!).ViewModel;
        await ShellFixture.PumpUntil(() => vm.Rows.Count > 3);
        var view = new KeyboardShortcutsView { DataContext = vm };
        var (window, header, list) = await ShowAsync(view, 2);
        AssertColumnsMatch(header, list);
        Assert.Equal(4, header.Columns.Count);

        var titles = vm.Rows.Select(r => r.Title).ToList();
        var sorted = titles.Order(Comparer<string>.Create(TableSort.Natural)).ToList();
        AssertSorts<KeybindingRowViewModel>(header, list, "Command", r => r.Title, sorted);

        // Down from the search box selects the first row the list shows (the last in the model's order, sorted the other way).
        vm.Selected = null;
        var search = view.GetVisualDescendants().OfType<TextBox>().First(t => t.Name == "SearchBox");
        search.RaiseEvent(new Avalonia.Input.KeyEventArgs { RoutedEvent = Avalonia.Input.InputElement.KeyDownEvent, Key = Avalonia.Input.Key.Down, Source = search });
        Assert.Same(list.ItemsSource!.Cast<KeybindingRowViewModel>().First(), vm.Selected);
        window.Close();
        TableStates.Restore(null);
    }

    [AvaloniaFact]
    public async Task Exception_settings_sort_by_type_and_by_module_condition()
    {
        TableStates.Restore(null);
        await using var f = ShellFixture.Create();
        var vm = f.Shell.ExceptionSettingsWindow;
        await ShellFixture.PumpUntil(() => vm.Rows.Count > 2);
        var (window, header, list) = await ShowAsync(new ExceptionSettingsView { DataContext = vm }, 2);
        AssertColumnsMatch(header, list);
        var types = vm.Rows.Select(r => r.Type).Order(Comparer<string>.Create(TableSort.Natural)).ToList();
        AssertSorts<ExceptionTypeRow>(header, list, "Break when thrown", r => r.Type, types);
        window.Close();
        TableStates.Restore(null);
    }

    [AvaloniaFact]
    public async Task Dotnet_tools_sort_by_each_column()
    {
        TableStates.Restore(null);
        await using var f = ShellFixture.Create();
        var vm = new DotnetToolsViewModel(f.Shell.Packages, f.Shell.Dialogs, _ => Task.CompletedTask);
        vm.Tools.Add(new DotnetToolRow("dotnet-ef", "9.0.1", "dotnet-ef", false));
        vm.Tools.Add(new DotnetToolRow("csharpier", "10.0.0", "dotnet-csharpier", true));
        vm.Tools.Add(new DotnetToolRow("reportgenerator", "5.2.0", "reportgenerator", false));
        var (window, header, list) = await ShowAsync(new DotnetToolsView { DataContext = vm }, 3);
        AssertColumnsMatch(header, list);
        Assert.Same(vm.Tools, list.ItemsSource); // no sort: the model's order
        AssertSorts<DotnetToolRow>(header, list, "Package id", r => r.Id, ["csharpier", "dotnet-ef", "reportgenerator"]);
        AssertSorts<DotnetToolRow>(header, list, "Version", r => r.Id, ["reportgenerator", "dotnet-ef", "csharpier"]); // 5.2 < 9.0 < 10.0
        AssertSorts<DotnetToolRow>(header, list, "Scope", r => r.Scope, ["global", "local", "local"]);

        // A tool installed while sorted takes its place.
        vm.Tools.Add(new DotnetToolRow("aspire", "1.0.0", "aspire", true));
        Assert.Equal(["local", "local", "global", "global"], list.ItemsSource!.Cast<DotnetToolRow>().Select(r => r.Scope));
        window.Close();
        TableStates.Restore(null);
    }

    [AvaloniaFact]
    public async Task Configuration_manager_and_batch_build_sort_their_projects()
    {
        TableStates.Restore(null);
        await using var f = ShellFixture.Create();
        var configurations = new ConfigurationManagerViewModel(f.Shell.ProjectManagement, f.Shell.Dialogs, () => null, _ => Task.CompletedTask);
        foreach (var (name, build) in new[] { ("Contoso.Web", true), ("App.Core", false), ("Contoso.Tests", true) })
        {
            var entry = new ProjectConfigurationEntry("Debug", "Any CPU", "Debug", "Any CPU", build);
            configurations.Rows.Add(new ProjectConfigurationRowViewModel(configurations, new ProjectConfigurationEntries($"/src/{name}/{name}.csproj", name, ["Debug", "Release"], ["Any CPU"], [entry]), entry));
        }

        var (window, header, list) = await ShowAsync(new ConfigurationManagerView { DataContext = configurations }, 3);
        AssertColumnsMatch(header, list);
        AssertSorts<ProjectConfigurationRowViewModel>(header, list, "Project", r => r.Name, ["App.Core", "Contoso.Tests", "Contoso.Web"]);
        AssertSorts<ProjectConfigurationRowViewModel>(header, list, "Build", r => r.Build ? "built" : "not built", ["not built", "built", "built"]);
        // The combo boxes and check boxes in the cells still work (in the rows made again for the new order).
        ShellFixture.Pump();
        Assert.Equal(3, list.GetVisualDescendants().OfType<CheckBox>().Count());
        Assert.Equal(6, list.GetVisualDescendants().OfType<ComboBox>().Count());
        window.Close();

        var batch = new BatchBuildViewModel(f.Shell.ProjectManagement, (_, _) => Task.FromResult<BatchBuildResult?>(null));
        batch.Rows.Add(new BatchBuildRowViewModel("/src/Contoso.Web/Contoso.Web.csproj", "Release", "Any CPU", true) { Status = "Succeeded" });
        batch.Rows.Add(new BatchBuildRowViewModel("/src/App.Core/App.Core.csproj", "Debug", "x64", false));
        batch.Rows.Add(new BatchBuildRowViewModel("/src/Contoso.Web/Contoso.Web.csproj", "Debug", "Any CPU", true) { Status = "Failed", Failed = true });
        (window, header, list) = await ShowAsync(new BatchBuildView { DataContext = batch }, 3);
        AssertColumnsMatch(header, list);
        Assert.True(header.Columns[0].IsFixed); // the check boxes' column
        AssertSorts<BatchBuildRowViewModel>(header, list, "Configuration", r => r.Configuration, ["Debug", "Debug", "Release"]);
        // By result: a row not built yet (no result) goes last whichever way.
        var result = header.GetVisualDescendants().OfType<Button>().Single(b => Avalonia.Automation.AutomationProperties.GetName(b) == "Result");
        result.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(["Failed", "Succeeded", null], list.ItemsSource!.Cast<BatchBuildRowViewModel>().Select(r => r.Status));
        result.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(["Succeeded", "Failed", null], list.ItemsSource!.Cast<BatchBuildRowViewModel>().Select(r => r.Status));
        window.Close();
        TableStates.Restore(null);
    }

    [AvaloniaFact]
    public async Task Startup_projects_resize_but_keep_their_start_order()
    {
        TableStates.Restore(null);
        await using var f = ShellFixture.Create();
        var vm = new StartupProjectsViewModel(f.Shell.Runs, f.Shell.Solutions, () => { });
        // Shown, it lists the solution's projects (none): the test's come after.
        var (window, header, list) = await ShowAsync(new StartupProjectsView { DataContext = vm }, 2, () => vm.Sets.Count > 0, () =>
        {
            vm.Rows.Add(new StartupProjectRowViewModel("/src/Contoso.Web/Contoso.Web.csproj", "Contoso.Web", Codalus.Workbench.Build.StartupAction.Start, true));
            vm.Rows.Add(new StartupProjectRowViewModel("/src/App.Core/App.Core.csproj", "App.Core", Codalus.Workbench.Build.StartupAction.None, false));
        });
        AssertColumnsMatch(header, list);
        Assert.Empty(header.GetVisualDescendants().OfType<Button>()); // no title sorts
        Assert.Same(vm.Rows, list.ItemsSource);
        header.Resize(1, 30);
        Assert.Equal(220, header.Widths[1]);
        window.Close();
        TableStates.Restore(null);
    }

    [AvaloniaFact]
    public async Task Live_properties_sort_by_property_and_keep_an_edits_error_under_its_row()
    {
        TableStates.Restore(null);
        var vm = new LivePropertiesViewModel(() => null);
        vm.Rows.Add(new LivePropertyRow(new LiveProperty("Width", "Auto", "Double", "Default", false), (_, _) => Task.CompletedTask) { Error = "'wide' isn't a valid Double." });
        vm.Rows.Add(new LivePropertyRow(new LiveProperty("Margin", "4", "Thickness", "Local", false), (_, _) => Task.CompletedTask));
        vm.Rows.Add(new LivePropertyRow(new LiveProperty("Background", "Red", "IBrush", "Style", false), (_, _) => Task.CompletedTask));
        var (window, header, list) = await ShowAsync(new LivePropertiesView { DataContext = vm }, 3);
        AssertColumnsMatch(header, list);
        Assert.True(double.IsNaN(header.Widths[1])); // the value fills
        AssertSorts<LivePropertyRow>(header, list, "Property", r => r.Name, ["Background", "Margin", "Width"]);
        AssertSorts<LivePropertyRow>(header, list, "Source", r => r.Source, ["Default", "Local", "Style"]);
        ShellFixture.Pump(); // the rows made again for the new order
        Assert.Contains(list.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "'wide' isn't a valid Double." && t.IsEffectivelyVisible);
        window.Close();
        TableStates.Restore(null);
    }
}
