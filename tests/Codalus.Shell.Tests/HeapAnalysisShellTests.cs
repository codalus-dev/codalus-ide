using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Avalonia.Headless.XUnit;
using Codalus.Shell.ViewModels;
using Codalus.Workbench.Settings;

namespace Codalus.Shell.Tests;

/// <summary>
/// The Memory tab's analysis (M69, ADR 0128) in the shell, on a <c>.gcdump</c> of samples/Diagnostics/Leaky
/// (tests/Shared/Heap): opened like a file, its types by what they keep alive, an order's paths to its roots, the
/// dominator tree, and the memory limit that asks first.
/// </summary>
public sealed class HeapAnalysisShellTests
{
    private static string Fixture(string folder, string name = "leaky.gcdump")
    {
        Directory.CreateDirectory(folder);
        var file = Path.Combine(folder, name);
        File.Copy(Path.Combine(ShellFixture.RepoRoot, "tests", "Shared", "Heap", "leaky.gcdump"), file, overwrite: true);
        return file;
    }

    private static ProfilingReportViewModel? Report(ShellFixture f) =>
        f.Shell.Layout.Documents.OfType<SolutionManagementDocument>().Select(d => d.ViewModel).OfType<ProfilingReportViewModel>().LastOrDefault();

    [AvaloniaFact]
    public async Task A_gcdump_opens_with_retained_sizes_the_dominator_tree_and_paths()
    {
        await using var f = ShellFixture.Create();
        var folder = Path.Combine(Path.GetTempPath(), "codalus-heapshell-" + Guid.NewGuid().ToString("N"));
        try
        {
            // Opened like any file: a report of its own, on the Memory tab, analyzed under the limit.
            Assert.Null(await f.Shell.OpenFileAsync(Fixture(folder)));
            await ShellFixture.PumpUntil(() => Report(f) is { IsAnalyzed: true } r && r.HeapTypes.Count > 0 && r.HeapTypes[0].Retained is not null, seconds: 120);
            var report = Report(f)!;
            Assert.Equal(ProfilingReportViewModel.MemoryTab, report.SelectedTab);
            Assert.StartsWith("leaky.gcdump: ", report.SelectedSnapshot!.Text, StringComparison.Ordinal);
            Assert.Equal("Order", report.HeapTypes[0].Name); // by what they keep alive
            Assert.False(report.CanAnalyzeAnyway);
            Assert.NotNull(report.AnalysisStatus);

            // An order: its objects by retained size, then the first one's paths, one through each leak.
            report.SelectedHeapType = report.HeapTypes[0];
            await ShellFixture.PumpUntil(() => report.HeapObjects.Count > 0 && report.Referrers.Count > 0);
            report.SelectedHeapObject = report.HeapObjects[0];
            await ShellFixture.PumpUntil(() => report.HeapPaths.Count == 2);
            Assert.Contains(report.HeapPaths, p => p.Path.Root.EndsWith(".Orders]", StringComparison.Ordinal));
            Assert.Contains(report.HeapPaths, p => p.Path.Root.EndsWith(".Changed]", StringComparison.Ordinal));
            Assert.All(report.HeapPaths, p => Assert.Equal("↑ " + p.Path.Root, p.Steps[^1]));
            Assert.Contains("a dump's paths also name the fields", report.PathsSummary, StringComparison.Ordinal);

            // The list read again (the analysis does it when it ends, as a search does): the rendered list drops its
            // selection with its rows, which cleared the referrers of a type picked while the analysis ran (the smoke
            // test's profiler.memory, 2026-12-15). The type, its referrers, its object and its paths stay.
            var selectedObject = report.SelectedHeapObject;
            await report.LoadHeapTypesAsync();
            Assert.Equal("Order", report.SelectedHeapType?.Name);
            Assert.Contains(report.SelectedHeapType, report.HeapTypes);
            Assert.NotEmpty(report.Referrers);
            Assert.Same(selectedObject, report.SelectedHeapObject);
            Assert.Equal(2, report.HeapPaths.Count);

            // The dominator tree: the event's handlers on top, then what they alone keep alive.
            report.ShowDominators = true;
            Assert.Equal(0, report.PathsRow);
            await ShellFixture.PumpUntil(() => report.DominatorTree.Count > 0);
            var top = report.DominatorTree[0];
            Assert.Equal("System.EventHandler", top.Name);
            Assert.InRange(top.Share, 0.2, 1);
            top.IsExpanded = true;
            await ShellFixture.PumpUntil(() => top.Children.Count > 0 && top.Children[0].Object is not null);
            report.SelectedDominator = top;
            await ShellFixture.PumpUntil(() => report.HeapPaths.Count > 0 && report.HeapPaths[0].Path.Steps[0].Object.Id == top.Object!.Id);

            // A root that holds the object itself is a path of one step through no referrer: the summary counts only
            // the paths through referrers ("through 3 of its 2 referrers" before, the smoke test's dominator tree).
            Assert.All(report.HeapPaths, p => Assert.Contains(p.Path.Steps.Count == 1 ? ": 1 step to " : " steps to ", p.Title, StringComparison.Ordinal));
            var counts = System.Text.RegularExpressions.Regex.Match(report.PathsSummary!, @"through (\d+) of its (\d+) referrers");
            Assert.True(counts.Success, report.PathsSummary);
            Assert.InRange(int.Parse(counts.Groups[1].Value, CultureInfo.InvariantCulture), 0, int.Parse(counts.Groups[2].Value, CultureInfo.InvariantCulture));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [AvaloniaFact]
    public async Task A_gcdump_handed_to_the_running_window_opens_its_report()
    {
        // `codalus leaky.gcdump` with the IDE running hands the file over, and it opened in the hex viewer: the batch that
        // opens such files together told a binary by its bytes before it looked for a heap snapshot (found by hand, 1.4).
        await using var f = ShellFixture.Create();
        var folder = Path.Combine(Path.GetTempPath(), "codalus-heapshell-" + Guid.NewGuid().ToString("N"));
        try
        {
            _ = f.Shell.OpenTogetherAsync(Fixture(folder), null);
            await ShellFixture.PumpUntil(() => Report(f) is { IsAnalyzed: true }, seconds: 120,
                describe: () => "documents: " + string.Join(", ", f.Shell.Layout.Documents.Select(d => $"{d.Title} ({d.GetType().Name})")));
            Assert.DoesNotContain(f.Shell.Layout.Documents, d => d is Views.HexDocument);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [AvaloniaFact]
    public async Task The_dominator_tree_option_takes_a_click_with_another_report_open()
    {
        // The 1.4 QA pass couldn't pick Dominator tree by mouse or keyboard: every report's view options shared one
        // radio group name, and a window groups radio buttons by name across all its views.
        await using var f = ShellFixture.Create();
        var folder = Path.Combine(Path.GetTempPath(), "codalus-heapshell-" + Guid.NewGuid().ToString("N"));
        try
        {
            var first = f.Shell.OpenHeapFile(Fixture(Path.Combine(folder, "first")));
            await ShellFixture.PumpUntil(() => first.IsAnalyzed, seconds: 120);
            var second = f.Shell.OpenHeapFile(Fixture(Path.Combine(folder, "second"))); // a report per folder
            await ShellFixture.PumpUntil(() => second.IsAnalyzed, seconds: 120);
            Assert.NotSame(first, second);
            var window = f.Window;
            await ShellFixture.PumpUntil(() => Dominators(second) is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true }, describe: () => $"views: {Views().Count}");

            var radio = Dominators(second)!;
            var before = Radios();
            ShellFixture.RenderFrame(window);
            var center = radio.TranslatePoint(new Point(radio.Bounds.Width / 2, radio.Bounds.Height / 2), window)!.Value;
            window.MouseDown(center, MouseButton.Left);
            window.MouseUp(center, MouseButton.Left);
            await ShellFixture.PumpUntil(() => second.DominatorTree.Count > 0, describe: () => $"views: {Views().Count}; shown: {(second.ShowDominators ? "dominators" : second.ShowTypes ? "types" : "holders")}");
            Assert.True(second.ShowDominators);
            Assert.True(radio.IsChecked, Radios());
            Assert.True(first.ShowTypes, $"the first report changed too: {(first.ShowDominators ? "dominators" : "holders")}; before the click: {before}; after: {Radios()}; active: {f.Shell.Layout.ActiveDocument?.Title}"); // the other report keeps its own

            // Back to the first tab and again to the second: each keeps its own view.
            f.Shell.Layout.OpenDocument(Document(first));
            await ShellFixture.PumpUntil(() => Dominators(first) is { IsEffectivelyVisible: true }, describe: Radios);
            Assert.True(first.ShowTypes, Radios());
            Assert.False(Dominators(first)!.IsChecked);
            f.Shell.Layout.OpenDocument(Document(second));
            await ShellFixture.PumpUntil(() => Dominators(second) is { IsEffectivelyVisible: true }, describe: Radios);
            Assert.True(second.ShowDominators, Radios());
            Assert.True(Dominators(second)!.IsChecked, Radios());

            // Side by side, both views in the window: a click in one changes only its own report.
            f.Shell.Layout.OpenInNewGroup(Document(first), below: false);
            await ShellFixture.PumpUntil(() => Dominators(first) is { IsEffectivelyVisible: true } && Dominators(second) is { IsEffectivelyVisible: true }, describe: Radios);
            Click(Types(second)!);
            await ShellFixture.PumpUntil(() => second.ShowTypes, describe: Radios);
            Click(Dominators(first)!);
            await ShellFixture.PumpUntil(() => first.ShowDominators && first.DominatorTree.Count > 0, describe: () => $"the first report shows {(first.ShowTypes ? "types" : "holders")}; {Radios()}");
            Assert.True(second.ShowTypes, Radios());
            Assert.True(Dominators(first)!.IsChecked, Radios());
            Assert.True(Types(second)!.IsChecked, Radios());

            void Click(RadioButton button)
            {
                ShellFixture.RenderFrame(window);
                var at = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), window)!.Value;
                window.MouseDown(at, MouseButton.Left);
                window.MouseUp(at, MouseButton.Left);
            }

            Docking.ShellDocument Document(ProfilingReportViewModel report) =>
                f.Shell.Layout.Documents.OfType<SolutionManagementDocument>().Single(d => ReferenceEquals(d.ViewModel, report));
            RadioButton? Types(ProfilingReportViewModel report) => Radio(report, "Types");

            string Radios() => string.Join("; ", Views().Select(v => (ReferenceEquals(v.DataContext, first) ? "first" : ReferenceEquals(v.DataContext, second) ? "second" : "other")
                + $" (visible {v.IsEffectivelyVisible}): " + string.Join(", ", v.GetVisualDescendants().OfType<RadioButton>().Select(r => $"{r.Content}={r.IsChecked}"))));
            List<Views.ProfilingReportView> Views() => [.. window.GetVisualDescendants().OfType<Views.ProfilingReportView>()];
            RadioButton? Dominators(ProfilingReportViewModel report) => Radio(report, "Dominator tree");
            RadioButton? Radio(ProfilingReportViewModel report, string text) =>
                Views().Where(v => ReferenceEquals(v.DataContext, report)).SelectMany(v => v.GetVisualDescendants().OfType<RadioButton>())
                    .FirstOrDefault(r => Equals(r.Content, text));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [AvaloniaFact]
    public async Task Above_the_memory_limit_the_analysis_asks_first()
    {
        await using var f = ShellFixture.Create();
        await f.Shell.Workbench.Settings.SetAsync(ShellHost.HeapAnalysisLimitSetting, 1, SettingScope.User, CancellationToken.None); // 1 MB
        var folder = Path.Combine(Path.GetTempPath(), "codalus-heapshell-" + Guid.NewGuid().ToString("N"));
        try
        {
            var report = f.Shell.OpenHeapFile(Fixture(folder));
            await ShellFixture.PumpUntil(() => report.CanAnalyzeAnyway, seconds: 120);
            Assert.False(report.IsAnalyzed);
            // The size is in the user's culture: "1,0 MB" in Greek or German.
            Assert.Contains($"more than the limit of {1.0.ToString("0.0", CultureInfo.CurrentCulture)} MB", report.AnalysisStatus, StringComparison.Ordinal);
            Assert.Null(report.HeapTypes[0].Retained);

            report.AnalyzeAnywayCommand.Execute(null);
            await ShellFixture.PumpUntil(() => report.IsAnalyzed && report.HeapTypes[0].Retained is not null);
            Assert.False(report.CanAnalyzeAnyway);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void The_limit_is_the_setting_or_a_quarter_of_the_memory()
    {
        Assert.Equal(512L << 20, ShellHost.HeapAnalysisLimit(512, 64L << 30));
        Assert.Equal(16L << 30, ShellHost.HeapAnalysisLimit(0, 64L << 30));
        Assert.Equal(256L << 20, ShellHost.HeapAnalysisLimit(0, 512L << 20)); // never below 256 MB
    }
}
