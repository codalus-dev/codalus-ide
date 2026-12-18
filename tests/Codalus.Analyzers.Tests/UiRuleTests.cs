namespace Codalus.Analyzers.Tests;

/// <summary>M75b's rules: the UI thread (CDL0002), <c>Ui.Post</c> (CDL0003) and UI text (CDL0004), marked as in <see cref="RuleTests"/>.</summary>
public sealed class UiRuleTests
{
    private const string Ui = """
        namespace Avalonia
        {
            public class AvaloniaObject { }

            public class Visual : AvaloniaObject
            {
                public bool IsVisible { get; set; }

                public void InvalidateVisual() { }
            }
        }

        namespace Avalonia.Controls
        {
            public class Control : Avalonia.Visual
            {
                public object? Content { get; set; }

                public object? Header { get; set; }

                public string? Title { get; set; }
            }

            public class TextBlock : Control
            {
                public string? Text { get; set; }
            }

            public class UserControl : Control { }

            public static class ToolTip
            {
                public static void SetTip(Control element, object? value) { }
            }
        }

        namespace Avalonia.Threading
        {
            public sealed class Dispatcher
            {
                public static Dispatcher UIThread { get; } = new();

                public void Post(System.Action action) { }
            }
        }

        namespace Codalus.Workbench.Localization
        {
            public static class Localizer
            {
                public static string Get(string key, string? english = null) => english ?? key;

                public static string Format(string key, string english, params object?[] args) => string.Format(english, args);
            }
        }

        namespace Codalus.Workbench.Notifications
        {
            public sealed class NotificationService
            {
                public System.Threading.Tasks.Task<string?> Info(string message, params string[] actions) => System.Threading.Tasks.Task.FromResult<string?>(null);
            }
        }

        namespace Codalus.Workbench.Build
        {
            public sealed class BuildService
            {
                public event System.EventHandler<string>? Finished;

                public void Raise() => Finished?.Invoke(this, "done");
            }
        }

        namespace Codalus.Shell.Infrastructure
        {
            public static class Ui
            {
                public static void Post(System.Action action) => action();
            }
        }

        """;

    [Fact]
    public async Task CDL0002_waits_on_the_UI_thread()
    {
        await AssertReportsAsync(new UiThreadBlockingAnalyzer(), Ui + """
            namespace App.Shell
            {
                using System.Threading.Tasks;

                public sealed class OrdersViewModel
                {
                    public string Load(Task<string> load)
                    {
                        load.Wait(); // CDL0002
                        System.Threading.Thread.Sleep(10); // CDL0002
                        _ = load.GetAwaiter().GetResult(); // CDL0002
                        return load.Result; // CDL0002
                    }

                    public async Task<string> LoadAsync(Task<string> load)
                    {
                        await load;
                        return load.Result;
                    }

                    public string Peek(Task<string> load) => load.IsCompletedSuccessfully ? load.Result : "";

                    public Task<int> Count(Task<string> load) => Task.Run(() => load.Result.Length);

                    public Task<int> Then(Task<string> load) => load.ContinueWith(t => t.Result.Length);

                    public async void Refresh() { await Task.Yield(); } // CDL0002

                    public async void OnClicked(object? sender, System.EventArgs e) { await Task.Yield(); }
                }

                public sealed class OrdersView : Avalonia.Controls.UserControl
                {
                    public void Show(Task<string> load) => Content = load.Result; // CDL0002
                }

                public sealed class Repository
                {
                    public string Load(Task<string> load) => load.Result;

                    public async void Save() { await Task.Yield(); }
                }
            }
            """);
    }

    [Fact]
    public async Task CDL0003_a_workbench_event_that_touches_a_control_off_Ui_Post()
    {
        await AssertReportsAsync(new UiPostAnalyzer(), Ui + """
            namespace App.Shell
            {
                using Avalonia.Controls;
                using Codalus.Shell.Infrastructure;
                using Codalus.Workbench.Build;

                public sealed class BuildView : UserControl
                {
                    private readonly TextBlock _status = new();

                    public BuildView(BuildService build)
                    {
                        build.Finished += (_, text) => _status.Text = text; // CDL0003
                        build.Finished += (_, text) => Ui.Post(() => _status.Text = text);
                        build.Finished += (_, _) => Avalonia.Threading.Dispatcher.UIThread.Post(() => IsVisible = true);
                        build.Finished += OnFinished;
                        build.Finished += OnFinishedPosted;
                        _status.Text = "ready";
                    }

                    private void OnFinished(object? sender, string text)
                    {
                        IsVisible = false; // CDL0003
                        InvalidateVisual(); // CDL0003
                    }

                    private void OnFinishedPosted(object? sender, string text) => Ui.Post(() => _status.Text = text);

                    private void NotAHandler() => _status.Text = "idle";
                }
            }
            """);
    }

    [Fact]
    public async Task CDL0004_literal_text_set_on_a_control_or_a_notification()
    {
        await AssertReportsAsync(new UiTextAnalyzer(), Ui + """
            namespace App.Shell
            {
                using Avalonia.Controls;
                using Codalus.Workbench.Localization;
                using Codalus.Workbench.Notifications;

                public static class Views
                {
                    public static Control Build(NotificationService notifications, int count, bool busy)
                    {
                        var title = new TextBlock { Text = "Orders" }; // CDL0004
                        var button = new Control { Content = busy ? "Stop" : Localizer.Get("go", "Go") }; // CDL0004
                        title.Text = $"{count} orders"; // CDL0004
                        title.Text = "Total: " + count; // CDL0004
                        ToolTip.SetTip(button, "Sends the order"); // CDL0004
                        _ = notifications.Info(Localizer.Get("saved", "Saved."), "Undo"); // CDL0004
                        _ = notifications.Info("Saved."); // CDL0004
                        title.Text = Localizer.Format("orders", "{0} orders", count);
                        title.Text = count.ToString();
                        title.Text = "—";
                        title.Text = $"{count}";
                        button.Header = Localizer.Get("header", "Header");
                        return title;
                    }
                }
            }
            """);
    }

    [Fact]
    public async Task The_UI_rules_dont_hold_in_tests()
    {
        const string Source = Ui + """
            namespace App.Shell.Tests
            {
                public sealed class OrdersViewModel
                {
                    public string Load(System.Threading.Tasks.Task<string> load) => load.Result;

                    public Avalonia.Controls.TextBlock Title() => new() { Text = "Orders" };
                }
            }
            """;
        Assert.Empty(await AnalyzerRun.RunAsync(new UiThreadBlockingAnalyzer(), Source, scope: "tests"));
        Assert.Empty(await AnalyzerRun.RunAsync(new UiTextAnalyzer(), Source, scope: "tests"));
    }

    private static async Task AssertReportsAsync(Microsoft.CodeAnalysis.Diagnostics.DiagnosticAnalyzer analyzer, string source)
    {
        var expected = source.Split('\n')
            .Select((line, index) => (Line: line.TrimEnd('\r'), Number: index + 1))
            .Where(line => line.Line.Contains("// CDL", StringComparison.Ordinal))
            .Select(line => (Id: line.Line[(line.Line.LastIndexOf("// CDL", StringComparison.Ordinal) + 3)..].Trim(), line.Number))
            .ToList();
        Assert.Equal(expected, await AnalyzerRun.RunAsync(analyzer, source));
    }
}
