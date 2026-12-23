using System.Formats.Tar;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Codalus.Shell.ViewModels;
using Codalus.Tests;
using Codalus.Workbench.Components;

namespace Codalus.Shell.Tests;

/// <summary>
/// The workloads (issue #821, ADR 0140) in the shell: the setup's Workloads step, with none checked, downloads what was
/// picked when it ends; the Workloads and Components window downloads a checked workload and removes a cleared one. A
/// mock release serves the workloads; a build that carries them all has no Workloads step and no cards. After an update
/// from 1.4, every workload is offered checked, and only the ones kept download; a workload a later version adds is offered
/// marked New.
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

        // Cards, apps and games first, then data and tools; none checked (D68), so nothing is downloaded unless the user picks.
        var picker = model.WorkloadPicker;
        Assert.Equal(["Apps and games (1)", "Data and tools (1)"], picker.Groups.Select(g => g.Title));
        Assert.Equal([Workloads.Godot, Workloads.Data], picker.Cards.Select(w => w.Id));
        Assert.Equal(["games", "database"], picker.Cards.Select(w => w.IconKind));
        Assert.All(picker.Cards, w => Assert.False(w.IsChecked));
        Assert.All(picker.Cards, w => Assert.True(w.CanChange));
        Assert.False(picker.HasDetails);
        Assert.Equal("Nothing to download", picker.TotalText);
        Assert.StartsWith("Nothing is downloaded now", model.WorkloadsTotal, StringComparison.Ordinal);
        picker.Cards.Single(w => w.Id == Workloads.Godot).IsChecked = true;
        Assert.Equal("Downloads 1 MB in the background when the setup is done.", model.WorkloadsTotal);
        Assert.Equal("Total download: 1 MB", picker.TotalText);
        Assert.Equal(("Godot", "To download"), picker.Details.Select(d => (d.Title, d.Status)).Single());

        // Leaving the step records the pick; coming back shows it.
        await model.BackAsync();
        Assert.Equal([Workloads.Godot], WorkloadChoices.Read(f.Shell.Paths.State));
        await model.NextAsync();
        Assert.True(picker.Cards.Single(w => w.Id == Workloads.Godot).IsChecked);
        Assert.False(picker.Cards.Single(w => w.Id == Workloads.Data).IsChecked);

        // The summary names them in the cards' order (the catalog has Data first).
        picker.Cards.Single(w => w.Id == Workloads.Data).IsChecked = true;
        await model.NextAsync(); // AI
        await model.NextAsync(); // the summary
        Assert.Equal("Godot, Data", model.Summary.Single(r => r.Label == "Workloads").Value);
        await model.BackAsync();
        await model.BackAsync();
        picker.Cards.Single(w => w.Id == Workloads.Data).IsChecked = false;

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

        // Nor does the window have cards: it opens on Individual components.
        var view = new ShellHost.ComponentsView(f.Shell);
        await f.Shell.RefreshComponentsAsync();
        Assert.Empty(f.Shell.WorkloadPicker.Cards);
        Assert.Equal(1, view.Tabs.SelectedIndex);
    }

    [AvaloniaFact]
    public async Task The_window_downloads_a_checked_workload_and_removes_a_cleared_one()
    {
        await using var f = ShellFixture.Create();
        await using var release = Release(out var assets);
        using var http = new HttpClient();
        f.Shell.UseDownloads(Downloads(http, release, assets));
        var godot = Workloads.Find(Workloads.Godot)!;
        var view = new ShellHost.ComponentsView(f.Shell);
        var window = new Window { Content = view, Width = 1100, Height = 700 };
        window.Show();
        await f.Shell.RefreshComponentsAsync();
        ShellFixture.Pump();

        // The Workloads tab: a card per workload, none checked; the workloads aren't rows of the components' table.
        var picker = f.Shell.WorkloadPicker;
        Assert.Equal(0, view.Tabs.SelectedIndex);
        Assert.Equal([Workloads.Godot, Workloads.Data], picker.Cards.Select(c => c.Id));
        Assert.All(picker.Cards, c => Assert.False(c.IsChecked));
        Assert.DoesNotContain(f.Shell.ComponentsRoot().Children!.Single(c => c.Id == "components").Rows!, r => r[0].Contains("workload", StringComparison.Ordinal));
        Assert.False(view.Apply.IsEnabled);

        // Its card clicked on, and off again: no change.
        var card = picker.Cards.Single(c => c.Id == Workloads.Godot);
        var toggle = view.Picker.GetVisualDescendants().OfType<ToggleButton>().Single(b => b.DataContext == card && b.Classes.Contains("workloadCard"));
        toggle.IsChecked = true;
        Assert.True(card.IsChecked);
        Assert.True(view.Apply.IsEnabled);
        Assert.Equal(("Godot", "To download"), picker.Details.Select(d => (d.Title, d.Status)).Single());
        Assert.Equal("Total download: 1 MB", picker.TotalText);
        toggle.IsChecked = false;
        Assert.False(view.Apply.IsEnabled);
        Assert.False(picker.HasDetails);

        // Checked and applied: downloaded, and agreed to; the card then says so.
        toggle.IsChecked = true;
        view.Apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await ShellFixture.PumpUntil(() => Workloads.IsInstalled(godot) && card is { IsHere: true, IsDownloading: false }, 30);
        Assert.Equal([Workloads.Godot], WorkloadChoices.Read(f.Shell.Paths.State));
        Assert.True(card.IsChecked);
        Assert.Equal("Downloaded", card.Note);
        Assert.False(view.Apply.IsEnabled);

        // The line beside Apply Changes stopped saying it downloads once the card says Downloaded (it kept the words of
        // the Apply in the smoke test's picture).
        Assert.DoesNotContain("in the background", picker.Message ?? string.Empty, StringComparison.Ordinal);

        // Cleared and applied: asked once, then removed and no longer agreed to.
        toggle.IsChecked = false;
        Assert.Equal(("Godot", "To remove"), picker.Details.Select(d => (d.Title, d.Status)).Single());
        Assert.Equal("Frees 1 MB", picker.FreesText);
        view.Apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await ShellFixture.PumpUntil(() => f.Shell.Dialogs.IsOpen);
        Assert.Equal("Remove Godot?", f.Shell.Dialogs.Title);
        ShellFixture.ConfirmDanger(f.Shell.Dialogs);
        await ShellFixture.PumpUntil(() => !Workloads.IsInstalled(godot) && !card.IsHere, 30);
        Assert.Empty(WorkloadChoices.Read(f.Shell.Paths.State)!);
        Assert.False(card.IsChecked);
        Assert.Equal("Godot is removed.", picker.Message);
        Assert.False(view.Apply.IsEnabled);
        window.Close();
    }

    [AvaloniaFact]
    public async Task After_an_update_from_1_4_every_workload_is_offered_checked_and_only_the_ones_kept_download()
    {
        await using var f = ShellFixture.Create();
        await using var release = Release(out var assets);
        using var http = new HttpClient();
        f.Shell.UseDownloads(Downloads(http, release, assets));
        var godot = Workloads.Find(Workloads.Godot)!;
        var data = Workloads.Find(Workloads.Data)!;

        // 1.4 had them all: each card is checked, and the total is what they download.
        f.Shell.ShowWorkloadsChoice();
        ShellFixture.Pump();
        var model = f.Shell.WorkloadsChoiceModel!;
        Assert.Equal([Workloads.Godot, Workloads.Data], model.Picker.Cards.Select(c => c.Id));
        Assert.All(model.Picker.Cards, c => Assert.True(c.IsChecked));
        Assert.Equal(2, model.Picker.ToDownload.Count);
        Assert.Equal("Downloads 1 MB in the background.", model.TotalText);
        Assert.Null(WorkloadChoices.Read(f.Shell.Paths.State));

        // Data cleared, then Download: only Godot is agreed to and downloads; the window closes.
        model.Picker.Cards.Single(c => c.Id == Workloads.Data).IsChecked = false;
        Assert.Equal([Workloads.Godot], model.Picker.ToDownload.Select(c => c.Id));
        model.DownloadCommand.Execute(null);
        model.DownloadCommand.Execute(null); // a double click
        ShellFixture.Pump();
        Assert.Null(f.Shell.WorkloadsChoiceModel);
        Assert.Equal([Workloads.Godot], WorkloadChoices.Read(f.Shell.Paths.State));
        await ShellFixture.PumpUntil(() => Workloads.IsInstalled(godot), 30);
        Assert.False(Workloads.IsInstalled(data));
        Assert.All(release.Requests, r => Assert.Contains("godot", r.Path, StringComparison.Ordinal));
    }

    [AvaloniaFact]
    public async Task Skipping_or_closing_the_choice_after_an_update_agrees_to_none()
    {
        await using var f = ShellFixture.Create();
        await using var release = Release(out var assets);
        using var http = new HttpClient();
        f.Shell.UseDownloads(Downloads(http, release, assets));

        f.Shell.ShowWorkloadsChoice();
        ShellFixture.Pump();
        f.Shell.WorkloadsChoiceModel!.SkipCommand.Execute(null);
        ShellFixture.Pump();
        Assert.Null(f.Shell.WorkloadsChoiceModel);
        Assert.Empty(WorkloadChoices.Read(f.Shell.Paths.State)!);

        // The window's close button is Skip too.
        File.Delete(Path.Combine(f.Shell.Paths.State, WorkloadChoices.FileName));
        f.Shell.ShowWorkloadsChoice();
        ShellFixture.Pump();
        var model = f.Shell.WorkloadsChoiceModel!;
        f.Shell.WorkloadsChoiceWindowView!.Close();
        ShellFixture.Pump();
        Assert.True(model.IsFinished);
        Assert.Empty(model.Chosen);
        Assert.Empty(WorkloadChoices.Read(f.Shell.Paths.State)!);
        Assert.Empty(release.Requests);
    }

    [AvaloniaFact]
    public async Task A_workload_a_version_adds_is_offered_marked_new_and_dont_show_again_turns_the_offer_off()
    {
        await using var f = ShellFixture.Create();
        await using var release = Release(out var assets);
        using var http = new HttpClient();
        f.Shell.UseDownloads(Downloads(http, release, assets));
        var godot = Workloads.Find(Workloads.Godot)!;
        var data = Workloads.Find(Workloads.Data)!;

        // Data was offered and agreed to before (not downloaded yet); Godot is new to the user.
        var state = f.Shell.Paths.State;
        Directory.CreateDirectory(state);
        File.WriteAllText(Path.Combine(state, WorkloadChoices.FileName), """{ "agreed": ["data"], "seen": ["data"] }""");
        Assert.Equal([Workloads.Godot], ShellHost.NewToUser(Workloads.Offered, WorkloadChoices.ReadSeen(state)!));
        Assert.Empty(ShellHost.NewToUser(Workloads.Offered, WorkloadChoices.FirstWorkloads)); // a file from before

        f.Shell.ShowWorkloadsChoice([Workloads.Godot]);
        ShellFixture.Pump();
        var model = f.Shell.WorkloadsChoiceModel!;
        Assert.Equal("New workloads", model.Heading);
        var godotCard = model.Picker.Cards.Single(c => c.Id == Workloads.Godot);
        var dataCard = model.Picker.Cards.Single(c => c.Id == Workloads.Data);
        Assert.True(godotCard.IsNew);
        Assert.False(godotCard.IsChecked);
        Assert.Equal("Godot, 1 MB, New", godotCard.AccessibleName);
        Assert.False(dataCard.IsNew);
        Assert.True(dataCard.IsChecked);

        // The badge shows on the new card only.
        var badges = f.Shell.WorkloadsChoiceWindowView!.GetVisualDescendants().OfType<TextBlock>().Where(t => t.Text == "New" && t.IsEffectivelyVisible).ToList();
        Assert.Single(badges);
        Assert.Same(godotCard, badges[0].DataContext);

        // Godot checked, "Don't show this again", Download: both agreed to, Godot offered, the offer of new ones off.
        godotCard.IsChecked = true;
        model.DontShowAgain = true;
        model.DownloadCommand.Execute(null);
        ShellFixture.Pump();
        Assert.Null(f.Shell.WorkloadsChoiceModel);
        Assert.Equal([Workloads.Data, Workloads.Godot], WorkloadChoices.Read(state));
        Assert.Contains(Workloads.Godot, WorkloadChoices.ReadSeen(state)!);
        await ShellFixture.PumpUntil(() => Workloads.IsInstalled(godot) && Workloads.IsInstalled(data), 30);
        Assert.False(f.Shell.Workbench.Settings.GetBoolean(ShellHost.OfferNewWorkloadsSetting, fallback: true));
    }

    [AvaloniaFact]
    public async Task Skipping_new_workloads_keeps_what_was_agreed_to_and_does_not_ask_again()
    {
        await using var f = ShellFixture.Create();
        await using var release = Release(out var assets);
        using var http = new HttpClient();
        f.Shell.UseDownloads(Downloads(http, release, assets));
        var state = f.Shell.Paths.State;
        Directory.CreateDirectory(state);
        File.WriteAllText(Path.Combine(state, WorkloadChoices.FileName), """{ "agreed": ["data"], "seen": ["data"] }""");

        f.Shell.ShowWorkloadsChoice([Workloads.Godot]);
        ShellFixture.Pump();
        f.Shell.WorkloadsChoiceModel!.SkipCommand.Execute(null);
        ShellFixture.Pump();
        Assert.Equal([Workloads.Data], WorkloadChoices.Read(state));
        Assert.Empty(ShellHost.NewToUser(Workloads.Offered, WorkloadChoices.ReadSeen(state)!));
        Assert.True(f.Shell.Workbench.Settings.GetBoolean(ShellHost.OfferNewWorkloadsSetting, fallback: true));
    }

    [Theory]
    [InlineData(SetupDecision.UsedBefore, false, true)]
    [InlineData(SetupDecision.Completed, false, true)]
    [InlineData(SetupDecision.SyncedProfile, false, true)]
    [InlineData(SetupDecision.UsedBefore, true, false)]
    [InlineData(SetupDecision.OpensSomething, false, false)]
    [InlineData(SetupDecision.SkippedBySwitch, false, false)]
    [InlineData(SetupDecision.Automation, false, false)]
    public void The_choice_after_an_update_waits_for_a_start_that_opens_nothing(SetupDecision setup, bool openedSomething, bool asks) =>
        Assert.Equal(asks, ShellHost.AsksWorkloadsAfterUpdate(setup, openedSomething));

    [AvaloniaFact]
    public void A_card_that_cannot_change_keeps_its_state()
    {
        // On the setup, a workload that's here shows checked and can't be cleared (the window removes it).
        var picker = new WorkloadPickerViewModel(removable: false);
        picker.Load([new WorkloadCardState(Workloads.Find(Workloads.Data)!, 75 << 20, IsHere: true, IsDownloading: false)]);
        var card = picker.Cards.Single();
        Assert.True(card.IsChecked);
        Assert.False(card.CanChange);
        card.IsChecked = false;
        Assert.True(card.IsChecked);
        Assert.False(picker.HasChanges);
        Assert.Equal(("Data", "Downloaded"), picker.Details.Select(d => (d.Title, d.Status)).Single());
        Assert.Equal("Data, 75 MB, Downloaded", card.AccessibleName);
    }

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
