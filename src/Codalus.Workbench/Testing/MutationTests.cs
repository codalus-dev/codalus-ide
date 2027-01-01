using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Codalus.Workbench.Localization;
using Codalus.Workbench.Mobile;

namespace Codalus.Workbench.Testing;

/// <summary>What a mutation run checks.</summary>
/// <param name="TestProject">The test project's file.</param>
/// <param name="Project">The file of the project whose code is changed, when the test project references several.</param>
/// <param name="Since">The commit or branch to compare with: only files changed since are checked (uncommitted and new ones too). Null: the whole project.</param>
/// <param name="TestingPlatform">Whether the tests run on Microsoft.Testing.Platform instead of VSTest.</param>
public sealed record MutationRunRequest(string TestProject, string? Project = null, string? Since = null, bool TestingPlatform = false);

/// <summary>A run that ended without a report, with what the tool said.</summary>
public sealed class MutationRunException(string message) : Exception(message);

/// <summary>
/// Mutation testing (M81) with Stryker.NET (Apache-2.0), the user's own .NET tool: one process per run, its reports in a
/// folder of the run's own, outside the project. It copies nothing and changes no source file: it compiles the changed
/// code into the tests' output folder. Which tool runs is the caller's question (a tool manifest's, a global one).
/// </summary>
public sealed partial class MutationTests(ToolProcessRunner run)
{
    public const string Package = "dotnet-stryker";

    /// <summary>The arguments after the tool's name.</summary>
    public static IReadOnlyList<string> Arguments(MutationRunRequest request, string output)
    {
        List<string> arguments = ["--reporter", "json", "--output", output, "--skip-version-check"];
        if (request.Project is { } project)
        {
            arguments.AddRange(["--project", Path.GetFileName(project)]);
        }

        if (request.Since is { } since)
        {
            arguments.Add("--since:" + since); // its value is optional: only the colon form carries one
        }

        if (request.TestingPlatform)
        {
            arguments.AddRange(["--test-runner", "mtp"]);
        }

        return arguments;
    }

    /// <summary>Runs the tool in the test project's folder and reads its report; each line it writes goes to <paramref name="onLine"/>, without colors.</summary>
    /// <param name="tool">The program and its first arguments: <c>dotnet tool run dotnet-stryker --</c>, or the tool itself.</param>
    /// <exception cref="MutationRunException">It ended without a report.</exception>
    public async Task<MutationReport> RunAsync(ToolCommand tool, MutationRunRequest request, Action<string>? onLine, CancellationToken cancellationToken)
    {
        var output = Directory.CreateTempSubdirectory("codalus-mutation-").FullName;
        try
        {
            var problems = new List<string>();
            var failing = 0;
            var onlyFailingTests = new HashSet<string>(StringComparer.Ordinal);
            var exit = await run(
                tool with { Arguments = [.. tool.Arguments, .. Arguments(request, output)], WorkingDirectory = Path.GetDirectoryName(request.TestProject) },
                line =>
                {
                    var text = Colors().Replace(line, string.Empty);
                    if (Problem().Match(text) is { Success: true } problem)
                    {
                        problems.Add(problem.Groups[1].Value);
                    }
                    else if (FailingTests().Match(text) is { Success: true } tests)
                    {
                        failing = int.Parse(tests.Groups[1].ValueSpan, CultureInfo.InvariantCulture);
                    }
                    else if (OnlyFailingTests().Match(text) is { Success: true } mutant)
                    {
                        onlyFailingTests.Add(mutant.Groups[1].Value);
                    }

                    onLine?.Invoke(text);
                },
                cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();

            // The exit code isn't the answer: a score under the project's own threshold fails the tool, with a report.
            var report = Path.Combine(output, "reports", "mutation-report.json");
            if (!File.Exists(report))
            {
                throw new MutationRunException(
                    problems.Any(p => p.StartsWith("Initial build failed", StringComparison.Ordinal)) ? Localizer.Get("msg.mutation.buildFailed", "The project doesn't build, so its code can't be checked. The output has the errors.")
                    : problems.Any(NeedsX64Runtime) ? Localizer.Get("msg.mutation.needsX64", "Stryker.NET runs these tests as x64 on Windows on Arm, and this computer has no x64 .NET. Install the x64 runtime of the .NET version the tests use, or move the tests to Microsoft.Testing.Platform.")
                    : problems.Count > 0 ? string.Join(Environment.NewLine, problems)
                    : Localizer.Format("msg.mutation.noReport", "Stryker.NET ended with exit code {0} and wrote no report.", exit));
            }

            try
            {
                return MutationReport.Parse(await File.ReadAllTextAsync(report, cancellationToken).ConfigureAwait(false), onlyFailingTests) with { FailingTests = failing };
            }
            catch (JsonException ex)
            {
                throw new MutationRunException(Localizer.Format("msg.mutation.reportUnreadable", "Stryker.NET's report can't be read: {0}", ex.Message));
            }
        }
        finally
        {
            try
            {
                Directory.Delete(output, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // A process that's still ending holds it: the system's temp folder is cleaned by itself.
            }
        }
    }

    /// <summary>
    /// On Windows on Arm, Stryker.NET runs VSTest projects through <c>vstest.console.exe</c>, a .NET Framework program that
    /// runs as x64 there, and VSTest then wants a test host of its own architecture. Neither has an option that reaches
    /// the tests' discovery, so the x64 runtime is needed (Windows on Arm CI, run 52983100402).
    /// </summary>
    private static bool NeedsX64Runtime(string problem) =>
        problem.Contains("host for the 'X64' architecture", StringComparison.OrdinalIgnoreCase);

    [GeneratedRegex(@"\x1b(\[[0-9;?]*[A-Za-z]|\][^\x07\x1b]*(\x07|\x1b\\))")]
    private static partial Regex Colors();

    /// <summary><c>[05:22:56 ERR] …</c>, as its log writes errors.</summary>
    [GeneratedRegex(@"^\[\d\d:\d\d:\d\d (?:ERR|FTL)\] (.+)$")]
    private static partial Regex Problem();

    /// <summary>Tests that fail before any change. It's nowhere in the report.</summary>
    [GeneratedRegex(@"^\[\d\d:\d\d:\d\d WRN\] (\d{1,9}) tests are failing\.")]
    private static partial Regex FailingTests();

    [GeneratedRegex(@"^\[\d\d:\d\d:\d\d INF\] Mutant (\d+) is only covered by failing tests\.")]
    private static partial Regex OnlyFailingTests();
}
