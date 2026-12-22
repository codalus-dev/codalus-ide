using System.Diagnostics;
using System.Reflection;

namespace Codalus.Release.Tests;

/// <summary>eng/nightly-pointer.sh, which tells installed nightlies which one is the newest, against a stand-in gh.</summary>
public sealed class NightlyPointerTests : IDisposable
{
    private const string Tag = "v1.5.0-nightly.20261221.2198";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Repo =>
        typeof(NightlyPointerTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().Single(a => a.Key == "CodalusRepoRoot").Value!;

    private readonly string _dir = Directory.CreateTempSubdirectory("codalus-pointer-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Fact]
    public async Task The_first_nightly_makes_the_pointer_s_release_and_the_next_ones_replace_its_file()
    {
        var (exit, output) = await RunAsync(Tag, existing: Tag);

        Assert.True(exit == 0, output);
        Assert.Contains("release create nightly", Calls(), StringComparison.Ordinal);
        Assert.Contains("--prerelease --latest=false", Calls(), StringComparison.Ordinal);
        Assert.Equal(Tag, File.ReadAllText(Path.Combine(_dir, "published")).Trim());

        File.Delete(Path.Combine(_dir, "calls"));
        (exit, output) = await RunAsync(Tag, existing: Tag + " nightly");

        Assert.True(exit == 0, output);
        Assert.DoesNotContain("release create", Calls(), StringComparison.Ordinal);
        Assert.Contains("--clobber", Calls(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("v1.4.0", "v1.4.0 nightly")]
    [InlineData("v1.5.0-nightly.20261299.1", "nightly")]
    public async Task A_tag_that_isn_t_a_published_nightly_changes_nothing(string tag, string existing)
    {
        var (exit, _) = await RunAsync(tag, existing);

        Assert.NotEqual(0, exit);
        Assert.False(File.Exists(Path.Combine(_dir, "published")));
    }

    private string Calls() => File.ReadAllText(Path.Combine(_dir, "calls"));

    private async Task<(int Exit, string Output)> RunAsync(string tag, string existing)
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("The script runs on Linux and macOS.");
            return default;
        }

        var gh = Path.Combine(_dir, "gh");
        await File.WriteAllTextAsync(gh, """
            #!/usr/bin/env bash
            echo "$*" >> "$STAND_IN/calls"
            case "$1 $2" in
              "release view") [[ " $EXISTING " == *" $3 "* ]] ;;
              "release create" | "release upload") cp "$4" "$STAND_IN/published" ;;
              api*) echo 0123456789012345678901234567890123456789 ;;
            esac
            """, Ct);
        File.SetUnixFileMode(gh, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var start = new ProcessStartInfo("bash", [Path.Combine(Repo, "eng", "nightly-pointer.sh"), tag])
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            Environment = { ["PATH"] = _dir + ":" + Environment.GetEnvironmentVariable("PATH"), ["STAND_IN"] = _dir, ["EXISTING"] = existing },
        };
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync(Ct);
        var error = process.StandardError.ReadToEndAsync(Ct);
        await process.WaitForExitAsync(Ct);
        return (process.ExitCode, await output + await error);
    }
}
