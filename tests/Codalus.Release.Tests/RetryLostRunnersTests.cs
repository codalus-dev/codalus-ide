using System.Diagnostics;
using System.Globalization;
using System.Reflection;

namespace Codalus.Release.Tests;

/// <summary>
/// eng/retry-lost-runners.sh, which re-runs the pipeline jobs that GitHub never gave a runner, against a stand-in gh. A job
/// that ran and failed must never be re-run by it.
/// </summary>
public sealed class RetryLostRunnersTests : IDisposable
{
    private const string NoRunner = "The job was not acquired by Runner of type hosted even after multiple attempts";

    private static readonly DateTimeOffset s_now = new(2026, 12, 23, 5, 41, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Repo =>
        typeof(RetryLostRunnersTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().Single(a => a.Key == "CodalusRepoRoot").Value!;

    private readonly string _dir = Directory.CreateTempSubdirectory("codalus-retry-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Fact]
    public async Task A_run_whose_only_failure_is_a_missing_runner_is_run_again()
    {
        Runs(Run(1));
        Jobs(1, Passed, Lost(11), Skipped, Ci);
        Annotation(11, NoRunner);

        Assert.Equal(["1"], await RetriedAsync());
        Assert.True(Pending());
    }

    [Theory]
    [InlineData(20, "completed", 1, true)] // too early for its next try
    [InlineData(20, "in_progress", 2, true)] // on a later attempt, whose end raises no event
    [InlineData(20, "in_progress", 1, false)] // a first attempt's end starts the workflow itself
    [InlineData(60, "completed", 6, false)] // its attempts are used up
    public async Task The_workflow_looks_again_while_a_run_waits_for_a_runner(int endedMinutesAgo, string status, int attempt, bool pending)
    {
        Runs(Run(1, status: status, endedMinutesAgo: endedMinutesAgo, attempt: attempt));
        Jobs(1, Lost(11));
        Annotation(11, NoRunner);

        Assert.Empty(await RetriedAsync());
        Assert.Equal(pending, Pending());
    }

    [Fact]
    public async Task A_dry_run_only_says_so()
    {
        Runs(Run(1));
        Jobs(1, Lost(11));
        Annotation(11, NoRunner);

        var (output, retried) = await RunAsync("--dry-run");

        Assert.Empty(retried);
        Assert.Contains("Would re-run run 1", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_run_with_a_job_that_ran_and_failed_is_left_alone()
    {
        Runs(Run(1));
        Jobs(1, Lost(11), """{ "id": 12, "name": "smoke", "conclusion": "failure", "runner_name": "runner 7", "steps": [{}] }""");
        Annotation(11, NoRunner);

        Assert.Empty(await RetriedAsync());
        Assert.False(Pending());
    }

    [Fact]
    public async Task A_queued_job_that_something_else_cancelled_is_left_alone()
    {
        Runs(Run(1));
        Jobs(1, Lost(11), Lost(12));
        Annotation(11, NoRunner);
        Annotation(12, "Canceling since a higher priority waiting request exists");

        Assert.Empty(await RetriedAsync());
    }

    [Theory]
    [InlineData(20, 1)] // it ended just now: the next hour's turn
    [InlineData(13 * 60, 1)] // a day's old failure isn't started again
    [InlineData(60, 6)] // the last attempt
    public async Task A_run_is_retried_about_an_hour_apart_and_not_forever(int endedMinutesAgo, int attempt)
    {
        Runs(Run(1, endedMinutesAgo: endedMinutesAgo, attempt: attempt));
        Jobs(1, Lost(11));
        Annotation(11, NoRunner);

        Assert.Empty(await RetriedAsync());
    }

    [Fact]
    public async Task An_older_run_never_replaces_its_branchs_newer_one()
    {
        // Run 3 is a fork's pull request from a branch that is also called develop: it isn't develop's newest run.
        Runs(
            Run(3, status: "in_progress", kind: "pull_request", owner: "someone", createdMinutesAgo: 10),
            Run(2, status: "in_progress", createdMinutesAgo: 30),
            Run(1, createdMinutesAgo: 300));
        Jobs(1, Lost(11));
        Annotation(11, NoRunner);

        Assert.Empty(await RetriedAsync());

        Runs(Run(3, status: "in_progress", kind: "pull_request", owner: "someone", createdMinutesAgo: 10), Run(1, createdMinutesAgo: 300));

        Assert.Equal(["1"], await RetriedAsync());
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(0, false)]
    public async Task A_pull_requests_run_is_retried_while_it_is_open(int open, bool retried)
    {
        Runs(Run(1, kind: "pull_request", branch: "fix"));
        Jobs(1, Lost(11));
        Annotation(11, NoRunner);
        File.WriteAllText(Path.Combine(_dir, "open"), open.ToString(CultureInfo.InvariantCulture));

        Assert.Equal(retried ? ["1"] : [], await RetriedAsync());
    }

    private const string Passed = """{ "id": 10, "name": "test", "conclusion": "success", "runner_name": "runner 1", "steps": [{}] }""";
    private const string Skipped = """{ "id": 13, "name": "publish", "conclusion": "skipped", "runner_name": null, "steps": [] }""";
    private const string Ci = """{ "id": 14, "name": "ci", "conclusion": "failure", "runner_name": "runner 2", "steps": [{}] }""";

    private static string Lost(int id) =>
        $$"""{ "id": {{id}}, "name": "packages (macos-latest, osx-arm64)", "conclusion": "cancelled", "runner_name": "", "steps": [] }""";

    private static string Run(
        int id, string status = "completed", string kind = "schedule", string branch = "develop", string owner = "codalus-dev",
        int endedMinutesAgo = 60, int createdMinutesAgo = 240, int attempt = 1) =>
        $$"""
        { "id": {{id}}, "status": "{{status}}", "conclusion": {{(status == "completed" ? "\"failure\"" : "null")}}, "event": "{{kind}}",
          "head_branch": "{{branch}}", "head_repository": { "full_name": "{{owner}}/codalus-ide", "owner": { "login": "{{owner}}" } },
          "run_attempt": {{attempt}}, "created_at": "{{Ago(createdMinutesAgo)}}", "updated_at": "{{Ago(endedMinutesAgo)}}" }
        """;

    private static string Ago(int minutes) => s_now.AddMinutes(-minutes).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    private void Runs(params string[] runs) =>
        File.WriteAllText(Path.Combine(_dir, "runs"), $$"""{ "workflow_runs": [{{string.Join(",", runs)}}] }""");

    private void Jobs(int run, params string[] jobs) =>
        File.WriteAllText(Path.Combine(_dir, $"jobs-{run}"), $$"""{ "jobs": [{{string.Join(",", jobs)}}] }""");

    private void Annotation(int job, string message) =>
        File.WriteAllText(Path.Combine(_dir, $"annotations-{job}"), $$"""[{ "message": "{{message}}" }]""");

    /// <summary>What the last run of the script told the workflow.</summary>
    private bool Pending() => File.ReadAllLines(Path.Combine(_dir, "output"))[^1] switch
    {
        "pending=true" => true,
        "pending=false" => false,
        var other => throw new InvalidOperationException(other),
    };

    private async Task<string[]> RetriedAsync() => (await RunAsync()).Retried;

    private async Task<(string Output, string[] Retried)> RunAsync(params string[] arguments)
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("The script runs on Linux.");
            return default;
        }

        var gh = Path.Combine(_dir, "gh");
        await File.WriteAllTextAsync(gh, """
            #!/usr/bin/env bash
            all="$*"
            case "$all" in
              *rerun-failed-jobs*) run="${all%/rerun-failed-jobs*}"; echo "${run##*/}" >> "$STAND_IN/retried" ;;
              *workflows/pipeline.yml/runs*) cat "$STAND_IN/runs" ;;
              */jobs\?*) run="${all%/jobs*}"; cat "$STAND_IN/jobs-${run##*/}" ;;
              */annotations) job="${all%/annotations}"; cat "$STAND_IN/annotations-${job##*/}" ;;
              */pulls*) cat "$STAND_IN/open" ;;
              *) echo "unexpected: $all" >&2; exit 1 ;;
            esac
            """, Ct);
        File.SetUnixFileMode(gh, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var start = new ProcessStartInfo("bash", [Path.Combine(Repo, "eng", "retry-lost-runners.sh"), .. arguments])
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            Environment =
            {
                ["PATH"] = _dir + ":" + Environment.GetEnvironmentVariable("PATH"),
                ["STAND_IN"] = _dir,
                ["CODALUS_RETRY_NOW"] = s_now.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture),
                ["CODALUS_RETRY_PAUSE"] = "0",
                ["GITHUB_STEP_SUMMARY"] = "",
                ["GITHUB_OUTPUT"] = Path.Combine(_dir, "output"),
            },
        };
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync(Ct);
        var error = process.StandardError.ReadToEndAsync(Ct);
        await process.WaitForExitAsync(Ct);
        var text = await output + await error;
        Assert.True(process.ExitCode == 0, text);
        var retried = Path.Combine(_dir, "retried");
        return (text, File.Exists(retried) ? await File.ReadAllLinesAsync(retried, Ct) : []);
    }
}
