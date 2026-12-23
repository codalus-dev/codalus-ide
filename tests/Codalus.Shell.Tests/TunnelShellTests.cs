using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Codalus.Shell.ViewModels;
using Codalus.Shell.Views;
using Codalus.Tests;
using Codalus.Workbench.Build;
using Codalus.Workbench.Settings;
using Codalus.Workbench.Tunnels;

namespace Codalus.Shell.Tests;

/// <summary>
/// Public tunnels in the shell (M102, ADR 0148, D95), on the stand-in cloudflared: who may open one is always asked, None
/// after a solution opens, a run told its public address, only the projects ticked, a typed port, and nothing in an
/// untrusted solution. No test reaches a network.
/// </summary>
public sealed class TunnelShellTests
{
    private static async Task<(ShellFixture Fixture, FakeCloudflared Fake, string Project)> OpenAsync(bool trust = true, bool appHost = false)
    {
        var f = ShellFixture.Create();
        var fake = new FakeCloudflared();
        f.Shell.Tunnels.Environment[fake.Variable.Key] = fake.Variable.Value;
        await f.Shell.Workbench.Settings.SetAsync(Cloudflared.ToolSetting, FakeCloudflared.Setting, SettingScope.User, CancellationToken.None);
        var folder = f.CopySample("BuildAndRun");
        if (appHost)
        {
            var project = Path.Combine(folder, "src", "Hello", "Hello.csproj");
            await File.WriteAllTextAsync(project, (await File.ReadAllTextAsync(project)).Replace("</Project>", "<PropertyGroup><IsAspireHost>true</IsAspireHost></PropertyGroup></Project>", StringComparison.Ordinal));
        }

        if (trust)
        {
            f.Shell.Trust.Trust(Path.GetDirectoryName(folder)!);
        }

        var opening = f.Shell.OpenSolutionAsync(Path.Combine(folder, "BuildAndRun.slnx"));
        if (!trust)
        {
            await ShellFixture.PumpUntil(() => f.Shell.Dialogs.IsOpen);
            Button(f, "Open Without Trusting").Command.Execute(null);
        }

        await opening;
        var hello = Path.Combine(folder, "src", "Hello", "Hello.csproj");
        if (trust)
        {
            await ShellFixture.PumpUntil(() => f.Shell.Solutions.Projects.Count == 2 && f.Shell.Solutions.Progress is { Completed: true }, seconds: 90);
            await File.WriteAllTextAsync(Path.Combine(folder, "src", "Hello", "Properties", "launchSettings.json"), """
                { "profiles": { "Web": { "commandName": "Project", "launchBrowser": true, "launchUrl": "swagger", "applicationUrl": "https://localhost:7032;http://localhost:5000" } } }
                """);
        }

        return (f, fake, hello);
    }

    private static Task Asked(ShellFixture f, string title) =>
        ShellFixture.PumpUntil(() => f.Shell.Dialogs.IsOpen && f.Shell.Dialogs.Title == title, describe: () => $"dialog '{f.Shell.Dialogs.Title}'");

    private static DialogButtonViewModel Button(ShellFixture f, string label) => Assert.Single(f.Shell.Dialogs.Buttons, b => b.Label == label);

    private static async Task CreateAsync(ShellFixture f, string? emails)
    {
        var creating = f.Shell.CreateTunnelAsync();
        await Asked(f, "New Tunnel");
        f.Shell.Dialogs.Alternatives.Single(a => a.Id == (emails is null ? "anyone" : "listed")).IsSelected = true;
        Button(f, "Create").Command.Execute(null);
        if (emails is not null)
        {
            await ShellFixture.PumpUntil(() => f.Shell.Dialogs.IsOpen && !f.Shell.Dialogs.HasAlternatives);
            f.Shell.Dialogs.InputText = emails;
            Button(f, "Create").Command.Execute(null);
        }

        await ShellFixture.PumpUntil(() => creating.IsCompleted);
    }

    private static async Task<LaunchPlan> PlanAsync(ShellFixture f, string project)
    {
        var plan = f.Shell.Runs.LaunchPlanAsync(project, CancellationToken.None);
        await ShellFixture.PumpUntil(() => plan.IsCompleted, seconds: 60);
        return (await plan).Plan;
    }

    [AvaloniaFact]
    public async Task Who_may_open_a_tunnel_is_never_picked_for_the_user()
    {
        var (f, fake, _) = await OpenAsync();
        await using var _1 = f;
        using var _2 = fake;
        var creating = f.Shell.CreateTunnelAsync();
        await Asked(f, "New Tunnel");
        Assert.DoesNotContain(f.Shell.Dialogs.Alternatives, a => a.IsSelected);
        Assert.False(Button(f, "Create").Command.CanExecute(null));
        f.Shell.Dialogs.Accept(); // Enter
        Assert.True(f.Shell.Dialogs.IsOpen);

        f.Shell.Dialogs.Alternatives[0].IsSelected = true;
        Assert.True(Button(f, "Create").Command.CanExecute(null));
        f.Shell.Dialogs.Accept();
        await ShellFixture.PumpUntil(() => f.Shell.Dialogs.IsOpen && !f.Shell.Dialogs.HasAlternatives);
        f.Shell.Dialogs.InputText = "ada@contoso.com, ada";
        Assert.Equal("'ada' isn't an email address.", f.Shell.Dialogs.Error);
        f.Shell.Dialogs.Cancel();
        await ShellFixture.PumpUntil(() => creating.IsCompleted);
        Assert.Empty(f.Shell.TunnelDefinitions);
        Assert.Empty(fake.Commands);
    }

    [AvaloniaFact]
    public async Task A_run_gets_its_public_address_and_opens_its_page_there()
    {
        var (f, fake, hello) = await OpenAsync();
        await using var _1 = f;
        using var _2 = fake;
        var opened = new List<Uri>();
        f.Shell.OpenExternalUrl = opened.Add;
        Assert.DoesNotContain("CODALUS_TUNNEL_URL", (await PlanAsync(f, hello)).Environment.Keys);
        Assert.Empty(fake.Commands);

        await CreateAsync(f, "ada@contoso.com");
        Assert.Empty(fake.Commands); // creating one connects nothing
        var plan = await PlanAsync(f, hello);
        Assert.Equal("https://quiet-river-sample-1.trycloudflare.com/", plan.Environment["CODALUS_TUNNEL_URL"]);
        Assert.Equal("https://quiet-river-sample-1.trycloudflare.com/", plan.Environment["VS_TUNNEL_URL"]);
        Assert.Equal("https://localhost:7032/swagger", plan.BrowserUrl); // what the IDE waits for
        Assert.Contains("Public URL: https://quiet-river-sample-1.trycloudflare.com/ (ada@contoso.com)", plan.Notes); // in the run's output
        Assert.Contains("--url https://localhost:7032", fake.Commands[0], StringComparison.Ordinal);
        Assert.Contains("--allowed-mail ada@contoso.com", fake.Commands[0], StringComparison.Ordinal);
        await PlanAsync(f, hello); // the next run keeps the address
        Assert.Single(fake.Commands);

        // The window lists the tunnel and what's open through it.
        f.Shell.ShowTunnels();
        await ShellFixture.PumpUntil(() => f.Window.GetVisualDescendants().OfType<TunnelsView>().Any() && f.Shell.TunnelsWindow.Rows.Count == 2);
        var row = f.Shell.TunnelsWindow.Rows[1];
        Assert.Equal("Hello, open at https://quiet-river-sample-1.trycloudflare.com/, leads to https://localhost:7032", row.AccessibleName);
        Assert.True(f.Shell.TunnelsWindow.Selected?.IsDefinition); // the one just created, for the toolbar
        f.Shell.TunnelsWindow.Selected = row;
        f.Shell.TunnelsWindow.Browse();
        Assert.Equal([new Uri("https://quiet-river-sample-1.trycloudflare.com/")], opened);

        // Delete on an open address closes it, and leaves the tunnel.
        var list = f.Window.GetVisualDescendants().OfType<TunnelsView>().Single().GetVisualDescendants().OfType<ListBox>().Single();
        list.ContainerFromIndex(1)!.Focus();
        f.Press(Avalonia.Input.Key.Delete);
        Assert.False(f.Shell.Dialogs.IsOpen);
        Assert.Empty(f.Shell.Tunnels.Open);
        Assert.Single(f.Shell.TunnelDefinitions);
        Assert.Contains("CODALUS_TUNNEL_URL", (await PlanAsync(f, hello)).Environment.Keys);

        // None: the program's tunnel closes and the next run is local again.
        f.Shell.UseTunnel(null);
        Assert.Empty(f.Shell.Tunnels.Open);
        Assert.DoesNotContain("CODALUS_TUNNEL_URL", (await PlanAsync(f, hello)).Environment.Keys);
    }

    [AvaloniaFact]
    public async Task A_solution_opened_again_has_its_tunnels_and_uses_none()
    {
        var (f, fake, hello) = await OpenAsync();
        await using var _1 = f;
        using var _2 = fake;
        await CreateAsync(f, "ada@contoso.com");
        await PlanAsync(f, hello);
        Assert.Single(f.Shell.Tunnels.Open);
        var solution = f.Shell.Solutions.Solution!.Path;

        await f.Shell.CloseSolutionAsync();
        Assert.Empty(f.Shell.Tunnels.Open);
        Assert.Empty(f.Shell.TunnelDefinitions);
        await f.Shell.OpenSolutionAsync(solution);
        await ShellFixture.PumpUntil(() => f.Shell.TunnelDefinitions.Count == 1, seconds: 60);
        Assert.Equal(["ada@contoso.com"], f.Shell.TunnelDefinitions[0].Emails);
        Assert.Null(f.Shell.ActiveTunnel);

        // The Start drop-down picks it.
        await ShellFixture.PumpUntil(() => f.Shell.Toolbar.Tunnels is { Names.Count: 1, Active: null });
        var menu = f.Window.GetVisualDescendants().OfType<StandardToolbar>().Single().LaunchMenu;
        await ShellFixture.PumpUntil(() => menu.Items.OfType<MenuItem>().Any(i => Equals(i.Header, "Tunnel (None)")), seconds: 60);
        var item = menu.Items.OfType<MenuItem>().Single(i => Equals(i.Header, "Tunnel (None)")).Items.OfType<MenuItem>().Single(i => Equals(i.Header, "Tunnel"));
        item.Command!.Execute(item.CommandParameter);
        Assert.Equal("Tunnel", f.Shell.ActiveTunnel?.Name);
    }

    [AvaloniaFact]
    public async Task Of_several_startup_projects_only_the_ones_ticked_get_a_tunnel()
    {
        var (f, fake, hello) = await OpenAsync();
        await using var _1 = f;
        using var _2 = fake;
        await CreateAsync(f, null);
        f.Shell.Runs.SetStartupProjects(true, [new StartupEntry(hello, StartupAction.Start)]);

        // The first start asks, with nothing ticked; cancelled, nothing is exposed.
        var first = f.Shell.Runs.LaunchPlanAsync(hello, CancellationToken.None);
        await Asked(f, "Projects behind 'Tunnel'");
        Assert.False(Assert.Single(f.Shell.Dialogs.Choices).IsChecked);
        f.Shell.Dialogs.Cancel();
        await ShellFixture.PumpUntil(() => first.IsCompleted);
        Assert.Empty(fake.Commands);

        // OK with none ticked is an answer: not asked again, still nothing exposed.
        var second = f.Shell.Runs.LaunchPlanAsync(hello, CancellationToken.None);
        await Asked(f, "Projects behind 'Tunnel'");
        Button(f, "OK").Command.Execute(null);
        await ShellFixture.PumpUntil(() => second.IsCompleted);
        await PlanAsync(f, hello);
        Assert.Empty(fake.Commands);

        var choosing = f.Shell.ChooseTunnelServicesAsync(f.Shell.ActiveTunnel!);
        await Asked(f, "Projects behind 'Tunnel'");
        f.Shell.Dialogs.Choices[0].IsChecked = true;
        Button(f, "OK").Command.Execute(null);
        await ShellFixture.PumpUntil(() => choosing.IsCompleted);
        Assert.Contains("CODALUS_TUNNEL_URL", (await PlanAsync(f, hello)).Environment.Keys);
    }

    [AvaloniaFact]
    public async Task A_typed_port_is_exposed_and_a_program_whose_tunnel_fails_still_runs()
    {
        var (f, fake, hello) = await OpenAsync();
        await using var _1 = f;
        using var _2 = fake;
        await CreateAsync(f, null);
        var exposing = f.Shell.ExposePortAsync(f.Shell.ActiveTunnel!);
        await Asked(f, "Expose a Port");
        f.Shell.Dialogs.InputText = "contoso.example:80";
        Assert.True(f.Shell.Dialogs.HasError);
        f.Shell.Dialogs.InputText = "8080";
        Button(f, "Expose").Command.Execute(null);
        await ShellFixture.PumpUntil(() => exposing.IsCompleted, seconds: 60);
        Assert.Equal(new Uri("http://localhost:8080"), Assert.Single(f.Shell.Tunnels.Open).Local);

        fake.Mode = "refuse";
        var plan = await PlanAsync(f, hello);
        Assert.DoesNotContain("CODALUS_TUNNEL_URL", plan.Environment.Keys);
        Assert.Contains(f.Shell.Workbench.Notifications.Items, n => n.Message.Contains("runs on its local address only", StringComparison.Ordinal) && n.Message.Contains("connection refused", StringComparison.Ordinal));

        // A missing tool is offered.
        await f.Shell.Workbench.Settings.SetAsync(Cloudflared.ToolSetting, "codalus-no-such-tool", SettingScope.User, CancellationToken.None);
        await PlanAsync(f, hello);
        Assert.Contains(f.Shell.Workbench.Notifications.Items, n => n.Actions.Contains("Install cloudflared…"));
    }

    [AvaloniaFact]
    public async Task An_Aspire_AppHosts_dashboard_never_gets_a_tunnel()
    {
        var (f, fake, hello) = await OpenAsync(appHost: true);
        await using var _1 = f;
        using var _2 = fake;
        Assert.True(f.Shell.IsAspireHost(hello));
        await CreateAsync(f, null);
        Assert.DoesNotContain("CODALUS_TUNNEL_URL", (await PlanAsync(f, hello)).Environment.Keys);
        Assert.Empty(fake.Commands);
    }

    [AvaloniaFact]
    public async Task An_untrusted_solution_has_no_tunnels()
    {
        var (f, fake, _) = await OpenAsync(trust: false);
        await using var _1 = f;
        using var _2 = fake;
        Assert.False(f.Shell.Solutions.Solution!.Trusted);
        await f.Shell.CreateTunnelAsync(); // says why, and asks nothing
        Assert.False(f.Shell.Dialogs.IsOpen);
        Assert.False(f.Shell.TunnelsWindow.CanCreate);
        Assert.Null(f.Shell.Toolbar.Tunnels);
    }
}
