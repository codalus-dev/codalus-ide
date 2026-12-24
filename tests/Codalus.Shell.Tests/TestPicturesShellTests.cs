using System.Diagnostics;
using Avalonia.Headless.XUnit;
using Codalus.Shell.ViewModels;
using Codalus.Tests;
using Codalus.Workbench.Testing;

namespace Codalus.Shell.Tests;

/// <summary>
/// Pictures of failed UI tests (M74b, ADR 0138), on samples/HeadlessTests: the Test Explorer offers Codalus.Testing.Avalonia
/// to a failed Avalonia headless test's project, and then shows a picture of the window the test left with its result.
/// </summary>
public sealed class TestPicturesShellTests
{
    [AvaloniaFact]
    public async Task A_failed_headless_test_shows_a_picture_of_its_window_once_the_package_is_added()
    {
        await using var f = ShellFixture.Create(builtInPlugins: ShellFixture.PluginBin("Codalus.Plugins.DotNetTest"));
        var folder = f.CopySample("HeadlessTests");

        // The package as the IDE publishes it, packed into the fixture's own feed under a version of this build's (NuGet
        // keeps each version it restored once).
        var version = await PackAsync(Path.Combine(folder, "feed"));
        var project = Path.Combine(folder, "tests", "Contoso.UiTests", "Contoso.UiTests.csproj");
        var csproj = File.ReadAllText(project);
        File.WriteAllText(project, string.Join('\n', csproj.Split('\n').Where(line => !line.Contains("Codalus.Testing.Avalonia", StringComparison.Ordinal))));

        f.Shell.Trust.Trust(Path.GetDirectoryName(folder)!);
        await f.Shell.OpenSolutionAsync(Path.Combine(folder, "HeadlessTests.slnx"));
        var explorer = f.Shell.TestExplorer;
        f.Shell.Layout.ShowToolWindow(TestExplorerViewModel.ToolWindowId);
        TestNode Total() => f.Shell.Tests.Read(roots => roots.SelectMany(r => r.Leaves()).SingleOrDefault(l => l.Label == "Shows_the_total"))!;
        await ShellFixture.PumpUntil(() => Total() is not null, seconds: 240);

        // Without the package: the failure, no files, and the offer.
        await RunAsync(f, Total);
        explorer.Reveal(Total().Key);
        ShellFixture.Pump();
        Assert.Equal("Shows_the_total", explorer.Selected?.Label);
        Assert.False(explorer.HasAttachments);
        Assert.True(explorer.HasPicturesOffer);
        Assert.Equal(project, explorer.PicturesOfferProject, StringComparer.OrdinalIgnoreCase);

        // The offer adds the package at the version the IDE ships; the test then takes this build's instead.
        explorer.AddPicturesOfFailedTestsCommand.Execute(null);
        await ShellFixture.PumpUntil(() => ShellFixture.ReadText(project).Contains("\"Codalus.Testing.Avalonia\" Version=\"" + ShellHost.PicturesPackageVersion + "\"", StringComparison.Ordinal), seconds: 60, describe: () => ShellFixture.ReadText(project));
        // The build host reads the project again for the package it just added: on Windows a write waits for that.
        await EditorSave.SaveAsync(
            project,
            File.ReadAllText(project).Replace("Version=\"" + ShellHost.PicturesPackageVersion + "\"", "Version=\"" + version + "\"", StringComparison.Ordinal),
            line => TestContext.Current.TestOutputHelper?.WriteLine(line),
            TestContext.Current.CancellationToken);
        await ShellFixture.PumpUntil(() => f.Shell.HeadlessProjectWithoutPictures(Total().Uri) is null, seconds: 240);

        // With it: the window's picture with the failed result, shown inline; the offer goes.
        await RunAsync(f, Total);
        explorer.Reveal(Total().Key);
        await ShellFixture.PumpUntil(() => explorer.HasAttachments, describe: () => WhyNoPicture(f, Total(), project));
        var picture = Assert.Single(explorer.DetailsAttachments);
        Assert.Equal("Window 1 - Contoso Orders.png", picture.Name);
        Assert.True(picture.IsPicture);
        await picture.Loaded;
        Assert.True(picture.HasPicture);
        Assert.False(explorer.HasPicturesOffer);
        using (var png = File.OpenRead(picture.Path))
        {
            Assert.Equal([0x89, (byte)'P', (byte)'N', (byte)'G'], [(byte)png.ReadByte(), (byte)png.ReadByte(), (byte)png.ReadByte(), (byte)png.ReadByte()]);
        }

        // The passing test has none.
        var title = f.Shell.Tests.Read(roots => roots.SelectMany(r => r.Leaves()).Single(l => l.Label == "Shows_the_title"));
        Assert.Equal(TestOutcome.Passed, title.Outcome);
        Assert.Empty(title.Result!.Attachments);
    }

    /// <summary>
    /// What a run that shows no picture did: seen once on a Mac (2026-12-24), where the result had no files and nothing said
    /// whether the build ran, took the package, or the test found no window to picture.
    /// </summary>
    private static string WhyNoPicture(ShellFixture f, TestNode test, string project)
    {
        string Channel(string id) => f.Shell.Workbench.Output.Channels.FirstOrDefault(c => c.Id == id)?.GetText() ?? "(none)";
        var obj = Path.Combine(Path.GetDirectoryName(project)!, "obj");
        var assets = Path.Combine(obj, "project.assets.json");
        var attribute = Directory.EnumerateFiles(obj, "*.AssemblyInfo.cs", SearchOption.AllDirectories).Any(file => ShellFixture.ReadText(file).Contains("PicturesOfFailedTests", StringComparison.Ordinal));
        var result = test.Result;
        return $"no picture with the result.\nIts files: {string.Join(", ", result?.Attachments.Select(a => a.Uri) ?? [])}"
            + $"\nIts messages: {string.Join(" | ", result?.Messages.Select(m => m.Message) ?? [])}\nIts output: {result?.Output}"
            + $"\nSelected: {f.Shell.TestExplorer.Selected?.Label}"
            + $"\nThe assets file has the package: {File.Exists(assets) && ShellFixture.ReadText(assets).Contains("Codalus.Testing.Avalonia/", StringComparison.Ordinal)}; the assembly has its attribute: {attribute}"
            + $"\nThe project:\n{ShellFixture.ReadText(project)}\nThe build:\n{Channel("codalus.build")}\nThe run:\n{Channel("codalus.tests")}";
    }

    private static async Task RunAsync(ShellFixture f, Func<TestNode> test)
    {
        TestRunRecord? finished = null;
        void OnFinished(object? sender, TestRunRecord run) => Volatile.Write(ref finished, run);
        f.Shell.Tests.RunFinished += OnFinished;
        try
        {
            var project = f.Shell.Tests.Read(roots => roots.Single(r => r.Leaves().Contains(test())).Key);
            await f.Shell.RunTestsAsync(TestRunKind.Run, [project]);
            await ShellFixture.PumpUntil(
                () => Volatile.Read(ref finished) is not null && !f.Shell.Tests.IsRunning,
                seconds: 300,
                describe: () => f.Shell.Workbench.Output.Channels.FirstOrDefault(c => c.Id == "codalus.tests")?.GetText() ?? string.Empty);
            // This run's own result: a run whose build or runner failed gives none, and the test keeps the result of the run
            // before it. The run's output and the Error List say why.
            var outcome = finished!.Results.TryGetValue(test().Key, out var result) ? result.Outcome : TestOutcome.None;
            Assert.True(
                outcome == TestOutcome.Failed,
                $"The test's outcome in this run is {outcome}, not Failed; the run's output:\n{f.Shell.Workbench.Output.Channels.FirstOrDefault(c => c.Id == "codalus.tests")?.GetText()}\nThe Error List:\n{string.Join('\n', f.Shell.ErrorList.Rows.Select(r => $"{r.Code} {r.File}({r.Line}): {r.Description}"))}");
        }
        finally
        {
            f.Shell.Tests.RunFinished -= OnFinished;
        }
    }

    /// <summary>Packs src/Codalus.Testing.Avalonia (built with the tests) into <paramref name="feed"/>; returns its version.</summary>
    private static async Task<string> PackAsync(string feed)
    {
        var source = Path.Combine(ShellFixture.RepoRoot, "src", "Codalus.Testing.Avalonia");

        // The offer adds the package's own version: they move together (docs/release/releasing.md).
        Assert.Contains($"<Version>{ShellHost.PicturesPackageVersion}</Version>", File.ReadAllText(Path.Combine(source, "Codalus.Testing.Avalonia.csproj")), StringComparison.Ordinal);
        var built = Directory.GetFiles(Path.Combine(source, "bin", ShellFixture.Configuration), "Codalus.Testing.Avalonia.dll", SearchOption.AllDirectories).Single();
        var version = "1.0.0-test." + File.GetLastWriteTimeUtc(built).Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture);
        Directory.CreateDirectory(feed);
        var start = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = source };
        foreach (var arg in new[] { "pack", "--no-build", "-c", ShellFixture.Configuration, "-o", feed, "-p:Version=" + version, "-p:PackageVersion=" + version })
        {
            start.ArgumentList.Add(arg);
        }

        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
        var error = process.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
        await process.WaitForExitAsync(TestContext.Current.CancellationToken);
        Assert.True(process.ExitCode == 0, await output + await error);
        return version;
    }
}
