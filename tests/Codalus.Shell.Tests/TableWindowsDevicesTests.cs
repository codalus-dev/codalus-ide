using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Codalus.Shell.Controls;
using Codalus.Shell.ViewModels;
using Codalus.Shell.Views;
using Codalus.Workbench.Diagnostics;
using Codalus.Workbench.Mobile;

namespace Codalus.Shell.Tests;

/// <summary>
/// The tables of the counters, benchmarks, Android and resource windows on the shared header (1.4): the header's columns
/// are the rows' columns, its splitters resize them, and the sortable ones sort by a title, numbers by value.
/// </summary>
[Collection(TableStatesSerial.Name)]
public sealed class TableWindowsDevicesTests
{
    private static Window Show(Control content)
    {
        var window = new Window { Width = 1100, Height = 500, Content = content };
        window.Show();
        ShellFixture.Pump();
        ShellFixture.Pump();
        return window;
    }

    /// <summary>The header of <paramref name="view"/>'s table named <paramref name="name"/> (the only one when null).</summary>
    private static TableHeader Header(Control view, string? name = null) =>
        view.GetVisualDescendants().OfType<TableHeader>().Single(h => name is null || h.Name == name);

    /// <summary>The header's columns are the rows': the rows take its widths, and each cell sits in one of its columns.</summary>
    private static void AssertRowsFollow(TableHeader header)
    {
        var list = Assert.IsAssignableFrom<ListBox>(header.Target);
        var rows = list.GetVisualDescendants().OfType<ListBoxItem>().ToList();
        Assert.NotEmpty(rows);
        foreach (var row in rows)
        {
            var panel = row.GetVisualDescendants().OfType<ColumnsPanel>().First();
            Assert.Equal(header.Widths, ColumnsPanel.GetWidths(panel));
            Assert.Equal(Enumerable.Range(0, header.Columns.Count), panel.Children.Select(ColumnsPanel.GetColumn).Order());
        }

        // A splitter resizes the column in every row.
        var column = Enumerable.Range(0, header.Columns.Count).First(i => !double.IsNaN(header.Widths[i]) && !header.Columns[i].IsFixed);
        var before = header.Widths[column];
        header.Resize(column, 20);
        ShellFixture.Pump();
        Assert.Equal(before + 20, header.Widths[column]);
        Assert.All(rows, r => Assert.Equal(header.Widths, ColumnsPanel.GetWidths(r.GetVisualDescendants().OfType<ColumnsPanel>().First())));
        header.Resize(column, -20);
    }

    /// <summary>Clicks the title named <paramref name="title"/>.</summary>
    private static void Click(TableHeader header, string title)
    {
        var button = header.GetVisualDescendants().OfType<Button>().Single(b => AutomationProperties.GetName(b) == title);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        ShellFixture.Pump();
    }

    private static List<T> Shown<T>(TableHeader header) => [.. ((ItemsControl)header.Target!).ItemsSource!.Cast<T>()];

    [AvaloniaFact]
    public async Task Counters_sort_by_their_latest_value_as_a_number()
    {
        TableStates.Restore(null);
        await using var f = ShellFixture.Create();
        var vm = new CountersViewModel(new DiagnosticsService(() => null), (_, _, _, _) => Task.FromResult<string?>(null));
        CounterRowViewModel Counter(string name, double value) =>
            new(new CounterKey("System.Runtime", name, null)) { Value = value.ToString("N0", System.Globalization.CultureInfo.InvariantCulture), Latest = value, Unit = "B" };
        vm.Rows.Add(Counter("gc-heap-size", 900));
        vm.Rows.Add(Counter("working-set", 12_000));
        vm.Rows.Add(Counter("alloc-rate", 2_000));
        var view = new CountersView { DataContext = vm };
        var window = Show(view);
        try
        {
            var header = Header(view);
            Assert.Equal(4, header.Columns.Count);
            AssertRowsFollow(header);
            Assert.Same(vm.Rows, ((ItemsControl)header.Target!).ItemsSource); // unsorted: as the monitor orders them

            Click(header, "Value");
            Assert.Equal(["gc-heap-size", "alloc-rate", "working-set"], Shown<CounterRowViewModel>(header).Select(r => r.Name)); // 900 < 2,000 < 12,000
            Click(header, "Value");
            Assert.Equal(["working-set", "alloc-rate", "gc-heap-size"], Shown<CounterRowViewModel>(header).Select(r => r.Name));
            Click(header, "Counter");
            Assert.Equal(["alloc-rate", "gc-heap-size", "working-set"], Shown<CounterRowViewModel>(header).Select(r => r.Name));

            // A counter that appears takes its place.
            vm.Rows.Add(Counter("cpu-usage", 1));
            Assert.Equal("cpu-usage", Shown<CounterRowViewModel>(header)[1].Name);
        }
        finally
        {
            window.Close();
            TableStates.Restore(null);
        }
    }

    [AvaloniaFact]
    public async Task Benchmark_results_sort_by_time_and_size_as_numbers()
    {
        TableStates.Restore(null);
        await using var f = ShellFixture.Create();
        var folder = Directory.CreateTempSubdirectory("codalus-benchmarks-").FullName;
        try
        {
            var service = new BenchmarkService(() => folder, folder);
            var vm = new BenchmarksViewModel(service, _ => Task.FromResult<BenchmarkRun?>(null), (_, _) => Task.CompletedTask);
            static BenchmarkResult Result(string method, double mean, long allocated) => new("Bench." + method, "Bench", method, null, mean, mean / 100, mean / 50, mean, allocated, null);
            vm.ShowResults(new BenchmarkRun(DateTimeOffset.Now, "Bench.csproj", [], "Default", false, 0,
                [Result("Slow", 2_000_000, 64), Result("Fast", 900, 4_096), Result("Mid", 50_000, 0)]));
            var view = new BenchmarksView { DataContext = vm };
            var window = Show(view);
            try
            {
                var header = Header(view, "ResultsHeader");
                Assert.Equal(6, header.Columns.Count);
                AssertRowsFollow(header);

                // 900 ns, 50 μs, 2 ms: by value, not by their text.
                Click(header, "Mean");
                Assert.Equal(["Fast", "Mid", "Slow"], Shown<BenchmarkResultRowViewModel>(header).Select(r => r.Result.Method));
                Click(header, "Mean");
                Assert.Equal(["Slow", "Mid", "Fast"], Shown<BenchmarkResultRowViewModel>(header).Select(r => r.Result.Method));
                Click(header, "Allocated");
                Assert.Equal(["Mid", "Slow", "Fast"], Shown<BenchmarkResultRowViewModel>(header).Select(r => r.Result.Method));

                // The next run's results come sorted the same way.
                vm.ShowResults(new BenchmarkRun(DateTimeOffset.Now, "Bench.csproj", [], "Default", false, 0, [Result("A", 1, 300), Result("B", 1, 100)]));
                Assert.Equal(["B", "A"], Shown<BenchmarkResultRowViewModel>(header).Select(r => r.Result.Method));
            }
            finally
            {
                window.Close();
            }
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
            TableStates.Restore(null);
        }
    }

    [AvaloniaFact]
    public async Task Android_packages_and_emulators_sort_and_the_device_log_keeps_its_order()
    {
        TableStates.Restore(null);
        await using var f = ShellFixture.Create();
        try
        {
            // The SDK Manager: by name, by version naturally (9 before 10), by whether they're checked.
            var sdk = f.Shell.AndroidSdkManager;
            sdk.Rows.Reset(
            [
                new SdkPackageRow(new SdkPackage("build-tools;10.0.0", "10.0.0", "Build Tools 10", Installed: false), () => { }),
                new SdkPackageRow(new SdkPackage("build-tools;9.0.0", "9.0.0", "Build Tools 9", Installed: true), () => { }),
                new SdkPackageRow(new SdkPackage("platforms;android-35", "2", "Android API 35", Installed: false), () => { }),
            ]);
            var sdkView = new AndroidSdkManagerView { DataContext = sdk };
            var window = Show(sdkView);
            var header = Header(sdkView);
            Assert.Equal(5, header.Columns.Count);
            AssertRowsFollow(header);
            Click(header, "Name");
            Assert.Equal(["Android API 35", "Build Tools 9", "Build Tools 10"], Shown<SdkPackageRow>(header).Select(r => r.Description));
            Click(header, "Version");
            Assert.Equal(["2", "9.0.0", "10.0.0"], Shown<SdkPackageRow>(header).Select(r => r.Version));
            Click(header, "Installed");
            Assert.Equal("Build Tools 9", Shown<SdkPackageRow>(header)[0].Description);
            window.Close();

            // The Device Manager: the API level by number, and the selection stays on the emulator it was on.
            static EmulatorRow Emulator(string name, string api) => new(new AndroidEmulator(name, "/avd/" + name, "/avd/" + name + ".ini",
                new Dictionary<string, string> { ["avd.ini.displayname"] = name, ["target"] = "android-" + api, ["abi.type"] = "x86_64" }), null);
            var devices = f.Shell.AndroidDeviceManager;
            devices.Emulators.Clear();
            devices.Emulators.Add(Emulator("Pixel 9", "35"));
            devices.Emulators.Add(Emulator("Nexus 5", "9"));
            devices.Emulators.Add(Emulator("Tablet", "28"));
            var devicesView = new AndroidDeviceManagerView { DataContext = devices };
            window = Show(devicesView);
            header = Header(devicesView);
            Assert.Equal(6, header.Columns.Count);
            AssertRowsFollow(header);
            var list = (ListBox)header.Target!;
            list.SelectedItem = devices.Emulators[0];
            Click(header, "API");
            Assert.Equal(["Nexus 5", "Tablet", "Pixel 9"], Shown<EmulatorRow>(header).Select(r => r.Name));
            Assert.Same(devices.Emulators[0], list.SelectedItem);
            Click(header, "API");
            Assert.Equal(["Pixel 9", "Tablet", "Nexus 5"], Shown<EmulatorRow>(header).Select(r => r.Name));
            window.Close();

            // The Device Log resizes but doesn't sort: its entries stay in the order they came.
            var log = f.Shell.DeviceLogWindow;
            log.Rows.Add(new DeviceLogRow(new DeviceLogEntry("12:00:01.000", DeviceLogLevel.Info, "Zygote", 100, "started")));
            log.Rows.Add(new DeviceLogRow(new DeviceLogEntry("12:00:00.000", DeviceLogLevel.Error, "App", 200, "failed")));
            var logView = new DeviceLogView { DataContext = log };
            window = Show(logView);
            header = Header(logView);
            Assert.Equal(5, header.Columns.Count);
            AssertRowsFollow(header);
            Assert.Empty(header.GetVisualDescendants().OfType<Button>());
            Assert.Same(log.Rows, ((ItemsControl)header.Target!).ItemsSource);
            window.Close();
        }
        finally
        {
            TableStates.Restore(null);
        }
    }

    [AvaloniaFact]
    public async Task Resources_sort_by_name_and_still_add_select_and_remove()
    {
        TableStates.Restore(null);
        await using var f = ShellFixture.Create();
        try
        {
            var folder = Path.Combine(f.UserData, "resx");
            Directory.CreateDirectory(folder);
            var path = Path.Combine(folder, "Strings.resx");
            var file = Codalus.Workbench.CustomTools.ResxFile.Empty();
            file.Set("Title", "Codalus", null);
            file.Set("About", "Version 2", "Shown in About");
            file.Set("Close", "Close", null);
            await File.WriteAllTextAsync(path, file.Save(), TestContext.Current.CancellationToken);
            Assert.Null(await f.Shell.OpenFileAsync(path));
            var document = Assert.IsType<ResxEditorDocument>(f.Shell.Layout.ActiveDocument);
            await ShellFixture.PumpUntil(() => document.Visible.Count == 3);
            await ShellFixture.PumpUntil(() => f.Window.GetVisualDescendants().OfType<ResxEditorView>().Any(v => v.IsEffectivelyVisible)
                                               && f.Window.GetVisualDescendants().OfType<ResxEditorView>().First().GetVisualDescendants().OfType<ListBoxItem>().Count() == 3);
            var view = f.Window.GetVisualDescendants().OfType<ResxEditorView>().First();
            var header = Header(view);
            Assert.Equal(3, header.Columns.Count);
            AssertRowsFollow(header);

            Click(header, "Name");
            Assert.Equal(["About", "Close", "Title"], Shown<ResxRowViewModel>(header).Select(r => r.Name));
            Click(header, "Name");
            Assert.Equal(["Title", "Close", "About"], Shown<ResxRowViewModel>(header).Select(r => r.Name));

            // Add Resource adds a row, sorted with the rest, and selects it; the file keeps its own order.
            Click(header, "Name");
            document.AddCommand.Execute(null);
            ShellFixture.Pump();
            var list = (ListBox)header.Target!;
            Assert.Equal(["About", "Close", "String", "Title"], Shown<ResxRowViewModel>(header).Select(r => r.Name));
            Assert.Same(document.Selected, list.SelectedItem);
            Assert.Equal("String", document.Selected!.Name);
            Assert.Equal(["Title", "About", "Close", "String"], document.Rows.Select(r => r.Name));

            // Remove Resource removes the selected row.
            document.RemoveCommand.Execute(null);
            ShellFixture.Pump();
            Assert.Equal(["About", "Close", "Title"], Shown<ResxRowViewModel>(header).Select(r => r.Name));

            // The search filters the sorted rows.
            document.Filter = "o";
            ShellFixture.Pump();
            Assert.Equal(["About", "Close", "Title"], Shown<ResxRowViewModel>(header).Select(r => r.Name)); // "Codalus", "Close", "About"
            document.Filter = "Ver";
            ShellFixture.Pump();
            Assert.Equal(["About"], Shown<ResxRowViewModel>(header).Select(r => r.Name));
        }
        finally
        {
            TableStates.Restore(null);
        }
    }
}
