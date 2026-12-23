using Codalus.Shell.Infrastructure;
using Codalus.Shell.ViewModels;
using Codalus.Workbench.Build;
using Codalus.Workbench.Localization;
using Codalus.Workbench.Output;
using Codalus.Projects.Protocol;
using Codalus.Workbench.Projects;
using Codalus.Workbench.Setup;
using Codalus.Workbench.Tunnels;

namespace Codalus.Shell;

/// <summary>
/// Public tunnels (M102, ADR 0148): the solution's tunnels, the one its runs use (None again whenever a solution opens), a
/// run's program told its public address and its page opened there, and a typed port exposed. Only in a trusted solution
/// on this machine; AI agents have no tool for any of it.
/// </summary>
public sealed partial class ShellHost
{
    private readonly Lock _tunnelGate = new();
    private IReadOnlyList<TunnelDefinition> _tunnelDefinitions = [];
    private string? _activeTunnel;
    private string? _openingMessage;

    public TunnelService Tunnels { get; } = new();

    public TunnelsViewModel TunnelsWindow { get; private set; } = null!;

    /// <summary>The solution's tunnels, in the order they were created.</summary>
    public IReadOnlyList<TunnelDefinition> TunnelDefinitions
    {
        get
        {
            lock (_tunnelGate)
            {
                return _tunnelDefinitions;
            }
        }
    }

    /// <summary>The tunnel runs use, or null (None).</summary>
    public TunnelDefinition? ActiveTunnel
    {
        get
        {
            lock (_tunnelGate)
            {
                return _tunnelDefinitions.FirstOrDefault(t => t.Name == _activeTunnel);
            }
        }
    }

    /// <summary>What a tunnel is being opened to, for the Tunnels window; null: nothing.</summary>
    public string? OpeningTunnel { get; private set; }

    /// <summary>Why tunnels can't be used now, with what to do, or null.</summary>
    public string? WhyNoTunnels =>
        Remote is not null ? Localizer.Get("msg.tunnels.notRemote", "Tunnels aren't available in a remote window. Forward the port to this machine and expose it from a local window.")
        : Solutions.Solution is not { } solution ? Localizer.Get("msg.tunnels.noSolution", "Open a solution to create a tunnel for its app.")
        : !solution.Trusted ? Localizer.Get("msg.tunnels.notTrusted", "Trust this solution's folder to use tunnels: one puts its app on the internet.")
        : null;

    public bool CanUseTunnels => WhyNoTunnels is null;

    private OutputChannel TunnelLog => Workbench.Output.GetOrCreate("codalus.tunnels", "Tunnels");

    private void InitializeTunnels()
    {
        TunnelsWindow = new TunnelsViewModel(this);
        Tunnels.Tool = () => Workbench.Settings.GetString(Cloudflared.ToolSetting);
        Tunnels.Log += (_, line) => TunnelLog.AppendLine(line);
        Tunnels.Changed += (_, _) => Ui.Post(TunnelsWindow.Refresh);
        Tunnels.Ended += (_, e) => Workbench.Notifications.Warning(Localizer.Format("msg.tunnels.ended", "The tunnel to {0} ended: {1}", e.Tunnel.Name, e.Message));
        Runs.OpenTunnel = OpenRunTunnelAsync;
        Solutions.SolutionChanged += (_, _) => Ui.Post(RefreshTunnels);
        RefreshTunnels();
    }

    private void RefreshTunnels()
    {
        TunnelsWindow.Refresh();
        Toolbar?.SetTunnels(CanUseTunnels ? new TunnelChoices([.. TunnelDefinitions.Select(t => t.Name)], ActiveTunnel?.Name) : null);
    }

    private void InitializeTunnelMenu()
    {
        Toolbar.SelectTunnel = UseTunnel;
        Toolbar.CreateTunnel = () => _ = CreateTunnelAsync();
        Toolbar.ShowTunnels = ShowTunnels;
    }

    public void ShowTunnels()
    {
        TunnelsWindow.Refresh();
        Layout.ShowToolWindow(TunnelsViewModel.ToolWindowId, focus: true);
    }

    // ------------------------------------------------------------------ the solution's tunnels

    /// <summary>A solution opened (its own tunnels, none active) or closed (none): what was open through the last one's ends.</summary>
    private void LoadTunnels(IReadOnlyList<TunnelDefinition>? definitions)
    {
        lock (_tunnelGate)
        {
            _tunnelDefinitions = definitions ?? [];
            _activeTunnel = null;
        }

        Tunnels.CloseAll();
        RefreshTunnels();
    }

    private void SetTunnel(TunnelDefinition definition)
    {
        lock (_tunnelGate)
        {
            _tunnelDefinitions = _tunnelDefinitions.Any(t => t.Name == definition.Name)
                ? [.. _tunnelDefinitions.Select(t => t.Name == definition.Name ? definition : t)]
                : [.. _tunnelDefinitions, definition];
        }

        SaveEditorSession();
        Ui.Post(RefreshTunnels);
    }

    /// <summary>Makes a tunnel the one runs use (null: None). The programs' tunnels open through another one close.</summary>
    public void UseTunnel(string? name)
    {
        lock (_tunnelGate)
        {
            _activeTunnel = name;
        }

        foreach (var open in Tunnels.Open.Where(t => t.Project is not null && t.Definition.Name != name))
        {
            Tunnels.Close(open.Id);
        }

        RefreshTunnels();
        if (name is not null && (Runs.Running.Count > 0 || Debugger.IsActive))
        {
            ShowMessage(Localizer.Format("msg.tunnels.fromNextStart", "{0} is used from the next start on.", name));
        }
    }

    /// <summary>
    /// New Tunnel: its name and who may open it, with nothing picked (the maintainer's, D95), then the addresses when it's
    /// for listed people. The new tunnel is the one the next run uses.
    /// </summary>
    public async Task CreateTunnelAsync()
    {
        if (WhyNoTunnels is { } why)
        {
            ShowMessage(why);
            return;
        }

        var solution = Solutions.Solution;
        var names = TunnelDefinitions.Select(t => t.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var suggested = Localizer.Get("msg.tunnels.defaultName", "Tunnel");
        for (var i = 2; names.Contains(suggested); i++)
        {
            suggested = Localizer.Format("msg.tunnels.defaultNameNumbered", "Tunnel {0}", i);
        }

        var next = Localizer.Get("msg.tunnels.create", "Create");
        var cancel = Localizer.Get("msg.tunnels.cancel", "Cancel");
        var title = Localizer.Get("msg.tunnels.newTunnel", "New Tunnel");
        var answer = await Dialogs.ShowAsync(new DialogRequest(
            title,
            Localizer.Get("msg.tunnels.newTunnelMessage", "A tunnel gives your running app a public URL through Cloudflare, with no account. The URL changes each time a tunnel opens. Name it, and choose who can open the URL."),
            [next, cancel])
        {
            Icon = "cloud",
            Input = suggested,
            InputSelection = (0, suggested.Length),
            Validate = name => name.Trim().Length == 0 ? Localizer.Get("msg.tunnels.nameNeeded", "Give the tunnel a name.")
                : names.Contains(name.Trim()) ? Localizer.Get("msg.tunnels.nameTaken", "This solution already has a tunnel with that name.")
                : null,
            Alternatives =
            [
                new DialogAlternative("listed", Localizer.Get("msg.tunnels.listedPeople", "Only people I list"), false)
                {
                    Description = Localizer.Get("msg.tunnels.listedPeopleDetail", "Visitors enter their email address and the one-time PIN Cloudflare sends them. Webhooks and other programs can't get in."),
                },
                new DialogAlternative("anyone", Localizer.Get("msg.tunnels.anyone", "Anyone with the URL"), false)
                {
                    Description = Localizer.Get("msg.tunnels.anyoneDetail", "For webhooks and quick tests."),
                    Note = Localizer.Get("msg.tunnels.anyoneNote", "Your app is open to the internet while the tunnel is, with its test data and error pages."),
                },
            ],
            AlternativeRequired = true,
        }).ConfigureAwait(true);
        if (answer.Button != next || answer.Checked.Count == 0)
        {
            return;
        }

        IReadOnlyList<string> emails = [];
        if (answer.Checked.Contains("listed"))
        {
            var people = await Dialogs.ShowAsync(new DialogRequest(
                title,
                Localizer.Get("msg.tunnels.emails", "Email addresses that can open the tunnel, separated by commas. *@contoso.com lets in everyone at contoso.com."),
                [next, cancel])
            {
                Icon = "cloud",
                Input = string.Empty,
                Validate = text => TunnelDefinition.ParseEmails(text, out var invalid).Count == 0 ? Localizer.Get("msg.tunnels.emailNeeded", "Enter at least one email address.")
                    : invalid is not null ? Localizer.Format("msg.tunnels.notAnEmail", "'{0}' isn't an email address.", invalid)
                    : null,
            }).ConfigureAwait(true);
            if (people.Button != next || people.Input is null)
            {
                return;
            }

            emails = TunnelDefinition.ParseEmails(people.Input, out _);
        }

        if (!CanUseTunnels || Solutions.Solution?.Path != solution?.Path)
        {
            return; // another solution opened meanwhile: the tunnel isn't its
        }

        var name = answer.Input!.Trim();
        SetTunnel(new TunnelDefinition(name, emails));
        UseTunnel(name);
        ShowTunnels();
        TunnelsWindow.Select(name);
    }

    public async Task DeleteTunnelAsync(TunnelDefinition definition)
    {
        if (!await Dialogs.ConfirmAsync(
            Localizer.Format("msg.tunnels.deleteTitle", "Delete '{0}'?", definition.Name),
            Localizer.Get("msg.tunnels.deleteMessage", "What is open through it closes, and its URLs stop working."),
            Localizer.Get("msg.tunnels.delete", "Delete")).ConfigureAwait(true))
        {
            return;
        }

        lock (_tunnelGate)
        {
            _tunnelDefinitions = [.. _tunnelDefinitions.Where(t => t.Name != definition.Name)];
            _activeTunnel = _activeTunnel == definition.Name ? null : _activeTunnel;
        }

        foreach (var open in Tunnels.Open.Where(t => t.Definition.Name == definition.Name))
        {
            Tunnels.Close(open.Id);
        }

        SaveEditorSession();
        RefreshTunnels();
    }

    // ------------------------------------------------------------------ runs

    /// <summary>
    /// The active tunnel for a program about to start (<see cref="RunService.OpenTunnel"/>): opened to its address before it
    /// starts, as it's told its URL. A tunnel that can't open doesn't keep the program from starting: it's said, and the
    /// program runs on its local address.
    /// </summary>
    private async Task<LaunchPlan> OpenRunTunnelAsync(RunInfo info, LaunchPlan plan, CancellationToken cancellationToken)
    {
        // An AppHost's own address is the Aspire dashboard: the resources' environment and logs, never for the internet.
        if (ActiveTunnel is not { } tunnel || !CanUseTunnels || IsAspireHost(info.Path))
        {
            return plan;
        }

        var urls = plan.Environment.GetValueOrDefault("ASPNETCORE_URLS");
        if (TunnelAddresses.Choose(urls) is not { } local)
        {
            return plan; // not a web program, or one whose address isn't known before it runs
        }

        OpenTunnel? own = null;
        if (await IsTunneledAsync(tunnel, info.Path).ConfigureAwait(false))
        {
            own = await TryOpenTunnelAsync(ActiveTunnel ?? tunnel, Path.GetFileNameWithoutExtension(info.Path), local, info.Path, cancellationToken).ConfigureAwait(false);
        }

        var before = Tunnels.Open.Where(t => t.Project is not null && t.Definition.Name == tunnel.Name && !SolutionService.PathComparer.Equals(t.Project, info.Path));
        var variables = new Dictionary<string, string>(plan.Environment, StringComparer.Ordinal);
        foreach (var (name, value) in TunnelAddresses.Variables(own, before))
        {
            variables[name] = value;
        }

        return plan with
        {
            Environment = variables,
            Notes = own is null ? plan.Notes : [.. plan.Notes, Localizer.Format("msg.tunnels.publicUrl", "Public URL: {0} ({1})", own.Public, TunnelRow.Access(own.Definition))],
        };
    }

    /// <summary>
    /// Whether a project gets the tunnel: the one startup project always; of several, the ones ticked, asked the first time.
    /// </summary>
    private async Task<bool> IsTunneledAsync(TunnelDefinition tunnel, string project)
    {
        if (!Runs.MultipleStartup && SolutionService.PathComparer.Equals(Runs.StartupProject, project))
        {
            return true;
        }

        if (tunnel.Services is null && Runs.MultipleStartup)
        {
            await ChooseTunnelServicesAsync(tunnel).ConfigureAwait(false);
            tunnel = ActiveTunnel ?? tunnel;
            if (tunnel.Services is null)
            {
                return false; // cancelled: nothing is exposed, and the next start asks again
            }
        }

        return tunnel.Services?.Contains(project, SolutionService.PathComparer) == true;
    }

    /// <summary>Which projects get the tunnel when several start together: none ticked until the user does.</summary>
    public async Task ChooseTunnelServicesAsync(TunnelDefinition definition)
    {
        var projects = Runs.MultipleStartup
            ? Runs.StartupEntries.Where(e => e.Action != StartupAction.None).Select(e => e.Project)
            : Solutions.Projects.Values.Where(p => Runs.IsExecutable(p.Path)).Select(p => p.Path);
        projects = projects.Where(p => !IsAspireHost(p));
        var use = Localizer.Get("msg.tunnels.useTunnel", "OK");
        var answer = await Dialogs.ShowAsync(new DialogRequest(
            Localizer.Format("msg.tunnels.chooseProjects", "Projects behind '{0}'", definition.Name),
            Localizer.Get("msg.tunnels.chooseProjectsMessage", "When several projects start together, only the ones ticked get a public URL. A single startup project always does."),
            [use, Localizer.Get("msg.tunnels.cancel", "Cancel")])
        {
            Icon = "cloud",
            Choices = [.. projects.Order(StringComparer.OrdinalIgnoreCase).Select(p => new DialogChoice(p, Path.GetFileNameWithoutExtension(p), definition.Services?.Contains(p, SolutionService.PathComparer) == true) { IsCode = false })],
        }).ConfigureAwait(false);
        if (answer.Button != use || !TunnelDefinitions.Any(t => t.Name == definition.Name))
        {
            return;
        }

        SetTunnel(definition with { Services = answer.Checked });
        foreach (var open in Tunnels.Open.Where(t => t.Definition.Name == definition.Name && t.Project is { } project
            && Runs.MultipleStartup && !answer.Checked.Contains(project, SolutionService.PathComparer)))
        {
            Tunnels.Close(open.Id);
        }
    }

    private async Task<OpenTunnel?> TryOpenTunnelAsync(TunnelDefinition definition, string name, Uri local, string? project, CancellationToken cancellationToken)
    {
        // Stop during a start ends the wait, whatever token its caller has.
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, project is null ? CancellationToken.None : Volatile.Read(ref _launch)?.Token ?? CancellationToken.None, _lifetime.Token);
        SetOpening(name);
        try
        {
            var tunnel = await Tunnels.OpenAsync(definition, name, local, project, cancel.Token).ConfigureAwait(false);
            TunnelLog.AppendLine(Localizer.Format("msg.tunnels.leadsTo", "{0} leads to {1} ({2})", tunnel.Public, local, name));
            return tunnel;
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch (TunnelException ex) when (ex.ToolMissing)
        {
            var install = Localizer.Get("msg.tunnels.install", "Install cloudflared…");
            var notification = Workbench.Notifications.Error(ex.Message, install);
            _ = notification.Result.ContinueWith(
                t =>
                {
                    if (t.Result == install)
                    {
                        Ui.Post(() => _ = InstallToolAsync(new ToolStatus("cloudflared", "cloudflared", false, ToolState.Missing, Localizer.Get("msg.tunnels.neededFor", "Tunnels through Cloudflare"))));
                    }
                },
                TaskScheduler.Default);
            return null;
        }
        catch (Exception ex) when (ex is TunnelException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Workbench.Notifications.Error(project is null
                ? Localizer.Format("msg.tunnels.couldNotOpen", "The tunnel to {0} couldn't be opened: {1}", name, ex.Message)
                : Localizer.Format("msg.tunnels.runsWithout", "The tunnel to {0} couldn't be opened, so it runs on its local address only: {1}", name, ex.Message));
            return null;
        }
        finally
        {
            SetOpening(null);
        }
    }

    private void SetOpening(string? name) => Ui.Post(() =>
    {
        OpeningTunnel = name;
        TunnelsWindow.Refresh();
        if (name is not null)
        {
            _openingMessage = Localizer.Format("msg.tunnels.opening", "Opening a tunnel to {0}…", name);
            StatusBar.ShowMessage(_openingMessage);
        }
        else if (StatusBar.Message == _openingMessage)
        {
            StatusBar.ClearMessage();
        }
    });

    /// <summary>The page a run opens: at the public address when a tunnel leads to it.</summary>
    private Uri RunPage(Uri page) => Tunnels.PublicUrl(page) ?? page;

    // ------------------------------------------------------------------ a port

    /// <summary>Expose Port: a port of this machine typed by the user (a container's, another program's), through a tunnel.</summary>
    public async Task ExposePortAsync(TunnelDefinition definition)
    {
        var expose = Localizer.Get("msg.tunnels.expose", "Expose");
        var answer = await Dialogs.ShowAsync(new DialogRequest(
            Localizer.Get("msg.tunnels.exposePort", "Expose a Port"),
            Localizer.Format("msg.tunnels.exposePortMessage", "The port of this machine that gets a public URL through '{0}', such as 8080 or https://localhost:8443. Who can open it: {1}.", definition.Name, TunnelRow.Access(definition)),
            [expose, Localizer.Get("msg.tunnels.cancel", "Cancel")])
        {
            Icon = "cloud",
            Input = string.Empty,
            Validate = text => TunnelAddresses.Parse(text) is null ? Localizer.Get("msg.tunnels.notAPort", "Enter a port from 1 to 65535, or an address on localhost.") : null,
        }).ConfigureAwait(true);
        if (answer.Button == expose && TunnelAddresses.Parse(answer.Input ?? string.Empty) is { } local && CanUseTunnels && TunnelDefinitions.Any(t => t.Name == definition.Name))
        {
            await TryOpenTunnelAsync(definition, local.Authority, local, project: null, CancellationToken.None).ConfigureAwait(true);
        }
    }
}
