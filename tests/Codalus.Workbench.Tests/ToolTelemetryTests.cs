using System.Diagnostics;
using System.Reflection;
using Codalus.Platform;
using Codalus.Rpc;
using Codalus.Workbench.Build;
using Codalus.Workbench.Output;
using Xunit;

namespace Codalus.Workbench.Tests;

/// <summary>M59: the tools' telemetry opt-outs, set for every host and tool the IDE starts through one helper.</summary>
public sealed class ToolTelemetryTests
{
    private static string Metadata(string key) =>
        typeof(ToolTelemetryTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().Single(a => a.Key == key).Value!;

    [Fact]
    public void The_helper_adds_each_opt_out_and_keeps_a_value_the_user_set()
    {
        var inherited = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["PATH"] = "/usr/bin",
            ["AVALONIA_TELEMETRY_OPTOUT"] = "0", // the user opted in
            ["TESTINGPLATFORM_TELEMETRY_OPTOUT"] = "", // set, even empty
        };
        ToolTelemetry.OptOut(inherited);
        Assert.Equal("1", inherited["DOTNET_CLI_TELEMETRY_OPTOUT"]);
        Assert.Equal("1", inherited["DOTNET_SVCUTIL_TELEMETRY_OPTOUT"]);
        Assert.Equal("0", inherited["AVALONIA_TELEMETRY_OPTOUT"]);
        Assert.Equal("", inherited["TESTINGPLATFORM_TELEMETRY_OPTOUT"]);
    }

    [Fact]
    public void On_top_of_an_inherited_environment_a_variable_already_inherited_is_left_to_it()
    {
        var added = new Dictionary<string, string>(StringComparer.Ordinal) { ["DOTNET_WATCH_SUPPRESS_EMOJIS"] = "1" };
        ToolTelemetry.OptOutOnTop(added, name => name == "AVALONIA_TELEMETRY_OPTOUT" ? "0" : null);
        Assert.False(added.ContainsKey("AVALONIA_TELEMETRY_OPTOUT"));
        Assert.Equal("1", added["DOTNET_CLI_TELEMETRY_OPTOUT"]);
        Assert.Equal("1", added["DOTNET_WATCH_SUPPRESS_EMOJIS"]);

        var with = ToolTelemetry.With(null, _ => null);
        Assert.Equal(ToolTelemetry.Variables.Order(), with.Keys.Order());
    }

    [Fact]
    public async Task A_host_started_here_gets_the_opt_outs_and_an_explicit_value_wins()
    {
        var (shell, arguments) = OperatingSystem.IsWindows() ? ("cmd.exe", new[] { "/d", "/c", "set" }) : ("/bin/sh", new[] { "-c", "env" });
        var launch = new ProcessLaunchInfo(shell, arguments)
        {
            Environment = new Dictionary<string, string> { ["AVALONIA_TELEMETRY_OPTOUT"] = "0" },
            ToolTelemetryOptOut = true,
            CheckRuntime = false,
        };
        var environment = await EnvironmentOfAsync(launch);
        Assert.Equal("0", environment["AVALONIA_TELEMETRY_OPTOUT"]);
        foreach (var name in ToolTelemetry.Variables.Where(n => n != "AVALONIA_TELEMETRY_OPTOUT"))
        {
            // CI sets them for the job itself: the inherited value stays, and is there either way.
            Assert.True(environment.ContainsKey(name), name + " is missing");
        }

        Assert.True(ProcessLaunchInfo.Host("codalus-buildhost.dll").ToolTelemetryOptOut);
        Assert.False(ProcessLaunchInfo.FromPath("codalus-buildhost.dll").ToolTelemetryOptOut);
    }

    [Fact]
    public void Dotnet_watch_runs_with_the_opt_outs_unless_the_environment_has_them()
    {
        var runs = new RunService(null!, new OutputService(), _ => { });
        var plan = new LaunchPlan("App", string.Empty, "/src/App", new Dictionary<string, string>(), null);
        var watch = runs.HotReloadPlan("/src/App/App.csproj", plan, null).Environment;
        foreach (var name in ToolTelemetry.Variables)
        {
            Assert.True(watch.ContainsKey(name) || Environment.GetEnvironmentVariable(name) is not null, name + " is missing");
        }

        Assert.DoesNotContain("TELEMETRY", string.Join(' ', plan.Environment.Keys), StringComparison.Ordinal); // the program's own plan is unchanged
    }

    [Fact]
    public void A_remote_test_environments_script_keeps_a_value_the_machine_has()
    {
        var exports = ToolTelemetry.PosixShellExports();
        Assert.StartsWith("export ", exports, StringComparison.Ordinal);
        Assert.All(ToolTelemetry.Variables, name => Assert.Contains($"{name}=\"${{{name}-1}}\"", exports, StringComparison.Ordinal));
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var start = new ProcessStartInfo("/bin/sh") { RedirectStandardOutput = true, UseShellExecute = false };
        start.ArgumentList.Add("-c");
        start.ArgumentList.Add($"{exports}; echo \"$AVALONIA_TELEMETRY_OPTOUT,$DOTNET_SVCUTIL_TELEMETRY_OPTOUT\"");
        start.Environment["AVALONIA_TELEMETRY_OPTOUT"] = "0";
        start.Environment.Remove("DOTNET_SVCUTIL_TELEMETRY_OPTOUT");
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEnd().Trim();
        process.WaitForExit();
        Assert.Equal("0,1", output);
    }

    [Fact]
    public void Avalonias_refusal_on_a_community_tier_gets_a_line_saying_how_to_build()
    {
        // The task's own message (Avalonia.BuildServices 11.3.2).
        var refusal = "App.csproj : error : Avalonia Accelerate Community requires telemetry. To opt out, please upgrade to a paid tier. Learn more: https://avaloniaui.net/accelerate/";
        Assert.Equal(ToolTelemetry.AvaloniaTierExplanation, BuildService.ExplainTelemetryRefusal(refusal));
        Assert.Contains("AVALONIA_TELEMETRY_OPTOUT=0", BuildService.ExplainTelemetryRefusal(refusal.Replace("Community", "Trial", StringComparison.Ordinal)), StringComparison.Ordinal);
        Assert.Null(BuildService.ExplainTelemetryRefusal("Build succeeded."));
    }

    [Fact]
    public void The_repositorys_builds_set_every_opt_out()
    {
        var root = Metadata("CodalusRepoRoot");
        var script = File.ReadAllText(Path.Combine(root, "eng", "telemetry-optout.sh"));
        var setup = File.ReadAllText(Path.Combine(root, ".github", "actions", "setup", "action.yml"));
        foreach (var name in ToolTelemetry.Variables)
        {
            Assert.Contains(name, script, StringComparison.Ordinal);
            Assert.Contains(name, setup, StringComparison.Ordinal);
        }

        foreach (var user in new[] { "validate.sh", "smoke-test.sh", "wsl-test.sh", "ci-test.sh", "compat-containers.sh", "package.sh" })
        {
            Assert.Contains("telemetry-optout.sh", File.ReadAllText(Path.Combine(root, "eng", user)), StringComparison.Ordinal);
        }
    }

    private static async Task<Dictionary<string, string>> EnvironmentOfAsync(ProcessLaunchInfo launch)
    {
        await using var process = await LocalProcessLauncher.Instance.StartAsync(launch, CancellationToken.None);
        using var reader = new StreamReader(process.Output);
        var text = await reader.ReadToEndAsync();
        await process.Exited.WaitAsync(TimeSpan.FromSeconds(30));
        var environment = new Dictionary<string, string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        foreach (var line in text.Split('\n'))
        {
            if (line.TrimEnd('\r') is var entry && entry.IndexOf('=', StringComparison.Ordinal) is > 0 and var equals)
            {
                environment[entry[..equals]] = entry[(equals + 1)..];
            }
        }

        return environment;
    }
}
