using System.Net;
using System.Security.Cryptography;
using System.Text;
using Codalus.Workbench.Updates;

namespace Codalus.Workbench.Tests;

/// <summary>The signed update feed (M32): verification, and finding a channel's feed and packages among GitHub releases.</summary>
public sealed class ReleaseFeedTests : IDisposable
{
    private const string Feed = """{"Assets":[{"PackageId":"Codalus","Version":"0.3.0","Type":"Full","FileName":"Codalus-0.3.0-win-x64-stable-full.nupkg","SHA256":"0EFD53C02037B6A0D3C72C91466D9AF27A230DB58163BF452FDEB0BCD778F0AE","Size":10}]}""";

    private readonly ECDsa _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private readonly string _publicKey;
    private readonly string _folder = Directory.CreateTempSubdirectory("codalus-feed-").FullName;

    public ReleaseFeedTests() => _publicKey = Convert.ToBase64String(_key.ExportSubjectPublicKeyInfo());

    public void Dispose()
    {
        _key.Dispose();
        Directory.Delete(_folder, recursive: true);
    }

    [Fact]
    public void A_feed_signed_with_the_key_verifies_and_anything_else_is_refused()
    {
        var bytes = Encoding.UTF8.GetBytes(Feed);
        var signature = FeedSignature.Sign(bytes, _key);

        FeedSignature.Verify(bytes, signature, _publicKey);

        Assert.Throws<FeedVerificationException>(() => FeedSignature.Verify(bytes, null, _publicKey));
        Assert.Throws<FeedVerificationException>(() => FeedSignature.Verify(bytes, "not base64!", _publicKey));
        var tampered = Encoding.UTF8.GetBytes(Feed.Replace("0.3.0", "0.3.1", StringComparison.Ordinal));
        Assert.Throws<FeedVerificationException>(() => FeedSignature.Verify(tampered, signature, _publicKey));
        using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        Assert.Throws<FeedVerificationException>(() => FeedSignature.Verify(bytes, FeedSignature.Sign(bytes, other), _publicKey));
    }

    [Fact]
    public void A_signed_feed_without_package_hashes_is_refused_too()
    {
        var bytes = Encoding.UTF8.GetBytes("""{"Assets":[{"FileName":"x-full.nupkg","SHA1":"9D0269DB4A9524879DBCA63FC32985391C057630"}]}""");

        var refused = Assert.Throws<FeedVerificationException>(() => FeedSignature.Verify(bytes, FeedSignature.Sign(bytes, _key), _publicKey));

        Assert.Contains("x-full.nupkg", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void The_built_in_key_is_a_P256_public_key()
    {
        using var key = ECDsa.Create();
        key.ImportSubjectPublicKeyInfo(Convert.FromBase64String(FeedSignature.ProjectKey), out _);

        Assert.Equal(256, key.KeySize);
    }

    [Fact]
    public async Task A_folder_store_serves_its_verified_feed_and_packages()
    {
        File.WriteAllText(Path.Combine(_folder, "releases.win-x64-stable.json"), Feed);
        File.WriteAllText(Path.Combine(_folder, "releases.win-x64-stable.json.sig"), FeedSignature.Sign(Encoding.UTF8.GetBytes(Feed), _key));
        File.WriteAllText(Path.Combine(_folder, "Codalus-0.3.0-win-x64-stable-full.nupkg"), "0123456789");
        var store = new FolderReleaseStore(_folder, _publicKey);
        var target = Path.Combine(_folder, "downloaded.nupkg");

        var feed = await store.GetFeedAsync("win-x64-stable", TestContext.Current.CancellationToken);
        await store.DownloadAsync("Codalus-0.3.0-win-x64-stable-full.nupkg", target, null, TestContext.Current.CancellationToken);

        Assert.Equal(Feed, feed?.Json);
        Assert.Equal("0123456789", File.ReadAllText(target));
        Assert.Null(await store.GetFeedAsync("win-x64-nightly", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task On_GitHub_a_channel_s_feed_is_in_the_newest_release_of_its_kind_that_isn_t_pulled()
    {
        var github = new FakeGitHub();
        github.Release("v0.4.0-nightly.20261012.3", "Codalus IDE 0.4.0-nightly.20261012.3", ("releases.win-x64-nightly.json", "{}"));
        github.Release("v0.3.1", "Codalus IDE 0.3.1 (pulled)", ("releases.win-x64-stable.json", "{}"), ("releases.win-x64-stable.json.sig", "x"));
        github.Release("v0.3.0", "Codalus IDE 0.3.0",
            ("releases.win-x64-stable.json", Feed),
            ("releases.win-x64-stable.json.sig", FeedSignature.Sign(Encoding.UTF8.GetBytes(Feed), _key)),
            ("Codalus-0.3.0-win-x64-stable-full.nupkg", "0123456789"));
        github.Release("v0.2.0", "Codalus IDE 0.2.0", ("Codalus-0.2.0-win-x64-stable-full.nupkg", "older"));
        using var http = new HttpClient(github);
        var store = new GitHubReleaseStore(http, "owner/repo", _publicKey, _ => Task.FromResult<string?>("token-123"));
        var target = Path.Combine(_folder, "package.nupkg");

        var feed = await store.GetFeedAsync("win-x64-stable", TestContext.Current.CancellationToken);
        await store.DownloadAsync("Codalus-0.2.0-win-x64-stable-full.nupkg", target, null, TestContext.Current.CancellationToken);

        Assert.Equal(("v0.3.0", Feed), (feed?.Tag, feed?.Json));
        Assert.Equal("older", File.ReadAllText(target)); // a package from an older release, found by name
        Assert.All(github.Requests.Where(r => r.RequestUri!.Host != "github.com"), r => Assert.Equal(("Bearer", "token-123"), (r.Headers.Authorization?.Scheme, r.Headers.Authorization?.Parameter)));
        Assert.All(github.Requests, r => Assert.NotEmpty(r.Headers.UserAgent));
        Assert.Contains(github.Requests, r => r.RequestUri!.AbsolutePath.EndsWith("/assets/v0.2.0/Codalus-0.2.0-win-x64-stable-full.nupkg", StringComparison.Ordinal));
    }

    [Fact]
    public async Task On_GitHub_an_unsigned_feed_is_refused_and_without_a_token_the_public_urls_are_used()
    {
        var github = new FakeGitHub();
        github.Release("v0.3.0", "Codalus IDE 0.3.0", ("releases.linux-x64-stable.json", Feed));
        using var http = new HttpClient(github);
        var store = new GitHubReleaseStore(http, "owner/repo", _publicKey, _ => Task.FromResult<string?>(null));

        await Assert.ThrowsAsync<FeedVerificationException>(() => store.GetFeedAsync("linux-x64-stable", TestContext.Current.CancellationToken));

        Assert.Contains(github.Requests, r => r.RequestUri!.Host == "downloads.example" && r.Headers.Authorization is null);
    }

    [Theory]
    [InlineData("stable", "v0.3.0", "0.3.0")]
    [InlineData("nightly", "v0.4.0-nightly.20261012.3", "0.4.0-nightly.20261012.3")]
    public async Task On_GitHub_a_public_repository_s_feed_and_packages_never_ask_the_API(string kind, string tag, string version)
    {
        var feedJson = Feed.Replace("0.3.0", version, StringComparison.Ordinal).Replace("win-x64-stable", "win-x64-" + kind, StringComparison.Ordinal);
        var feedName = $"releases.win-x64-{kind}.json";
        var package = $"Codalus-{version}-win-x64-{kind}-full.nupkg";
        var github = new FakeGitHub { Latest = "v0.3.0", RateLimited = true };
        github.Release("nightly", "Nightly update pointer", ("latest.txt", "v0.4.0-nightly.20261012.3\n"));
        github.Release(tag, "Codalus IDE " + version, (feedName, feedJson), (feedName + ".sig", FeedSignature.Sign(Encoding.UTF8.GetBytes(feedJson), _key)), (package, "0123456789"));
        using var http = new HttpClient(github);
        var store = new GitHubReleaseStore(http, "owner/repo", _publicKey, _ => throw new InvalidOperationException("No token is needed."));
        var target = Path.Combine(_folder, "package.nupkg");

        var feed = await store.GetFeedAsync("win-x64-" + kind, TestContext.Current.CancellationToken);
        await store.DownloadAsync(package, target, null, TestContext.Current.CancellationToken);

        Assert.Equal((tag, feedJson, "https://github.com/owner/repo/releases/tag/" + tag), (feed?.Tag, feed?.Json, feed?.ReleasePage?.AbsoluteUri));
        Assert.Equal("0123456789", File.ReadAllText(target));
        Assert.All(github.Requests, r => Assert.Equal("github.com", r.RequestUri!.Host));
    }

    [Theory]
    [InlineData(null)] // no pointer yet, or it's being replaced
    [InlineData("v0.3.0")] // a stable release's tag
    [InlineData("v0.4.0-nightly.1/../../../elsewhere")]
    [InlineData("v0.4.0-nightly.20261013.9")] // a nightly without this platform's feed
    public async Task On_GitHub_the_API_answers_when_the_nightly_pointer_doesn_t(string? pointer)
    {
        var github = new FakeGitHub { Latest = "v0.3.0" };
        if (pointer is not null)
        {
            github.Release("nightly", "Nightly update pointer", ("latest.txt", pointer));
        }

        github.Release("v0.4.0-nightly.20261012.3", "Codalus IDE", ("releases.win-x64-nightly.json", Feed), ("releases.win-x64-nightly.json.sig", FeedSignature.Sign(Encoding.UTF8.GetBytes(Feed), _key)));
        using var http = new HttpClient(github);
        var store = new GitHubReleaseStore(http, "owner/repo", _publicKey, _ => Task.FromResult<string?>(null));

        var feed = await store.GetFeedAsync("win-x64-nightly", TestContext.Current.CancellationToken);

        Assert.Equal("v0.4.0-nightly.20261012.3", feed?.Tag);
        Assert.DoesNotContain(github.Requests, r => r.RequestUri!.AbsolutePath.Contains("elsewhere", StringComparison.Ordinal));
    }

    [Fact]
    public async Task On_GitHub_a_public_feed_that_isn_t_signed_is_refused()
    {
        var github = new FakeGitHub { Latest = "v0.3.0" };
        github.Release("v0.3.0", "Codalus IDE 0.3.0", ("releases.win-x64-stable.json", Feed));
        using var http = new HttpClient(github);
        var store = new GitHubReleaseStore(http, "owner/repo", _publicKey, _ => Task.FromResult<string?>(null));

        await Assert.ThrowsAsync<FeedVerificationException>(() => store.GetFeedAsync("win-x64-stable", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task On_GitHub_the_API_s_limit_says_when_to_try_again()
    {
        var github = new FakeGitHub { RateLimited = true };
        using var http = new HttpClient(github);
        var store = new GitHubReleaseStore(http, "owner/repo", _publicKey, _ => Task.FromResult<string?>(null));

        var limit = await Assert.ThrowsAsync<UpdateRateLimitException>(() => store.GetFeedAsync("win-x64-stable", TestContext.Current.CancellationToken));

        Assert.Equal(github.Reset, limit.RetryAt);
        // The limit ends within the minute it names: the next one is safe.
        var after = github.Reset.AddSeconds(60 - github.Reset.Second).ToLocalTime().ToString("t", System.Globalization.CultureInfo.CurrentCulture);
        Assert.Equal($"GitHub's limit on requests is reached for now. Try again after {after}.", limit.Message);
    }

    [Fact]
    public void Only_a_request_limit_is_reported_as_one()
    {
        var now = new DateTimeOffset(2026, 12, 22, 13, 8, 0, TimeSpan.Zero);
        using var forbidden = new HttpResponseMessage(HttpStatusCode.Forbidden);
        using var secondary = new HttpResponseMessage(HttpStatusCode.Forbidden) { Headers = { { "Retry-After", "60" }, { "X-RateLimit-Remaining", "41" } } };
        using var past = new HttpResponseMessage(HttpStatusCode.Forbidden) { Headers = { { "X-RateLimit-Remaining", "0" }, { "X-RateLimit-Reset", "1" } } };
        using var tooMany = new HttpResponseMessage(HttpStatusCode.TooManyRequests);

        Assert.Null(UpdateRateLimitException.From(forbidden, now));
        Assert.Equal(now.AddMinutes(1), UpdateRateLimitException.From(secondary, now)?.RetryAt);
        Assert.Equal((true, null), (UpdateRateLimitException.From(past, now) is { } p, UpdateRateLimitException.From(past, now)?.RetryAt)); // a clock that's ahead: no time
        Assert.Equal("GitHub's limit on requests is reached for now. Try again later.", UpdateRateLimitException.From(tooMany, now)?.Message);
    }

    /// <summary>
    /// GitHub's releases API and asset downloads, in memory; github.com's plain downloads too once <see cref="Latest"/> is
    /// set (without it, as for a private repository, they're all 404).
    /// </summary>
    private sealed class FakeGitHub : HttpMessageHandler
    {
        private readonly List<(string Tag, string Name, (string Name, string Content)[] Assets)> _releases = [];

        public List<HttpRequestMessage> Requests { get; } = [];

        public string? Latest { get; init; }

        /// <summary>The API's hourly limit is used up, until <see cref="Reset"/>.</summary>
        public bool RateLimited { get; init; }

        public DateTimeOffset Reset { get; } = new(DateTime.UtcNow.Date.AddDays(1).AddSeconds(12 * 3600 + 30), TimeSpan.Zero);

        public void Release(string tag, string name, params (string Name, string Content)[] assets) => _releases.Add((tag, name, assets));

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            var path = request.RequestUri!.AbsolutePath;
            if (request.RequestUri.Host == "github.com")
            {
                if (Latest is null)
                {
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
                }

                if (path == "/owner/repo/releases/latest")
                {
                    // As after the redirect HttpClient follows.
                    var page = Ok(string.Empty);
                    page.RequestMessage = new HttpRequestMessage(request.Method, "https://github.com/owner/repo/releases/tag/" + Latest);
                    return Task.FromResult(page);
                }
            }
            else if (RateLimited)
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden)
                {
                    ReasonPhrase = "rate limit exceeded",
                    Headers = { { "X-RateLimit-Remaining", "0" }, { "X-RateLimit-Reset", Reset.ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture) } },
                });
            }

            if (path == "/repos/owner/repo/releases")
            {
                var json = new StringBuilder("[");
                foreach (var (tag, name, assets) in _releases)
                {
                    json.Append(json.Length > 1 ? "," : string.Empty)
                        .Append(System.Globalization.CultureInfo.InvariantCulture, $$"""{"tag_name":"{{tag}}","name":"{{name}}","draft":false,"html_url":"https://github.example/{{tag}}","assets":[""")
                        .Append(string.Join(',', assets.Select(a =>
                            $$"""{"name":"{{a.Name}}","url":"https://api.github.com/repos/owner/repo/releases/assets/{{tag}}/{{a.Name}}","browser_download_url":"https://downloads.example/{{tag}}/{{a.Name}}"}""")))
                        .Append("]}");
                }

                return Task.FromResult(Ok(json.Append(']').ToString()));
            }

            // Asset URLs name their release (as GitHub's do, by id): /…/<tag>/<name>.
            var segments = path.Split('/');
            var (tag2, name2) = (segments[^2], segments[^1]);
            var content = _releases.Where(r => r.Tag == tag2).SelectMany(r => r.Assets).FirstOrDefault(a => a.Name == name2).Content;
            return Task.FromResult(content is null ? new HttpResponseMessage(HttpStatusCode.NotFound) : Ok(content));
        }

        private static HttpResponseMessage Ok(string content) => new(HttpStatusCode.OK) { Content = new StringContent(content) };
    }
}
