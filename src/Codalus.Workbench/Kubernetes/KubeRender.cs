using System.Text.RegularExpressions;

namespace Codalus.Workbench.Kubernetes;

/// <summary>What Render renders: a Helm chart (with a values file of its own, or the chart's) or a Kustomize folder.</summary>
public sealed record KubeRenderTarget(string Folder, bool IsHelm, string? ValuesFile)
{
    /// <summary>The name its rendered document is shown under: the chart's or the folder's.</summary>
    public string Name => Path.GetFileName(Folder.TrimEnd('/', '\\'));
}

/// <summary>A template's part of a rendered document: the lines from <see cref="Line"/> on came from <see cref="Template"/>.</summary>
public sealed record KubeRenderSource(int Line, string Template);

/// <summary>
/// Render (M79b, ADR 0143): what Helm (<c>helm template</c>, the chart's values and the values file asked for) or Kustomize
/// (<c>kubectl kustomize</c>) would send to the cluster, as one YAML document the IDE then checks like any manifest. Helm
/// names each part's template in a <c># Source:</c> comment, so a problem in the rendered YAML points at its template.
/// Both are the user's tools, one process each; nothing reaches a cluster.
/// </summary>
public static partial class KubeRender
{
    /// <summary>The setting with Helm's command line (empty: <c>helm</c> on the search path).</summary>
    public const string HelmSetting = "kubernetes.helm";

    /// <summary>The Helm of the setting's value.</summary>
    public static Kubectl Helm(string? setting) =>
        new(Debugging.CommandLine.Split(setting is { Length: > 0 } ? setting : "helm"))
        {
            MissingMessage = $"Helm wasn't found. Install Helm and make sure it is on the search path, or set '{HelmSetting}'.",
        };

    /// <summary>
    /// What a right-clicked file or folder renders: a chart's folder, <c>Chart.yaml</c> or a values file in it (Helm), or
    /// a folder with a <c>kustomization.yaml</c> or the file itself (Kustomize); null for anything else.
    /// </summary>
    public static KubeRenderTarget? TargetFor(string path)
    {
        if (Directory.Exists(path))
        {
            return IsChart(path) ? new KubeRenderTarget(path, true, null)
                : KustomizationIn(path) is not null ? new KubeRenderTarget(path, false, null)
                : null;
        }

        var name = Path.GetFileName(path);
        var folder = Path.GetDirectoryName(path);
        if (folder is null)
        {
            return null;
        }

        if (name is "Chart.yaml" or "Chart.yml")
        {
            return new KubeRenderTarget(folder, true, null);
        }

        if (ValuesFile().IsMatch(name) && IsChart(folder))
        {
            // The chart's own values.yaml is what Helm reads anyway: only another file is passed.
            return new KubeRenderTarget(folder, true, name is "values.yaml" or "values.yml" ? null : path);
        }

        return name is "kustomization.yaml" or "kustomization.yml" or "Kustomization" ? new KubeRenderTarget(folder, false, null) : null;
    }

    public static bool IsChart(string folder) => File.Exists(Path.Combine(folder, "Chart.yaml")) || File.Exists(Path.Combine(folder, "Chart.yml"));

    private static readonly string[] s_kustomizations = ["kustomization.yaml", "kustomization.yml", "Kustomization"];

    private static string? KustomizationIn(string folder) =>
        s_kustomizations.Select(n => Path.Combine(folder, n)).FirstOrDefault(File.Exists);

    /// <summary>Renders a target; throws <see cref="KubectlException"/> with the tool's own message when it fails.</summary>
    public static async Task<string> RenderAsync(KubeRenderTarget target, Kubectl helm, Kubectl kubectl, string? ns, CancellationToken cancellationToken)
    {
        List<string> arguments;
        Kubectl tool;
        if (target.IsHelm)
        {
            tool = helm;
            arguments = ["template", ReleaseName(target.Name), target.Folder];
            if (target.ValuesFile is { } values)
            {
                arguments.AddRange(["--values", values]);
            }

            if (ns is { Length: > 0 })
            {
                arguments.AddRange(["--namespace", ns]);
            }
        }
        else
        {
            tool = kubectl;
            arguments = ["kustomize", target.Folder];
        }

        var result = await tool.RunAsync(arguments, cancellationToken).ConfigureAwait(false);
        return result.Succeeded ? result.Output : throw new KubectlException(result.Message);
    }

    /// <summary>A release name Helm takes (lowercase letters, digits and dashes, at most 53 characters).</summary>
    public static string ReleaseName(string name)
    {
        var cleaned = InvalidRelease().Replace(name.ToLowerInvariant(), "-").Trim('-');
        return cleaned.Length == 0 ? "release" : cleaned.Length > 53 ? cleaned[..53].TrimEnd('-') : cleaned;
    }

    /// <summary>The <c># Source: chart/templates/x.yaml</c> comments of Helm's output, by line (zero-based).</summary>
    public static IReadOnlyList<KubeRenderSource> Sources(string rendered)
    {
        var sources = new List<KubeRenderSource>();
        var lines = rendered.Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            if (SourceComment().Match(lines[i]) is { Success: true } match)
            {
                sources.Add(new KubeRenderSource(i, match.Groups[1].Value.Trim()));
            }
        }

        return sources;
    }

    /// <summary>
    /// The template file a rendered line came from: its <c># Source:</c>'s path under the chart (the comment starts with
    /// the chart's name, then the path in it), or null for a line before any.
    /// </summary>
    public static string? TemplateAt(IReadOnlyList<KubeRenderSource> sources, string chartFolder, int line)
    {
        var source = sources.LastOrDefault(s => s.Line <= line);
        if (source is null)
        {
            return null;
        }

        var parts = source.Template.Split('/', 2);
        if (parts.Length < 2)
        {
            return null;
        }

        // A subchart's template: chart/charts/sub/templates/x.yaml.
        return Path.GetFullPath(Path.Combine(chartFolder, parts[1].Replace('/', Path.DirectorySeparatorChar)));
    }

    [GeneratedRegex(@"^values([.-][^/\\]*)?\.ya?ml$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ValuesFile();

    [GeneratedRegex("[^a-z0-9-]+", RegexOptions.CultureInvariant)]
    private static partial Regex InvalidRelease();

    [GeneratedRegex(@"^#\s*Source:\s*(.+?)\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex SourceComment();
}
