using System.Collections.ObjectModel;
using System.Globalization;
using Codalus.Shell.Infrastructure;
using Codalus.Workbench.Kubernetes;
using Codalus.Workbench.Localization;

namespace Codalus.Shell.ViewModels;

/// <summary>A category of the kinds tree (Workloads, Network…), with its kinds.</summary>
public sealed class KubeKindGroup(string category, string title)
{
    public string Category { get; } = category;

    public string Title { get; } = title;

    public ObservableCollection<KubeKindRow> Kinds { get; } = [];
}

/// <summary>A kind in the tree: its plural name as kubectl shows it (Deployments, Certificates).</summary>
public sealed class KubeKindRow(KubeKind kind) : ObservableObject
{
    public KubeKind Kind { get; } = kind;

    public string Title => Kind.Kind;

    public override string ToString() => Kind.Kind;
}

/// <summary>A resource in the list: its name, namespace, status and age.</summary>
public sealed record KubeResourceRow(KubeResource Resource, string Age)
{
    public string Name => Resource.Name;

    /// <summary>The status, and the namespace when every namespace is listed.</summary>
    public string Detail { get; init; } = Resource.Status;

    public bool IsOk => Resource.Health == KubeHealth.Ok;

    public bool IsPending => Resource.Health == KubeHealth.Pending;

    public bool IsFailed => Resource.Health == KubeHealth.Failed;

    public string AccessibleName => string.Join(", ", new[] { Resource.Name, Detail, Age }.Where(s => s.Length > 0));
}

/// <summary>A running port forward, with its Open and Stop buttons.</summary>
public sealed record KubePortForwardRow(KubePortForward Forward)
{
    public string Display => Forward.Display;
}

/// <summary>What the Kubernetes window asks of the shell: its dialogs, the editor, the terminal and the browser.</summary>
public interface IKubernetesActions
{
    /// <summary>kubectl, as the settings say.</summary>
    Kubectl Kubectl { get; }

    /// <summary>Whether the user marked <paramref name="context"/> as production.</summary>
    bool IsProduction(string context);

    /// <summary>Marks or unmarks a context as production (the user's settings).</summary>
    Task SetProductionAsync(string context, bool production);

    /// <summary>
    /// Asks before a change to the cluster: <paramref name="danger"/> for one that destroys (D38); a production context
    /// also asks to type its name. True to go ahead.
    /// </summary>
    Task<bool> ConfirmChangeAsync(string context, string title, string message, string action, bool danger);

    /// <summary>
    /// The window's context is <paramref name="context"/> now, or its Refresh read it again (<paramref name="refresh"/>):
    /// the cluster's schemas follow (M79b).
    /// </summary>
    void ContextShown(string context, bool refresh);

    /// <summary>Asks for a number (replicas, a port); null when cancelled.</summary>
    Task<int?> AskNumberAsync(string title, string message, int initial, int minimum, int maximum);

    /// <summary>Opens a resource's YAML in the editor, where Apply to Cluster sends it back.</summary>
    Task EditYamlAsync(string context, KubeResource resource, string yaml);

    /// <summary>Applies the active editor's manifest (with its dry-run diff first).</summary>
    Task ApplyActiveEditorAsync();

    /// <summary>A shell in a pod's container, in the integrated terminal.</summary>
    void OpenShell(string context, KubeResource pod, string? container);

    /// <summary>Attaches the debugger to a .NET process in a pod's container (null: the user picks it), M79c.</summary>
    Task<bool> AttachToPodAsync(string? context, KubeResource? pod, string? container);

    void OpenUrl(Uri uri);

    /// <summary>A short message in the status bar (a change that went through).</summary>
    void ShowMessage(string message);
}

/// <summary>
/// The Kubernetes window (M79a, ADR 0143): the contexts of the user's kubeconfig and their namespaces, resources by
/// kind (Workloads, Network, Config, Storage, Cluster and the cluster's custom resources), and the selected one's
/// description, YAML and logs; port forwards; and the changes (apply, delete, scale, restart, cordon), each asked
/// first and asked again with the context's name in a production context. Everything is the user's kubectl, one
/// process per operation, never blocking the UI.
/// </summary>
public sealed class KubernetesViewModel : ObservableObject
{
    public const string ToolWindowId = "kubernetes";

    /// <summary>The namespace picker's first entry: every namespace.</summary>
    public static string AllNamespaces => Localizer.Get("msg.kubernetes.allNamespaces", "All namespaces");

    private readonly IKubernetesActions _actions;
    private readonly KubePortForwards _forwards;
    private string? _context;
    private string? _namespace;
    private KubeKindRow? _kind;
    private KubeResourceRow? _selected;
    private string? _status;
    private bool _isBusy;
    private bool _isProduction;
    private string _describe = string.Empty;
    private string _yaml = string.Empty;
    private string _logs = string.Empty;
    private string _filter = string.Empty;
    private string? _container;
    private bool _previous;
    private int _tab;
    private bool _loaded;
    private int _refreshes;
    private int _lists;
    private int _details;
    private CancellationTokenSource? _logFollow;
    private IReadOnlyList<KubeResourceRow> _all = [];

    public KubernetesViewModel(IKubernetesActions actions, KubePortForwards forwards)
    {
        _actions = actions;
        _forwards = forwards;
        foreach (var category in KubeKinds.Categories)
        {
            var group = new KubeKindGroup(category, CategoryTitle(category));
            foreach (var kind in KubeKinds.BuiltIn.Where(k => k.Category == category))
            {
                group.Kinds.Add(new KubeKindRow(kind));
            }

            Groups.Add(group);
        }

        _kind = Groups[0].Kinds.First(k => k.Kind.Resource == "deployments");
        _forwards.Changed += (_, _) => Ui.Post(SyncForwards);
    }

    public ObservableCollection<string> Contexts { get; } = [];

    public ObservableCollection<string> Namespaces { get; } = [];

    public ObservableCollection<KubeKindGroup> Groups { get; } = [];

    public ObservableCollection<KubeResourceRow> Resources { get; } = [];

    public ObservableCollection<string> PodContainers { get; } = [];

    public ObservableCollection<KubePortForwardRow> PortForwards { get; } = [];

    public bool HasPortForwards => PortForwards.Count > 0;

    /// <summary>The context every command names; kubectl's current one at first. Changing it never changes kubectl's.</summary>
    public string? Context
    {
        get => _context;
        set
        {
            if (value is null || !SetField(ref _context, value))
            {
                return;
            }

            IsProduction = _actions.IsProduction(value);
            _actions.ContextShown(value, refresh: false);
            _ = LoadContextAsync(value, keepNamespace: false);
        }
    }

    /// <summary>The namespace picked; <see cref="AllNamespaces"/> lists every one.</summary>
    public string? Namespace
    {
        get => _namespace;
        set
        {
            if (value is null || !SetField(ref _namespace, value))
            {
                return;
            }

            _ = ListAsync();
        }
    }

    /// <summary>The namespace for kubectl: null for every namespace.</summary>
    public string? NamespaceScope => _namespace is null || _namespace == AllNamespaces ? null : _namespace;

    public KubeKindRow? Kind
    {
        get => _kind;
        set
        {
            if (value is null || !SetField(ref _kind, value))
            {
                return;
            }

            OnPropertyChanged(nameof(KindTitle));
            _ = ListAsync();
        }
    }

    /// <summary>The list's header: <c>Deployments in shop</c>.</summary>
    public string KindTitle => _kind is null ? string.Empty
        : _kind.Kind.Namespaced && NamespaceScope is { } ns ? Localizer.Format("msg.kubernetes.kindInNamespace", "{0} in {1}", _kind.Kind.Kind, ns)
        : _kind.Kind.Kind;

    public KubeResourceRow? Selected
    {
        get => _selected;
        set
        {
            if (!SetField(ref _selected, value))
            {
                return;
            }

            OnPropertyChanged(nameof(HasSelection));
            OnPropertyChanged(nameof(IsPod));
            OnPropertyChanged(nameof(CanScale));
            OnPropertyChanged(nameof(CanRestart));
            OnPropertyChanged(nameof(IsNode));
            OnPropertyChanged(nameof(CanForward));
            OnPropertyChanged(nameof(DetailsPlaceholder));
            _ = LoadDetailsAsync();
        }
    }

    public bool HasSelection => _selected is not null;

    public bool IsPod => _selected?.Resource.Kind.IsPod == true;

    public bool IsNode => _selected?.Resource.Kind.Resource == "nodes";

    public bool CanScale => _selected?.Resource.Kind.CanScale == true;

    public bool CanRestart => _selected?.Resource.Kind.CanRestart == true;

    public bool CanForward => _selected?.Resource.Kind.Resource is "pods" or "services" or "deployments" or "statefulsets";

    /// <summary>Only the resources whose name contains this text.</summary>
    public string Filter
    {
        get => _filter;
        set
        {
            if (SetField(ref _filter, value ?? string.Empty))
            {
                ApplyFilter();
            }
        }
    }

    private string? _listMessage;
    private string? _none;

    public string? Status
    {
        get => _status;
        private set
        {
            if (SetField(ref _status, value))
            {
                OnPropertyChanged(nameof(HasStatus));
            }
        }
    }

    public bool HasStatus => _status is not null;

    /// <summary>Why the list is empty (nothing of the kind, or nothing matches the filter), shown in the list itself.</summary>
    public string? ListMessage
    {
        get => _listMessage;
        private set
        {
            if (SetField(ref _listMessage, value))
            {
                OnPropertyChanged(nameof(HasListMessage));
            }
        }
    }

    public bool HasListMessage => _listMessage is not null;

    /// <summary>The details' hint while nothing is selected.</summary>
    public string? DetailsPlaceholder => _selected is null ? Localizer.Get("msg.kubernetes.selectAResource", "Select a resource.") : null;

    /// <summary>No context to show (no kubectl, no kubeconfig, or it has no contexts): the empty state, with what to do.</summary>
    public bool IsEmpty => Contexts.Count == 0;

    public bool IsBusy
    {
        get => _isBusy;
        private set => SetField(ref _isBusy, value);
    }

    /// <summary>The context is marked as production: the red banner shows, and every change asks for its name.</summary>
    public bool IsProduction
    {
        get => _isProduction;
        private set
        {
            if (SetField(ref _isProduction, value))
            {
                OnPropertyChanged(nameof(ProductionBanner));
            }
        }
    }

    public string ProductionBanner => _context is null ? string.Empty : Localizer.Format("msg.kubernetes.productionBanner", "{0} is a production context: every change asks you to type its name.", _context);

    /// <summary>The detail tab: 0 Describe, 1 YAML, 2 Logs.</summary>
    public int Tab
    {
        get => _tab;
        set
        {
            if (SetField(ref _tab, value))
            {
                _ = LoadDetailsAsync();
            }
        }
    }

    public string Describe
    {
        get => _describe;
        private set => SetField(ref _describe, value);
    }

    public string Yaml
    {
        get => _yaml;
        private set => SetField(ref _yaml, value);
    }

    public string Logs
    {
        get => _logs;
        private set => SetField(ref _logs, value);
    }

    /// <summary>The pod's container whose log shows (its first at first).</summary>
    public string? Container
    {
        get => _container;
        set
        {
            if (value is not null && SetField(ref _container, value) && _tab == 2)
            {
                _ = LoadDetailsAsync();
            }
        }
    }

    public bool HasManyContainers => PodContainers.Count > 1;

    /// <summary>The log of the container's previous run (a crashed one's last words).</summary>
    public bool Previous
    {
        get => _previous;
        set
        {
            if (SetField(ref _previous, value) && _tab == 2)
            {
                _ = LoadDetailsAsync();
            }
        }
    }

    // ------------------------------------------------------------------ loading

    /// <summary>Loads the window the first time it is shown.</summary>
    public Task EnsureLoadedAsync() => _loaded ? Task.CompletedTask : RefreshAsync();

    /// <summary>Reads the kubeconfig's contexts again and lists the kind again, keeping the context and namespace.</summary>
    public async Task RefreshAsync()
    {
        _loaded = true;
        var refresh = ++_refreshes;
        IsBusy = true;
        try
        {
            var config = await _actions.Kubectl.ConfigAsync(CancellationToken.None).ConfigureAwait(true);
            if (refresh != _refreshes)
            {
                return; // a newer refresh (another kubectl, M79a's smoke run 50815230798) answers instead
            }

            var keep = _context;
            Contexts.Clear();
            foreach (var each in config.Contexts)
            {
                Contexts.Add(each.Name);
            }

            OnPropertyChanged(nameof(IsEmpty));
            if (Contexts.Count == 0)
            {
                Status = Localizer.Get("msg.kubernetes.noContexts", "Your kubeconfig has no contexts. Add a cluster with your provider's CLI (az aks get-credentials, aws eks update-kubeconfig, gcloud container clusters get-credentials) or start a local one (kind, minikube, Docker Desktop), then refresh.");
                Resources.Clear();
                return;
            }

            var context = keep is not null && Contexts.Contains(keep) ? keep : config.Current is { } current && Contexts.Contains(current) ? current : Contexts[0];
            _context = context;
            OnPropertyChanged(nameof(Context));
            IsProduction = _actions.IsProduction(context);
            OnPropertyChanged(nameof(ProductionBanner));
            var defaultNamespace = config.Contexts.First(c => c.Name == context).Namespace;
            _actions.ContextShown(context, refresh: keep is not null);
            await LoadContextAsync(context, keepNamespace: keep == context, defaultNamespace).ConfigureAwait(true);
        }
        catch (KubectlException ex) when (refresh == _refreshes)
        {
            Contexts.Clear();
            OnPropertyChanged(nameof(IsEmpty));
            Resources.Clear();
            Status = ex.Message;
        }
        catch (KubectlException)
        {
            // A newer refresh answers.
        }
        finally
        {
            if (refresh == _refreshes)
            {
                IsBusy = false;
            }
        }
    }

    /// <summary>The context's namespaces and custom resources' kinds, then the kind's list.</summary>
    private async Task LoadContextAsync(string context, bool keepNamespace, string? defaultNamespace = null)
    {
        var list = ++_lists;
        IsBusy = true;
        try
        {
            var kubectl = _actions.Kubectl;
            var keep = keepNamespace ? _namespace : null;
            if (defaultNamespace is null && !keepNamespace)
            {
                defaultNamespace = (await kubectl.ConfigAsync(CancellationToken.None).ConfigureAwait(true)).Contexts.FirstOrDefault(c => c.Name == context)?.Namespace;
            }

            IReadOnlyList<string> namespaces;
            try
            {
                namespaces = await kubectl.NamespacesAsync(context, CancellationToken.None).ConfigureAwait(true);
            }
            catch (KubectlException ex) when (ex.Message.Contains("Forbidden", StringComparison.Ordinal))
            {
                // A user who may not list namespaces still has the context's own.
                namespaces = [defaultNamespace ?? "default"];
            }

            IReadOnlyList<KubeKind> custom;
            try
            {
                custom = await kubectl.CustomResourceKindsAsync(context, CancellationToken.None).ConfigureAwait(true);
            }
            catch (KubectlException)
            {
                custom = [];
            }

            if (list != _lists)
            {
                return;
            }

            Namespaces.Clear();
            Namespaces.Add(AllNamespaces);
            foreach (var ns in namespaces)
            {
                Namespaces.Add(ns);
            }

            var pick = keep is not null && Namespaces.Contains(keep) ? keep
                : defaultNamespace is { } d && Namespaces.Contains(d) ? d
                : Namespaces.Contains("default") ? "default"
                : AllNamespaces;
            _namespace = pick;
            OnPropertyChanged(nameof(Namespace));
            OnPropertyChanged(nameof(KindTitle));

            var group = Groups.First(g => g.Category == KubeKinds.CustomResources);
            group.Kinds.Clear();
            foreach (var kind in custom)
            {
                group.Kinds.Add(new KubeKindRow(kind));
            }

            if (_kind?.Kind.Category == KubeKinds.CustomResources && !custom.Contains(_kind.Kind))
            {
                _kind = Groups[0].Kinds[0];
                OnPropertyChanged(nameof(Kind));
            }

            await ListAsync().ConfigureAwait(true);
        }
        catch (KubectlException ex)
        {
            if (list == _lists)
            {
                Namespaces.Clear();
                _namespace = null;
                OnPropertyChanged(nameof(Namespace));
                OnPropertyChanged(nameof(KindTitle));
                _all = [];
                _none = null;
                ApplyFilter();
                Status = Localizer.Format("msg.kubernetes.contextDoesntAnswer", "{0} doesn't answer: {1}", context, ex.Message);
            }
        }
        finally
        {
            if (list == _lists)
            {
                IsBusy = false;
            }
        }
    }

    /// <summary>Lists the selected kind in the namespace, keeping the selection.</summary>
    public async Task ListAsync()
    {
        if (_context is not { } context || _kind is not { } kind)
        {
            return;
        }

        var list = ++_lists;
        IsBusy = true;
        OnPropertyChanged(nameof(KindTitle));
        try
        {
            var resources = await _actions.Kubectl.ListAsync(context, NamespaceScope, kind.Kind, CancellationToken.None).ConfigureAwait(true);
            if (list != _lists)
            {
                return;
            }

            var now = DateTimeOffset.UtcNow;
            var all = NamespaceScope is null && kind.Kind.Namespaced;
            _all = [.. resources.Select(r => new KubeResourceRow(r, KubeKinds.Age(r.Created, now)) { Detail = all && r.Namespace is { } ns ? ns + " · " + r.Status : r.Status })];
            _none = resources.Count == 0
                ? Localizer.Format("msg.kubernetes.noResources", "No {0} in {1}.", kind.Kind.Kind, kind.Kind.Namespaced ? NamespaceScope ?? AllNamespaces.ToLowerInvariant() : context)
                : null;
            Status = null;
            ApplyFilter();
        }
        catch (KubectlException ex)
        {
            if (list == _lists)
            {
                _all = [];
                _none = null;
                ApplyFilter();
                Status = ex.Message;
            }
        }
        finally
        {
            if (list == _lists)
            {
                IsBusy = false;
            }
        }
    }

    private void ApplyFilter()
    {
        var keep = _selected?.Resource;
        Resources.Clear();
        foreach (var row in _all.Where(r => _filter.Length == 0 || r.Name.Contains(_filter, StringComparison.OrdinalIgnoreCase)))
        {
            Resources.Add(row);
        }

        ListMessage = _none ?? (_all.Count > 0 && Resources.Count == 0
            ? Localizer.Format("msg.kubernetes.noMatch", "Nothing here matches \"{0}\".", _filter)
            : null);
        var again = keep is null ? null : Resources.FirstOrDefault(r => r.Resource.Name == keep.Name && r.Resource.Namespace == keep.Namespace && r.Resource.Kind == keep.Kind);
        if (again is not null)
        {
            _selected = again;
            OnPropertyChanged(nameof(Selected));
            _ = LoadDetailsAsync();
        }
        else
        {
            Selected = null;
        }
    }

    /// <summary>The selected resource's tab: its description, its YAML, or its log (followed).</summary>
    public async Task LoadDetailsAsync()
    {
        var load = ++_details;
        _logFollow?.Cancel();
        _logFollow = null;
        if (_selected is not { } row || _context is not { } context)
        {
            Describe = Yaml = Logs = string.Empty;
            PodContainers.Clear();
            OnPropertyChanged(nameof(HasManyContainers));
            return;
        }

        var resource = row.Resource;
        if (!PodContainers.SequenceEqual(resource.Containers))
        {
            PodContainers.Clear();
            foreach (var name in resource.Containers)
            {
                PodContainers.Add(name);
            }

            _container = resource.Containers is [var first, ..] ? first : null;
            OnPropertyChanged(nameof(Container));
            OnPropertyChanged(nameof(HasManyContainers));
        }

        try
        {
            switch (_tab)
            {
                case 0:
                    var describe = await _actions.Kubectl.DescribeAsync(context, resource, CancellationToken.None).ConfigureAwait(true);
                    if (load == _details)
                    {
                        Describe = describe;
                    }

                    break;
                case 1:
                    var yaml = await _actions.Kubectl.YamlAsync(context, resource, CancellationToken.None).ConfigureAwait(true);
                    if (load == _details)
                    {
                        Yaml = yaml;
                    }

                    break;
                default:
                    await FollowLogsAsync(load, context, resource).ConfigureAwait(true);
                    break;
            }
        }
        catch (KubectlException ex)
        {
            if (load == _details)
            {
                switch (_tab)
                {
                    case 0:
                        Describe = ex.Message;
                        break;
                    case 1:
                        Yaml = ex.Message;
                        break;
                    default:
                        Logs = ex.Message;
                        break;
                }
            }
        }
    }

    /// <summary>A pod's last 500 lines, then each new one; the follow ends with another selection, tab or container.</summary>
    private async Task FollowLogsAsync(int load, string context, KubeResource resource)
    {
        if (!resource.Kind.IsPod)
        {
            Logs = Localizer.Get("msg.kubernetes.logsArePods", "Logs are a pod's: select a pod under Workloads → Pod.");
            return;
        }

        Logs = string.Empty;
        var follow = new CancellationTokenSource();
        _logFollow = follow;
        var pending = new System.Text.StringBuilder();
        var scheduled = false;
        void OnLine(string line)
        {
            // Lines arrive on kubectl's reader thread; they're added in batches on the UI thread.
            lock (pending)
            {
                pending.Append(line).Append('\n');
                if (scheduled)
                {
                    return;
                }

                scheduled = true;
            }

            Ui.Post(() =>
            {
                string text;
                lock (pending)
                {
                    text = pending.ToString();
                    pending.Clear();
                    scheduled = false;
                }

                if (load == _details)
                {
                    Logs = TrimLog(Logs + text);
                }
            });
        }

        try
        {
            var result = await _actions.Kubectl.LogsAsync(context, resource.Namespace, resource.Name, _container, 500, follow: !_previous, _previous, OnLine, follow.Token).ConfigureAwait(true);
            if (!result.Succeeded && load == _details)
            {
                Logs += result.Message;
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    /// <summary>Keeps the last 5,000 lines of a followed log.</summary>
    private static string TrimLog(string text)
    {
        var lines = 0;
        for (var i = text.Length - 1; i >= 0; i--)
        {
            if (text[i] == '\n' && ++lines > 5000)
            {
                return text[(i + 1)..];
            }
        }

        return text;
    }

    /// <summary>Stops following a log (the window was closed).</summary>
    public void StopFollowing()
    {
        _logFollow?.Cancel();
        _logFollow = null;
    }

    // ------------------------------------------------------------------ changes

    private async Task ChangeAsync(string title, string message, string action, bool danger, Func<Kubectl, string, KubeResource, Task<string>> change)
    {
        if (_selected is not { } row || _context is not { } context)
        {
            return;
        }

        if (!await _actions.ConfirmChangeAsync(context, title, message, action, danger).ConfigureAwait(true))
        {
            return;
        }

        IsBusy = true;
        try
        {
            var output = await change(_actions.Kubectl, context, row.Resource).ConfigureAwait(true);
            _actions.ShowMessage(output.Trim());
            Status = null;
        }
        catch (KubectlException ex)
        {
            Status = Localizer.Format("msg.kubernetes.couldntChange", "{0} failed: {1}", action, ex.Message);
        }
        finally
        {
            IsBusy = false;
        }

        await ListAsync().ConfigureAwait(true);
    }

    public Task DeleteAsync()
    {
        if (_selected is not { } row)
        {
            return Task.CompletedTask;
        }

        var resource = row.Resource;
        return ChangeAsync(
            Localizer.Format("msg.kubernetes.deleteTitle", "Delete {0} {1}?", resource.Kind.Kind, resource.Name),
            Localizer.Format("msg.kubernetes.deleteMessage", "{0} {1} is deleted from {2}{3}. What it owns (a deployment's pods, a namespace's resources) goes with it, and it can't be undone.", resource.Kind.Kind, resource.Name, _context, resource.Namespace is { } ns ? " (" + ns + ")" : string.Empty),
            Localizer.Get("msg.kubernetes.delete", "Delete"),
            danger: true,
            (kubectl, context, r) => kubectl.DeleteAsync(context, r, CancellationToken.None));
    }

    public async Task ScaleAsync()
    {
        if (_selected is not { } row || !row.Resource.Kind.CanScale)
        {
            return;
        }

        var resource = row.Resource;
        var replicas = await _actions.AskNumberAsync(
            Localizer.Format("msg.kubernetes.scaleTitle", "Scale {0}", resource.Name),
            Localizer.Format("msg.kubernetes.scaleMessage", "Replicas of {0} {1} (it has {2}):", resource.Kind.Kind, resource.Name, (resource.Replicas ?? 0).ToString(CultureInfo.CurrentCulture)),
            resource.Replicas ?? 1,
            0,
            1000).ConfigureAwait(true);
        if (replicas is not { } count)
        {
            return;
        }

        await ChangeAsync(
            Localizer.Format("msg.kubernetes.scaleConfirmTitle", "Scale {0} to {1}?", resource.Name, count.ToString(CultureInfo.CurrentCulture)),
            count == 0
                ? Localizer.Format("msg.kubernetes.scaleToZero", "Every pod of {0} {1} stops: it serves nothing until it is scaled up again.", resource.Kind.Kind, resource.Name)
                : Localizer.Format("msg.kubernetes.scaleMessageConfirm", "{0} {1} goes from {2} to {3} replicas.", resource.Kind.Kind, resource.Name, (resource.Replicas ?? 0).ToString(CultureInfo.CurrentCulture), count.ToString(CultureInfo.CurrentCulture)),
            Localizer.Get("msg.kubernetes.scale", "Scale"),
            danger: count == 0,
            (kubectl, context, r) => kubectl.ScaleAsync(context, r, count, CancellationToken.None)).ConfigureAwait(true);
    }

    public Task RestartAsync()
    {
        if (_selected is not { } row || !row.Resource.Kind.CanRestart)
        {
            return Task.CompletedTask;
        }

        var resource = row.Resource;
        return ChangeAsync(
            Localizer.Format("msg.kubernetes.restartTitle", "Restart {0}?", resource.Name),
            Localizer.Format("msg.kubernetes.restartMessage", "The pods of {0} {1} are replaced one by one, as its rollout strategy says.", resource.Kind.Kind, resource.Name),
            Localizer.Get("msg.kubernetes.restart", "Restart"),
            danger: false,
            (kubectl, context, r) => kubectl.RestartAsync(context, r, CancellationToken.None));
    }

    public Task CordonAsync()
    {
        if (_selected is not { } row || row.Resource.Kind.Resource != "nodes")
        {
            return Task.CompletedTask;
        }

        var resource = row.Resource;
        var cordoned = resource.Status.Contains("SchedulingDisabled", StringComparison.Ordinal);
        return ChangeAsync(
            cordoned ? Localizer.Format("msg.kubernetes.uncordonTitle", "Uncordon {0}?", resource.Name) : Localizer.Format("msg.kubernetes.cordonTitle", "Cordon {0}?", resource.Name),
            cordoned
                ? Localizer.Format("msg.kubernetes.uncordonMessage", "New pods can be scheduled on {0} again.", resource.Name)
                : Localizer.Format("msg.kubernetes.cordonMessage", "No new pods are scheduled on {0}; the pods it runs keep running.", resource.Name),
            cordoned ? Localizer.Get("msg.kubernetes.uncordon", "Uncordon") : Localizer.Get("msg.kubernetes.cordon", "Cordon"),
            danger: false,
            (kubectl, context, r) => kubectl.CordonAsync(context, r.Name, !cordoned, CancellationToken.None));
    }

    /// <summary>Opens the selected resource's YAML in the editor, to change and apply.</summary>
    public async Task EditAsync()
    {
        if (_selected is not { } row || _context is not { } context)
        {
            return;
        }

        if (row.Resource.Kind.Resource == "secrets")
        {
            // Its values would be written to a file in the cache, in the clear.
            _actions.ShowMessage(Localizer.Get("msg.kubernetes.secretsArentEdited", "Secrets aren't opened in the editor, as their values would be written to disk: use 'kubectl edit secret' in the terminal, or apply a manifest."));
            return;
        }

        try
        {
            var yaml = await _actions.Kubectl.YamlAsync(context, row.Resource, CancellationToken.None).ConfigureAwait(true);
            await _actions.EditYamlAsync(context, row.Resource, yaml).ConfigureAwait(true);
        }
        catch (KubectlException ex)
        {
            Status = ex.Message;
        }
    }

    public Task ApplyAsync() => _actions.ApplyActiveEditorAsync();

    /// <summary>
    /// Attach Debugger: to a .NET process in the selected pod (M79c). A pod with several containers asks which,
    /// rather than take the one the Logs tab shows.
    /// </summary>
    public Task AttachDebuggerAsync() =>
        _selected is { } row && row.Resource.Kind.IsPod && _context is { } context
            ? _actions.AttachToPodAsync(context, row.Resource, row.Resource.Containers.Count == 1 ? row.Resource.Containers[0] : null)
            : Task.CompletedTask;

    public void OpenShell()
    {
        if (_selected is { } row && row.Resource.Kind.IsPod && _context is { } context)
        {
            _actions.OpenShell(context, row.Resource, _container);
        }
    }

    /// <summary>Asks for the local port and forwards it to the selected pod's, service's or workload's port.</summary>
    public async Task PortForwardAsync()
    {
        if (_selected is not { } row || _context is not { } context || !CanForward)
        {
            return;
        }

        var resource = row.Resource;
        var remote = resource.Ports is [var first, ..] ? first : 0;
        if (remote == 0 && resource.Kind.Resource is "deployments" or "statefulsets")
        {
            // A workload's port is its pods'.
            try
            {
                var json = await _actions.Kubectl.GetAsync(context, resource, CancellationToken.None).ConfigureAwait(true);
                remote = (json["spec"]?["template"]?["spec"]?["containers"] as System.Text.Json.Nodes.JsonArray)?.OfType<System.Text.Json.Nodes.JsonObject>()
                    .SelectMany(c => (c["ports"] as System.Text.Json.Nodes.JsonArray)?.OfType<System.Text.Json.Nodes.JsonObject>() ?? [])
                    .Select(p => KubeKinds.Int(p["containerPort"])).OfType<int>().FirstOrDefault() ?? 0;
            }
            catch (KubectlException)
            {
            }
        }

        var port = await _actions.AskNumberAsync(
            Localizer.Format("msg.kubernetes.forwardTitle", "Forward a Port of {0}", resource.Name),
            Localizer.Format("msg.kubernetes.forwardRemoteMessage", "The port of {0} {1} to reach from this machine:", resource.Kind.Kind, resource.Name),
            remote == 0 ? 80 : remote,
            1,
            65535).ConfigureAwait(true);
        if (port is not { } remotePort)
        {
            return;
        }

        IsBusy = true;
        try
        {
            var forward = await _forwards.StartAsync(_actions.Kubectl, context, resource, remotePort is > 1024 ? remotePort : 0, remotePort, CancellationToken.None).ConfigureAwait(true);
            _actions.ShowMessage(Localizer.Format("msg.kubernetes.forwarding", "Forwarding {0}", forward.Display));
            Status = null;
        }
        catch (KubectlException ex) when (remotePort > 1024)
        {
            // The same local port is taken: one kubectl picks.
            try
            {
                var forward = await _forwards.StartAsync(_actions.Kubectl, context, resource, 0, remotePort, CancellationToken.None).ConfigureAwait(true);
                _actions.ShowMessage(Localizer.Format("msg.kubernetes.forwarding", "Forwarding {0}", forward.Display));
                Status = null;
            }
            catch (KubectlException again)
            {
                Status = Localizer.Format("msg.kubernetes.couldntForward", "Couldn't forward the port: {0}", again.Message.Length > 0 ? again.Message : ex.Message);
            }
        }
        catch (KubectlException ex)
        {
            Status = Localizer.Format("msg.kubernetes.couldntForward", "Couldn't forward the port: {0}", ex.Message);
        }
        finally
        {
            IsBusy = false;
        }
    }

    public void OpenForward(KubePortForwardRow row) => _actions.OpenUrl(new Uri(row.Forward.Url));

    public void StopForward(KubePortForwardRow row) => _forwards.Stop(row.Forward.Id);

    private void SyncForwards()
    {
        PortForwards.Clear();
        foreach (var forward in _forwards.Forwards)
        {
            PortForwards.Add(new KubePortForwardRow(forward));
        }

        OnPropertyChanged(nameof(HasPortForwards));
    }

    /// <summary>Marks the context as production, or unmarks it.</summary>
    public async Task ToggleProductionAsync()
    {
        if (_context is not { } context)
        {
            return;
        }

        await _actions.SetProductionAsync(context, !IsProduction).ConfigureAwait(true);
        IsProduction = _actions.IsProduction(context);
    }

    /// <summary>The settings changed (the production contexts): the banner follows.</summary>
    public void SettingsChanged(bool kubectlChanged = false)
    {
        if (kubectlChanged && _loaded)
        {
            // Another kubectl reads another kubeconfig: what the window shows came from the old one (or said it
            // wasn't found), so it reads again without waiting for a Refresh.
            _ = RefreshAsync();
            return;
        }

        if (_context is { } context)
        {
            IsProduction = _actions.IsProduction(context);
        }
    }

    private static string CategoryTitle(string category) => category switch
    {
        KubeKinds.Workloads => Localizer.Get("msg.kubernetes.workloads", "Workloads"),
        KubeKinds.Network => Localizer.Get("msg.kubernetes.network", "Network"),
        KubeKinds.Config => Localizer.Get("msg.kubernetes.config", "Config"),
        KubeKinds.Storage => Localizer.Get("msg.kubernetes.storage", "Storage"),
        KubeKinds.Cluster => Localizer.Get("msg.kubernetes.cluster", "Cluster"),
        _ => Localizer.Get("msg.kubernetes.customResources", "Custom Resources"),
    };
}
