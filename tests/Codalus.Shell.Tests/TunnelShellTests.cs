using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Codalus.Shell.ViewModels;
using Codalus.Shell.Views;
using Codalus.Tests;
using Codalus.Workbench.Aspire;
using Codalus.Workbench.Build;
using Codalus.Workbench.Containers;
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
        f.Shell.Tunnels.Resolves = (_, _) => Task.FromResult<bool?>(true); // no test asks real DNS
        f.Shell.Tunnels.FirstLook = TimeSpan.Zero;
        f.Shell.Tunnels.LookAgain = TimeSpan.FromMilliseconds(20);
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

    /// <summary>New Tunnel's first question (its name and service) answered; the second is who may open it.</summary>
    private static async Task NextAsync(ShellFixture f, string provider = "cloudflare")
    {
        await Asked(f, "New Tunnel");
        Assert.Equal("cloudflare", Assert.Single(f.Shell.Dialogs.Alternatives, a => a.IsSelected).Id);
        f.Shell.Dialogs.Alternatives.Single(a => a.Id == provider).IsSelected = true;
        Button(f, "Next").Command.Execute(null);
        await ShellFixture.PumpUntil(() => f.Shell.Dialogs.IsOpen && f.Shell.Dialogs.Alternatives.Any(a => a.Id == "anyone"));
    }

    private static async Task CreateAsync(ShellFixture f, string? emails, string provider = "cloudflare")
    {
        var creating = f.Shell.CreateTunnelAsync();
        await NextAsync(f, provider);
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
        await NextAsync(f);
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
        await ShellFixture.PumpUntil(() => f.Window.GetVisualDescendants().OfType<TunnelsView>().Any() && f.Shell.TunnelsWindow.Rows is [_, { IsReady: true }]);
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
    public async Task An_ngrok_tunnel_goes_through_the_users_ngrok_and_is_kept_as_one()
    {
        var (f, fake, hello) = await OpenAsync();
        await using var _1 = f;
        using var _2 = fake;
        await f.Shell.Workbench.Settings.SetAsync(Ngrok.ToolSetting, FakeCloudflared.Setting, SettingScope.User, CancellationToken.None);
        await CreateAsync(f, "ada@contoso.com", "ngrok");
        Assert.Equal("ada@contoso.com, through ngrok", f.Shell.TunnelsWindow.Rows[0].Detail);
        Assert.Equal("https://quiet-river-sample.ngrok-free.app/", (await PlanAsync(f, hello)).Environment["CODALUS_TUNNEL_URL"]);

        var solution = f.Shell.Solutions.Solution!.Path;
        await f.Shell.CloseSolutionAsync();
        await f.Shell.OpenSolutionAsync(solution);
        await ShellFixture.PumpUntil(() => f.Shell.TunnelDefinitions.Count == 1, seconds: 60);
        Assert.Equal(Ngrok.ProviderId, f.Shell.TunnelDefinitions[0].Provider);
    }

    [AvaloniaFact]
    public async Task A_page_waits_for_its_public_name_and_opens_at_its_local_address_when_that_is_late()
    {
        var (f, fake, hello) = await OpenAsync();
        await using var _1 = f;
        using var _2 = fake;
        var opened = new List<Uri>();
        f.Shell.OpenExternalUrl = opened.Add;
        var published = false;
        f.Shell.Tunnels.Resolves = (_, _) => Task.FromResult<bool?>(Volatile.Read(ref published));
        f.Shell.Tunnels.Grace = TimeSpan.FromSeconds(1);
        await CreateAsync(f, null);
        await PlanAsync(f, hello);

        // Opened now, the browser would remember that the name doesn't exist.
        var page = new Uri("https://localhost:7032/swagger");
        f.Shell.TryOpenExternalUrl(page);
        Assert.Empty(opened);
        await ShellFixture.PumpUntil(() => opened.Count == 1);
        Assert.Equal(page, opened[0]);
        await ShellFixture.PumpUntil(() => f.Shell.Workbench.Notifications.Items.Any(n => n.Message.StartsWith("Cloudflare hasn't published the public URL of Hello yet", StringComparison.Ordinal)));
        await ShellFixture.PumpUntil(() => f.Shell.TunnelsWindow.Rows is [_, { IsWaiting: true }]);
        var row = f.Shell.TunnelsWindow.Rows[1];
        Assert.Equal("Hello, https://quiet-river-sample-1.trycloudflare.com/, not published yet", row.AccessibleName);
        f.Shell.TunnelsWindow.Selected = row;
        f.Shell.TunnelsWindow.Browse();
        Assert.Single(opened);

        Volatile.Write(ref published, true);
        await ShellFixture.PumpUntil(() => f.Shell.Workbench.Notifications.Items.Any(n => n.Actions.Contains("Open in Browser")));
        var news = f.Shell.Workbench.Notifications.Items.Single(n => n.Actions.Contains("Open in Browser"));
        Assert.Equal("The public URL of Hello works now: https://quiet-river-sample-1.trycloudflare.com/", news.Message);
        await ShellFixture.PumpUntil(() => f.Shell.TunnelsWindow.Rows is [_, { IsReady: true }]);
        f.Shell.TryOpenExternalUrl(page);
        Assert.Equal(new Uri("https://quiet-river-sample-1.trycloudflare.com/swagger"), opened[^1]);
    }

    [AvaloniaFact]
    public async Task An_ngrok_too_old_for_the_account_is_updated_from_the_message()
    {
        var (f, fake, hello) = await OpenAsync();
        await using var _1 = f;
        using var _2 = fake;
        await f.Shell.Workbench.Settings.SetAsync(Ngrok.ToolSetting, FakeCloudflared.Setting, SettingScope.User, CancellationToken.None);
        await CreateAsync(f, null, "ngrok");
        fake.Mode = "outdated";
        Assert.DoesNotContain("CODALUS_TUNNEL_URL", (await PlanAsync(f, hello)).Environment.Keys);
        var error = Assert.Single(f.Shell.Workbench.Notifications.Items, n => n.Actions.Contains("Update ngrok"));
        Assert.StartsWith("The tunnel to Hello couldn't be opened, so it runs on its local address only: ngrok 3.19.0 is too old: your account needs 3.31.0 or later. Codalus IDE runs ", error.Message, StringComparison.Ordinal);

        // The stand-in finds its folder in the IDE's environment here: the update isn't a tunnel's process.
        Environment.SetEnvironmentVariable(fake.Variable.Key, fake.Variable.Value);
        try
        {
            fake.Mode = "stuck";
            await f.Shell.UpdateTunnelToolAsync(TunnelProvider.Find(Ngrok.ProviderId)!);
            Assert.Contains(f.Shell.Workbench.Notifications.Items, n => n.Actions.Contains("Open Download Page"));
            fake.Mode = "outdated";
            await f.Shell.UpdateTunnelToolAsync(TunnelProvider.Find(Ngrok.ProviderId)!);
        }
        finally
        {
            Environment.SetEnvironmentVariable(fake.Variable.Key, null);
        }

        Assert.Contains(f.Shell.Workbench.Notifications.Items, n => n.Message.StartsWith("ngrok is updated.", StringComparison.Ordinal));
        Assert.Contains("CODALUS_TUNNEL_URL", (await PlanAsync(f, hello)).Environment.Keys);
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
        await Asked(f, "Services behind 'Tunnel'");
        Assert.False(Assert.Single(f.Shell.Dialogs.Choices).IsChecked);
        f.Shell.Dialogs.Cancel();
        await ShellFixture.PumpUntil(() => first.IsCompleted);
        Assert.Empty(fake.Commands);

        // OK with none ticked is an answer: not asked again, still nothing exposed.
        var second = f.Shell.Runs.LaunchPlanAsync(hello, CancellationToken.None);
        await Asked(f, "Services behind 'Tunnel'");
        Button(f, "OK").Command.Execute(null);
        await ShellFixture.PumpUntil(() => second.IsCompleted);
        await PlanAsync(f, hello);
        Assert.Empty(fake.Commands);

        var choosing = f.Shell.ChooseTunnelServicesAsync(f.Shell.ActiveTunnel!);
        await Asked(f, "Services behind 'Tunnel'");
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

    /// <summary>A stand-in for docker whose compose app has a web front on the port in <paramref name="port"/> and a database.</summary>
    private static string StandInEngine(string folder, string port)
    {
        var script = Path.Combine(folder, "docker-stand-in");
        StandInScript.Write(script, $$"""
            #!/bin/sh
            printf '%s\n' "$*" >> '{{port}}.log'
            case "$1" in
              version) echo linux ;;
              ps)
                case "$*" in
                  *service=front*) printf '1\tshop-front-1\tfront\trunning\tUp\t0.0.0.0:%s->8080/tcp, [::]:%s->8080/tcp\n' "$(cat '{{port}}')" "$(cat '{{port}}')" ;;
                  *service=db*) printf '2\tshop-db-1\tdb\trunning\tUp\t127.0.0.1:5432->5432/tcp\n' ;;
                esac ;;
              compose)
                case "$*" in
                  *" config "*) echo "unknown flag: --format" >&2; exit 1 ;;
                esac ;;
            esac
            exit 0
            """);
        return script;
    }

    [AvaloniaFact]
    public async Task Compose_services_that_are_ticked_get_tunnels_once_they_run()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The stand-in engine is a shell script (Linux and macOS).");
        var (f, fake, _) = await OpenAsync();
        await using var _1 = f;
        using var _2 = fake;
        var port = Path.Combine(f.UserData, "port");
        await File.WriteAllTextAsync(port, "5001", TestContext.Current.CancellationToken);
        await f.Shell.Workbench.Settings.SetAsync(ContainerEngine.ToolSetting, StandInEngine(f.UserData, port), SettingScope.User, CancellationToken.None);
        var file = Path.Combine(f.Shell.Solutions.Solution!.Directory, "compose.yaml");
        await File.WriteAllTextAsync(file, "services:\n  front:\n    image: contoso/front\n  db:\n    image: contoso/db\n", TestContext.Current.CancellationToken);

        Assert.True(await f.Shell.ComposeUpAsync(file)); // no tunnel is used: nothing asked
        await CreateAsync(f, null); // the services run already: which of them?
        await Asked(f, "Services behind 'Tunnel'");
        Assert.Equal(["db http://localhost:5432", "front http://localhost:5001"], f.Shell.Dialogs.Choices.Select(c => $"{c.Label} {c.Detail}"));
        Assert.DoesNotContain(f.Shell.Dialogs.Choices, c => c.IsChecked);
        Assert.Empty(fake.Commands);
        f.Shell.Dialogs.Choices[1].IsChecked = true;
        Button(f, "OK").Command.Execute(null);
        await ShellFixture.PumpUntil(() => f.Shell.Tunnels.Open.Count == 1, seconds: 60);
        Assert.Equal(("front", new Uri("http://localhost:5001")), (f.Shell.Tunnels.Open[0].Name, f.Shell.Tunnels.Open[0].Local));
        await ShellFixture.PumpUntil(() => f.Shell.ContainerLog.GetText().Contains("[front] Public URL: https://quiet-river-sample-1.trycloudflare.com/ (", StringComparison.Ordinal));

        // The next Compose Up doesn't ask again: the same port keeps its URL, another one gets a new tunnel in its place.
        Assert.True(await f.Shell.ComposeUpAsync(file));
        await ShellFixture.PumpUntil(() => f.Shell.ContainerLog.GetText().Split("[front] Public URL:").Length == 3, seconds: 60);
        Assert.Single(fake.Commands);
        await File.WriteAllTextAsync(port, "5002", TestContext.Current.CancellationToken);
        Assert.True(await f.Shell.ComposeUpAsync(file));
        await ShellFixture.PumpUntil(() => f.Shell.Tunnels.Open is [{ Local.Port: 5002 }], seconds: 60);
        Assert.False(f.Shell.Dialogs.IsOpen);

        // Unticked while it runs, its tunnel closes; ticked again, it opens.
        foreach (var ticked in new[] { false, true })
        {
            var choosing = f.Shell.ChooseTunnelServicesAsync(f.Shell.ActiveTunnel!);
            await Asked(f, "Services behind 'Tunnel'");
            Assert.Equal(!ticked, f.Shell.Dialogs.Choices.Single(c => c.Label == "front").IsChecked);
            f.Shell.Dialogs.Choices.Single(c => c.Label == "front").IsChecked = ticked;
            Button(f, "OK").Command.Execute(null);
            await ShellFixture.PumpUntil(() => choosing.IsCompleted, seconds: 60);
            Assert.Equal(ticked ? 1 : 0, f.Shell.Tunnels.Open.Count);
        }

        Assert.True(await f.Shell.ComposeDownAsync(file));
        Assert.Empty(f.Shell.Tunnels.Open);
    }

    [AvaloniaFact]
    public async Task A_project_in_a_container_of_its_own_is_told_its_public_address()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The stand-in engine is a shell script (Linux and macOS).");
        var (f, fake, hello) = await OpenAsync();
        await using var _1 = f;
        using var _2 = fake;
        var port = Path.Combine(f.UserData, "port");
        await f.Shell.Workbench.Settings.SetAsync(ContainerEngine.ToolSetting, StandInEngine(f.UserData, port), SettingScope.User, CancellationToken.None);
        await File.WriteAllTextAsync(Path.Combine(Path.GetDirectoryName(hello)!, "Dockerfile"), "FROM contoso/aspnet AS base\nEXPOSE 8080\nFROM base AS final\n", TestContext.Current.CancellationToken);
        await CreateAsync(f, null);
        var (info, _, _) = await f.Shell.Runs.GetProfilesAsync(hello, TestContext.Current.CancellationToken);
        var profile = new LaunchProfile("Container (Dockerfile)", LaunchProfile.Docker);

        // The port is one the system handed out: the tunnel to it closes with the container.
        Assert.True(await f.Shell.StartInContainerAsync(hello, info, profile, debug: false));
        await ShellFixture.PumpUntil(() => f.Shell.Tunnels.Open.Count == 0, seconds: 60);
        var run = Assert.Single(await File.ReadAllLinesAsync(port + ".log", TestContext.Current.CancellationToken), c => c.StartsWith("run ", StringComparison.Ordinal));
        Assert.Contains("CODALUS_TUNNEL_URL=https://quiet-river-sample-1.trycloudflare.com/", run, StringComparison.Ordinal);

        // One the profile names keeps its URL for the next run.
        Assert.True(await f.Shell.StartInContainerAsync(hello, info, profile with { HttpPort = 5099 }, debug: false));
        await ShellFixture.PumpUntil(() => f.Shell.Runs.Running.Count == 0, seconds: 60);
        Assert.Equal(new Uri("http://localhost:5099"), Assert.Single(f.Shell.Tunnels.Open).Local);
        Assert.Contains("--url http://localhost:5099", fake.Commands[1], StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public async Task Aspire_resources_that_are_ticked_get_tunnels_and_the_dashboard_isnt_offered()
    {
        var (f, fake, hello) = await OpenAsync(appHost: true);
        await using var _1 = f;
        using var _2 = fake;
        await CreateAsync(f, null);
        f.Shell.TunnelSettleTime = TimeSpan.FromMilliseconds(50);
        using var client = new AspireResourceClient(new Uri("http://localhost:1"), "key");
        f.Shell.AspireWindow.Attach("AppHost", client);

        static AspireResource Resource(string name, string state, string url) =>
            new(name + "-abc", "Project", name, state, null, [new AspireUrl("http", url, false)], [], [], [], false);
        Task Apply(params AspireResource[] resources)
        {
            f.Shell.AspireWindow.Apply(new AspireResourceChange(resources, null, null));
            return f.Shell.TunnelAspireAsync(hello, CancellationToken.None);
        }

        // The question waits for the list to be still, and is asked once however often the resources change.
        var dashboard = Resource("aspire-dashboard", "Running", "https://localhost:17001");
        _ = Apply(dashboard, Resource("api", "Starting", "http://localhost:5101"));
        _ = Apply(dashboard, Resource("api", "Running", "http://localhost:5101"));
        _ = Apply(dashboard, Resource("api", "Running", "http://localhost:5101"), Resource("web", "Running", "http://web.dev.localhost:41000"));
        await Asked(f, "Services behind 'Tunnel'");
        Assert.Equal(["api", "web"], f.Shell.Dialogs.Choices.Select(c => c.Label));
        f.Shell.Dialogs.Cancel();
        await Apply(dashboard, Resource("api", "Running", "http://localhost:5101"));
        Assert.False(f.Shell.Dialogs.IsOpen); // cancelled: not asked again in this run
        Assert.Empty(fake.Commands);

        var all = new[] { dashboard, Resource("api", "Running", "http://localhost:5101"), Resource("web", "Running", "http://web.dev.localhost:41000") };
        await Apply(all);
        var choosing = f.Shell.ChooseTunnelServicesAsync(f.Shell.ActiveTunnel!);
        await Asked(f, "Services behind 'Tunnel'");
        foreach (var choice in f.Shell.Dialogs.Choices)
        {
            choice.IsChecked = true;
        }

        Button(f, "OK").Command.Execute(null);
        await ShellFixture.PumpUntil(() => choosing.IsCompleted, seconds: 60);
        Assert.Equal([new Uri("http://localhost:5101"), new Uri("http://localhost:41000")], f.Shell.Tunnels.Open.Select(t => t.Local));

        // One the user closes stays closed while the others change.
        f.Shell.Tunnels.Close(f.Shell.Tunnels.Open[0].Id);
        await Apply(dashboard, all[1]);
        await Apply(all);
        Assert.Equal("web", Assert.Single(f.Shell.Tunnels.Open).Name);

        // The AppHost stops: a port the system handed out is anyone's now, one of the project's own keeps its URL.
        await Apply(dashboard, all[2], Resource("api", "Running", "http://localhost:5102"));
        Assert.Equal(["web", "api"], f.Shell.Tunnels.Open.Select(t => t.Name));
        f.Shell.EndTunnelTargets(hello, closeAll: false);
        Assert.Equal("api", Assert.Single(f.Shell.Tunnels.Open).Name);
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
