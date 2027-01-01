using System.Text.Json;
using Codalus.LanguageServices.Protocol;
using Codalus.Workbench.Mobile;
using Codalus.Workbench.Testing;

namespace Codalus.Workbench.Tests;

/// <summary>Mutation testing (M81): the report of a real Stryker.NET 5.2.0 run read, and a run's command line, failures and cancelling.</summary>
public sealed class MutationTestsTests
{
    private static readonly string s_report = File.ReadAllText(Path.Combine(ContainerToolsTests.RepoRoot, "tests", "Codalus.Workbench.Tests", "TestData", "Mutation", "stryker-5.2.0-report.json"));

    [Fact]
    public void The_report_has_the_score_and_every_mutant_with_its_code()
    {
        var report = MutationReport.Parse(s_report);

        var file = Assert.Single(report.Files);
        Assert.Equal("/src/Contoso/Lib/Discount.cs", file.Path);
        Assert.Equal(new MutationCounts(Detected: 3, Survived: 2, NoCoverage: 2), report.Counts);
        Assert.Equal(42.86, report.Counts.Score!.Value, 2); // what Stryker.NET itself said

        var survived = file.Mutants.First(m => m.Status == MutantStatus.Survived && m.Mutator == "Logical mutation");
        Assert.Equal(("Logical mutation", "total > 100 && member", "total > 100 || member"), (survived.Mutator, survived.Original, survived.Replacement));
        Assert.Equal((new Position(5, 12), new Position(5, 33)), (survived.Start, survived.End));
        Assert.Equal(["T.Members_pay_less"], survived.CoveredBy);
        Assert.True(survived.IsUndetected);
        Assert.Equal(["T.Members_pay_less"], file.Mutants.First(m => m.Status == MutantStatus.Killed).KilledBy);

        var ignored = file.Mutants.First(m => m.Status == MutantStatus.Ignored); // several lines of code
        Assert.StartsWith("{\n        if", ignored.Original, StringComparison.Ordinal);
        Assert.False(ignored.IsUndetected || ignored.IsDetected);
    }

    [Fact]
    public void A_report_of_nothing_has_no_score_and_a_file_that_isnt_one_says_so()
    {
        Assert.Null(MutationReport.Parse("""{ "schemaVersion": "2", "files": {} }""").Counts.Score);
        Assert.Throws<JsonException>(() => MutationReport.Parse("[]"));
        Assert.Throws<JsonException>(() => MutationReport.Parse("""{ "files": 1 }"""));
    }

    [Fact]
    public async Task A_run_is_one_process_in_the_test_projects_folder_and_leaves_nothing()
    {
        ToolCommand? ran = null;
        string? output = null;
        var lines = new List<string>();
        var tests = new MutationTests((command, onLine, _) =>
        {
            ran = command;
            output = command.Arguments[command.Arguments.ToList().IndexOf("--output") + 1];
            Directory.CreateDirectory(Path.Combine(output, "reports"));
            File.WriteAllText(Path.Combine(output, "reports", "mutation-report.json"), s_report);
            onLine!("\u001b[39;49m\u001b[30m[\u001b[39;49m05:24:44 INF] 5 total mutants will be tested\u001b[0m");
            return Task.FromResult(1); // under the project's own threshold
        });

        var project = Path.Combine(Path.GetTempPath(), "Contoso.Tests", "Contoso.Tests.csproj");
        var report = await tests.RunAsync(new("dotnet", ["tool", "run", "dotnet-stryker", "--"]), new(project, "/src/Contoso/Contoso.csproj", "develop", TestingPlatform: true), lines.Add, TestContext.Current.CancellationToken);

        Assert.Equal(3, report.Counts.Detected);
        Assert.Equal(Path.GetDirectoryName(project), ran!.WorkingDirectory);
        Assert.Equal(["tool", "run", "dotnet-stryker", "--", "--reporter", "json", "--output", output!, "--skip-version-check", "--project", "Contoso.csproj", "--since:develop", "--test-runner", "mtp"], ran.Arguments);
        Assert.Equal(["[05:24:44 INF] 5 total mutants will be tested"], lines);
        Assert.False(Directory.Exists(output));
    }

    [Fact]
    public async Task A_run_says_which_tests_failed_before_any_change_and_which_mutants_only_they_run()
    {
        // As Stryker.NET 5.2.0 writes it: on all code the report has the reason, on what changed only the log has.
        static string Mutant(string id, string reason) =>
            $$"""{ "id": "{{id}}", "mutatorName": "String mutation", "replacement": "\"\"", "status": "Survived", "statusReason": "{{reason}}", "location": { "start": { "line": {{id}}, "column": 1 }, "end": { "line": {{id}}, "column": 4 } } }""";
        var tests = new MutationTests((command, onLine, _) =>
        {
            var reports = Path.Combine(command.Arguments[command.Arguments.ToList().IndexOf("--output") + 1], "reports");
            Directory.CreateDirectory(reports);
            File.WriteAllText(Path.Combine(reports, "mutation-report.json"), $$"""{ "files": { "/src/Lib/A.cs": { "source": "", "mutants": [{{Mutant("1", "Only covered by already failing tests.")}}, {{Mutant("20", "Mutant changed compared to target commit")}}, {{Mutant("21", "Mutant changed compared to target commit")}}] } } }""");
            onLine!("[15:47:30 WRN] 2 tests are failing. Stryker will continue but outcome will be impacted.");
            onLine("[15:47:33 INF] Mutant 20 is only covered by failing tests.");
            return Task.FromResult(0);
        });

        var report = await tests.RunAsync(new("stryker", []), new("/src/T/T.csproj"), null, TestContext.Current.CancellationToken);

        Assert.Equal(2, report.FailingTests);
        Assert.Equal([("1", true), ("20", true), ("21", false)], Assert.Single(report.Files).Mutants.Select(m => (m.Id, m.OnlyFailingTests)));
        Assert.Equal(3, report.Counts.Survived); // the score stays what Stryker.NET says

        // Another test project whose tests pass says more about the same change.
        var store = new MutationStore();
        store.Begin(DateTimeOffset.UnixEpoch);
        store.Add("/src/Lib/Lib.csproj", report);
        store.Add("/src/Lib/Lib.csproj", new([new("/src/Lib/A.cs", [Assert.Single(report.Files).Mutants[0] with { OnlyFailingTests = false }])]));
        Assert.False(store.UndetectedIn("/src/Lib/A.cs")[0].OnlyFailingTests);
    }

    [Fact]
    public async Task A_run_without_a_report_says_what_the_tool_said_and_a_cancelled_one_is_cancelled()
    {
        var failing = new MutationTests((_, onLine, _) =>
        {
            onLine!("[05:24:44 INF] Analysis starting.");
            onLine("[05:24:45 ERR] No project found, check settings and ensure project file is not corrupted.");
            return Task.FromResult(1);
        });
        var failure = await Assert.ThrowsAsync<MutationRunException>(() => failing.RunAsync(new("stryker", []), new("/src/T/T.csproj"), null, TestContext.Current.CancellationToken));
        Assert.Equal("No project found, check settings and ensure project file is not corrupted.", failure.Message);

        // Code that doesn't build: the tool's own message is its command line and the start of the build's output.
        var broken = new MutationTests((_, onLine, _) =>
        {
            onLine!("[05:24:45 ERR] Initial build failed. Command was [dotnet build T.csproj] (in folder '/src/T/T.csproj'). Result:   Determining projects to restore...");
            return Task.FromResult(1);
        });
        failure = await Assert.ThrowsAsync<MutationRunException>(() => broken.RunAsync(new("stryker", []), new("/src/T/T.csproj"), null, TestContext.Current.CancellationToken));
        Assert.StartsWith("The project doesn't build", failure.Message, StringComparison.Ordinal);

        // Windows on Arm without an x64 .NET, as the tool writes it there (CI, run 52983100402).
        var emulated = new MutationTests((_, onLine, _) =>
        {
            onLine!("[05:24:45 ERR] TestDiscoverer: Test discovery failed for C:\\src\\T.dll: Test Discovery Error Message: Microsoft.VisualStudio.TestPlatform.ObjectModel.TestPlatformException: Could not find 'dotnet.exe' host for the 'X64' architecture.");
            return Task.FromResult(1);
        });
        failure = await Assert.ThrowsAsync<MutationRunException>(() => emulated.RunAsync(new("stryker", []), new("/src/T/T.csproj"), null, TestContext.Current.CancellationToken));
        Assert.Contains("Install the x64 runtime", failure.Message, StringComparison.Ordinal);

        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var stopped = new MutationTests((_, _, _) =>
        {
            cancel.Cancel();
            return Task.FromResult(137);
        });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => stopped.RunAsync(new("stryker", []), new("/src/T/T.csproj"), null, cancel.Token));
    }

    [Fact]
    public void Two_test_projects_results_of_a_project_are_one_and_the_best_counts()
    {
        var store = new MutationStore();
        var changes = 0;
        store.Changed += (_, _) => changes++;
        static MutationReport Report(params Mutant[] mutants) => new([new("/src/Lib/A.cs", mutants)]);
        static Mutant At(int line, MutantStatus status, params string[] by) => new(line + status.ToString(), "/src/Lib/A.cs", "Equality mutation", new(line, 0), new(line, 5), "a > b", "a < b", status, null) { CoveredBy = by };

        store.Begin(DateTimeOffset.UnixEpoch);
        store.Add("/src/Lib/Lib.csproj", Report(At(1, MutantStatus.NoCoverage), At(2, MutantStatus.Survived, "T.One"), At(3, MutantStatus.Survived)));
        store.Add("/src/Lib/Lib.csproj", Report(At(1, MutantStatus.Killed, "U.Two"), At(2, MutantStatus.Survived, "U.Two"), At(3, MutantStatus.NoCoverage)));

        var project = Assert.Single(store.Projects);
        Assert.Equal(("Lib", new MutationCounts(1, 2, 0)), (project.Name, project.Counts));
        Assert.Equal([2, 3], store.UndetectedIn("/src/Lib/A.cs").Select(m => m.Start.Line));
        Assert.Equal(["T.One", "U.Two"], store.UndetectedIn("/src/Lib/A.cs")[0].CoveredBy);
        Assert.Equal(3, changes);

        store.Begin(DateTimeOffset.UnixEpoch); // the next run's results replace them
        Assert.Empty(store.Projects);
        Assert.True(store.HasResults);
        store.Clear();
        Assert.False(store.HasResults);
    }

    [Fact]
    public void A_run_goes_over_each_test_project_with_each_project_it_references()
    {
        static string At(string relative) => Path.GetFullPath(Path.Combine(Path.GetTempPath(), "Contoso", relative));
        var (lib, web, libTests, webTests, fsharp) = (At("Lib/Lib.csproj"), At("Web/Web.csproj"), At("Lib/Tests/Lib.Tests.csproj"), At("Web.Tests/Web.Tests.csproj"), At("F/F.fsproj"));
        MutationProject[] projects =
        [
            new(lib, false, false, []),
            new(web, false, false, [lib]),
            new(fsharp, false, false, []),
            new(libTests, true, false, [lib, fsharp]),
            new(webTests, true, true, [web, lib, libTests]),
        ];
        IEnumerable<(string, string)> Pairs(string? scope, MutationBase? since) => MutationPlan.For(projects, scope, since).Select(r => (Path.GetFileName(r.TestProject), Path.GetFileName(r.Project!)));

        Assert.Equal([("Lib.Tests.csproj", "Lib.csproj"), ("Web.Tests.csproj", "Lib.csproj"), ("Web.Tests.csproj", "Web.csproj")], Pairs(null, null));
        Assert.Equal([("Lib.Tests.csproj", "Lib.csproj")], Pairs(libTests, null));
        Assert.Equal([("Web.Tests.csproj", "Web.csproj")], Pairs(web, null));

        // Only what changed: a project's own code, or its tests' (a test project inside the project's folder is its own).
        Assert.Equal([("Web.Tests.csproj", "Web.csproj")], Pairs(null, new("abc", "main", [At("Web/Pages/Home.cs"), At("Lib/readme.md")])));
        Assert.Equal([("Lib.Tests.csproj", "Lib.csproj")], Pairs(null, new("abc", "main", [At("Lib/Tests/LibTests.cs")])));
        Assert.Empty(Pairs(null, new("abc", null, [])));
        var run = Assert.Single(MutationPlan.For(projects, web, new("abc", "main", [At("Web/A.cs")])));
        Assert.Equal(("abc", true), (run.Since, run.TestingPlatform));
    }

    [Fact]
    public async Task Your_changes_are_those_since_the_branch_left_the_main_one()
    {
        var cancellation = TestContext.Current.CancellationToken;
        var root = Directory.CreateTempSubdirectory("codalus-mutation-git-").FullName;
        using var git = new Codalus.Workbench.Git.GitService(watch: false);
        async Task<string> Git(params string[] arguments) =>
            (await git.RunAsync(root, ["-c", "user.name=Contoso", "-c", "user.email=dev@contoso.com", "-c", "commit.gpgsign=false", .. arguments], cancellation)).Output.Trim();
        Task Write(string name) => File.WriteAllTextAsync(Path.Combine(root, name), name + Guid.NewGuid(), cancellation);
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "src"));
            Assert.Null(await MutationBase.FindAsync(git, root, cancellation)); // no repository

            await Git("init", "-q", "-b", "main");
            Assert.Null(await MutationBase.FindAsync(git, root, cancellation)); // no commit yet
            await Write("A.cs");
            await Git("add", ".");
            await Git("commit", "-q", "-m", "one");
            var first = await Git("rev-parse", "HEAD");
            await Write("A.cs");
            await Write("Nouveauté.cs");

            // On the main branch with no remote: what isn't committed, new files too.
            var since = await MutationBase.FindAsync(git, Path.Combine(root, "src"), cancellation);
            Assert.Equal((first, null), (since!.Commit, since.Name));
            Assert.Equal([Path.Combine(root, "A.cs"), Path.Combine(root, "Nouveauté.cs")], since.Changed.Order(StringComparer.Ordinal));

            // On a branch: its commits too, but not what the main branch got since.
            await Git("switch", "-q", "-c", "feature");
            await Git("add", ".");
            await Git("commit", "-q", "-m", "two");
            await Git("switch", "-q", "main");
            await Write("Other.cs");
            await Git("add", ".");
            await Git("commit", "-q", "-m", "three");
            await Git("switch", "-q", "feature");
            since = await MutationBase.FindAsync(git, root, cancellation);
            Assert.Equal((first, "main"), (since!.Commit, since.Name));
            Assert.Equal([Path.Combine(root, "A.cs"), Path.Combine(root, "Nouveauté.cs")], since.Changed.Order(StringComparer.Ordinal));
        }
        finally
        {
            foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
            {
                File.SetAttributes(file, FileAttributes.Normal); // git's objects are read-only: Windows wouldn't delete them
            }

            Directory.Delete(root, recursive: true);
        }
    }
}
