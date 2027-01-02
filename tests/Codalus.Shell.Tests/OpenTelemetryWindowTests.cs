using System.Text.Json;
using System.Text.RegularExpressions;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using Codalus.Shell.ViewModels;
using Codalus.Shell.Views;

namespace Codalus.Shell.Tests;

/// <summary>
/// The OpenTelemetry window (M80, ADR 0166) with the real host and the real app (samples/Diagnostics/Telemetry): the app
/// started before it opened, its traces, logs and metrics once started again, Go to Source, the agents' app_telemetry,
/// and setting OpenTelemetry up in an app that doesn't use it.
/// </summary>
[Collection(TableStatesSerial.Name)]
public sealed class OpenTelemetryWindowTests
{
    private const string PlainProgram = """
        var builder = WebApplication.CreateBuilder(args);

        var app = builder.Build();
        app.MapGet("/hello", () => "hello");
        app.Run();
        """;

    private static async Task<string> OpenAsync(ShellFixture f, Action<string>? change = null)
    {
        var folder = f.CopySample(Path.Combine("Diagnostics", "Telemetry"));
        Directory.CreateDirectory(Path.Combine(folder, "Properties"));
        File.WriteAllText(Path.Combine(folder, "Properties", "launchSettings.json"),
            """{ "profiles": { "http": { "commandName": "Project", "applicationUrl": "http://127.0.0.1:0", "environmentVariables": { "ASPNETCORE_ENVIRONMENT": "Development" } } } }""");
        change?.Invoke(folder);
        var project = Path.Combine(folder, "Telemetry.csproj");
        f.Shell.Trust.Trust(Path.GetDirectoryName(folder)!);
        await f.Shell.OpenSolutionAsync(project);
        await ShellFixture.PumpUntil(() => f.Shell.Solutions.Projects.Count == 1 && f.Shell.Solutions.Progress is { Completed: true }, seconds: 180);
        f.Shell.SetStartupProject(project);
        return folder;
    }

    private static async Task<Uri> ListeningAsync(ShellFixture f, int? notProcess = null)
    {
        await ShellFixture.PumpUntil(() => f.Shell.Runs.Running.Any(p => !p.HasExited && p.ProcessId != notProcess), seconds: 180);
        return new Uri(await f.Shell.Runs.Running.Last(p => !p.HasExited).Listening.WaitAsync(TimeSpan.FromSeconds(60)));
    }

    private static async Task StopAsync(ShellFixture f)
    {
        foreach (var running in f.Shell.Runs.Running)
        {
            await running.StopAsync();
        }
    }

    private static async Task<string> ToolAsync(ShellFixture f, string arguments)
    {
        var result = await f.Shell.IdeToolAsync("app_telemetry", JsonElement.Parse(arguments), "Claude", CancellationToken.None);
        Assert.False(result.IsError, result.Text);
        return result.Text;
    }

    [AvaloniaFact]
    public async Task An_app_started_before_the_window_is_started_again_and_its_telemetry_shows()
    {
        await using var f = ShellFixture.Create();
        var folder = await OpenAsync(f);
        var program = Path.Combine(folder, "Program.cs");
        try
        {
            await f.Shell.StartWithoutDebuggingAsync();
            await ListeningAsync(f);
            var first = f.Shell.Runs.Running.Single(p => !p.HasExited).ProcessId;

            // However the window opens, it says why nothing arrives and offers to start the app again.
            await f.Shell.Workbench.Commands.ExecuteAsync("workbench.view." + OpenTelemetryViewModel.ToolWindowId, CancellationToken.None);
            var vm = f.Shell.OpenTelemetry;
            await ShellFixture.PumpUntil(() => vm.HasOffer, seconds: 60, () => "no offer: " + vm.Message);
            Assert.Equal(("Telemetry started before this window opened, so it doesn't send its telemetry here.", "Restart Telemetry"), (vm.Message, vm.OfferText));
            Assert.Contains("started before this window opened", await ToolAsync(f, "{}"), StringComparison.Ordinal);
            vm.OfferCommand.Execute(null);

            using var http = new HttpClient { BaseAddress = await ListeningAsync(f, first) };
            await ShellFixture.PumpUntil(() => f.Shell.Layout.IsInFront(OpenTelemetryViewModel.ToolWindowId), seconds: 30, () => "the Output window stayed in front of the telemetry");
            Assert.Equal("ok", await http.GetStringAsync("/checkout"));
            using (await http.GetAsync("/fail"))
            {
            }

            await ShellFixture.PumpUntil(() => vm.Traces.Count == 2, seconds: 60, () => $"{vm.Traces.Count} traces: {vm.Status} {vm.Message}");
            Assert.False(vm.HasMessage);
            Assert.Equal(["All services", "Telemetry"], vm.Services);

            // The trace's waterfall, and from the request's span to its endpoint.
            vm.SelectedTrace = vm.Traces.Single(t => t.Name == "GET /checkout");
            await ShellFixture.PumpUntil(() => vm.Spans.Count == 2, seconds: 30);
            Assert.Equal(["GET /checkout", "price the cart"], vm.Spans.Select(s => s.Name));
            Assert.True(vm.Spans[1].Start > 0 && vm.Spans[1].Length < 1);
            vm.SelectedSpan = vm.Spans[0];
            Assert.Contains("http.route = /checkout", vm.Details, StringComparison.Ordinal);
            await ShellFixture.PumpUntil(() => vm.GoToSourceCommand.CanExecute(null), seconds: 60, () => "no source for the request");
            await vm.GoToSourceAsync();
            Assert.Equal(program, f.Shell.ActiveEditor?.Model.Path);
            await AtLineAsync(f, "MapGet(\"/checkout\"");

            // A failed request's span goes to the line that threw.
            vm.ErrorsOnly = true;
            await ShellFixture.PumpUntil(() => vm.Traces.Count == 1, seconds: 30);
            vm.SelectedTrace = vm.Traces[0];
            await ShellFixture.PumpUntil(() => vm.Spans.Count == 1, seconds: 30);
            vm.SelectedSpan = vm.Spans[0];
            Assert.True(vm.Spans[0].HasError);
            vm.ShowLogsCommand.Execute(null);
            await ShellFixture.PumpUntil(() => vm.Logs.Any(l => l.IsError), seconds: 30);
            Assert.True(vm is { IsLogs: true, ShowsOnlyTrace: true });
            vm.SelectedLog = vm.Logs.First(l => l.IsError);
            await vm.GoToSourceAsync();
            await AtLineAsync(f, "The cart is empty.");

            // The other views: every log again, then the metrics with the selected one's chart.
            var ofTrace = vm.Logs.Count;
            vm.AllLogsCommand.Execute(null);
            await ShellFixture.PumpUntil(() => vm.Logs.Count > ofTrace, seconds: 30);
            vm.View = 2;
            await ShellFixture.PumpUntil(() => vm.Metrics.Any(m => m.Name == "shop.orders"), seconds: 30);
            vm.SelectedMetric = vm.Metrics.First(m => m.Name == "shop.orders");
            await ShellFixture.PumpUntil(() => vm.Points.Count > 0, seconds: 30);
            Assert.StartsWith("1 (", vm.SelectedMetric!.Value, StringComparison.Ordinal);

            // Right of the list with room for both, under it in a tall window, else the list alone.
            var view = new OpenTelemetryView { DataContext = vm };
            var window = new Window { Width = 1200, Height = 240, Content = view };
            window.Show();
            var details = view.FindControl<Panel>("Details")!;
            await ShellFixture.PumpUntil(() => details.IsEffectivelyVisible && Grid.GetColumn(details) == 2, seconds: 10);
            Assert.Contains(view.GetVisualDescendants().OfType<ListBox>(), l => l.IsEffectivelyVisible && l.ItemCount == vm.Metrics.Count);
            window.Width = 500;
            await ShellFixture.PumpUntil(() => !details.IsEffectivelyVisible, seconds: 10);
            window.Height = 700;
            await ShellFixture.PumpUntil(() => details.IsEffectivelyVisible && Grid.GetRow(details) == 2, seconds: 10);

            // Enter on a trace goes on to its spans.
            vm.View = 0;
            vm.ErrorsOnly = false;
            await ShellFixture.PumpUntil(() => vm.Traces.Count == 2, seconds: 30);
            view.FocusPrimary();
            await ShellFixture.PumpUntil(() => vm.Spans.Count > 0, seconds: 30);
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            Assert.True(view.FindControl<ListBox>("SpanList")!.IsKeyboardFocusWithin);
            window.Close();
            vm.View = 2;
            Assert.Equal(["Copy"], OpenTelemetryView.MenuItems(vm).OfType<MenuItem>().Select(i => i.Header?.ToString()));

            // The agents' tool reads the same.
            var traces = await ToolAsync(f, "{}");
            Assert.Contains("price the cart", traces, StringComparison.Ordinal);
            var id = Regex.Match(await ToolAsync(f, """{"errors":true}"""), @"GET /fail .* trace (\w{32})").Groups[1].Value;
            var trace = await ToolAsync(f, $$"""{"trace":"{{id}}"}""");
            Assert.Contains("FAILED", trace, StringComparison.Ordinal);
            Assert.Contains("InvalidOperationException: The cart is empty.", trace, StringComparison.Ordinal);
            Assert.Contains("shop.orders", await ToolAsync(f, """{"show":"metrics","search":"shop.orders"}"""), StringComparison.Ordinal);
            Assert.Contains("Order placed", await ToolAsync(f, """{"show":"logs","search":"Order placed"}"""), StringComparison.Ordinal);
            Assert.StartsWith("Nothing matches.", await ToolAsync(f, """{"search":"no such thing"}"""), StringComparison.Ordinal);

            // Closing the window stops receiving, and forgets.
            f.Shell.Layout.CloseToolWindow(OpenTelemetryViewModel.ToolWindowId);
            await ShellFixture.PumpUntil(() => vm.Receiver is null && vm.Traces.Count == 0, seconds: 30);
        }
        finally
        {
            await StopAsync(f);
        }
    }

    // The window was open when the IDE closed: it came back with the layout, received nothing and said "run an app".
    [AvaloniaFact]
    public async Task The_window_receives_when_a_layout_brings_it_back_and_stops_when_one_leaves_it_out()
    {
        await using var f = ShellFixture.Create();
        var without = f.Shell.Layout.Capture(null);
        f.Shell.ShowOpenTelemetry();
        await ShellFixture.PumpUntil(() => f.Shell.OpenTelemetry.Receiver is not null, seconds: 60);
        var with = f.Shell.Layout.Capture(null);

        Assert.True(f.Shell.Layout.Restore(without));
        await ShellFixture.PumpUntil(() => f.Shell.OpenTelemetry.Receiver is null, seconds: 60);

        Assert.True(f.Shell.Layout.Restore(with));
        await ShellFixture.PumpUntil(() => f.Shell.OpenTelemetry.Receiver is not null, seconds: 60);
        Assert.NotNull(await f.Shell.OpenTelemetry.EndpointAsync(CancellationToken.None));

        f.Shell.Layout.ResetLayout();
        await ShellFixture.PumpUntil(() => f.Shell.OpenTelemetry.Receiver is null, seconds: 60);
    }

    [AvaloniaFact]
    public async Task An_app_without_open_telemetry_is_offered_its_set_up()
    {
        await using var f = ShellFixture.Create();
        await OpenAsync(f, folder =>
        {
            File.WriteAllText(Path.Combine(folder, "Program.cs"), PlainProgram);
            var project = Path.Combine(folder, "Telemetry.csproj");
            File.WriteAllText(project, Regex.Replace(File.ReadAllText(project), "<PackageReference[^>]*/>", string.Empty));
        });
        try
        {
            f.Shell.ShowOpenTelemetry();
            await f.Shell.StartWithoutDebuggingAsync();
            await ListeningAsync(f);
            var vm = f.Shell.OpenTelemetry;
            await ShellFixture.PumpUntil(() => vm.HasOffer, seconds: 60, () => "no offer: " + vm.Message);
            Assert.Equal(("Telemetry doesn't use OpenTelemetry, so nothing arrives from it.", "Set Up OpenTelemetry…"), (vm.Message, vm.OfferText));
        }
        finally
        {
            await StopAsync(f);
        }
    }

    [AvaloniaFact]
    public async Task Set_up_shows_what_it_adds_and_adds_it_on_apply()
    {
        // The packages are there already, so nothing is asked of a package source.
        await using var f = ShellFixture.Create();
        var folder = await OpenAsync(f, folder =>
        {
            File.WriteAllText(Path.Combine(folder, "Program.cs"), PlainProgram);
            var project = Path.Combine(folder, "Telemetry.csproj");
            File.WriteAllText(project, File.ReadAllText(project).Replace("  </ItemGroup>", "    <PackageReference Include=\"OpenTelemetry.Instrumentation.Runtime\" Version=\"1.22.0\" />\n  </ItemGroup>", StringComparison.Ordinal));
        });
        var project = Path.Combine(folder, "Telemetry.csproj");
        var program = Path.Combine(folder, "Program.cs");

        var cancelled = f.Shell.SetUpTelemetryAsync(project);
        await ShellFixture.PumpUntil(() => f.Shell.Dialogs.IsOpen, 60);
        Assert.Equal("Set Up OpenTelemetry", f.Shell.Dialogs.Title);
        f.Shell.Dialogs.Cancel();
        await cancelled;
        Assert.Equal(PlainProgram, File.ReadAllText(program));

        var applied = f.Shell.SetUpTelemetryAsync(project);
        await ShellFixture.PumpUntil(() => f.Shell.Dialogs.IsOpen, 60);
        f.Shell.Dialogs.Accept();
        await applied;
        Assert.Contains("openTelemetry.UseOtlpExporter();", f.Shell.ActiveEditor!.Model.Text.Text + File.ReadAllText(program), StringComparison.Ordinal);
        await AtLineAsync(f, "// OpenTelemetry: sent to");
        Assert.Equal("Restart Telemetry", f.Shell.OpenTelemetry.OfferText);
    }

    /// <summary>The caret's line, once it shows <paramref name="expected"/> (the editor's view loads after the document opens).</summary>
    private static Task AtLineAsync(ShellFixture f, string expected)
    {
        string? Line() => f.Shell.ActiveEditor is { Controller: { } controller } editor
            ? editor.Model.Text.Text.Split('\n').ElementAtOrDefault(controller.Editor.TextArea.Caret.Line - 1)?.Trim() : null;
        return ShellFixture.PumpUntil(() => Line()?.Contains(expected, StringComparison.Ordinal) == true, seconds: 30, () => $"the caret is at '{Line()}', not at '{expected}'");
    }
}
