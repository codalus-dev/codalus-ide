using System.Text.Json;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Codalus.Projects.Protocol;
using Codalus.Shell.ViewModels;
using Codalus.Shell.Views;
using Codalus.Workbench.Mobile;
using Codalus.Workbench.Testing;

namespace Codalus.Shell.Tests;

/// <summary>Mutation testing in the shell (M81): on a small solution, with a stand-in for Stryker.NET that writes a real run's report.</summary>
public sealed class MutationTestingShellTests
{
    private static readonly string s_report = Path.Combine(ShellFixture.RepoRoot, "tests", "Codalus.Workbench.Tests", "TestData", "Mutation", "stryker-5.2.0-report.json");

    /// <summary>What the stand-in tool was asked to run.</summary>
    private readonly List<ToolCommand> _ran = [];
    private readonly List<string> _toolActions = [];

    /// <summary>A repository with a library, committed, and a test project that references it.</summary>
    private static async Task<string> CreateSolutionAsync(ShellFixture f)
    {
        var folder = Path.Combine(f.UserData, "Contoso");
        void Write(string file, string text)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(folder, file))!);
            File.WriteAllText(Path.Combine(folder, file), text);
        }

        using var report = JsonDocument.Parse(await File.ReadAllTextAsync(s_report));
        Write("Contoso.slnx", """<Solution><Project Path="Lib/Lib.csproj" /><Project Path="Lib.Tests/Lib.Tests.csproj" /></Solution>""");
        Write("Lib/Lib.csproj", """<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>""");
        Write("Lib/Discount.cs", report.RootElement.GetProperty("files").EnumerateObject().First().Value.GetProperty("source").GetString()!);
        Write("Lib.Tests/Lib.Tests.csproj", """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup><TargetFramework>net10.0</TargetFramework><IsTestProject>true</IsTestProject></PropertyGroup>
              <ItemGroup><ProjectReference Include="../Lib/Lib.csproj" /></ItemGroup>
            </Project>
            """);
        Write(".gitignore", "bin/\nobj/\n");
        foreach (var arguments in new[] { new[] { "init", "-q", "-b", "main" }, ["add", "."], ["-c", "user.name=Contoso", "-c", "user.email=dev@contoso.com", "-c", "commit.gpgsign=false", "commit", "-q", "-m", "one"] })
        {
            await f.Shell.Git.RunAsync(folder, arguments, TestContext.Current.CancellationToken);
        }

        f.Shell.Trust.Trust(folder);
        await f.Shell.OpenSolutionAsync(Path.Combine(folder, "Contoso.slnx"));
        await ShellFixture.PumpUntil(() => f.Shell.Solutions.Projects.Values.Count(p => p.State == ProjectStates.Loaded) == 2, seconds: 120);
        return folder;
    }

    private void UseStandIn(ShellFixture f, string folder, bool installed = true, Task? until = null, string? error = null, string[]? log = null)
    {
        var tool = new DotnetToolInfo(MutationTests.Package, "5.2.0", ["dotnet-stryker"]);
        f.Shell.MutationTools = _ => Task.FromResult(new ToolsResult(installed ? "manifest" : null, installed ? [tool] : [], []));
        f.Shell.MutationToolAction = (action, _) =>
        {
            _toolActions.Add(action.Action);
            return Task.FromResult(new ToolCommandResult(true, action.Action));
        };
        f.Shell.MutationToolRunner = async (command, onLine, cancellationToken) =>
        {
            _ran.Add(command);
            onLine!(error ?? "[05:24:44 INF] 7 total mutants will be tested");
            foreach (var line in log ?? [])
            {
                onLine(line);
            }

            await (until ?? Task.CompletedTask).WaitAsync(cancellationToken);
            if (error is not null)
            {
                return 1;
            }

            var reports = Path.Combine(command.Arguments[command.Arguments.ToList().IndexOf("--output") + 1], "reports");
            Directory.CreateDirectory(reports);
            var path = JsonEncodedText.Encode(Path.Combine(folder, "Lib", "Discount.cs")).ToString();
            await File.WriteAllTextAsync(Path.Combine(reports, "mutation-report.json"), (await File.ReadAllTextAsync(s_report, cancellationToken)).Replace("/src/Contoso/Lib/Discount.cs", path, StringComparison.Ordinal), cancellationToken);
            return 0;
        };
    }

    [AvaloniaFact]
    public async Task A_run_checks_your_changes_and_shows_what_no_test_noticed()
    {
        await using var f = ShellFixture.Create();
        f.Window.Width = 1400;
        f.Window.Height = 900;
        var folder = await CreateSolutionAsync(f);
        UseStandIn(f, folder);
        var results = f.Shell.MutationResults;

        // Nothing changed: it says so, runs nothing and offers all code.
        await f.RunAsync("testing.mutation.run");
        await ShellFixture.PumpUntil(() => !results.IsRunning);
        Assert.True(f.Shell.Layout.IsVisible(MutationResultsViewModel.ToolWindowId));
        Assert.StartsWith("No tested C# code changed since the last commit.", results.Message, StringComparison.Ordinal);
        Assert.True(results.OffersAll);
        Assert.Empty(_ran);

        // A change to the library: one run of its tests, since the commit.
        var code = Path.Combine(folder, "Lib", "Discount.cs");
        await File.AppendAllTextAsync(code, "// changed\n", TestContext.Current.CancellationToken);
        await f.RunAsync("testing.mutation.run");
        await ShellFixture.PumpUntil(() => !results.IsRunning && results.HasRows);
        var run = Assert.Single(_ran);
        Assert.Equal(Path.Combine(folder, "Lib.Tests"), run.WorkingDirectory);
        Assert.Contains(run.Arguments, a => a.StartsWith("--since:", StringComparison.Ordinal));
        Assert.Contains("Lib.csproj", run.Arguments);
        Assert.Equal(["restore"], _toolActions); // the solution's own tool, restored first
        Assert.Null(results.Message);
        Assert.StartsWith("Score 42", results.Summary, StringComparison.Ordinal);
        Assert.Contains("changes since the last commit", results.Summary, StringComparison.Ordinal);

        // The tree: the project, the file and what no test noticed; the rest on request.
        Assert.Equal(["Lib", "Discount.cs"], results.Rows.Where(r => !r.IsMutant).Select(r => r.Label));
        Assert.Equal(4, results.Rows.Count(r => r.IsMutant));
        results.ShowAll = true;
        Assert.Equal(7, results.Rows.Count(r => r.IsMutant));
        results.ShowAll = false;
        results.FilterText = "member";
        var survived = Assert.Single(results.Rows, r => r.IsMutant);
        Assert.Equal("total > 100 && member → total > 100 || member", survived.Label);
        results.FilterText = string.Empty;

        // The selected one's details, its code, and the change as a diff.
        results.Selected = results.Rows.First(r => r.Label == survived.Label);
        ShellFixture.Pump();
        Assert.True(results.HasDetails);
        Assert.Equal("T.Members_pay_less", results.CoveringTests);
        var view = f.Window.GetVisualDescendants().OfType<MutationResultsView>().Single();
        var (list, details) = (view.GetVisualDescendants().OfType<TreeRowsList>().Single(), view.GetVisualDescendants().OfType<Avalonia.Controls.ScrollViewer>().Single(s => s.Name == "Details"));
        Assert.True(details.IsVisible && details.Bounds.X >= list.Bounds.Right, "right of the list, which keeps its height");
        f.Window.Width = 700; // too narrow and too low for both: the list alone
        await ShellFixture.PumpUntil(() => !details.IsVisible);
        f.Window.Width = 1400;
        await ShellFixture.PumpUntil(() => details.IsVisible);
        await results.OpenSelectedAsync();
        await ShellFixture.PumpUntil(() => f.Shell.ActiveEditor?.Model.Path == code);
        Assert.Equal(6, f.Shell.ActiveEditor!.Controller!.Editor.TextArea.Caret.Line);

        // The editor marks the lines of what no test noticed; a mark follows edits above it and goes with its own code.
        var margin = f.Shell.ActiveEditor.Controller.MutationMargin;
        Assert.Equal([6, 12], margin.Glyphs.Keys.Order().Take(2));
        Assert.Equal(["total > 100 → total >= 100", survived.Label], margin.Glyphs[6].Select(MutationResultsViewModel.Describe));
        var document = f.Shell.ActiveEditor.Controller.Editor.Document;
        document.Insert(0, "// a line\n");
        Assert.Contains(7, margin.Glyphs.Keys);
        document.Replace(document.Text.IndexOf("total > 100", StringComparison.Ordinal), "total > 100".Length, "total > 200");
        Assert.DoesNotContain(7, margin.Glyphs.Keys);
        document.UndoStack.Undo();
        document.UndoStack.Undo();
        results.SetExpanded(results.Rows[0], false);
        f.Shell.ShowInMutationResults(survived.Mutant!);
        Assert.Same(survived.Mutant, results.Selected?.Mutant);

        results.ShowChangeCommand.Execute(null);
        await ShellFixture.PumpUntil(() => f.Shell.Layout.ActiveDocument is DiffDocument);
        var diff = (DiffDocument)f.Shell.Layout.ActiveDocument!;
        await ShellFixture.PumpUntil(() => diff.ViewModel.NewText.Contains("total > 100 || member", StringComparison.Ordinal));

        // Collapsed and cleared.
        results.SetExpanded(results.Rows[0], false);
        Assert.Single(results.Rows);
        await f.RunAsync("testing.mutation.clear");
        await ShellFixture.PumpUntil(() => !results.HasRows);
        Assert.True(results.ShowsEmpty);
        Assert.Empty(margin.Glyphs);
    }

    [AvaloniaFact]
    public async Task The_tool_is_installed_once_the_user_agrees_and_a_run_can_be_stopped()
    {
        await using var f = ShellFixture.Create();
        var folder = await CreateSolutionAsync(f);
        var results = f.Shell.MutationResults;
        var never = new TaskCompletionSource();
        UseStandIn(f, folder, installed: false, until: never.Task);

        var refused = f.Shell.RunMutationTestsAsync(everything: true);
        await ShellFixture.PumpUntil(() => f.Shell.Dialogs.IsOpen);
        f.Shell.Dialogs.Buttons.Single(b => b.Label == "Cancel").Command.Execute(null);
        await refused;
        Assert.Contains("need Stryker.NET", results.Message, StringComparison.Ordinal);
        Assert.Empty(_toolActions);

        var run = f.Shell.RunMutationTestsAsync(everything: true);
        await ShellFixture.PumpUntil(() => f.Shell.Dialogs.IsOpen);
        f.Shell.Dialogs.Buttons.Single(b => b.Label == "Install").Command.Execute(null);
        await ShellFixture.PumpUntil(() => _ran.Count == 1);
        Assert.Equal(["createManifest", "install"], _toolActions);
        Assert.DoesNotContain(_ran[0].Arguments, a => a.StartsWith("--since", StringComparison.Ordinal));
        Assert.Contains("Checking Lib with Lib.Tests", results.ProgressText, StringComparison.Ordinal);
        await f.RunAsync("testing.mutation.cancel");
        await run;
        Assert.Equal("Stopped.", results.Message);
        Assert.False(f.Shell.IsMutationTesting);
    }

    [AvaloniaFact]
    public async Task A_test_that_already_failed_is_said_with_the_results_and_on_what_only_it_runs()
    {
        await using var f = ShellFixture.Create();
        f.Window.Width = 1400;
        f.Window.Height = 900;
        var folder = await CreateSolutionAsync(f);
        var survived = MutationReport.Parse(await File.ReadAllTextAsync(s_report, TestContext.Current.CancellationToken)).Files[0].Mutants.First(m => m.Status == MutantStatus.Survived);
        UseStandIn(f, folder, log: ["[05:24:43 WRN] 1 tests are failing. Stryker will continue but outcome will be impacted.", $"[05:24:44 INF] Mutant {survived.Id} is only covered by failing tests."]);
        var results = f.Shell.MutationResults;

        await f.Shell.RunMutationTestsAsync(everything: true);
        await ShellFixture.PumpUntil(() => results.HasRows);

        Assert.StartsWith("Lib.Tests has tests that already fail (1)", results.Message, StringComparison.Ordinal);
        Assert.Equal((true, false), (results.IsWarning, results.IsFailure)); // no link to the output: the list needs the room
        Assert.StartsWith("Score 42", results.Summary, StringComparison.Ordinal);
        var row = Assert.Single(results.Rows, r => r.Mutant?.OnlyFailingTests == true);
        Assert.EndsWith("only failing tests run it", row.Detail, StringComparison.Ordinal);
        Assert.Equal("eye-off", row.Icon);
        results.Selected = row;
        Assert.StartsWith("Every test that runs this code already fails without the change", results.DetailsStatus, StringComparison.Ordinal);
        results.Selected = results.Rows.First(r => r.Mutant is { Status: MutantStatus.Survived, OnlyFailingTests: false });
        Assert.StartsWith("Every test still passes with this change", results.DetailsStatus, StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public async Task A_failed_run_says_what_the_tool_said()
    {
        await using var f = ShellFixture.Create();
        var folder = await CreateSolutionAsync(f);
        UseStandIn(f, folder, error: "[05:24:45 ERR] Failed to build the project.");

        await f.Shell.RunMutationTestsAsync(everything: true);

        Assert.Equal("Lib with Lib.Tests: Failed to build the project.", f.Shell.MutationResults.Message);
        Assert.True(f.Shell.MutationResults is { IsFailure: true, IsWarning: true });
        Assert.False(f.Shell.MutationResults.ShowsEmpty);
    }
}
