using System.Text.Json;
using Codalus.Workbench.Localization;

namespace Codalus.Workbench.Kubernetes;

/// <summary>
/// A cluster's own API schemas (M79b, ADR 0143): its <c>/openapi/v3</c> group version documents, custom resources
/// included, read with <c>kubectl get --raw</c> and cached in a folder per context, which the markup host checks
/// manifests against (<c>kubernetesSchemas</c>). A context that can't be reached keeps the cache it had, if any; without
/// one the bundled schemas apply.
/// </summary>
public static class KubeOpenApi
{
    /// <summary>The folder with a context's documents, under <paramref name="cache"/>.</summary>
    public static string FolderFor(string cache, string context) => Path.Combine(cache, "kubernetes-schemas", SafeName(context));

    /// <summary>Whether a context's documents are cached.</summary>
    public static bool IsCached(string cache, string context) =>
        Directory.Exists(FolderFor(cache, context)) && Directory.EnumerateFiles(FolderFor(cache, context), "*.json").Any();

    /// <summary>
    /// Reads the context's documents into its folder, replacing what it had once all of them have arrived; returns how many
    /// there are. Throws <see cref="KubectlException"/> when the cluster can't be read.
    /// </summary>
    public static async Task<int> FetchAsync(Kubectl kubectl, string cache, string context, CancellationToken cancellationToken)
    {
        string index;
        try
        {
            index = await RawAsync(kubectl, context, "/openapi/v3", cancellationToken).ConfigureAwait(false);
        }
        catch (KubectlException ex) when (ex.Message.Contains("(NotFound)", StringComparison.Ordinal))
        {
            throw new KubectlException(NoSchemas(context), ex); // a cluster older than 1.27, which answers 404
        }

        var documents = new List<(string Path, string Url)>();
        try
        {
            using var json = JsonDocument.Parse(index);
            if (json.RootElement.TryGetProperty("paths", out var paths) && paths.ValueKind == JsonValueKind.Object)
            {
                foreach (var path in paths.EnumerateObject())
                {
                    // The API groups' documents (not /version, /.well-known or the OpenID ones).
                    if (!path.Name.StartsWith("api/", StringComparison.Ordinal) && !path.Name.StartsWith("apis/", StringComparison.Ordinal))
                    {
                        continue;
                    }

                    var url = path.Value.ValueKind == JsonValueKind.Object && path.Value.TryGetProperty("serverRelativeURL", out var relative) && relative.ValueKind == JsonValueKind.String
                        ? relative.GetString()!
                        : "/openapi/v3/" + path.Name;
                    documents.Add((path.Name, url));
                }
            }
        }
        catch (JsonException ex)
        {
            throw new KubectlException(Localizer.Format("msg.kubernetes.openApiNotJson", "{0}'s /openapi/v3 couldn't be read: {1}", context, ex.Message), ex);
        }

        if (documents.Count == 0)
        {
            throw new KubectlException(NoSchemas(context));
        }

        var folder = FolderFor(cache, context);
        var incoming = folder + ".new-" + Guid.NewGuid().ToString("N")[..8];
        Directory.CreateDirectory(incoming);
        try
        {
            using var gate = new SemaphoreSlim(4);
            await Task.WhenAll(documents.Select(async document =>
            {
                await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
                try
                {
                    var text = await RawAsync(kubectl, context, document.Url, cancellationToken).ConfigureAwait(false);
                    await File.WriteAllTextAsync(Path.Combine(incoming, SafeName(document.Path.Replace("/", "__", StringComparison.Ordinal)) + ".json"), text, cancellationToken).ConfigureAwait(false);
                }
                finally
                {
                    gate.Release();
                }
            })).ConfigureAwait(false);

            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, recursive: true);
            }

            Directory.Move(incoming, folder);
            return documents.Count;
        }
        finally
        {
            if (Directory.Exists(incoming))
            {
                Directory.Delete(incoming, recursive: true);
            }
        }
    }

    private static string NoSchemas(string context) =>
        Localizer.Format("msg.kubernetes.noSchemas", "{0} lists no API schemas at /openapi/v3 (Kubernetes 1.27 or later serves them).", context);

    private static async Task<string> RawAsync(Kubectl kubectl, string context, string url, CancellationToken cancellationToken)
    {
        var result = await kubectl.RunAsync([.. Kubectl.Scope(context, null), "get", "--raw", url], cancellationToken).ConfigureAwait(false);
        return result.Succeeded ? result.Output : throw new KubectlException(result.Message);
    }

    internal static string SafeName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        return new string([.. name.Select(c => invalid.Contains(c) || c == ':' ? '_' : c)]);
    }
}
