using Avalonia.Controls;
using Codalus.LanguageServices.Protocol;
using Codalus.Projects.Protocol;
using Codalus.Shell.Infrastructure;
using Codalus.Shell.ViewModels;
using Codalus.Workbench.Localization;
using Codalus.Workbench.Mobile;
using Codalus.Workbench.StatusBar;
using Codalus.Workbench.Testing;

namespace Codalus.Shell;

/// <summary>
/// Mutation testing (M81, ADR 0164): Stryker.NET, the user's own .NET tool, changes the code a bit at a time and runs the
/// tests; a change that no test notices is shown. A run checks what the current branch changed, or everything on request:
/// one process for each test project and project it tests, one after the other.
/// </summary>
public sealed partial class ShellHost
{
    private const string MutationStatusItem = "codalus.mutationTests";

    private CancellationTokenSource? _mutationRun;

    /// <summary>Runs the tool (tests: a stand-in).</summary>
    internal ToolProcessRunner MutationToolRunner { get; set; } = ToolProcess.RunAsync;

    /// <summary>The solution's and the user's .NET tools (tests: described ones).</summary>
    internal Func<CancellationToken, Task<ToolsResult>>? MutationTools { get; set; }

    public MutationStore Mutations { get; } = new();

    public MutationResultsViewModel MutationResults { get; private set; } = null!;

    public bool IsMutationTesting => _mutationRun is not null;

    private Workbench.Output.OutputChannel MutationChannel => Workbench.Output.GetOrCreate("codalus.mutationTests", "Mutation Tests");

    private void InitializeMutationTesting()
    {
        MutationResults = new MutationResultsViewModel(this);
        Mutations.Changed += (_, _) => Ui.Post(() => Workbench.Context.Set("mutationResultsAvailable", Mutations.HasResults));
        Solutions.SolutionChanged += (_, _) => Ui.Post(() =>
        {
            if (Solutions.Solution is null)
            {
                CancelMutationTests();
                Mutations.Clear();
            }
        });
    }

    /// <summary>
    /// Runs mutation tests on what the branch changed, or on <paramref name="everything"/>; the project selected in Solution
    /// Explorer, when it has the focus, or all of them.
    /// </summary>
    public Task RunMutationTestsAsync(bool everything) =>
        RunMutationTestsAsync(everything, LastFocusedView == SolutionExplorerViewModel.ToolWindowId ? SelectedProjectPath() : null);

    public async Task RunMutationTestsAsync(bool everything, string? project)
    {
        if (!RequireTrustedSolution(Localizer.Get("msg.mutation.feature", "Mutation testing")))
        {
            return;
        }

        if (IsMutationTesting)
        {
            StatusBar.ShowMessage(Localizer.Get("msg.mutation.alreadyRunning", "Mutation tests are already running."), TimeSpan.FromSeconds(4));
            return;
        }

        using var run = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _mutationRun = run;
        Workbench.Context.Set("mutationTestsRunning", true);
        MutationResults.Begin();
        Layout.ShowToolWindow(MutationResultsViewModel.ToolWindowId, focus: false);
        try
        {
            await SaveBeforeTestBuildAsync().ConfigureAwait(true);
            await RunMutationTestsCoreAsync(everything, project, run.Token).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            MutationResults.End(Localizer.Get("msg.mutation.stopped", "Stopped."));
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or Rpc.JsonRpcRemoteException or Rpc.JsonRpcConnectionLostException or Codalus.Workbench.Git.GitException)
        {
            MutationChannel.AppendLine(ex.Message);
            MutationResults.End(Localizer.Format("msg.mutation.couldNotRun", "Mutation tests could not run: {0}", ex.Message), failed: true);
        }
        finally
        {
            _mutationRun = null;
            Workbench.Context.Set("mutationTestsRunning", false);
            Workbench.StatusBar.Remove(MutationStatusItem);
        }
    }

    public void CancelMutationTests() => _mutationRun?.Cancel();

    private async Task RunMutationTestsCoreAsync(bool everything, string? project, CancellationToken cancellationToken)
    {
        MutationResults.Progress(Localizer.Get("msg.mutation.preparing", "Looking for the tests and what changed…"));
        var projects = Solutions.Projects.Values.Select(p => new MutationProject(
            p.Path, p.IsTestProject, p.TestPlatform == TestPlatforms.Mtp, [.. p.References.Where(r => r.Kind == ReferenceKinds.Project).Select(r => r.Path).OfType<string>()])).ToList();
        if (MutationPlan.For(projects, project, since: null).Count == 0)
        {
            MutationResults.End(project is null
                ? Localizer.Get("msg.mutation.noTests", "No test project here references a C# project, so there is nothing to check.")
                : Localizer.Format("msg.mutation.noTestsOfProject", "No test project references {0}, so there is nothing to check.", Path.GetFileNameWithoutExtension(project)));
            return;
        }

        MutationBase? since = null;
        if (!everything)
        {
            since = await MutationBase.FindAsync(Git, Solutions.Solution!.Directory, cancellationToken).ConfigureAwait(true);
            if (since is null)
            {
                MutationResults.End(Localizer.Get("msg.mutation.noRepository", "What changed can't be told: the solution is in no Git repository, or in one without a commit. Run on all code instead."), offerAll: true);
                return;
            }
        }

        var runs = MutationPlan.For(projects, project, since);
        if (runs.Count == 0)
        {
            MutationResults.End(since!.Name is { } branch
                ? Localizer.Format("msg.mutation.nothingChangedSince", "No tested C# code changed since {0}. Run on all code to check the rest.", branch)
                : Localizer.Get("msg.mutation.nothingChanged", "No tested C# code changed since the last commit. Run on all code to check the rest."), offerAll: true);
            return;
        }

        if (await MutationToolAsync(cancellationToken).ConfigureAwait(true) is not { } tool)
        {
            MutationResults.End(Localizer.Get("msg.mutation.needsStryker", "Mutation tests need Stryker.NET. Run them again to install it."));
            return;
        }

        var scope = since switch
        {
            null => Localizer.Get("msg.mutation.allCode", "all code"),
            { Name: { } name } => Localizer.Format("msg.mutation.changesSince", "changes since {0}", name),
            _ => Localizer.Get("msg.mutation.uncommitted", "changes since the last commit"),
        };
        MutationChannel.Clear();
        MutationResults.Scope(scope);
        Mutations.Begin(DateTimeOffset.Now);
        var tests = new MutationTests(MutationToolRunner);
        List<string> warnings = [];
        for (var i = 0; i < runs.Count; i++)
        {
            var request = runs[i];
            var (code, by) = (Path.GetFileNameWithoutExtension(request.Project!), Path.GetFileNameWithoutExtension(request.TestProject));
            var text = runs.Count == 1
                ? Localizer.Format("msg.mutation.running", "Checking {0} with {1}…", code, by)
                : Localizer.Format("msg.mutation.runningOf", "Checking {0} with {1} ({2} of {3})…", code, by, i + 1, runs.Count);
            MutationResults.Progress(text);
            Workbench.StatusBar.Set(new StatusBarItem(MutationStatusItem, text, StatusBarAlignment.Left, 40, "shell")
            {
                Tooltip = Localizer.Get("msg.mutation.stopTooltip", "Stop the mutation tests"),
                Command = "testing.mutation.cancel",
            });
            MutationChannel.AppendLine($"> {request.TestProject} ({code})");
            try
            {
                var report = await tests.RunAsync(tool, request, MutationChannel.AppendLine, cancellationToken).ConfigureAwait(true);
                Mutations.Add(request.Project!, report);
                if (report.FailingTests > 0)
                {
                    warnings.Add(Localizer.Format("msg.mutation.failingTests", "{0} has tests that already fail, without any change ({1}). What only they check counts as not noticed, so the score may be too low. Fix them, then run the mutation tests again.", by, report.FailingTests));
                }
            }
            catch (MutationRunException ex)
            {
                // The others may still run: a project the tool can't build doesn't cost their results.
                MutationChannel.AppendLine(ex.Message);
                warnings.Add(Localizer.Format("msg.mutation.runFailed", "{0} with {1}: {2}", code, by, ex.Message));
            }
        }

        MutationResults.End(warnings.Count > 0 ? string.Join(Environment.NewLine, warnings.Distinct()) : null, failed: warnings.Count > 0);
    }

    /// <summary>
    /// The solution's local tool, else the user's global one; else it's installed as a local tool once the user agrees, as
    /// for <c>dotnet ef</c>. Null: they didn't.
    /// </summary>
    private async Task<ToolCommand?> MutationToolAsync(CancellationToken cancellationToken)
    {
        static bool Is(DotnetToolInfo tool) => tool.Id.Equals(MutationTests.Package, StringComparison.OrdinalIgnoreCase);
        var local = new ToolCommand("dotnet", ["tool", "run", MutationTests.Package, "--"]);
        var tools = await (MutationTools?.Invoke(cancellationToken) ?? Packages.ToolsAsync(cancellationToken)).ConfigureAwait(true);
        if (tools.Local.Any(Is))
        {
            MutationResults.Progress(Localizer.Get("msg.entityFramework.restoringTheNetTools", "Restoring the .NET tools…"));
            await RunToolActionAsync(new ToolCommandParams(ToolActions.Restore), cancellationToken).ConfigureAwait(true);
            return local;
        }

        if (tools.Global.Any(Is))
        {
            return new ToolCommand(MutationTests.Package, []);
        }

        if (!await Dialogs.ConfirmAsync(
            Localizer.Get("msg.mutation.installStryker", "Install Stryker.NET"),
            Localizer.Get("msg.mutation.installStrykerQuestion", "Mutation tests run with Stryker.NET (dotnet-stryker, Apache-2.0). Install it as a local tool of this solution (a tool manifest in .config/dotnet-tools.json)? It is downloaded from your NuGet sources."),
            Localizer.Get("msg.entityFramework.install", "Install")).ConfigureAwait(true))
        {
            return null;
        }

        MutationResults.Progress(Localizer.Get("msg.mutation.installing", "Installing Stryker.NET…"));
        if (tools.Manifest is null)
        {
            await RunToolActionAsync(new ToolCommandParams(ToolActions.CreateManifest), cancellationToken).ConfigureAwait(true);
        }

        await RunToolActionAsync(new ToolCommandParams(ToolActions.Install, MutationTests.Package), cancellationToken).ConfigureAwait(true);
        return local;
    }

    /// <summary>Changes the solution's tools (tests: a stand-in).</summary>
    internal Func<ToolCommandParams, CancellationToken, Task<ToolCommandResult>>? MutationToolAction { get; set; }

    private async Task RunToolActionAsync(ToolCommandParams action, CancellationToken cancellationToken)
    {
        var result = await (MutationToolAction?.Invoke(action, cancellationToken) ?? Packages.RunToolCommandAsync(action, cancellationToken)).ConfigureAwait(true);
        MutationChannel.AppendLine(result.Output);
        if (!result.Succeeded)
        {
            throw new InvalidOperationException(result.Output.Trim());
        }
    }

    public void ShowMutationOutput() => Workbench.Output.Show(MutationChannel);

    /// <summary>Goes to a mutant's code.</summary>
    public Task OpenMutantAsync(Mutant mutant) => OpenFileAsync(mutant.Path, preview: true, mutant.Start);

    /// <summary>The file as it is next to the file with the mutant's change.</summary>
    public async Task ShowMutantChangeAsync(Mutant mutant)
    {
        var text = (_models.Values.FirstOrDefault(m => string.Equals(m.Path, mutant.Path, StringComparison.OrdinalIgnoreCase))?.Text.Text)
            ?? await File.ReadAllTextAsync(mutant.Path, _lifetime.Token).ConfigureAwait(true);
        if (mutant.ApplyTo(text) is not { } changed)
        {
            StatusBar.ShowMessage(Localizer.Get("msg.mutation.codeChanged", "The code changed since the run. Run the mutation tests again."), TimeSpan.FromSeconds(5));
            return;
        }

        await OpenTextDiffAsync(
            mutant.Path,
            Localizer.Get("msg.mutation.yourCode", "Your code"),
            text,
            Localizer.Get("msg.mutation.withChange", "With the change"),
            changed).ConfigureAwait(true);
    }

    /// <summary>The editor margin's menu: what to do with the line's change, or with each of its changes.</summary>
    void Editor.IEditorServices.ShowMutantMenu(IReadOnlyList<Mutant> mutants, Control anchor)
    {
        var menu = new ContextMenu();
        foreach (var mutant in mutants)
        {
            var items = menu.Items;
            if (mutants.Count > 1)
            {
                var change = MutationResultsViewModel.Describe(mutant);
                var entry = Controls.MenuEntry.Create(change, null);
                entry.Header = Controls.MenuEntry.Header(change, null); // not a header with access keys: code has underscores
                menu.Items.Add(entry);
                items = entry.Items;
            }

            if (mutant.Replacement is not null)
            {
                items.Add(Controls.MenuEntry.Create(Localizer.Get("mutationResults.showChange", "Show the Change"), "compare", click: () => _ = ShowMutantChangeAsync(mutant)));
            }

            if (mutant.CoveredBy.Count > 0)
            {
                items.Add(Controls.MenuEntry.Create(Localizer.Get("mutationResults.runTests", "Run These Tests"), "play", click: () => _ = RunMutantTestsAsync(mutant)));
            }

            items.Add(Controls.MenuEntry.Create(Localizer.Get("mutationResults.showInResults", "Show in Mutation Results"), "shield", click: () => ShowInMutationResults(mutant)));
        }

        menu.Open(anchor);
    }

    internal void ShowInMutationResults(Mutant mutant)
    {
        Layout.ShowToolWindow(MutationResultsViewModel.ToolWindowId);
        MutationResults.Reveal(mutant);
    }

    /// <summary>The Test Explorer's tests that run a mutant's code, by the names the tool gives.</summary>
    internal IReadOnlyList<TestNode> TestsOf(Mutant mutant) => mutant.CoveredBy.Count == 0 ? [] : Tests.Read(roots =>
    {
        var index = TestNames.Index(roots.SelectMany(r => r.Leaves()));
        return mutant.CoveredBy.SelectMany(name => index.Matches(name, null)).Distinct().ToList();
    });

    public Task RunMutantTestsAsync(Mutant mutant)
    {
        if (TestsOf(mutant) is { Count: > 0 } tests)
        {
            return RunTestsAsync(TestRunKind.Run, [.. tests.Select(t => t.Key)]);
        }

        StatusBar.ShowMessage(Localizer.Get("msg.mutation.testsNotFound", "The Test Explorer doesn't list these tests yet. Build the solution first."), TimeSpan.FromSeconds(5));
        return Task.CompletedTask;
    }
}
