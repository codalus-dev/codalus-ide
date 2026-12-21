using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Codalus.Shell.Infrastructure;
using Codalus.Shell.ViewModels;
using Codalus.Workbench.Ai.Ide;
using Codalus.Workbench.Kubernetes;
using Codalus.Workbench.Localization;
using Codalus.Workbench.Settings;

namespace Codalus.Shell;

/// <summary>
/// Kubernetes (M79a, ADR 0143, D72): the Kubernetes window, Apply to Cluster from the editor (the cluster's own dry run
/// and a diff first), the production guard (a context the user marks as production asks for its name before every
/// change, and shows a red banner), and the agents' tools. Everything is the user's kubectl and kubeconfig.
/// </summary>
public sealed partial class ShellHost : IKubernetesActions
{
    /// <summary>The resources' YAML opened for editing, by file: the context and namespace Apply sends them to.</summary>
    private readonly Dictionary<string, (string Context, string? Namespace)> _kubernetesEdits = new(Codalus.Shell.Editor.SolutionPaths.Comparer);

    public KubernetesViewModel KubernetesWindow { get; private set; } = null!;

    internal KubePortForwards KubernetesForwards { get; } = new();

    /// <summary>Tests: variables for every kubectl command (the stand-in kubectl's cluster).</summary>
    internal Dictionary<string, string> KubectlEnvironment { get; } = new(StringComparer.Ordinal);

    /// <summary>kubectl, as <c>kubernetes.kubectl</c> says (<c>kubectl</c> on the search path by default).</summary>
    public Kubectl Kubectl
    {
        get
        {
            var kubectl = Kubectl.Resolve(Workbench.Settings.GetString(Kubectl.ToolSetting));
            foreach (var (name, value) in KubectlEnvironment)
            {
                kubectl.Environment[name] = value;
            }

            return kubectl;
        }
    }

    private void InitializeKubernetes()
    {
        KubernetesWindow = new KubernetesViewModel(this, KubernetesForwards);
        KubernetesForwards.Ended += (_, e) => Ui.Post(() =>
            Workbench.Notifications.Warning(Localizer.Format("msg.kubernetes.forwardEnded", "The port forward {0} ended: {1}", e.Forward.Display, e.Message)));
        Workbench.Settings.Changed += OnKubernetesSettingsChanged;
    }

    private void OnKubernetesSettingsChanged(object? sender, SettingsChangedEventArgs e)
    {
        if (e.Affects(Kubectl.ProductionContextsSetting) || e.Affects(Kubectl.ToolSetting))
        {
            var kubectlChanged = e.Affects(Kubectl.ToolSetting);
            Ui.Post(() => KubernetesWindow.SettingsChanged(kubectlChanged));
        }
    }

    public async Task ShowKubernetesAsync()
    {
        Layout.ShowToolWindow(KubernetesViewModel.ToolWindowId, focus: true);
        await KubernetesWindow.EnsureLoadedAsync().ConfigureAwait(true);
    }

    // ------------------------------------------------------------------ the production guard

    public bool IsProduction(string context) =>
        Workbench.Settings.GetStrings(Kubectl.ProductionContextsSetting).Contains(context, StringComparer.Ordinal);

    public async Task SetProductionAsync(string context, bool production)
    {
        var contexts = Workbench.Settings.GetStrings(Kubectl.ProductionContextsSetting).Where(c => c != context).ToList();
        if (production)
        {
            contexts.Add(context);
        }

        await Workbench.Settings.SetAsync(Kubectl.ProductionContextsSetting, JsonSerializer.SerializeToElement(contexts.ToArray(), Docking.ShellJsonContext.Default.StringArray), SettingScope.User, CancellationToken.None).ConfigureAwait(true);
        ShowMessage(production
            ? Localizer.Format("msg.kubernetes.markedProduction", "{0} is marked as production: every change asks for its name.", context)
            : Localizer.Format("msg.kubernetes.unmarkedProduction", "{0} isn't marked as production any more.", context));
    }

    public Task<bool> ConfirmChangeAsync(string context, string title, string message, string action, bool danger) =>
        ConfirmKubernetesChangeAsync(context, title, message, action, danger, details: null);

    /// <summary>
    /// Asks before a change. A production context's dialog asks to type the context's name, and its action stays off
    /// until the name is right; another context's is a confirmation, a dangerous one's default Cancel (D38).
    /// </summary>
    internal async Task<bool> ConfirmKubernetesChangeAsync(string context, string title, string message, string action, bool danger, IReadOnlyList<DetailLine>? details)
    {
        var cancel = Localizer.Get("msg.kubernetes.cancel", "Cancel");
        if (!IsProduction(context))
        {
            var answer = await Dialogs.ShowAsync(new DialogRequest(title, message, [action, cancel])
            {
                IsDanger = danger,
                DefaultButton = danger ? cancel : action,
                Details = details,
                Context = Localizer.Format("msg.kubernetes.dialogContext", "Kubernetes context {0}", context),
            }).ConfigureAwait(true);
            return answer.Button == action;
        }

        var result = await Dialogs.ShowAsync(new DialogRequest(
            title,
            message + "\n\n" + Localizer.Format("msg.kubernetes.typeTheContext", "{0} is a production context. Type its name to go ahead.", context),
            [action, cancel])
        {
            IsDanger = true,
            // The action is the default but stays off until the name is typed: Enter can't change production by itself.
            DefaultButton = action,
            Input = string.Empty,
            Validate = typed => typed == context ? null : Localizer.Format("msg.kubernetes.typeTheContextExactly", "Type {0} exactly.", context),
            Details = details,
            Icon = "shield",
            Context = Localizer.Format("msg.kubernetes.dialogContextProduction", "Production context {0}", context),
        }).ConfigureAwait(true);
        return result.Button == action && result.Input == context;
    }

    public async Task<int?> AskNumberAsync(string title, string message, int initial, int minimum, int maximum)
    {
        var text = await Dialogs.InputAsync(title, message, initial.ToString(CultureInfo.CurrentCulture), value =>
            int.TryParse(value.Trim(), NumberStyles.Integer, CultureInfo.CurrentCulture, out var n) && n >= minimum && n <= maximum
                ? null
                : Localizer.Format("msg.kubernetes.numberBetween", "A whole number from {0} to {1}.", minimum.ToString(CultureInfo.CurrentCulture), maximum.ToString(CultureInfo.CurrentCulture))).ConfigureAwait(true);
        return text is not null && int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.CurrentCulture, out var number) ? number : null;
    }

    // ------------------------------------------------------------------ the editor

    /// <summary>
    /// Writes a resource's YAML to the cache and opens it: Apply to Cluster sends it back to its context and namespace,
    /// after the cluster's dry run and its diff.
    /// </summary>
    public async Task EditYamlAsync(string context, KubeResource resource, string yaml)
    {
        var folder = Path.Combine(Paths.Cache, "kubernetes", SafeName(context), SafeName(resource.Namespace ?? "_cluster"));
        var path = Path.Combine(folder, SafeName(resource.Kind.Kind.ToLowerInvariant() + "-" + resource.Name) + ".yaml");
        try
        {
            Directory.CreateDirectory(folder);
            if (Editors.FirstOrDefault(e => Codalus.Shell.Editor.SolutionPaths.Comparer.Equals(e.Model.Path, path)) is { Model.IsModified: true })
            {
                // An edit not applied yet stays as it is: the open copy is shown, not overwritten.
                await OpenFileAsync(path).ConfigureAwait(true);
                return;
            }

            await File.WriteAllTextAsync(path, yaml, CancellationToken.None).ConfigureAwait(true);
            _kubernetesEdits[path] = (context, resource.Namespace);
            await OpenFileAsync(path).ConfigureAwait(true);
            StatusBar.ShowMessage(Localizer.Format("msg.kubernetes.editing", "{0} {1} from {2}: change it, then Apply to Cluster (in the editor's context menu) to send it back.", resource.Kind.Kind, resource.Name, context), TimeSpan.FromSeconds(8));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Workbench.Notifications.Error(Localizer.Format("msg.kubernetes.couldntOpenYaml", "Couldn't open the YAML of {0}: {1}", resource.Name, ex.Message));
        }
    }

    private static string SafeName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        return new string([.. name.Select(c => invalid.Contains(c) || c == ':' ? '_' : c)]);
    }

    public Task ApplyActiveEditorAsync()
    {
        if (ActiveEditor is not { } editor || editor.Model.LanguageId != "yaml")
        {
            Workbench.Notifications.Info(Localizer.Get("msg.kubernetes.openAManifestFirst", "Open a manifest (a .yaml file) in the editor first, or Edit YAML on a resource in the Kubernetes window."));
            return Task.CompletedTask;
        }

        return ApplyManifestAsync(editor.Model.Path, editor.Model.Text.Text);
    }

    /// <summary>
    /// Apply to Cluster: the cluster's server-side dry run of <paramref name="manifest"/>, its diff against what the
    /// cluster has, a confirmation (with the context's name in production), then the apply. A manifest opened by Edit
    /// YAML goes back to its own context and namespace; any other to the Kubernetes window's.
    /// </summary>
    internal async Task<bool> ApplyManifestAsync(string path, string manifest)
    {
        await KubernetesWindow.EnsureLoadedAsync().ConfigureAwait(true);
        var (context, ns) = _kubernetesEdits.TryGetValue(path, out var edit) ? edit : (KubernetesWindow.Context, KubernetesWindow.NamespaceScope);
        if (context is null)
        {
            Workbench.Notifications.Error(Localizer.Get("msg.kubernetes.noContextToApply", "There is no Kubernetes context to apply to: the Kubernetes window lists none. Add one to your kubeconfig, then refresh it."));
            return false;
        }

        var name = Path.GetFileName(path);
        IReadOnlyList<KubeApplyChange> changes;
        using var cancel = new CancellationTokenSource();
        var task = Workbench.Progress.Begin(Localizer.Format("msg.kubernetes.dryRun", "Checking {0} with {1}…", name, context), "Kubernetes", cancel.Cancel);
        try
        {
            changes = await Kubectl.DryRunApplyAsync(context, ns, manifest, cancel.Token).ConfigureAwait(true);
        }
        catch (KubectlException ex)
        {
            Workbench.Notifications.Error(Localizer.Format("msg.kubernetes.dryRunFailed", "{0} refuses {1}: {2}", context, name, ex.Message));
            return false;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        finally
        {
            task.End();
        }

        var changing = changes.Where(c => c.Changes).ToList();
        if (changing.Count == 0)
        {
            ShowMessage(Localizer.Format("msg.kubernetes.nothingToApply", "Nothing to apply: {0} already has what {1} says.", context, name));
            return false;
        }

        // The diff, as the cluster would have it after (its defaults, admission and validation included).
        await OpenTextDiffAsync(
            Path.ChangeExtension(path, null) + " (" + context + ").yaml",
            Localizer.Format("msg.kubernetes.diffNow", "{0} now", context),
            KubeYaml.WriteAll(changing.Select(c => c.Before is { } before ? KubeYaml.ForDiff(before) : null).Where(n => n is not null)),
            Localizer.Get("msg.kubernetes.diffAfter", "After the apply (the cluster's dry run)"),
            KubeYaml.WriteAll(changing.Select(c => KubeYaml.ForDiff(c.After)))).ConfigureAwait(true);
        // The objects as notes, a short list sized to them: the diff behind the dialog shows the changes themselves, and
        // a box of changes would fill the dialog and hide it (QA, M79a). One object is in the message already.
        List<DetailLine> details = changing.Count == 1 ? [] : [.. changing.Select(c => new DetailLine(
            (c.Before is null ? Localizer.Get("msg.kubernetes.created", "created") : Localizer.Get("msg.kubernetes.changed", "changed")) + "  " + c.Display,
            "note"))];
        var apply = Localizer.Get("msg.kubernetes.apply", "Apply");
        if (!await ConfirmKubernetesChangeAsync(
            context,
            Localizer.Format("msg.kubernetes.applyTitle", "Apply {0} to {1}?", name, context),
            changing.Count == 1
                ? Localizer.Format("msg.kubernetes.applyOne", "{0} is {1}, as the diff shows.", changing[0].Display, changing[0].Before is null ? Localizer.Get("msg.kubernetes.createdWord", "created") : Localizer.Get("msg.kubernetes.changedWord", "changed"))
                : Localizer.Format("msg.kubernetes.applyMany", "{0} objects are created or changed, as the diff shows.", changing.Count.ToString(CultureInfo.CurrentCulture)),
            apply,
            danger: false,
            details).ConfigureAwait(true))
        {
            return false;
        }

        try
        {
            var output = await Kubectl.ApplyAsync(context, ns, manifest, CancellationToken.None).ConfigureAwait(true);
            ShowMessage(output.Trim().ReplaceLineEndings(" · "));
            KubeLog.AppendLine($"kubectl apply ({context}): {output.Trim()}");
        }
        catch (KubectlException ex)
        {
            Workbench.Notifications.Error(Localizer.Format("msg.kubernetes.applyFailed", "The apply to {0} failed: {1}", context, ex.Message));
            return false;
        }

        if (KubernetesWindow.Context == context)
        {
            await KubernetesWindow.ListAsync().ConfigureAwait(true);
        }

        return true;
    }

    internal Codalus.Workbench.Output.OutputChannel KubeLog => Workbench.Output.GetOrCreate("codalus.kubernetes", "Kubernetes");

    // ------------------------------------------------------------------ the terminal and the browser

    public void OpenShell(string context, KubeResource pod, string? container)
    {
        var command = Kubectl.ExecCommand(context, pod.Namespace, pod.Name, container);
        try
        {
            var session = Terminals.Run($"{pod.Name} ({context})", command[0], [.. command.Skip(1)], Solutions.Solution?.Directory ?? Environment.CurrentDirectory, KubectlEnvironment.Count > 0 ? KubectlEnvironment : null);
            Layout.ShowToolWindow(TerminalViewModel.ToolWindowId);
            TerminalWindow.Show(session);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            Workbench.Notifications.Error(Localizer.Format("msg.kubernetes.couldntOpenShell", "Couldn't open a shell in {0}: {1}", pod.Name, ex.Message));
        }
    }

    public void OpenUrl(Uri uri) => OpenExternalUrl(uri);

    // ------------------------------------------------------------------ agents' tools (D72's question 7)

    /// <summary>The context and namespace a tool's arguments name, else the window's, else kubectl's current.</summary>
    private async Task<(string Context, string? Namespace)> KubernetesScopeAsync(JsonElement args, CancellationToken cancellationToken)
    {
        var context = Str(args, "context") is { Length: > 0 } given ? given : KubernetesWindow.Context;
        if (context is null)
        {
            var config = await Kubectl.ConfigAsync(cancellationToken).ConfigureAwait(true);
            context = config.Current ?? throw new IdeToolException("kubectl has no current context, and none was given: kubernetes_contexts lists them.");
        }

        var ns = Str(args, "namespace") is { Length: > 0 } n ? n : context == KubernetesWindow.Context ? KubernetesWindow.NamespaceScope : null;
        return (context, ns == "*" ? null : ns);
    }

    /// <summary>A kind an agent named: a plural (deployments), a kind (Deployment), or a custom resource's.</summary>
    private async Task<KubeKind> KubernetesKindAsync(string context, string kind, CancellationToken cancellationToken)
    {
        var known = KubeKinds.BuiltIn.FirstOrDefault(k => string.Equals(k.Resource, kind, StringComparison.OrdinalIgnoreCase) || string.Equals(k.Kind, kind, StringComparison.OrdinalIgnoreCase));
        if (known is not null)
        {
            return known;
        }

        var custom = await Kubectl.CustomResourceKindsAsync(context, cancellationToken).ConfigureAwait(true);
        return custom.FirstOrDefault(k => string.Equals(k.Resource, kind, StringComparison.OrdinalIgnoreCase) || string.Equals(k.Kind, kind, StringComparison.OrdinalIgnoreCase) || k.Resource.StartsWith(kind.ToLowerInvariant() + ".", StringComparison.Ordinal))
            ?? throw new IdeToolException($"{context} has no kind '{kind}': use a plural kubectl knows (deployments, pods, services…) or a custom resource's.");
    }

    private async Task<KubeResource> KubernetesResourceAsync(JsonElement args, CancellationToken cancellationToken)
    {
        var (context, ns) = await KubernetesScopeAsync(args, cancellationToken).ConfigureAwait(true);
        var kind = await KubernetesKindAsync(context, Str(args, "kind") ?? throw new IdeToolException("A kind is needed."), cancellationToken).ConfigureAwait(true);
        var name = Str(args, "name") is { Length: > 0 } given ? given : throw new IdeToolException("A resource's name is needed: kubernetes_list lists them.");
        if (kind.Namespaced && ns is null)
        {
            ns = (await Kubectl.ConfigAsync(cancellationToken).ConfigureAwait(true)).Contexts.FirstOrDefault(c => c.Name == context)?.Namespace ?? "default";
        }

        return new KubeResource(kind, name, kind.Namespaced ? ns : null, string.Empty, KubeHealth.None, null, new Dictionary<string, string>(), [], [], null);
    }

    /// <summary>The Kubernetes tools that read (no approval).</summary>
    private async Task<IdeToolResult> KubernetesReadToolAsync(string tool, JsonElement args, CancellationToken cancellationToken)
    {
        try
        {
            switch (tool)
            {
                case "kubernetes_contexts":
                {
                    var config = await Kubectl.ConfigAsync(cancellationToken).ConfigureAwait(true);
                    if (config.Contexts.Count == 0)
                    {
                        return new("The user's kubeconfig has no contexts.");
                    }

                    var text = new StringBuilder();
                    foreach (var c in config.Contexts)
                    {
                        text.Append("- ").Append(c.Name).Append(" (cluster ").Append(c.Cluster).Append(", namespace ").Append(c.Namespace ?? "default").Append(')');
                        var marks = new List<string>();
                        if (c.Name == config.Current)
                        {
                            marks.Add("kubectl's current context");
                        }

                        if (c.Name == KubernetesWindow.Context)
                        {
                            marks.Add("shown in the Kubernetes window" + (KubernetesWindow.NamespaceScope is { } shown ? ", namespace " + shown : ""));
                        }

                        if (IsProduction(c.Name))
                        {
                            marks.Add("PRODUCTION: every change is asked about");
                        }

                        if (marks.Count > 0)
                        {
                            text.Append(" — ").AppendJoin("; ", marks);
                        }

                        text.Append('\n');
                    }

                    return new(text.ToString().TrimEnd());
                }

                case "kubernetes_list":
                {
                    var (context, ns) = await KubernetesScopeAsync(args, cancellationToken).ConfigureAwait(true);
                    var kind = await KubernetesKindAsync(context, Str(args, "kind") ?? "pods", cancellationToken).ConfigureAwait(true);
                    if (Str(args, "namespace") is null && ns is null && kind.Namespaced)
                    {
                        ns = (await Kubectl.ConfigAsync(cancellationToken).ConfigureAwait(true)).Contexts.FirstOrDefault(c => c.Name == context)?.Namespace ?? "default";
                    }

                    var resources = await Kubectl.ListAsync(context, ns, kind, cancellationToken).ConfigureAwait(true);
                    var where = kind.Namespaced ? (ns is null ? "every namespace" : "namespace " + ns) + " of " + context : context;
                    if (resources.Count == 0)
                    {
                        return new($"No {kind.Resource} in {where}.");
                    }

                    var now = DateTimeOffset.UtcNow;
                    var text = new StringBuilder().Append(kind.Resource).Append(" in ").Append(where).Append(":\n");
                    foreach (var r in resources)
                    {
                        text.Append("- ").Append(ns is null && r.Namespace is { } rn ? rn + "/" : "").Append(r.Name);
                        if (r.Status.Length > 0)
                        {
                            text.Append(": ").Append(r.Status);
                        }

                        text.Append(" (age ").Append(KubeKinds.Age(r.Created, now)).Append(')');
                        if (r.Containers.Count > 1)
                        {
                            text.Append(", containers ").AppendJoin(", ", r.Containers);
                        }

                        text.Append('\n');
                    }

                    return new(text.ToString().TrimEnd());
                }

                case "kubernetes_describe":
                {
                    var resource = await KubernetesResourceAsync(args, cancellationToken).ConfigureAwait(true);
                    var (context, _) = await KubernetesScopeAsync(args, cancellationToken).ConfigureAwait(true);
                    return new(await Kubectl.DescribeAsync(context, resource, cancellationToken).ConfigureAwait(true));
                }

                case "kubernetes_get":
                {
                    var resource = await KubernetesResourceAsync(args, cancellationToken).ConfigureAwait(true);
                    var (context, _) = await KubernetesScopeAsync(args, cancellationToken).ConfigureAwait(true);
                    var json = await Kubectl.GetAsync(context, resource, cancellationToken).ConfigureAwait(true);
                    return new(KubeYaml.Write(KubeYaml.RedactSecret(KubeYaml.ForDisplay(json))));
                }

                case "kubernetes_logs":
                {
                    var (context, ns) = await KubernetesScopeAsync(args, cancellationToken).ConfigureAwait(true);
                    var pod = Str(args, "pod") is { Length: > 0 } p ? p : throw new IdeToolException("A pod's name is needed: kubernetes_list with kind pods lists them.");
                    var lines = Math.Clamp(Int(args, "lines") ?? 200, 1, 2000);
                    var previous = args.ValueKind == JsonValueKind.Object && args.TryGetProperty("previous", out var prev) && prev.ValueKind == JsonValueKind.True;
                    var container = Str(args, "container");
                    if (container is null)
                    {
                        var pods = await Kubectl.ListAsync(context, ns, KubeKinds.Find("pods")!, cancellationToken).ConfigureAwait(true);
                        container = pods.FirstOrDefault(r => r.Name == pod)?.Containers is [var first, ..] ? first : null;
                    }

                    var result = await Kubectl.LogsAsync(context, ns, pod, container, lines, follow: false, previous, _ => { }, cancellationToken).ConfigureAwait(true);
                    return result.Succeeded
                        ? new(result.Output.Length > 0 ? result.Output : "The log is empty.")
                        : IdeToolResult.Error(result.Message);
                }

                default:
                    throw new Codalus.Workbench.Ai.Mcp.McpException($"There is no tool '{tool}'.");
            }
        }
        catch (KubectlException ex)
        {
            return IdeToolResult.Error(ex.Message);
        }
    }

    /// <summary>
    /// The Kubernetes tools that change a cluster: each asks the user, with what it changes (an apply's dry run first),
    /// whatever <c>ai.agent.ideActions</c> says. "Allow for This Chat" is offered for a context that isn't production;
    /// a production context asks every time, for its name.
    /// </summary>
    internal async Task<IdeToolResult> KubernetesChangeToolAsync(string tool, JsonElement args, string? caller, CancellationToken cancellationToken)
    {
        try
        {
            var (context, ns) = await KubernetesScopeAsync(args, cancellationToken).ConfigureAwait(true);
            var who = caller ?? Localizer.Get("msg.ideTools.anAgent", "An AI agent (codalus mcp)");
            string what;
            List<DetailLine> details = [];
            Func<Task<string>> change;
            switch (tool)
            {
                case "kubernetes_apply":
                {
                    var manifest = Str(args, "manifest");
                    if (manifest is null && Str(args, "path") is { Length: > 0 } relative)
                    {
                        var root = Solutions.Solution?.Directory ?? throw new IdeToolException("No workspace is open to read the manifest from: pass the manifest itself.");
                        var full = Path.GetFullPath(Path.Combine(root, relative));
                        if (!Codalus.Workbench.FileSystem.FileSystems.IsUnder(full, root))
                        {
                            throw new IdeToolException("The path is outside the workspace.");
                        }

                        manifest = await File.ReadAllTextAsync(full, cancellationToken).ConfigureAwait(true);
                    }

                    if (manifest is not { Length: > 0 } text)
                    {
                        throw new IdeToolException("A manifest is needed: its YAML, or a file's path.");
                    }

                    var changes = await Kubectl.DryRunApplyAsync(context, ns, text, cancellationToken).ConfigureAwait(true);
                    var changing = changes.Where(c => c.Changes).ToList();
                    if (changing.Count == 0)
                    {
                        return new($"Nothing to apply: {context} already has what the manifest says ({string.Join(", ", changes.Select(c => c.Display))}).");
                    }

                    what = Localizer.Format("msg.kubernetes.agentApply", "apply a manifest to {0}:", context);
                    foreach (var c in changing)
                    {
                        details.Add(new DetailLine((c.Before is null ? "+ " : "~ ") + c.Display, "header"));
                        details.AddRange(DiffLines(c));
                    }

                    change = () => Kubectl.ApplyAsync(context, ns, text, cancellationToken);
                    break;
                }

                case "kubernetes_delete":
                {
                    var resource = await KubernetesResourceAsync(args, cancellationToken).ConfigureAwait(true);
                    what = Localizer.Format("msg.kubernetes.agentDelete", "delete {0} {1} from {2}{3}.", resource.Kind.Kind, resource.Name, context, resource.Namespace is { } rn ? " (" + rn + ")" : "");
                    change = () => Kubectl.DeleteAsync(context, resource, cancellationToken);
                    break;
                }

                case "kubernetes_scale":
                {
                    var resource = await KubernetesResourceAsync(args, cancellationToken).ConfigureAwait(true);
                    if (!resource.Kind.CanScale)
                    {
                        throw new IdeToolException($"{resource.Kind.Kind} can't be scaled: only deployments, stateful sets and replica sets.");
                    }

                    var replicas = Int(args, "replicas") is { } r and >= 0 ? r : throw new IdeToolException("replicas is needed: 0 or more.");
                    what = Localizer.Format("msg.kubernetes.agentScale", "scale {0} {1} in {2} to {3} replicas.", resource.Kind.Kind, resource.Name, context, replicas.ToString(CultureInfo.CurrentCulture));
                    change = () => Kubectl.ScaleAsync(context, resource, replicas, cancellationToken);
                    break;
                }

                case "kubernetes_restart":
                {
                    var resource = await KubernetesResourceAsync(args, cancellationToken).ConfigureAwait(true);
                    if (!resource.Kind.CanRestart)
                    {
                        throw new IdeToolException($"{resource.Kind.Kind} can't be restarted: only deployments, stateful sets and daemon sets.");
                    }

                    what = Localizer.Format("msg.kubernetes.agentRestart", "restart the pods of {0} {1} in {2}.", resource.Kind.Kind, resource.Name, context);
                    change = () => Kubectl.RestartAsync(context, resource, cancellationToken);
                    break;
                }

                default:
                    throw new Codalus.Workbench.Ai.Mcp.McpException($"There is no tool '{tool}'.");
            }

            if (!await ApproveClusterChangeAsync(tool, context, who, what, details, caller, cancellationToken).ConfigureAwait(true))
            {
                return IdeToolResult.Error("The user didn't allow it. Don't try again; ask what they want instead.");
            }

            var output = await change().ConfigureAwait(true);
            KubeLog.AppendLine($"{tool} ({caller ?? "codalus mcp"}, {context}): {output.Trim()}");
            if (KubernetesWindow.Context == context)
            {
                _ = KubernetesWindow.ListAsync();
            }

            return new(output.Trim());
        }
        catch (KubectlException ex)
        {
            return IdeToolResult.Error(ex.Message);
        }
    }

    /// <summary>The lines of a change's diff, for the approval dialog: what the apply removes and adds.</summary>
    private static IEnumerable<DetailLine> DiffLines(KubeApplyChange change)
    {
        var before = change.Before is { } b ? KubeYaml.Write(KubeYaml.ForDiff(b)).Split('\n') : [];
        var after = KubeYaml.Write(KubeYaml.ForDiff(change.After)).Split('\n');
        var removed = before.Except(after, StringComparer.Ordinal).Where(l => l.Length > 0).Take(40);
        var added = after.Except(before, StringComparer.Ordinal).Where(l => l.Length > 0).Take(80);
        return [.. removed.Select(l => new DetailLine("- " + l, "removed")), .. added.Select(l => new DetailLine("+ " + l, "added"))];
    }

    private async Task<bool> ApproveClusterChangeAsync(string tool, string context, string who, string what, IReadOnlyList<DetailLine> details, string? caller, CancellationToken cancellationToken)
    {
        var grantKey = (caller ?? "codalus mcp") + "\u001fkubernetes\u001f" + context;
        var production = IsProduction(context);
        lock (_ideActionGrants)
        {
            if (!production && _ideActionGrants.Contains(grantKey))
            {
                return true;
            }
        }

        var allow = Localizer.Get("msg.ideTools.allow", "Allow");
        var allowChat = Localizer.Get("msg.ideTools.allowForChat", "Allow for This Chat");
        var reject = Localizer.Get("msg.ai.reject", "Reject");
        var message = Localizer.Format("msg.ideTools.approveMessage", "{0} asks the IDE to {1}", who, what);
        if (production)
        {
            var result = await ShowCancellableAsync(new DialogRequest(
                Localizer.Format("msg.ideTools.approveTitle", "Allow {0}?", tool),
                message + "\n\n" + Localizer.Format("msg.kubernetes.typeTheContext", "{0} is a production context. Type its name to go ahead.", context),
                [allow, reject])
            {
                DefaultButton = allow,
                IsDanger = true,
                Input = string.Empty,
                Validate = typed => typed == context ? null : Localizer.Format("msg.kubernetes.typeTheContextExactly", "Type {0} exactly.", context),
                Details = [new DetailLine(tool, "header"), .. details],
                Icon = "shield",
                Context = Localizer.Format("msg.kubernetes.dialogContextProduction", "Production context {0}", context),
            }, cancellationToken).ConfigureAwait(true);
            return result.Button == allow && result.Input == context;
        }

        var choice = await ShowCancellableAsync(new DialogRequest(
            Localizer.Format("msg.ideTools.approveTitle", "Allow {0}?", tool),
            message,
            [allow, allowChat, reject])
        {
            DefaultButton = reject,
            Details = [new DetailLine(tool, "header"), .. details],
            Icon = "shield",
            Context = Localizer.Format("msg.kubernetes.dialogContext", "Kubernetes context {0}", context),
        }, cancellationToken).ConfigureAwait(true);
        if (choice.Button == allowChat)
        {
            lock (_ideActionGrants)
            {
                _ideActionGrants.Add(grantKey);
            }

            return true;
        }

        return choice.Button == allow;
    }
}
