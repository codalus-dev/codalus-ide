using System.Formats.Tar;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using Avalonia.Headless.XUnit;
using Codalus.Shell.ViewModels;
using Codalus.Tests;
using Codalus.Workbench.Components;

namespace Codalus.Shell.Tests;

/// <summary>
/// The workloads (issue #821, ADR 0140) in the shell: the setup's Workloads step, with none checked, downloads what was
/// picked when it ends; the Workloads and Components window downloads a checked workload and removes a cleared one. A
/// mock release serves the workloads; a build that carries them all has no Workloads step and no boxes.
/// </summary>
public sealed class WorkloadsShellTests : IDisposable
{
    private static readonly JsonSerializerOptions s_json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private readonly string _root = Directory.CreateTempSubdirectory("codalus-workloads-shell-").FullName;

    public void Dispose()
    {
        Workloads.Downloads = null;
        Directory.Delete(_root, recursive: true);
    }

    [AvaloniaFact]
    public async Task The_setup_offers_the_workloads_unchecked_and_downloads_the_ones_picked_when_it_ends()
    {
        await using var f = ShellFixture.Create();
        await using var release = Release(out var assets);
        using var http = new HttpClient();
        f.Shell.UseDownloads(Downloads(http, release, assets));
        var godot = Workloads.Find(Workloads.Godot)!;

        var model = new SetupViewModel(f.Shell, firstStart: true);
        Assert.Equal(["Appearance", "Keyboard", "Your settings", "Tools", "Workloads", "AI"], model.Steps.Select(s => s.Title));
        Assert.Equal("Step 6 of 6: AI", model.Steps[5].AccessibleName);

        await model.NextAsync(); // the welcome page
        for (var i = 0; i < 3; i++)
        {
            await model.NextAsync();
        }

        Assert.Equal(SetupStep.Tools, model.Current);
        Assert.Equal("Next: Workloads", model.NextTitle);
        await model.NextAsync();
        Assert.True(model.IsWorkloads);
        Assert.Equal("Next: AI", model.NextTitle);

        // None checked (D68), so nothing is downloaded unless the user picks.
        Assert.Equal([Workloads.Data, Workloads.Godot], model.Workloads.Select(w => w.Id));
        Assert.All(model.Workloads, w => Assert.False(w.IsChecked));
        Assert.All(model.Workloads, w => Assert.True(w.CanChange));
        Assert.StartsWith("Nothing is downloaded now", model.WorkloadsTotal, StringComparison.Ordinal);
        model.Workloads.Single(w => w.Id == Workloads.Godot).IsChecked = true;
        Assert.Equal("Downloads 1 MB in the background when the setup is done.", model.WorkloadsTotal);

        // Leaving the step records the pick; coming back shows it.
        await model.BackAsync();
        Assert.Equal([Workloads.Godot], WorkloadChoices.Read(f.Shell.Paths.State));
        await model.NextAsync();
        Assert.True(model.Workloads.Single(w => w.Id == Workloads.Godot).IsChecked);
        Assert.False(model.Workloads.Single(w => w.Id == Workloads.Data).IsChecked);

        await model.NextAsync(); // AI
        Assert.Equal(SetupStep.Ai, model.Current);
        await model.NextAsync(); // the summary
        Assert.Equal("Godot", model.Summary.Single(r => r.Label == "Workloads").Value);
        Assert.False(Workloads.IsInstalled(godot));

        // Done: the picked workload downloads in the background, and only it.
        await model.NextAsync();
        Assert.True(model.IsFinished);
        await ShellFixture.PumpUntil(() => Workloads.IsInstalled(godot), 30);
        Assert.False(Workloads.IsInstalled(Workloads.Find(Workloads.Data)!));
        Assert.All(release.Requests, r => Assert.Contains("godot", r.Path, StringComparison.Ordinal));
    }

    [AvaloniaFact]
    public async Task Without_workloads_to_download_the_setup_has_no_Workloads_step()
    {
        await using var f = ShellFixture.Create();
        var model = new SetupViewModel(f.Shell, firstStart: true);
        Assert.DoesNotContain(model.Steps, s => s.Step == SetupStep.Workloads);
        Assert.Equal("Step 5 of 5: AI", model.Steps[4].AccessibleName);

        await model.NextAsync();
        for (var i = 0; i < 3; i++)
        {
            await model.NextAsync();
        }

        Assert.Equal("Next: AI", model.NextTitle);
        await model.NextAsync();
        Assert.Equal(SetupStep.Ai, model.Current);
        await model.BackAsync();
        Assert.Equal(SetupStep.Tools, model.Current);

        // Nor does the window show boxes.
        await f.Shell.RefreshComponentsAsync();
        Assert.DoesNotContain(f.Shell.ComponentsRoot().Children!, c => c.Kind == "checkbox");
    }

    [AvaloniaFact]
    public async Task The_window_downloads_a_checked_workload_and_removes_a_cleared_one()
    {
        await using var f = ShellFixture.Create();
        await using var release = Release(out var assets);
        using var http = new HttpClient();
        f.Shell.UseDownloads(Downloads(http, release, assets));
        var godot = Workloads.Find(Workloads.Godot)!;
        f.Shell.Layout.ShowToolWindow(ShellHost.ComponentsWindow);
        await f.Shell.RefreshComponentsAsync();

        // A box per workload, none checked; the workloads aren't rows of the components' table.
        var root = f.Shell.ComponentsRoot();
        Assert.Equal(["workload:data:0", "workload:godot:0"], root.Children!.Where(c => c.Kind == "checkbox").Select(c => c.Id));
        Assert.All(root.Children!.Where(c => c.Kind == "checkbox"), c => Assert.False(c.Checked));
        Assert.Contains("Godot (1 MB): Not downloaded", root.Children!.Select(c => c.Text));
        Assert.DoesNotContain(root.Children!.Single(c => c.Id == "components").Rows!, r => r[0].Contains("workload", StringComparison.Ordinal));
        Assert.True(Apply(f).Disabled);

        // Checking and clearing again is no change.
        await f.Shell.OnComponentsEventAsync("workload:godot:0", "change", null, value: "true");
        Assert.False(Apply(f).Disabled);
        Assert.Contains("Downloads Godot (1 MB).", f.Shell.ComponentsRoot().Children!.Select(c => c.Text));
        await f.Shell.OnComponentsEventAsync("workload:godot:0", "change", null, value: "false");
        Assert.True(Apply(f).Disabled);

        // Checked and applied: downloaded, and agreed to.
        await f.Shell.OnComponentsEventAsync("workload:godot:0", "change", null, value: "true");
        await f.Shell.OnComponentsEventAsync("applyWorkloads", "click", null);
        await ShellFixture.PumpUntil(() => Workloads.IsInstalled(godot) && f.Shell.ComponentsRoot().Children!.Any(c => c.Text == "Godot (1 MB): Downloaded"), 30);
        Assert.Equal([Workloads.Godot], WorkloadChoices.Read(f.Shell.Paths.State));
        Assert.True(f.Shell.ComponentsRoot().Children!.Single(c => c.Id == "workload:godot:1").Checked);

        // The line under Apply Changes stopped saying it downloads once the box says Downloaded (it kept the words of the
        // Apply in the smoke test's picture).
        Assert.DoesNotContain(f.Shell.ComponentsRoot().Children!, c => c.Text?.Contains("in the background", StringComparison.Ordinal) == true);

        // Cleared and applied: asked once, then removed and no longer agreed to.
        await f.Shell.OnComponentsEventAsync("workload:godot:1", "change", null, value: "false");
        Assert.Contains("Removes Godot.", f.Shell.ComponentsRoot().Children!.Select(c => c.Text));
        var applying = f.Shell.OnComponentsEventAsync("applyWorkloads", "click", null);
        await ShellFixture.PumpUntil(() => f.Shell.Dialogs.IsOpen);
        Assert.Equal("Remove Godot?", f.Shell.Dialogs.Title);
        ShellFixture.ConfirmDanger(f.Shell.Dialogs);
        await applying;
        Assert.False(Workloads.IsInstalled(godot));
        Assert.Empty(WorkloadChoices.Read(f.Shell.Paths.State)!);
        Assert.Contains(f.Shell.ComponentsRoot().Children!, c => c.Text == "Godot (1 MB): Not downloaded");
        Assert.Contains("Godot is removed.", f.Shell.ComponentsRoot().Children!.Select(c => c.Text));
    }

    private static Codalus.Plugins.Protocol.ViewNodeDto Apply(ShellFixture f) =>
        f.Shell.ComponentsRoot().Children!.Where(c => c.Kind == "toolbar").SelectMany(c => c.Children!).Single(b => b.Id == "applyWorkloads");

    /// <summary>A release with the Data and Godot workloads, each one folder with its host's folder in it, as eng/package.sh makes them.</summary>
    private static MockHttpServer Release(out (string Id, string Asset, byte[] Archive)[] assets)
    {
        var version = ShellInfo.Version;
        var made = new[]
        {
            (Workloads.ComponentId(Workloads.Data), $"codalus-workload-data-{version}-test.tar.gz", Archive("codalus-workload-data", "datahost/codalus-datahost.dll")),
            (Workloads.ComponentId(Workloads.Godot), $"codalus-workload-godot-{version}-test.tar.gz", Archive("codalus-workload-godot", "gdscripthost/codalus-gdscripthost.dll")),
        };
        assets = made;
        return new MockHttpServer(request => made.FirstOrDefault(a => request.Path == "/releases/" + a.Item2) is { Item3: { } body }
            ? new MockHttpResponse(200, body, "application/gzip")
            : MockHttpResponse.NotFound());
    }

    /// <summary>An installation whose <c>components.json</c> names the release's workloads.</summary>
    private ComponentDownloads Downloads(HttpClient http, MockHttpServer release, (string Id, string Asset, byte[] Archive)[] assets)
    {
        var index = Path.Combine(_root, "components.json");
        File.WriteAllText(index, JsonSerializer.Serialize(
            assets.Select(a => new ComponentAsset(a.Id, a.Asset, Convert.ToHexStringLower(SHA256.HashData(a.Archive)), a.Archive.Length, release.BaseUrl + "/releases/" + a.Asset)).ToArray(),
            s_json));
        return new ComponentDownloads(Path.Combine(_root, "cache"), ShellInfo.Version, http, index);
    }

    private static byte[] Archive(string top, string file)
    {
        using var buffer = new MemoryStream();
        using (var gzip = new GZipStream(buffer, CompressionLevel.Fastest, leaveOpen: true))
        using (var tar = new TarWriter(gzip, TarEntryFormat.Pax))
        {
            tar.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, top + "/" + file) { DataStream = new MemoryStream("a host"u8.ToArray()) });
        }

        return buffer.ToArray();
    }
}
