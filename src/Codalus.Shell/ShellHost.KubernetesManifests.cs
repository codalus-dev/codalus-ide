using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Codalus.LanguageServices.Protocol;
using Codalus.Shell.Infrastructure;
using Codalus.Shell.ViewModels;
using Codalus.Workbench.Kubernetes;
using Codalus.Workbench.Localization;

namespace Codalus.Shell;

/// <summary>
/// Kubernetes manifests (M79b, ADR 0143, D72): the cluster's own schemas for the markup host (read with kubectl when the
/// first manifest opens, cached per context, read again on the Kubernetes window's Refresh; a manifest opened with Edit
/// YAML uses its own context's), and Render: a Helm chart or a Kustomize folder rendered into a read-only YAML document
/// that is checked like any manifest, its problems pointing at their templates in the Error List.
/// </summary>
public sealed partial class ShellHost
{
    /// <summary>The Error List's source for a rendered chart's problems.</summary>
    public const string HelmErrorSource = "Helm";

    /// <summary>The contexts whose schemas were read (or tried) this session.</summary>
    private readonly Dictionary<string, Task> _kubernetesSchemaReads = new(StringComparer.Ordinal);

    /// <summary>The rendered documents: what they rendered, and Helm's sources by line.</summary>
    private readonly ConcurrentDictionary<string, (KubeRenderTarget Target, IReadOnlyList<KubeRenderSource> Sources)> _kubernetesRenders = new(Editor.SolutionPaths.Comparer);

    private string? _kubeconfigContext;
    private bool _kubeconfigContextRead;

    /// <summary>Where rendered documents are written.</summary>
    internal string KubernetesRenderFolder => Path.Combine(Paths.Cache, "kubernetes-render");

    internal bool IsKubernetesRender(string path) => _kubernetesRenders.ContainsKey(path);

    /// <summary>A rendered document's tab label: "rendered by Helm".</summary>
    private string KubernetesRenderLabel(string path) =>
        Localizer.Format("msg.kubernetes.renderedLabel", "rendered by {0}", _kubernetesRenders.TryGetValue(path, out var render) && !render.Target.IsHelm ? "Kustomize" : "Helm");

    private void InitializeKubernetesManifests()
    {
        ErrorList.ShownElsewhere = path => _kubernetesRenders.TryGetValue(path, out var render) && render.Sources.Count > 0;
        Languages.Diagnostics.Changed += (_, path) =>
        {
            if (_kubernetesRenders.ContainsKey(path))
            {
                Ui.Post(ShowRenderProblems);
            }
        };
        Layout.DocumentClosed += (_, document) =>
        {
            if (document is Editor.CodeEditorDocument { Model.Path: { } path } && !Editors.Any(e => Editor.SolutionPaths.Comparer.Equals(e.Model.Path, path)) && _kubernetesRenders.TryRemove(path, out var _))
            {
                ShowRenderProblems();
            }
        };
    }

    void IKubernetesActions.ContextShown(string context, bool refresh)
    {
        _ = ConfigureLanguagesAsync(); // the default schemas are this context's now
        if (refresh || Editors.Any(e => e.Model.LanguageId == "yaml" && LooksLikeManifest(e.Model.Text.Text)))
        {
            _ = ReadKubernetesSchemasAsync(context, refresh);
        }
    }

    /// <summary>A YAML document opened: a manifest's first opening reads its cluster's schemas.</summary>
    private void OnYamlOpened(string path, string text)
    {
        if (_kubernetesEdits.TryGetValue(path, out var edit))
        {
            _ = ReadKubernetesSchemasAsync(edit.Context, refresh: false);
        }
        else if (LooksLikeManifest(text))
        {
            _ = ReadKubernetesSchemasAsync(null, refresh: false);
        }
    }

    internal static bool LooksLikeManifest(string text) =>
        ManifestKind().IsMatch(text.Length > 16_384 ? text[..16_384] : text);

    /// <summary>
    /// Reads a context's schemas (the Kubernetes window's, else the kubeconfig's current one) once a session, or again
    /// when <paramref name="refresh"/>; then the markup host checks against them. A cluster that can't be read keeps the
    /// cached ones, or the bundled ones; the Kubernetes output says why.
    /// </summary>
    internal async Task ReadKubernetesSchemasAsync(string? context, bool refresh)
    {
        context ??= KubernetesWindow.Context ?? await KubeconfigContextAsync().ConfigureAwait(true);
        if (context is null)
        {
            return;
        }

        if (!refresh && _kubernetesSchemaReads.TryGetValue(context, out var reading))
        {
            await reading.ConfigureAwait(true);
            return;
        }

        var read = ReadAsync(context);
        _kubernetesSchemaReads[context] = read;
        await read.ConfigureAwait(true);

        async Task ReadAsync(string name)
        {
            using var cancel = new CancellationTokenSource(TimeSpan.FromMinutes(2));
            var kubectl = Kubectl;
            try
            {
                var count = await Task.Run(() => KubeOpenApi.FetchAsync(kubectl, Paths.Cache, name, cancel.Token), CancellationToken.None).ConfigureAwait(true);
                KubeLog.AppendLine($"Schemas of {name}: {count} API group versions, for checking manifests.");
            }
            catch (KubectlException ex)
            {
                KubeLog.AppendLine($"Schemas of {name} weren't read ({ex.Message}): manifests are checked against "
                    + (KubeOpenApi.IsCached(Paths.Cache, name) ? "the ones read before." : "Kubernetes 1.38's."));
            }
            catch (OperationCanceledException)
            {
                KubeLog.AppendLine($"Schemas of {name} weren't read in 2 minutes.");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                KubeLog.AppendLine($"Schemas of {name} couldn't be cached: {ex.Message}");
            }

            await ConfigureLanguagesAsync().ConfigureAwait(true);
        }
    }

    private async Task<string?> KubeconfigContextAsync()
    {
        if (!_kubeconfigContextRead)
        {
            _kubeconfigContextRead = true;
            try
            {
                _kubeconfigContext = (await Kubectl.ConfigAsync(CancellationToken.None).ConfigureAwait(true)).Current;
            }
            catch (KubectlException)
            {
                _kubeconfigContext = null; // no kubectl or no kubeconfig: the bundled schemas
            }
        }

        return _kubeconfigContext;
    }

    /// <summary>The markup host's <c>kubernetesSchemas</c>: the window's context's for every file, Edit YAML's contexts' for theirs.</summary>
    private JsonArray KubernetesSchemaOptions()
    {
        var entries = new JsonArray();
        if ((KubernetesWindow?.Context ?? _kubeconfigContext) is { } context && KubeOpenApi.IsCached(Paths.Cache, context))
        {
            entries.Add((JsonNode)new JsonObject { ["folder"] = KubeOpenApi.FolderFor(Paths.Cache, context), ["name"] = context });
        }

        foreach (var edited in _kubernetesEdits.Values.Select(e => e.Context).Distinct(StringComparer.Ordinal))
        {
            if (KubeOpenApi.IsCached(Paths.Cache, edited))
            {
                entries.Add((JsonNode)new JsonObject
                {
                    ["under"] = Path.Combine(Paths.Cache, "kubernetes", SafeName(edited)),
                    ["folder"] = KubeOpenApi.FolderFor(Paths.Cache, edited),
                    ["name"] = edited,
                });
            }
        }

        return entries;
    }

    // ------------------------------------------------------------------ Render

    /// <summary>
    /// Render: the chart or kustomization at <paramref name="path"/> (the Solution Explorer's item or the active document
    /// when none is given) rendered by Helm or Kustomize into a read-only YAML document, checked like any manifest; Apply
    /// to Cluster works on it.
    /// </summary>
    public async Task RenderKubernetesAsync(string? path)
    {
        path ??= Explorer.Selected?.Node.Path ?? (Layout is null ? null : ActiveEditor?.Model.Path);
        if (path is null || KubeRender.TargetFor(path) is not { } target)
        {
            Workbench.Notifications.Info(Localizer.Get("msg.kubernetes.renderWhat", "Render works on a Helm chart (its folder, Chart.yaml or a values file) or a folder with a kustomization.yaml: select one in Solution Explorer."));
            return;
        }

        var tool = target.IsHelm ? "Helm" : "Kustomize";
        using var cancel = new CancellationTokenSource();
        var progress = Workbench.Progress.Begin(Localizer.Format("msg.kubernetes.rendering", "Rendering {0} with {1}…", target.Name, tool), "Kubernetes", cancel.Cancel);
        string rendered;
        try
        {
            var helm = KubeRender.Helm(Workbench.Settings.GetString(KubeRender.HelmSetting));
            foreach (var (name, value) in KubectlEnvironment)
            {
                helm.Environment[name] = value;
            }

            var kubectl = Kubectl;
            var ns = KubernetesWindow.NamespaceScope;
            rendered = await Task.Run(() => KubeRender.RenderAsync(target, helm, kubectl, ns, cancel.Token), CancellationToken.None).ConfigureAwait(true);
        }
        catch (KubectlException ex)
        {
            KubeLog.AppendLine($"{tool} ({target.Folder}): {ex.Message}");
            Workbench.Notifications.Error(Localizer.Format("msg.kubernetes.renderFailed", "{0} couldn't render {1}: {2}", tool, target.Name, ex.Message));
            return;
        }
        catch (OperationCanceledException)
        {
            return;
        }
        finally
        {
            progress.End();
        }

        var file = Path.Combine(KubernetesRenderFolder, SafeName(target.Name + (target.ValuesFile is { } values ? " (" + Path.GetFileNameWithoutExtension(values) + ")" : string.Empty)) + ".yaml");
        try
        {
            Directory.CreateDirectory(KubernetesRenderFolder);
            await File.WriteAllTextAsync(file, rendered, CancellationToken.None).ConfigureAwait(true);
            if (FindModel(file) is { } open)
            {
                await open.ReloadAsync(CancellationToken.None).ConfigureAwait(true); // rendered again: the open document shows it
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Workbench.Notifications.Error(Localizer.Format("msg.kubernetes.couldntOpenRender", "Couldn't open what {0} rendered: {1}", tool, ex.Message));
            return;
        }

        _kubernetesRenders[file] = (target, target.IsHelm ? KubeRender.Sources(rendered) : []);
        await OpenFileAsync(file).ConfigureAwait(true);
        var context = KubernetesWindow.Context ?? await KubeconfigContextAsync().ConfigureAwait(true);
        StatusBar.ShowMessage(context is null
            ? Localizer.Format("msg.kubernetes.renderedNoContext", "{0} rendered {1}: any problems are listed in the Error List.", tool, target.Name)
            : Localizer.Format("msg.kubernetes.rendered", "{0} rendered {1}: any problems are listed in the Error List, and Apply to Cluster sends it to {2}.", tool, target.Name, context), TimeSpan.FromSeconds(8));
        ShowRenderProblems();
    }

    private Editor.CodeDocument? FindModel(string path) => _models.TryGetValue(path, out var model) ? model : null;

    /// <summary>A rendered chart's problems in the Error List, each at its template (the rendered document's line in its text).</summary>
    private void ShowRenderProblems()
    {
        var rows = new List<ErrorListRow>();
        foreach (var (path, (target, sources)) in _kubernetesRenders.Where(r => r.Value.Sources.Count > 0))
        {
            var lines = _models.TryGetValue(path, out var model) ? model.Text.Text.Split('\n') : [];
            foreach (var d in Languages.Diagnostics.For(path).Where(d => d.Severity != DiagnosticSeverity.Hint))
            {
                var template = KubeRender.TemplateAt(sources, target.Folder, d.Range.Start.Line);
                var line = d.Range.Start.Line < lines.Length ? lines[d.Range.Start.Line] : string.Empty;
                var at = template is null ? null : LineInTemplate(template, line);
                rows.Add(new ErrorListRow(
                    d.Severity switch { DiagnosticSeverity.Error => "error", DiagnosticSeverity.Warning => "warning", _ => "info" },
                    d.Code ?? string.Empty,
                    d.Message + " " + Localizer.Format("msg.kubernetes.renderedLine", "(line {0} of what Helm rendered)", d.Range.Start.Line + 1),
                    target.Name,
                    Path.GetFileName(template ?? path),
                    (at ?? d.Range.Start.Line) + 1,
                    at is null ? d.Range.Start.Character + 1 : 1,
                    template is not null && at is not null ? template : path,
                    at is { } templateLine ? new Position(templateLine, 0) : d.Range.Start));
            }
        }

        ErrorList.SetLive(HelmErrorSource, rows);
    }

    /// <summary>The template's line a rendered line most likely came from: the first with the same key, or the same text.</summary>
    private static int? LineInTemplate(string template, string renderedLine)
    {
        string[] lines;
        try
        {
            lines = File.ReadAllLines(template);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }

        var text = renderedLine.Trim();
        var key = text.TrimStart('-', ' ').Split(':', 2)[0].Trim();
        for (var i = 0; i < lines.Length; i++)
        {
            if (lines[i].Trim() == text)
            {
                return i;
            }
        }

        for (var i = 0; key.Length > 0 && i < lines.Length; i++)
        {
            if (lines[i].TrimStart('-', ' ', '\t').StartsWith(key + ":", StringComparison.Ordinal))
            {
                return i;
            }
        }

        return File.Exists(template) ? 0 : null;
    }

    [GeneratedRegex(@"^apiVersion:\s*\S+[ \t]*\r?$[\s\S]*?^kind:\s*\S+|^kind:\s*\S+[ \t]*\r?$[\s\S]*?^apiVersion:\s*\S+", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex ManifestKind();
}
