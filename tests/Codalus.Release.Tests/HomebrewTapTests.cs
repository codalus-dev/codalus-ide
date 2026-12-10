using System.Diagnostics;
using System.Reflection;
using System.Text.RegularExpressions;

namespace Codalus.Release.Tests;

/// <summary>
/// The Homebrew casks (eng/packaging/homebrew/Casks) as eng/update-homebrew-tap.sh renders them for the pipeline's
/// homebrew job, in its dry run: nothing is downloaded or pushed. The checksums come from a stand-in SHA256SUMS.txt.
/// </summary>
public sealed class HomebrewTapTests : IDisposable
{
    private const string Arm64Sum = "1111111111111111111111111111111111111111111111111111111111111111";
    private const string X64Sum = "2222222222222222222222222222222222222222222222222222222222222222";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Repo =>
        typeof(HomebrewTapTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().Single(a => a.Key == "CodalusRepoRoot").Value!;

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "codalus-homebrew-" + Guid.NewGuid().ToString("N"));

    public HomebrewTapTests() => Directory.CreateDirectory(_dir);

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

    /// <summary>The script is bash, run by the homebrew job on Linux; Windows' bash on the PATH may be WSL's.</summary>
    private static void NeedsBash() => Assert.SkipWhen(OperatingSystem.IsWindows(), "The tap script runs on Linux and macOS.");

    private string Sums(string version)
    {
        var path = Path.Combine(_dir, "SHA256SUMS.txt");
        File.WriteAllText(path, $"""
            {Arm64Sum}  codalus-{version}-osx-arm64.app.zip
            {X64Sum}  codalus-{version}-osx-x64.app.zip
            3333333333333333333333333333333333333333333333333333333333333333  codalus-{version}-osx-arm64.pkg
            4444444444444444444444444444444444444444444444444444444444444444  codalus-{version}-win-x64-setup.exe

            """);
        return path;
    }

    private static async Task<(int Exit, string Output, string Error)> RunAsync(params string[] args)
    {
        var start = new ProcessStartInfo("bash") { RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = Repo };
        start.ArgumentList.Add(Path.Combine(Repo, "eng", "update-homebrew-tap.sh"));
        foreach (var arg in args)
        {
            start.ArgumentList.Add(arg);
        }

        // Nothing may reach the tap: no token, and no gh (every run passes --sums).
        start.Environment.Remove("CODALUS_TAP_TOKEN");
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync(Ct);
        var error = process.StandardError.ReadToEndAsync(Ct);
        await process.WaitForExitAsync(Ct);
        return (process.ExitCode, await output, await error);
    }

    [Theory]
    [InlineData("stable", "1.4.0", "codalus", "codalus@nightly")]
    [InlineData("nightly", "1.4.0-nightly.20261210.1", "codalus@nightly", "codalus")]
    public async Task The_cask_names_the_release_and_both_macOS_app_zips(string kind, string version, string cask, string other)
    {
        NeedsBash();
        var output = Path.Combine(_dir, "out");
        var (exit, printed, error) = await RunAsync("--dry-run", "--sums", Sums(version), "--out", output, kind, version);
        Assert.True(exit == 0, error);

        var rendered = await File.ReadAllTextAsync(Path.Combine(output, "Casks", cask + ".rb"), Ct);
        Assert.Equal(rendered, printed);
        Assert.DoesNotContain("{{", rendered, StringComparison.Ordinal);
        Assert.Contains($"cask \"{cask}\" do", rendered, StringComparison.Ordinal);
        Assert.Contains($"version \"{version}\"", rendered, StringComparison.Ordinal);
        // Each architecture's zip with its own checksum: arm64 is Apple silicon, x64 Intel.
        Assert.Contains("arch arm: \"arm64\", intel: \"x64\"", rendered, StringComparison.Ordinal);
        Assert.Matches($@"sha256 arm:\s+""{Arm64Sum}"",\s+intel:\s+""{X64Sum}""", rendered);
        Assert.Contains("releases/download/v#{version}/codalus-#{version}-osx-#{arch}.app.zip", rendered, StringComparison.Ordinal);
        Assert.Contains($"conflicts_with cask: \"{other}\"", rendered, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_cask_installs_the_app_the_package_builds_on_the_macOS_it_needs()
    {
        NeedsBash();
        var plist = await File.ReadAllTextAsync(Path.Combine(Repo, "eng", "packaging", "macos", "Info.plist"), Ct);
        string Key(string key) => Regex.Match(plist, $@"<key>{key}</key>\s*<string>([^<]*)</string>").Groups[1].Value;
        var macOS = new Dictionary<string, string> { ["15.0"] = ":sequoia", ["26.0"] = ":tahoe" };
        // The bundle the .app.zip holds, as the packages' smoke test opens it.
        var smoke = await File.ReadAllTextAsync(Path.Combine(Repo, "eng", "smoke-test.sh"), Ct);
        Assert.Contains($"\"$install/zip/Codalus IDE.app/Contents/MacOS/{Key("CFBundleExecutable")}\"", smoke, StringComparison.Ordinal);

        foreach (var cask in new[] { "codalus.rb", "codalus@nightly.rb" })
        {
            var template = await File.ReadAllTextAsync(Path.Combine(Repo, "eng", "packaging", "homebrew", "Casks", cask), Ct);
            Assert.Contains("app \"Codalus IDE.app\"", template, StringComparison.Ordinal);
            // The CLI on the PATH: the shell resolves its own path through the link (Native AOT reads the real one).
            Assert.Contains($"binary \"#{{appdir}}/Codalus IDE.app/Contents/MacOS/{Key("CFBundleExecutable")}\"", template, StringComparison.Ordinal);
            Assert.Contains($"depends_on macos: \">= {macOS[Key("LSMinimumSystemVersion")]}\"", template, StringComparison.Ordinal);
            Assert.Contains($"~/Library/Preferences/{Key("CFBundleIdentifier")}.plist", template, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task A_release_without_an_app_zip_is_refused()
    {
        NeedsBash();
        var (exit, _, error) = await RunAsync("--dry-run", "--sums", Sums("1.4.0"), "--out", Path.Combine(_dir, "out"), "stable", "1.5.0");
        Assert.NotEqual(0, exit);
        Assert.Contains("no SHA-256 for codalus-1.5.0-osx-arm64.app.zip", error, StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(_dir, "out", "Casks", "codalus.rb")));
    }

    [Theory]
    [InlineData("stable", "1.4.0-nightly.20261210.1")]
    [InlineData("nightly", "1.4.0")]
    public async Task A_version_of_the_other_kind_is_refused(string kind, string version)
    {
        NeedsBash();
        var (exit, _, _) = await RunAsync("--dry-run", "--sums", Sums(version), kind, version);
        Assert.Equal(2, exit);
    }

    [Fact]
    public async Task Without_its_token_nothing_is_pushed()
    {
        NeedsBash();
        var (exit, _, error) = await RunAsync("--sums", Sums("1.4.0"), "--tap", "contoso/homebrew-tap", "stable", "1.4.0");
        Assert.NotEqual(0, exit);
        Assert.Contains("CODALUS_TAP_TOKEN isn't set", error, StringComparison.Ordinal);
    }
}
