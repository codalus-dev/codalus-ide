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

        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var stopped = new MutationTests((_, _, _) =>
        {
            cancel.Cancel();
            return Task.FromResult(137);
        });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => stopped.RunAsync(new("stryker", []), new("/src/T/T.csproj"), null, cancel.Token));
    }
}
