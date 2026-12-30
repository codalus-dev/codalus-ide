using System.Collections.Concurrent;
using System.Globalization;
using Codalus.Shell.Infrastructure;
using Codalus.Shell.ViewModels;
using Codalus.Workbench.Build;
using Codalus.Workbench.Containers;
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

    /// <summary>The services that run now, by what started them (a compose file, an AppHost's project).</summary>
    private readonly Dictionary<string, IReadOnlyList<TunnelTarget>> _tunnelTargets = new(SolutionService.PathComparer);

    /// <summary>The services a tunnel was opened to (or tried) since they started: one the user closes stays closed.</summary>
    private readonly HashSet<TunnelTarget> _tunnelsOffered = [];

    /// <summary>The groups whose question was cancelled since they started: not asked again until the next start.</summary>
    private readonly HashSet<string> _tunnelsDeclined = new(SolutionService.PathComparer);

    private readonly SemaphoreSlim _tunnelServices = new(1, 1);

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
        Tunnels.Tool = provider => Workbench.Settings.GetString(provider.ToolSetting);
        Tunnels.Log += (_, line) => TunnelLog.AppendLine(line);
        Tunnels.Changed += (_, _) => Ui.Post(TunnelsWindow.Refresh);
        Tunnels.Ended += (_, e) => Workbench.Notifications.Warning(Localizer.Format("msg.tunnels.ended", "The tunnel to {0} ended: {1}", e.Tunnel.Name, e.Message));
        Tunnels.Delayed += (_, tunnel) =>
        {
            var message = Localizer.Format("msg.tunnels.late", "{0} hasn't published the public URL of {1} yet, so nobody can open it. This can take several minutes. Keep the tunnel open, as a new one starts the wait again. Codalus IDE tells you when the URL works.", TunnelProvider.Find(tunnel.Definition.Provider)?.Name, tunnel.Name);
            TunnelLog.AppendLine(message);
            Workbench.Notifications.Warning(message);
        };
        Tunnels.Published += (_, tunnel) => OnTunnelPublished(tunnel);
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
            _tunnelTargets.Clear();
            _tunnelsOffered.Clear();
            _tunnelsDeclined.Clear();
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
        if (name is null)
        {
            return;
        }

        var running = RunningTunnelGroups();
        foreach (var group in running)
        {
            _ = OpenServiceTunnelsAsync(group, again: true); // its services run already, and aren't told their URLs
        }

        if (running.Count == 0 && (Runs.Running.Count > 0 || Debugger.IsActive))
        {
            ShowMessage(Localizer.Format("msg.tunnels.fromNextStart", "{0} is used from the next start on.", name));
        }
    }

    /// <summary>
    /// New Tunnel: its name and service, who may open it, with nothing picked (the maintainer's, D95), then the addresses
    /// when it's for listed people. The new tunnel is the one the next run uses.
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

        var next = Localizer.Get("msg.tunnels.next", "Next");
        var create = Localizer.Get("msg.tunnels.create", "Create");
        var cancel = Localizer.Get("msg.tunnels.cancel", "Cancel");
        var title = Localizer.Get("msg.tunnels.newTunnel", "New Tunnel");
        var service = await Dialogs.ShowAsync(new DialogRequest(
            title,
            Localizer.Get("msg.tunnels.nameAndService", "A tunnel gives your running app a public URL. Name it, and choose the service it goes through."),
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
                new DialogAlternative(Cloudflared.ProviderId, "Cloudflare", true) { Description = Localizer.Get("msg.tunnels.cloudflareDetail", "Free, with no account. The URL changes each time a tunnel opens.") },
                new DialogAlternative(Ngrok.ProviderId, "ngrok", false) { Description = Localizer.Get("msg.tunnels.ngrokDetail", "With your ngrok account. The URL stays the same. On the free plan, one service at a time, and browsers show ngrok's warning page first.") },
            ],
        }).ConfigureAwait(true);
        if (service.Button != next || service.Checked.Count == 0)
        {
            return;
        }

        var name = service.Input!.Trim();
        var provider = service.Checked[0];
        var answer = await Dialogs.ShowAsync(new DialogRequest(
            title,
            Localizer.Format("msg.tunnels.whoCanOpen", "Who can open the URLs of '{0}'?", name),
            [create, cancel])
        {
            Icon = "cloud",
            Alternatives =
            [
                new DialogAlternative("listed", Localizer.Get("msg.tunnels.listedPeople", "Only people I list"), false)
                {
                    Description = provider == Ngrok.ProviderId
                        ? Localizer.Get("msg.tunnels.listedPeopleNgrok", "Visitors sign in with their Google account. Webhooks and other programs can't get in. ngrok's free plan allows a few visitors a month.")
                        : Localizer.Get("msg.tunnels.listedPeopleDetail", "Visitors enter their email address and the one-time PIN Cloudflare sends them. Webhooks and other programs can't get in."),
                },
                new DialogAlternative("anyone", Localizer.Get("msg.tunnels.anyone", "Anyone with the URL"), false)
                {
                    Description = Localizer.Get("msg.tunnels.anyoneDetail", "For webhooks and quick tests."),
                    Note = Localizer.Get("msg.tunnels.anyoneNote", "Your app is open to the internet while the tunnel is, with its test data and error pages."),
                },
            ],
            AlternativeRequired = true,
        }).ConfigureAwait(true);
        if (answer.Button != create || answer.Checked.Count == 0)
        {
            return;
        }

        IReadOnlyList<string> emails = [];
        if (answer.Checked.Contains("listed"))
        {
            var people = await Dialogs.ShowAsync(new DialogRequest(
                title,
                Localizer.Get("msg.tunnels.emails", "Email addresses that can open the tunnel, separated by commas. *@contoso.com lets in everyone at contoso.com."),
                [create, cancel])
            {
                Icon = "cloud",
                Input = string.Empty,
                Validate = text => TunnelDefinition.ParseEmails(text, out var invalid).Count == 0 ? Localizer.Get("msg.tunnels.emailNeeded", "Enter at least one email address.")
                    : invalid is not null ? Localizer.Format("msg.tunnels.notAnEmail", "'{0}' isn't an email address.", invalid)
                    : null,
            }).ConfigureAwait(true);
            if (people.Button != create || people.Input is null)
            {
                return;
            }

            emails = TunnelDefinition.ParseEmails(people.Input, out _);
        }

        if (!CanUseTunnels || Solutions.Solution?.Path != solution?.Path)
        {
            return; // another solution opened meanwhile: the tunnel isn't its
        }

        SetTunnel(new TunnelDefinition(name, emails) { Provider = provider });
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

        var (own, tunnelVariables) = await OpenProjectTunnelAsync(tunnel, info.Path, local, cancellationToken).ConfigureAwait(false);
        var variables = new Dictionary<string, string>(plan.Environment, StringComparer.Ordinal);
        foreach (var (name, value) in tunnelVariables)
        {
            variables[name] = value;
        }

        return plan with
        {
            Environment = variables,
            Notes = own is null ? plan.Notes : [.. plan.Notes, PublicUrlNote(own)],
        };
    }

    private static string PublicUrlNote(OpenTunnel tunnel) => Localizer.Format("msg.tunnels.publicUrl", "Public URL: {0} ({1})", tunnel.Public, TunnelRow.Access(tunnel.Definition));

    /// <summary>A project's tunnel, when it gets one, and the variables that tell it its URL and those of the ones before it.</summary>
    private async Task<(OpenTunnel? Own, IReadOnlyDictionary<string, string> Variables)> OpenProjectTunnelAsync(TunnelDefinition tunnel, string project, Uri local, CancellationToken cancellationToken)
    {
        OpenTunnel? own = null;
        if (await IsTunneledAsync(tunnel, project).ConfigureAwait(false))
        {
            own = await TryOpenTunnelAsync(ActiveTunnel ?? tunnel, Path.GetFileNameWithoutExtension(project), local, project, cancellationToken).ConfigureAwait(false);
        }

        var before = Tunnels.Open.Where(t => t.Project is not null && t.Definition.Name == tunnel.Name && !SolutionService.PathComparer.Equals(t.Project, project));
        return (own, TunnelAddresses.Variables(own, before));
    }

    /// <summary>
    /// The tunnel of a project that runs in a container of its own, opened to the port it's published on before the
    /// container starts, as its program is told its URL.
    /// </summary>
    private async Task<(ContainerLaunch Launch, OpenTunnel? Tunnel)> OpenContainerTunnelAsync(ContainerLaunch launch)
    {
        if (ActiveTunnel is not { } tunnel || !CanUseTunnels || launch.HttpHostPort is not { } port)
        {
            return (launch, null);
        }

        var local = TunnelAddresses.Parse(port.ToString(CultureInfo.InvariantCulture))!;
        var (own, variables) = await OpenProjectTunnelAsync(tunnel, launch.Project, local, CancellationToken.None).ConfigureAwait(true);
        if (own is not null && TunnelAddresses.IsHandedOut(local))
        {
            _containerTunnels[launch.Name] = own.Id;
        }

        return (launch.With(variables), own);
    }

    /// <summary>The tunnels that close with their container, by its name: its port is free for any program after it.</summary>
    private readonly ConcurrentDictionary<string, string> _containerTunnels = new(StringComparer.Ordinal);

    private void CloseContainerTunnel(string container)
    {
        if (_containerTunnels.TryRemove(container, out var id))
        {
            Tunnels.Close(id);
        }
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

        if (Runs.MultipleStartup && !tunnel.IsAnswered(TunnelTargets.StartupGroup))
        {
            await AskTunnelServicesAsync(tunnel, StartupChoices(), [TunnelTargets.StartupGroup]).ConfigureAwait(false);
            tunnel = ActiveTunnel ?? tunnel;
            if (!tunnel.IsAnswered(TunnelTargets.StartupGroup))
            {
                return false; // cancelled: nothing is exposed, and the next start asks again
            }
        }

        return tunnel.Services.Contains(project, SolutionService.PathComparer);
    }

    /// <summary>The projects a tunnel can lead to: the startup projects when there are several, else every one that runs.</summary>
    private IReadOnlyList<(string Key, string Name, string? Detail)> StartupChoices()
    {
        var projects = Runs.MultipleStartup
            ? Runs.StartupEntries.Where(e => e.Action != StartupAction.None).Select(e => e.Project)
            : Solutions.Projects.Values.Where(p => Runs.IsExecutable(p.Path)).Select(p => p.Path);
        return [.. projects.Where(p => !IsAspireHost(p)).Order(StringComparer.OrdinalIgnoreCase).Select(p => (p, Path.GetFileNameWithoutExtension(p), (string?)null))];
    }

    private static IEnumerable<(string Key, string Name, string? Detail)> ServiceChoices(IEnumerable<TunnelTarget> targets) =>
        targets.OrderBy(t => t.Name, StringComparer.OrdinalIgnoreCase).Select(t => (t.Key, t.Name, (string?)t.Local.GetLeftPart(UriPartial.Authority)));

    /// <summary>
    /// Choose Services: which projects, compose services and Aspire resources get the tunnel when several start together.
    /// Of those running, the ones ticked get it at once and the others' closes.
    /// </summary>
    public async Task ChooseTunnelServicesAsync(TunnelDefinition definition)
    {
        var running = RunningTunnelGroups();
        List<string> groups = [.. running];
        List<(string Key, string Name, string? Detail)> choices = [];
        if (Runs.MultipleStartup || running.Count == 0)
        {
            groups.Add(TunnelTargets.StartupGroup);
            choices.AddRange(StartupChoices());
        }

        choices.AddRange(running.SelectMany(g => ServiceChoices(TunnelTargetsOf(g))));
        if (choices.Count == 0)
        {
            ShowMessage(Localizer.Get("msg.tunnels.noServices", "No project here runs a program. Start the compose app or the AppHost to choose among its services."));
            return;
        }

        if (await AskTunnelServicesAsync(definition, choices, groups).ConfigureAwait(true) && ActiveTunnel?.Name == definition.Name)
        {
            foreach (var group in running)
            {
                await OpenServiceTunnelsAsync(group, again: true).ConfigureAwait(true);
            }
        }
    }

    /// <summary>Asks which services get the tunnel, none ticked until the user does. False: cancelled.</summary>
    private async Task<bool> AskTunnelServicesAsync(TunnelDefinition definition, IReadOnlyList<(string Key, string Name, string? Detail)> choices, IReadOnlyList<string> groups)
    {
        var use = Localizer.Get("msg.tunnels.useTunnel", "OK");
        var answer = await Dialogs.ShowAsync(new DialogRequest(
            Localizer.Format("msg.tunnels.chooseServices", "Services behind '{0}'", definition.Name),
            Localizer.Get("msg.tunnels.chooseServicesMessage", "When several services start together, only the ones ticked get a public URL. A single startup project always does."),
            [use, Localizer.Get("msg.tunnels.cancel", "Cancel")])
        {
            Icon = "cloud",
            Choices = [.. choices.Select(c => new DialogChoice(c.Key, c.Name, definition.Services.Contains(c.Key, SolutionService.PathComparer), c.Detail) { IsCode = false })],
        }).ConfigureAwait(false);
        if (answer.Button != use || TunnelDefinitions.FirstOrDefault(t => t.Name == definition.Name) is not { } current)
        {
            return false;
        }

        // What wasn't in the list (another compose file's services) keeps its answer.
        var shown = choices.Select(c => c.Key).Concat(groups.Select(TunnelTargets.Answered)).ToHashSet(SolutionService.PathComparer);
        SetTunnel(current with { Services = [.. current.Services.Where(s => !shown.Contains(s)), .. groups.Select(TunnelTargets.Answered), .. answer.Checked] });
        foreach (var open in Tunnels.Open.Where(t => t.Definition.Name == definition.Name && t.Project is { } project
            && shown.Contains(project) && !answer.Checked.Contains(project, SolutionService.PathComparer)
            && (Runs.MultipleStartup || !SolutionService.PathComparer.Equals(project, Runs.StartupProject))))
        {
            Tunnels.Close(open.Id);
        }

        return true;
    }

    // ------------------------------------------------------------------ compose services and Aspire resources

    private IReadOnlyList<string> RunningTunnelGroups()
    {
        lock (_tunnelGate)
        {
            return [.. _tunnelTargets.Where(g => g.Value.Count > 0).Select(g => g.Key)];
        }
    }

    private IReadOnlyList<TunnelTarget> TunnelTargetsOf(string group)
    {
        lock (_tunnelGate)
        {
            return _tunnelTargets.GetValueOrDefault(group) ?? [];
        }
    }

    /// <summary>What a compose file or an AppHost runs now. False: nothing changed.</summary>
    private bool SetTunnelTargets(string group, IReadOnlyList<TunnelTarget> targets)
    {
        lock (_tunnelGate)
        {
            if ((_tunnelTargets.GetValueOrDefault(group) ?? []).SequenceEqual(targets))
            {
                return false;
            }

            _tunnelTargets[group] = targets;
            return true;
        }
    }

    /// <summary>
    /// A compose app was taken down or an AppHost stopped. Its tunnels to ports of the user's choice stay, so that the
    /// next run has the same URLs; those to ports the system handed out close, and all of them with
    /// <paramref name="closeAll"/>.
    /// </summary>
    internal void EndTunnelTargets(string group, bool closeAll)
    {
        lock (_tunnelGate)
        {
            _tunnelTargets.Remove(group);
            _tunnelsDeclined.Remove(group);
            _tunnelsOffered.RemoveWhere(t => IsOf(group, t.Key));
        }

        foreach (var open in Tunnels.Open.Where(t => t.Project is { } key && IsOf(group, key) && (closeAll || TunnelAddresses.IsHandedOut(t.Local))))
        {
            Tunnels.Close(open.Id);
        }
    }

    private static bool IsOf(string group, string key) => key.Length > group.Length && key[group.Length] == '#' && SolutionService.PathComparer.Equals(key[..group.Length], group);

    /// <summary>
    /// Opens the active tunnel to the services of a group that the user ticked, asked the first time. They run already:
    /// their ports aren't known before, so they aren't told their URLs. <paramref name="again"/>: also to those whose
    /// tunnel the user closed since they started.
    /// </summary>
    private async Task OpenServiceTunnelsAsync(string group, bool again)
    {
        if (ActiveTunnel is null || !CanUseTunnels)
        {
            return;
        }

        try
        {
            await _tunnelServices.WaitAsync(_lifetime.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        try
        {
            if (again)
            {
                lock (_tunnelGate)
                {
                    _tunnelsDeclined.Remove(group);
                    _tunnelsOffered.RemoveWhere(t => IsOf(group, t.Key));
                }
            }

            if (ActiveTunnel is not { } tunnel || TunnelTargetsOf(group) is not { Count: > 0 } targets)
            {
                return;
            }

            if (!tunnel.IsAnswered(group))
            {
                lock (_tunnelGate)
                {
                    if (!_tunnelsDeclined.Add(group))
                    {
                        return;
                    }
                }

                if (!await AskTunnelServicesAsync(tunnel, [.. ServiceChoices(targets)], [group]).ConfigureAwait(false) || ActiveTunnel is not { } answered || answered.Name != tunnel.Name)
                {
                    return;
                }

                tunnel = answered;
            }

            foreach (var target in TunnelTargetsOf(group).Where(t => tunnel.Services.Contains(t.Key, SolutionService.PathComparer)))
            {
                lock (_tunnelGate)
                {
                    if (!_tunnelsOffered.Add(target))
                    {
                        continue;
                    }
                }

                if (await TryOpenTunnelAsync(tunnel, target.Name, target.Local, target.Key, CancellationToken.None).ConfigureAwait(false) is not { } open)
                {
                    continue;
                }

                if (!TunnelTargetsOf(group).Contains(target) || ActiveTunnel?.Name != tunnel.Name)
                {
                    Tunnels.Close(open.Id); // it ended, or another tunnel was picked, while this one connected
                    continue;
                }

                (IsComposeFile(group) ? ContainerLog : AspireLog).AppendLine($"[{target.Name}] {PublicUrlNote(open)}");
            }
        }
        finally
        {
            _tunnelServices.Release();
        }
    }

    /// <summary>After Compose Up (or a restart, which can move a service to another port): its services' published ports.</summary>
    private async Task TunnelComposeAsync(string file, bool started)
    {
        if (!CanUseTunnels)
        {
            return;
        }

        var engine = ContainerEngine;
        var project = ContainerEngine.ComposeProjectName(file);
        var targets = new List<TunnelTarget>();
        try
        {
            var model = _compose is { } run && string.Equals(run.File, file, StringComparison.OrdinalIgnoreCase)
                ? run.Model
                : await engine.ComposeModelAsync(ComposeFiles(file), project, _lifetime.Token).ConfigureAwait(false);
            foreach (var service in model.Services)
            {
                if (await engine.ComposeServiceContainerAsync(project, service.Name, service.ContainerName, _lifetime.Token).ConfigureAwait(false) is { IsRunning: true } container)
                {
                    targets.AddRange(TunnelTargets.Compose(file, service.Name, container.Ports));
                }
            }
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (InvalidOperationException ex)
        {
            TunnelLog.AppendLine(ex.Message);
            return;
        }

        SetTunnelTargets(file, targets);
        await OpenServiceTunnelsAsync(file, again: started).ConfigureAwait(false);
    }

    /// <summary>
    /// The AppHost's resources changed. Their endpoints come one by one as they start, so the tunnels (and the question)
    /// wait until the list has been still for a moment.
    /// </summary>
    internal async Task TunnelAspireAsync(string appHost, CancellationToken lifetime)
    {
        if (!SetTunnelTargets(appHost, [.. AspireWindow.Resources.Select(r => TunnelTargets.Aspire(appHost, r.Resource)).OfType<TunnelTarget>().DistinctBy(t => t.Key)]))
        {
            return;
        }

        var check = ++_tunnelCheck;
        try
        {
            await Task.Delay(TunnelSettleTime, lifetime).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (check == _tunnelCheck)
        {
            await OpenServiceTunnelsAsync(appHost, again: false).ConfigureAwait(true);
        }
    }

    /// <summary>Counts the changes of the AppHost's resources (UI thread): the last one opens the tunnels.</summary>
    private int _tunnelCheck;

    /// <summary>How long the AppHost's resources must stay as they are before their tunnels open.</summary>
    internal TimeSpan TunnelSettleTime { get; set; } = TimeSpan.FromSeconds(3);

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
        catch (TunnelException ex) when (ex.ToolMissing && TunnelProvider.Find(definition.Provider) is not null)
        {
            var provider = TunnelProvider.Find(definition.Provider)!;
            var install = Localizer.Format("msg.tunnels.install", "Install {0}…", provider.Tool);
            var notification = Workbench.Notifications.Error(ex.Message, install);
            _ = notification.Result.ContinueWith(
                t =>
                {
                    if (t.Result == install)
                    {
                        Ui.Post(() => _ = InstallToolAsync(new ToolStatus(provider.Tool, provider.Tool, false, ToolState.Missing, Localizer.Format("msg.tunnels.neededFor", "Tunnels through {0}", provider.Name))));
                    }
                },
                TaskScheduler.Default);
            return null;
        }
        catch (Exception ex) when (ex is TunnelException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            var message = project is null
                ? Localizer.Format("msg.tunnels.couldNotOpen", "The tunnel to {0} couldn't be opened: {1}", name, ex.Message)
                : Localizer.Format("msg.tunnels.runsWithout", "The tunnel to {0} couldn't be opened, so it runs on its local address only: {1}", name, ex.Message);
            if (ex is TunnelException { ToolOutdated: true } && TunnelProvider.Find(definition.Provider) is { } provider)
            {
                var update = Localizer.Format("msg.tunnels.update", "Update {0}", provider.Tool);
                // The IDE's PATH can lead to another copy than the terminal's, which the user updates.
                if (ToolPath(TunnelCommand(provider)[0]) is { } path)
                {
                    message += " " + Localizer.Format("msg.tunnels.toolPath", "Codalus IDE runs {0}.", path);
                }

                _ = Workbench.Notifications.Error(message, update).Result.ContinueWith(
                    t =>
                    {
                        if (t.Result == update)
                        {
                            Ui.Post(() => _ = UpdateTunnelToolAsync(provider));
                        }
                    },
                    TaskScheduler.Default);
            }
            else
            {
                Workbench.Notifications.Error(message);
            }

            return null;
        }
        finally
        {
            SetOpening(null);
        }
    }

    /// <summary>The tool's command line: the setting's, or its name on the search path.</summary>
    private IReadOnlyList<string> TunnelCommand(TunnelProvider provider) =>
        Codalus.Workbench.Debugging.CommandLine.Split(Tunnels.Tool(provider) ?? string.Empty) is { Count: > 0 } set ? set : [provider.Tool];

    private string? ToolPath(string program) => Path.IsPathFullyQualified(program) ? program : EnvironmentCheck.FindOnPath(program);

    /// <summary>Runs the tool's own <c>update</c> command, which replaces the program wherever it was installed from.</summary>
    internal async Task UpdateTunnelToolAsync(TunnelProvider provider)
    {
        var command = TunnelCommand(provider);
        SetupLog.AppendLine($"[{DateTime.Now:T}] Running: {string.Join(' ', command)} update");
        var message = Localizer.Format("msg.tunnels.updating", "Updating {0}…", provider.Tool);
        StatusBar.ShowMessage(message);
        var (code, _) = await StreamInstallAsync(command[0], [.. command.Skip(1), "update"], null, _lifetime.Token).ConfigureAwait(true);
        if (StatusBar.Message == message)
        {
            StatusBar.ClearMessage();
        }

        if (code == 0)
        {
            Workbench.Notifications.Info(Localizer.Format("msg.tunnels.updated", "{0} is updated. Start the app again to open its tunnel.", provider.Tool));
            return;
        }

        var page = Localizer.Get("msg.tunnels.downloadPage", "Open Download Page");
        _ = Workbench.Notifications.Error(Localizer.Format("msg.tunnels.updateFailed", "{0} couldn't update itself (exit code {1}). The Environment Setup output says why. Its download page has the current version.", provider.Tool, code), page).Result.ContinueWith(
            t =>
            {
                if (t.Result == page)
                {
                    Ui.Post(() => TryOpenExternalUrl(new Uri(InstallPlans.NgrokPage)));
                }
            },
            TaskScheduler.Default);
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

    /// <summary>
    /// Opens a run's page: at the public address when a tunnel leads to it and its name is in DNS. A browser that looks for
    /// it earlier remembers that it doesn't exist, so the page waits; when the name is late, it opens at its local address.
    /// </summary>
    private void OpenRunPage(Uri page, Action<Uri> open)
    {
        if (Tunnels.Open.FirstOrDefault(t => t.Map(page) is not null) is not { } tunnel)
        {
            open(page);
            return;
        }

        var address = tunnel.Map(page)!;
        if (Tunnels.IsPublished(tunnel.Id))
        {
            open(address);
            return;
        }

        _ = Task.Run(async () =>
        {
            var published = await Tunnels.WhenPublishedAsync(tunnel.Id).ConfigureAwait(false);
            Ui.Post(() => open(published ? address : page));
        });
    }

    /// <summary>Opens a tunnel's public URL, or says that it can't be opened yet.</summary>
    internal void BrowseTunnel(OpenTunnel tunnel)
    {
        if (Tunnels.IsPublished(tunnel.Id))
        {
            TryOpenExternalUrl(tunnel.Public);
        }
        else
        {
            ShowMessage(Localizer.Format("msg.tunnels.notPublished", "{0} hasn't published this URL yet. Try again when the Tunnels window no longer says so.", TunnelProvider.Find(tunnel.Definition.Provider)?.Name));
        }
    }

    private void OnTunnelPublished(OpenTunnel tunnel)
    {
        var message = Localizer.Format("msg.tunnels.published", "The public URL of {0} works now: {1}", tunnel.Name, tunnel.Public);
        TunnelLog.AppendLine(message);
        var open = Localizer.Get("tunnels.openInBrowser", "Open in Browser");
        var copy = Localizer.Get("tunnels.copyUrl", "Copy URL");
        _ = Workbench.Notifications.Info(message, open, copy).Result.ContinueWith(
            t => Ui.Post(() =>
            {
                if (t.Result == open)
                {
                    TryOpenExternalUrl(tunnel.Public);
                }
                else if (t.Result == copy)
                {
                    _ = CopyTextAsync(tunnel.Public.ToString());
                }
            }),
            TaskScheduler.Default);
    }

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
