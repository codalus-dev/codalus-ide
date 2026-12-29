using System.Diagnostics;
using System.Reflection;
using Codalus.Tests;

namespace Codalus.Release.Tests;

/// <summary>
/// Notarization on macOS (eng/packaging/macos): notarize.sh, and vpk-bin/xcrun, which hands it the one call vpk makes
/// for the app. Apple's service is a stand-in xcrun that answers what the test says, so nothing is uploaded.
/// </summary>
public sealed class NotarizeTests : IDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string MacPackaging => Path.Combine(
        typeof(NotarizeTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().Single(a => a.Key == "CodalusRepoRoot").Value!,
        "eng", "packaging", "macos");

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "codalus notarize-" + Guid.NewGuid().ToString("N"));

    public NotarizeTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_dir, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>Runs vpk's own call (OsxBuildTools.Notarize) with vpk-bin first on the PATH, as eng/package.sh does.</summary>
    private Task<(int Exit, string Output, string Error, string[] Calls)> NotarizeAsVpkAsync(params string[] answers) =>
        RunAsync(answers, "notarytool", "submit", "-f", "json", "--wait", "--keychain-profile", "codalus notary", "--keychain", "/keys/build.keychain",
            "/tmp/Codalus IDE.zip");

    /// <summary>
    /// <paramref name="answers"/> are what the status requests get in turn: a status, or "timeout" for a request that
    /// fails; the last one repeats.
    /// </summary>
    private async Task<(int Exit, string Output, string Error, string[] Calls)> RunAsync(string[] answers, params string[] arguments)
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("The scripts run on macOS.");
            return default;
        }

        await File.WriteAllLinesAsync(Path.Combine(_dir, "answers"), answers, Ct);
        StandIn("xcrun", """
            #!/usr/bin/env bash
            echo "$*" >> "$STAND_IN/calls"
            case "$2" in
              submit) echo '{"id":"20d251ed","message":"Successfully uploaded file"}' ;;
              wait) [ "$(head -1 "$STAND_IN/answers")" != timeout ] || { echo "The request timed out." >&2; exit 1; } ;;
              info)
                answer="$(head -1 "$STAND_IN/answers")"
                [ "$(wc -l < "$STAND_IN/answers")" -le 1 ] || { tail -n +2 "$STAND_IN/answers" > "$STAND_IN/rest"; mv "$STAND_IN/rest" "$STAND_IN/answers"; }
                [ "$answer" != timeout ] || { echo "The request timed out." >&2; exit 1; }
                echo "{\"id\":\"20d251ed\",\"status\":\"$answer\"}" ;;
              log) echo "the log of $3" ;;
              *) echo "the real xcrun: $*" ;;
            esac
            """);
        // plutil -extract <key> raw -o - <file>, and no waiting between two requests.
        StandIn("plutil", """
            #!/usr/bin/env bash
            sed -E "s/.*\"$2\":\"([^\"]*)\".*/\1/" "$6"
            """);
        StandIn("sleep", "#!/usr/bin/env bash\n");

        var start = new ProcessStartInfo("bash", [Path.Combine(MacPackaging, "vpk-bin", "xcrun"), .. arguments])
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            Environment =
            {
                ["PATH"] = Path.Combine(MacPackaging, "vpk-bin") + ":" + _dir + ":" + Environment.GetEnvironmentVariable("PATH"),
                ["STAND_IN"] = _dir,
            },
        };
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync(Ct);
        var error = process.StandardError.ReadToEndAsync(Ct);
        await process.WaitForExitAsync(Ct);
        return (process.ExitCode, await output, await error, await File.ReadAllLinesAsync(Path.Combine(_dir, "calls"), Ct));
    }

    private void StandIn(string name, string script) => StandInScript.Write(Path.Combine(_dir, name), script);

    [Fact]
    public async Task A_status_request_that_times_out_asks_again_about_the_same_submission()
    {
        // The nightly of 2026-12-29 (run 52470883226): one poll of the app's submission timed out, and nothing was released.
        var (exit, output, error, calls) = await NotarizeAsVpkAsync("timeout", "In Progress", "Accepted");

        Assert.True(exit == 0, error);
        // vpk parses stdout as one JSON object and goes on when its status is Accepted.
        Assert.Equal("""{"id":"20d251ed","status":"Accepted"}""", output.Trim());
        var submit = Assert.Single(calls, c => c.StartsWith("notarytool submit", StringComparison.Ordinal));
        Assert.Equal("notarytool submit /tmp/Codalus IDE.zip --keychain-profile codalus notary --keychain /keys/build.keychain --output-format json", submit);
        Assert.Equal(3, calls.Count(c => c.StartsWith("notarytool wait 20d251ed", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task A_rejected_app_fails_with_Apples_log()
    {
        var (exit, output, error, calls) = await NotarizeAsVpkAsync("Invalid");

        Assert.Equal(1, exit);
        Assert.Contains("\"status\":\"Invalid\"", output, StringComparison.Ordinal);
        Assert.Contains("the log of 20d251ed", error, StringComparison.Ordinal);
        Assert.Single(calls, c => c.StartsWith("notarytool wait", StringComparison.Ordinal));
    }

    [Fact]
    public async Task No_verdict_in_five_waits_fails()
    {
        var (exit, _, error, calls) = await NotarizeAsVpkAsync("timeout");

        Assert.Equal(1, exit);
        Assert.Contains("no verdict for submission 20d251ed", error, StringComparison.Ordinal);
        Assert.Equal(5, calls.Count(c => c.StartsWith("notarytool wait", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task Every_other_call_is_the_real_xcruns()
    {
        var (exit, output, _, calls) = await RunAsync(["Accepted"], "stapler", "staple", "/tmp/Codalus IDE.app");

        Assert.Equal(0, exit);
        Assert.Equal("the real xcrun: stapler staple /tmp/Codalus IDE.app", output.Trim());
        Assert.Equal(["stapler staple /tmp/Codalus IDE.app"], calls);
    }
}
