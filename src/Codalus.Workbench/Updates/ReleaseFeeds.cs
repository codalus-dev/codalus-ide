using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Codalus.Workbench.Localization;

namespace Codalus.Workbench.Updates;

/// <summary>A channel's update feed (Velopack's <c>releases.&lt;channel&gt;.json</c>), verified, and where its files are.</summary>
public sealed record ReleaseFeed(string Tag, string Json, Uri? ReleasePage);

/// <summary>A feed or package that must not be trusted: no signature, a signature that doesn't verify, or no hashes.</summary>
public sealed class FeedVerificationException(string message) : Exception(message);

/// <summary>Where releases live (M32, ADR 0029): GitHub releases, or a local folder (tests and the update test script).</summary>
public interface IReleaseStore
{
    /// <summary>The newest release's feed for <paramref name="channel"/> (<c>&lt;rid&gt;-&lt;kind&gt;</c>), verified; null when there is none.</summary>
    Task<ReleaseFeed?> GetFeedAsync(string channel, CancellationToken cancellationToken);

    /// <summary>Downloads a file a feed names (a full or delta package) to <paramref name="destination"/>.</summary>
    Task DownloadAsync(string fileName, string destination, Action<int>? progress, CancellationToken cancellationToken);
}

/// <summary>
/// The feed signature (D19): each <c>releases.&lt;channel&gt;.json</c> has a <c>.sig</c> next to it, the base64 of an
/// ECDSA P-256 / SHA-256 signature (DER) over the file's bytes, made with the project's key. The public key is built in.
/// A feed that doesn't verify is refused; a feed whose packages lack SHA-256 hashes is refused too, since the hashes in
/// the signed feed are what Velopack checks each download against.
/// </summary>
public static class FeedSignature
{
    /// <summary>The project's feed key (SubjectPublicKeyInfo, base64), also in eng/packaging/update-feed-key.pub.pem.</summary>
    public const string ProjectKey = "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEl8piDBAqEMnvJ+kX8ug8Tu88jP5tkFWP9zAAwmWfztlwylb44JfsI3Vu7T0BZ/s6wKWFRkzVJQ/N+x/rxP5PrQ==";

    public static void Verify(byte[] feed, string? signature, string publicKey)
    {
        if (string.IsNullOrWhiteSpace(signature))
        {
            throw new FeedVerificationException("The update feed has no signature.");
        }

        byte[] der;
        try
        {
            der = Convert.FromBase64String(signature.Trim());
        }
        catch (FormatException)
        {
            throw new FeedVerificationException("The update feed's signature isn't valid base64.");
        }

        using var key = ECDsa.Create();
        key.ImportSubjectPublicKeyInfo(Convert.FromBase64String(publicKey), out _);
        if (!key.VerifyData(feed, der, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence))
        {
            throw new FeedVerificationException("The update feed's signature doesn't verify: it wasn't made with the project's key.");
        }

        using var document = JsonDocument.Parse(feed);
        if (!document.RootElement.TryGetProperty("Assets", out var assets) || assets.ValueKind != JsonValueKind.Array)
        {
            throw new FeedVerificationException("The update feed lists no packages.");
        }

        foreach (var asset in assets.EnumerateArray())
        {
            if (!asset.TryGetProperty("SHA256", out var sha) || sha.GetString() is not { Length: 64 })
            {
                throw new FeedVerificationException($"The update feed has no SHA-256 for {(asset.TryGetProperty("FileName", out var name) ? name.GetString() : "a package")}.");
            }
        }
    }

    /// <summary>Signs a feed (tests; the release workflow signs with openssl, see eng/package.sh).</summary>
    public static string Sign(byte[] feed, ECDsa key) =>
        Convert.ToBase64String(key.SignData(feed, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence));

    public static string FeedName(string channel) => $"releases.{channel}.json";
}

/// <summary>A folder holding feeds and packages (the update test script; integration tests).</summary>
public sealed class FolderReleaseStore(string folder, string publicKey) : IReleaseStore
{
    public async Task<ReleaseFeed?> GetFeedAsync(string channel, CancellationToken cancellationToken)
    {
        var path = Path.Combine(folder, FeedSignature.FeedName(channel));
        if (!File.Exists(path))
        {
            return null;
        }

        var bytes = await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
        var signature = File.Exists(path + ".sig") ? await File.ReadAllTextAsync(path + ".sig", cancellationToken).ConfigureAwait(false) : null;
        FeedSignature.Verify(bytes, signature, publicKey);
        return new ReleaseFeed(Path.GetFileName(folder), Encoding.UTF8.GetString(bytes), null);
    }

    public async Task DownloadAsync(string fileName, string destination, Action<int>? progress, CancellationToken cancellationToken)
    {
        var source = Path.Combine(folder, Path.GetFileName(fileName));
        await using var input = File.OpenRead(source);
        await using var output = File.Create(destination);
        await input.CopyToAsync(output, cancellationToken).ConfigureAwait(false);
        progress?.Invoke(100);
    }
}

/// <summary>
/// GitHub refused a request because this network (without a token, by IP address) or account has made too many: its message
/// says when to try again, when GitHub does.
/// </summary>
public sealed class UpdateRateLimitException(DateTimeOffset? retryAt) : HttpRequestException(Describe(retryAt))
{
    public DateTimeOffset? RetryAt { get; } = retryAt;

    /// <summary>The limit a response reports, or null when it's refused for another reason (or not at all).</summary>
    public static UpdateRateLimitException? From(HttpResponseMessage response, DateTimeOffset now)
    {
        if (response.StatusCode is not (HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests))
        {
            return null;
        }

        // The hourly limit says when it resets; the secondary limits say how long to wait.
        var retryAfter = response.Headers.RetryAfter is { } retry ? retry.Date ?? now + retry.Delta : null;
        var spent = Header("X-RateLimit-Remaining") == "0";
        if (!spent && retryAfter is null && response.StatusCode != HttpStatusCode.TooManyRequests)
        {
            return null;
        }

        var reset = spent && long.TryParse(Header("X-RateLimit-Reset"), NumberStyles.None, CultureInfo.InvariantCulture, out var seconds) && seconds <= DateTimeOffset.MaxValue.ToUnixTimeSeconds()
            ? DateTimeOffset.FromUnixTimeSeconds(seconds)
            : (DateTimeOffset?)null;
        return new UpdateRateLimitException((retryAfter ?? reset) is { } at && at > now ? at : null);

        string? Header(string name) => response.Headers.TryGetValues(name, out var values) ? values.FirstOrDefault() : null;
    }

    private static string Describe(DateTimeOffset? retryAt)
    {
        if (retryAt is not { } at)
        {
            return Localizer.Get("msg.updateService.rateLimit", "GitHub's limit on requests is reached for now. Try again later.");
        }

        // Up to the next whole minute: at the minute the limit ends in, it can still be in force.
        var minute = at.AddTicks((TimeSpan.TicksPerMinute - (at.UtcTicks % TimeSpan.TicksPerMinute)) % TimeSpan.TicksPerMinute);
        return Localizer.Format("msg.updateService.rateLimitUntil", "GitHub's limit on requests is reached for now. Try again after {0}.", minute.ToLocalTime().ToString("t", CultureInfo.CurrentCulture));
    }
}

/// <summary>
/// The repository's GitHub releases. A channel's feed is in the newest release of its kind (stable: <c>vX.Y.Z</c>;
/// nightly: <c>vX.Y.Z-nightly.…</c>), and is read from github.com's plain downloads, which GitHub's API limit (60 requests
/// an hour for everyone behind an IP address) doesn't count: <c>/releases/latest</c> names the newest stable release, and
/// the file <see cref="NightlyPointer"/> the newest nightly (eng/nightly-pointer.sh). Packages named by a feed may sit in
/// older releases (delta chains): each is in its own version's.
/// <para>
/// What the downloads don't answer is looked up through the API: a newest release without the channel's feed, a private
/// repository (which needs a token, D20). There a release named "… (pulled)" is skipped. How a bad release is withdrawn is
/// in docs/release/releasing.md.
/// </para>
/// </summary>
public sealed partial class GitHubReleaseStore(HttpClient http, string repository, string publicKey, Func<CancellationToken, Task<string?>> token) : IReleaseStore
{
    private const string Api = "https://api.github.com";

    /// <summary>The asset, of the release tagged <c>nightly</c>, that holds the newest nightly's tag.</summary>
    public const string NightlyPointer = "nightly/latest.txt";

    private readonly string _site = $"https://github.com/{repository}/releases";

    /// <summary>The version each package of the feeds read so far belongs to, by file name.</summary>
    private readonly ConcurrentDictionary<string, string> _packages = new(StringComparer.Ordinal);
    private List<Release>? _releases;

    private sealed record Asset(string Name, Uri ApiUrl, Uri DownloadUrl);

    private sealed record Release(string Tag, string Name, bool Draft, Uri? Page, IReadOnlyList<Asset> Assets);

    public async Task<ReleaseFeed?> GetFeedAsync(string channel, CancellationToken cancellationToken)
    {
        ReleaseFeed? feed = null;
        try
        {
            feed = await PublicFeedAsync(channel, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException)
        {
            // github.com didn't answer: the API may
        }

        feed ??= await ApiFeedAsync(channel, cancellationToken).ConfigureAwait(false);
        if (feed is not null)
        {
            using var document = JsonDocument.Parse(feed.Json);
            foreach (var asset in document.RootElement.GetProperty("Assets").EnumerateArray())
            {
                if (asset.TryGetProperty("FileName", out var file) && asset.TryGetProperty("Version", out var version)
                    && file.GetString() is { } name && version.GetString() is { } value)
                {
                    _packages[name] = value;
                }
            }
        }

        return feed;
    }

    /// <summary>The channel's feed from github.com's plain downloads; null when they don't have it.</summary>
    private async Task<ReleaseFeed?> PublicFeedAsync(string channel, CancellationToken cancellationToken)
    {
        var kind = channel[(channel.LastIndexOf('-') + 1)..];
        var tag = kind switch
        {
            InstallInfo.Stable => await LatestStableTagAsync(cancellationToken).ConfigureAwait(false),
            InstallInfo.Nightly => await PublicBytesAsync($"{_site}/download/{NightlyPointer}", cancellationToken).ConfigureAwait(false) is { } pointer
                ? Encoding.UTF8.GetString(pointer).Trim()
                : null,
            _ => null,
        };
        if (tag is null || !ReleaseTag().IsMatch(tag) || !OfKind(tag, kind))
        {
            return null;
        }

        // Both files from the release's own address: "latest" could move on between them.
        var address = $"{_site}/download/{tag}/{FeedSignature.FeedName(channel)}";
        if (await PublicBytesAsync(address, cancellationToken).ConfigureAwait(false) is not { } bytes)
        {
            return null;
        }

        var signature = await PublicBytesAsync(address + ".sig", cancellationToken).ConfigureAwait(false) is { } sig ? Encoding.UTF8.GetString(sig) : null;
        FeedSignature.Verify(bytes, signature, publicKey);
        return new ReleaseFeed(tag, Encoding.UTF8.GetString(bytes), new Uri($"{_site}/tag/{tag}"));
    }

    /// <summary><c>/releases/latest</c> redirects to the newest stable release's page (<c>…/tag/v1.4.0</c>).</summary>
    private async Task<string?> LatestStableTagAsync(CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Head, $"{_site}/latest");
        request.Headers.UserAgent.ParseAdd(UserAgent);
        using var response = await http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        return response.IsSuccessStatusCode && response.RequestMessage?.RequestUri is { } page ? page.Segments[^1] : null;
    }

    /// <summary>A public file; null when there's none.</summary>
    private async Task<byte[]?> PublicBytesAsync(string address, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, address);
        request.Headers.UserAgent.ParseAdd(UserAgent);
        using var response = await http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }

        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task<ReleaseFeed?> ApiFeedAsync(string channel, CancellationToken cancellationToken)
    {
        var kind = channel[(channel.LastIndexOf('-') + 1)..];
        var feedName = FeedSignature.FeedName(channel);
        var releases = await ReleasesAsync(refresh: true, cancellationToken).ConfigureAwait(false);
        var release = releases.FirstOrDefault(r => !r.Draft && OfKind(r.Tag, kind) && !r.Name.EndsWith("(pulled)", StringComparison.OrdinalIgnoreCase)
            && r.Assets.Any(a => a.Name == feedName));
        if (release is null)
        {
            return null;
        }

        var bytes = await GetBytesAsync(release.Assets.First(a => a.Name == feedName), cancellationToken).ConfigureAwait(false);
        var signature = release.Assets.FirstOrDefault(a => a.Name == feedName + ".sig") is { } sig
            ? Encoding.UTF8.GetString(await GetBytesAsync(sig, cancellationToken).ConfigureAwait(false))
            : null;
        FeedSignature.Verify(bytes, signature, publicKey);
        return new ReleaseFeed(release.Tag, Encoding.UTF8.GetString(bytes), release.Page);
    }

    public async Task DownloadAsync(string fileName, string destination, Action<int>? progress, CancellationToken cancellationToken)
    {
        using var response = await PackageAsync(fileName, cancellationToken).ConfigureAwait(false);
        var total = response.Content.Headers.ContentLength ?? 0;
        await using var input = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        await using var output = File.Create(destination);
        var buffer = new byte[81920];
        long copied = 0;
        int read;
        while ((read = await input.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
        {
            await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
            copied += read;
            if (total > 0)
            {
                progress?.Invoke((int)(copied * 100 / total));
            }
        }
    }

    /// <summary>A package: from its version's release, or wherever the API finds its name.</summary>
    private async Task<HttpResponseMessage> PackageAsync(string fileName, CancellationToken cancellationToken)
    {
        if (_packages.TryGetValue(fileName, out var version))
        {
            using var direct = new HttpRequestMessage(HttpMethod.Get, $"{_site}/download/v{Uri.EscapeDataString(version)}/{Uri.EscapeDataString(fileName)}");
            direct.Headers.UserAgent.ParseAdd(UserAgent);
            try
            {
                var found = await http.SendAsync(direct, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
                if (found.IsSuccessStatusCode)
                {
                    return found;
                }

                found.Dispose();
            }
            catch (HttpRequestException)
            {
                // github.com didn't answer: the API may
            }
        }

        var releases = await ReleasesAsync(refresh: false, cancellationToken).ConfigureAwait(false);
        var asset = releases.SelectMany(r => r.Assets).FirstOrDefault(a => a.Name == fileName)
            ?? throw new FileNotFoundException($"No release has {fileName}.");
        using var request = await RequestAsync(asset, cancellationToken).ConfigureAwait(false);
        var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        try
        {
            EnsureSuccess(response);
            return response;
        }
        catch
        {
            response.Dispose();
            throw;
        }
    }

    /// <summary>As <see cref="HttpResponseMessage.EnsureSuccessStatusCode"/>, with GitHub's request limit said in words.</summary>
    private static void EnsureSuccess(HttpResponseMessage response)
    {
        if (UpdateRateLimitException.From(response, DateTimeOffset.UtcNow) is { } limit)
        {
            throw limit;
        }

        response.EnsureSuccessStatusCode();
    }

    private static bool OfKind(string tag, string kind) => kind switch
    {
        InstallInfo.Stable => StableTag().IsMatch(tag),
        _ => tag.Contains($"-{kind}.", StringComparison.Ordinal),
    };

    /// <summary>A release's tag of either kind: what the pointer or a redirect says goes into an address only when it's one.</summary>
    [System.Text.RegularExpressions.GeneratedRegex(@"^v\d+\.\d+\.\d+(-nightly\.[0-9.]+)?\z")]
    private static partial System.Text.RegularExpressions.Regex ReleaseTag();

    [System.Text.RegularExpressions.GeneratedRegex(@"^v\d+\.\d+\.\d+$")]
    private static partial System.Text.RegularExpressions.Regex StableTag();

    private async Task<List<Release>> ReleasesAsync(bool refresh, CancellationToken cancellationToken)
    {
        if (_releases is { } cached && !refresh)
        {
            return cached;
        }

        // Newest first; three pages reach back far enough for a delta chain (nightlies are pruned to 14).
        var releases = new List<Release>();
        for (var page = 1; page <= 3; page++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"{Api}/repos/{repository}/releases?per_page=100&page={page}");
            await AuthorizeAsync(request, cancellationToken).ConfigureAwait(false);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
            using var response = await http.SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                throw new HttpRequestException($"No releases found for {repository} (a private repository needs a token: CODALUS_UPDATE_TOKEN or `gh auth login`).");
            }

            EnsureSuccess(response);
            using var document = JsonDocument.Parse(await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false));
            var count = 0;
            foreach (var item in document.RootElement.EnumerateArray())
            {
                count++;
                var assets = item.GetProperty("assets").EnumerateArray()
                    .Select(a => new Asset(a.GetProperty("name").GetString()!, new Uri(a.GetProperty("url").GetString()!), new Uri(a.GetProperty("browser_download_url").GetString()!)))
                    .ToList();
                releases.Add(new Release(
                    item.GetProperty("tag_name").GetString()!,
                    item.TryGetProperty("name", out var name) ? name.GetString() ?? string.Empty : string.Empty,
                    item.TryGetProperty("draft", out var draft) && draft.GetBoolean(),
                    item.TryGetProperty("html_url", out var page2) && page2.GetString() is { } url ? new Uri(url) : null,
                    assets));
            }

            if (count < 100)
            {
                break;
            }
        }

        return _releases = releases;
    }

    private async Task<byte[]> GetBytesAsync(Asset asset, CancellationToken cancellationToken)
    {
        using var request = await RequestAsync(asset, cancellationToken).ConfigureAwait(false);
        using var response = await http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        EnsureSuccess(response);
        return await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>With a token, through the API (a private repository's assets need it); without one, the public download URL.</summary>
    private async Task<HttpRequestMessage> RequestAsync(Asset asset, CancellationToken cancellationToken)
    {
        var bearer = await token(cancellationToken).ConfigureAwait(false);
        var request = new HttpRequestMessage(HttpMethod.Get, bearer is null ? asset.DownloadUrl : asset.ApiUrl);
        request.Headers.UserAgent.ParseAdd(UserAgent);
        if (bearer is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/octet-stream"));
        }

        return request;
    }

    /// <summary>GitHub's API refuses requests without one.</summary>
    private const string UserAgent = "Codalus-Updates";

    private async Task AuthorizeAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        request.Headers.UserAgent.ParseAdd(UserAgent);
        if (await token(cancellationToken).ConfigureAwait(false) is { } bearer)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        }
    }
}
