using System.Text.Json.Nodes;
using Codalus.Tests;
using Codalus.Workbench.Aspire;
using Codalus.Workbench.Tunnels;

namespace Codalus.Workbench.Tests;

/// <summary>Public tunnels (M102, ADR 0148) against the stand-in cloudflared: no test reaches a network.</summary>
public sealed class TunnelTests
{
    private static readonly TunnelDefinition s_anyone = new("Demo", []);
    private static readonly TunnelDefinition s_listed = new("Review", ["ada@contoso.com", "*@fabrikam.com"]);
    private static readonly Uri s_local = new("https://localhost:7032");

    private static TunnelService Service(FakeCloudflared fake)
    {
        var service = new TunnelService { Tool = _ => FakeCloudflared.Setting, Resolves = (_, _) => Task.FromResult<bool?>(true), FirstLook = TimeSpan.Zero, LookAgain = TimeSpan.FromMilliseconds(20) };
        service.Environment[fake.Variable.Key] = fake.Variable.Value;
        return service;
    }

    [Fact]
    public async Task A_tunnel_whose_name_isnt_in_DNS_yet_is_open_but_not_published()
    {
        // cloudflare/cloudflared#1835: connected, while the name reaches DNS minutes later.
        using var fake = new FakeCloudflared();
        using var service = Service(fake);
        service.Grace = TimeSpan.FromMilliseconds(100);
        bool? answer = false;
        var asked = new System.Collections.Concurrent.ConcurrentQueue<string>();
        service.Resolves = (host, _) =>
        {
            asked.Enqueue(host);
            return Task.FromResult(answer);
        };
        var delayed = new TaskCompletionSource<OpenTunnel>(TaskCreationOptions.RunContinuationsAsynchronously);
        var published = new TaskCompletionSource<OpenTunnel>(TaskCreationOptions.RunContinuationsAsynchronously);
        service.Delayed += (_, t) => delayed.SetResult(t);
        service.Published += (_, t) => published.SetResult(t);

        var tunnel = await service.OpenAsync(s_anyone, "Contoso.Web", s_local, null, TestContext.Current.CancellationToken);
        Assert.False(await service.WhenPublishedAsync(tunnel.Id)); // a page that waits is told it's late
        Assert.Equal(tunnel, await delayed.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken));
        Assert.False(service.IsPublished(tunnel.Id));
        Assert.Equal(tunnel.Public.Host, asked.First());

        answer = null; // offline for a moment: still not published
        await Task.Delay(200, TestContext.Current.CancellationToken);
        Assert.False(service.IsPublished(tunnel.Id));
        answer = true;
        Assert.Equal(tunnel, await published.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken));
        Assert.True(await service.WhenPublishedAsync(tunnel.Id));

        service.Close(tunnel.Id);
        Assert.False(service.IsPublished(tunnel.Id));
    }

    [Fact]
    public async Task A_name_published_in_time_or_that_cant_be_checked_is_no_news()
    {
        using var fake = new FakeCloudflared();
        using var service = Service(fake);
        service.Delayed += (_, _) => Assert.Fail("late");
        service.Published += (_, _) => Assert.Fail("news");
        var tunnel = await service.OpenAsync(s_anyone, "Contoso.Web", s_local, null, TestContext.Current.CancellationToken);
        Assert.True(await service.WhenPublishedAsync(tunnel.Id));
        service.Close(tunnel.Id);

        service.Resolves = (_, _) => Task.FromResult<bool?>(null); // the resolver is blocked: as before, the address is given out
        tunnel = await service.OpenAsync(s_anyone, "Contoso.Web", s_local, null, TestContext.Current.CancellationToken);
        Assert.True(await service.WhenPublishedAsync(tunnel.Id));

        // Closed while its name is awaited: whoever waits goes on.
        service.CloseAll();
        service.Resolves = (_, _) => Task.FromResult<bool?>(false);
        tunnel = await service.OpenAsync(s_anyone, "Contoso.Web", s_local, null, TestContext.Current.CancellationToken);
        var waiting = service.WhenPublishedAsync(tunnel.Id);
        service.Close(tunnel.Id);
        Assert.False(await waiting.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData("""{"Status":3,"Authority":[{"name":"trycloudflare.com","type":6,"TTL":60}]}""", false)]
    [InlineData("""{"Status":0,"Answer":[{"name":"quiet-river-sample.trycloudflare.com","type":1,"TTL":300,"data":"192.0.2.1"}]}""", true)]
    [InlineData("""{"Status":0}""", false)]
    [InlineData("""{"Status":2}""", null)]
    [InlineData("<html>blocked</html>", null)]
    public void The_resolvers_answer_says_whether_a_name_is_there(string json, bool? expected) => Assert.Equal(expected, PublicDns.Read(json));

    [Fact]
    public async Task An_ngrok_too_old_for_the_account_says_so_in_short()
    {
        using var fake = new FakeCloudflared { Mode = "outdated" };
        using var service = Service(fake);
        var ex = await Assert.ThrowsAsync<TunnelException>(() => service.OpenAsync(new TunnelDefinition("Tunnel", []) { Provider = Ngrok.ProviderId }, "Contoso.Web", s_local, null, TestContext.Current.CancellationToken));
        Assert.True(ex.ToolOutdated);
        Assert.Equal("ngrok 3.19.0 is too old: your account needs 3.31.0 or later.", ex.Message);
        Assert.False(Ngrok.IsOutdated("ERR_NGROK_1210"));

        // Any other reason is told without the help text around it.
        Assert.Equal((2, 1, 0), (
            Ngrok.Read("""{"lvl":"eror","msg":"session closing","err":"remote gone away"}""").Weight,
            Ngrok.Read("ERROR:  the tunnel is taken").Weight,
            Ngrok.Read("Flags:").Weight));
    }

    [Fact]
    public async Task A_tunnel_opens_once_connected_and_is_kept_for_the_next_run()
    {
        using var fake = new FakeCloudflared();
        using var service = Service(fake);
        service.Environment["CODALUS_TEST"] = "1";

        var first = await service.OpenAsync(s_anyone, "Contoso.Web", s_local, "Contoso.Web.csproj", TestContext.Current.CancellationToken);
        Assert.Equal(new Uri("https://quiet-river-sample-1.trycloudflare.com/"), first.Public);
        Assert.Same(first, await service.OpenAsync(s_anyone, "Contoso.Web", s_local, "Contoso.Web.csproj", TestContext.Current.CancellationToken));
        Assert.Single(fake.Commands);
        Assert.Equal(new Uri("https://quiet-river-sample-1.trycloudflare.com/swagger?x=1#top"), service.PublicUrl(new Uri("https://localhost:7032/swagger?x=1#top")));
        Assert.Null(service.PublicUrl(new Uri("http://localhost:5000/")));

        service.Close(first.Id);
        Assert.Empty(service.Open);
    }

    [Fact]
    public async Task The_same_address_with_another_access_closes_the_tunnel_that_was_open()
    {
        using var fake = new FakeCloudflared();
        using var service = Service(fake);
        await service.OpenAsync(s_anyone, "Contoso.Web", s_local, null, TestContext.Current.CancellationToken);
        var listed = await service.OpenAsync(s_listed, "Contoso.Web", s_local, null, TestContext.Current.CancellationToken);

        Assert.Same(listed, Assert.Single(service.Open));
        Assert.DoesNotContain("--allowed-mail", fake.Commands[0], StringComparison.Ordinal);
        Assert.Contains("--allowed-mail ada@contoso.com --allowed-mail *@fabrikam.com", fake.Commands[1], StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_ngrok_tunnel_has_the_accounts_address_and_lets_in_only_the_people_listed()
    {
        using var fake = new FakeCloudflared();
        using var service = Service(fake);
        var tunnel = await service.OpenAsync(s_listed with { Provider = Ngrok.ProviderId, Emails = ["Ada@contoso.com", "*@fabrikam.com", "o'neil@contoso.com"] }, "Contoso.Web", s_local, null, TestContext.Current.CancellationToken);

        Assert.Equal(new Uri("https://quiet-river-sample.ngrok-free.app/"), tunnel.Public);
        Assert.StartsWith("http https://localhost:7032 --log stdout --log-format json --log-level info --traffic-policy-file ", fake.Commands[0], StringComparison.Ordinal);
        var policy = JsonNode.Parse(await File.ReadAllTextAsync(Path.Combine(fake.Folder, "policy.json"), TestContext.Current.CancellationToken))!["on_http_request"]!.AsArray();
        Assert.Equal(["oauth", "deny"], policy.Select(rule => (string?)rule!["actions"]![0]!["type"]));
        const string Email = "actions.ngrok.oauth.identity.email";
        Assert.Equal(
            $"!({Email} == 'Ada@contoso.com' || {Email} == 'ada@contoso.com' || {Email}.endsWith('@fabrikam.com') || {Email} == 'o\\'neil@contoso.com')",
            (string?)policy[1]!["expressions"]![0]);

        // Open to anyone: no policy.
        Assert.DoesNotContain("--traffic-policy-file", Ngrok.Arguments(s_local, [], "policy.json"));
    }

    [Fact]
    public async Task An_ngrok_without_an_account_or_access_rules_opens_nothing_and_says_what_to_do()
    {
        using var fake = new FakeCloudflared { Mode = "signedout" };
        using var service = Service(fake);
        var anyone = s_anyone with { Provider = Ngrok.ProviderId };
        async Task<string> FailAsync(TunnelDefinition definition) =>
            (await Assert.ThrowsAsync<TunnelException>(() => service.OpenAsync(definition, "Contoso.Web", s_local, null, TestContext.Current.CancellationToken))).Message;

        Assert.Contains("ngrok config add-authtoken", await FailAsync(anyone), StringComparison.Ordinal);
        fake.Mode = "refuse";
        Assert.Contains("is already online. ERR_NGROK_334", await FailAsync(anyone), StringComparison.Ordinal);
        fake.Mode = "old";
        Assert.Contains("unknown flag: --traffic-policy-file", await FailAsync(s_listed with { Provider = Ngrok.ProviderId }), StringComparison.Ordinal);
        Assert.Empty(service.Open);

        service.Tool = _ => "codalus-no-such-tool";
        Assert.Equal("ngrok, the tool for tunnels through ngrok, wasn't found (codalus-no-such-tool). Install it, or set 'tunnels.ngrok'.", await FailAsync(anyone));
    }

    /// <summary>A program on another port than last time: the tunnel to the port it left closes, as anything may listen there now.</summary>
    [Fact]
    public async Task A_service_that_moved_to_another_port_leaves_no_tunnel_behind()
    {
        using var fake = new FakeCloudflared();
        using var service = Service(fake);
        await service.OpenAsync(s_anyone, "front", new Uri("http://localhost:32768"), "compose.yaml#front", TestContext.Current.CancellationToken);
        var typed = await service.OpenAsync(s_anyone, "localhost:9000", new Uri("http://localhost:9000"), null, TestContext.Current.CancellationToken);
        var moved = await service.OpenAsync(s_anyone, "front", new Uri("http://localhost:32770"), "compose.yaml#front", TestContext.Current.CancellationToken);

        Assert.Equal([typed, moved], service.Open);
    }

    [Theory]
    [InlineData("0.0.0.0:32768->8080/tcp, [::]:32768->8080/tcp", "front=http://localhost:32768/")]
    [InlineData("127.0.0.1:5000->8080/tcp, 127.0.0.1:5001->8443/tcp", "front:8080=http://localhost:5000/ front:8443=https://localhost:5001/")]
    [InlineData("192.0.2.7:5000->8080/tcp, 5353->53/udp, 8080/tcp", "")]
    [InlineData("", "")]
    public void A_compose_service_is_reached_at_its_published_ports(string ports, string expected)
    {
        var targets = TunnelTargets.Compose("/src/compose.yaml", "front", ports);
        Assert.Equal(expected, string.Join(' ', targets.Select(t => $"{t.Name}={t.Local}")));
        Assert.All(targets, t => Assert.Equal("/src/compose.yaml#" + t.Name, t.Key));
    }

    [Fact]
    public void An_Aspire_resource_is_reached_at_its_own_web_endpoint_and_the_dashboard_never()
    {
        static AspireResource Resource(string name, string state, bool hidden, params AspireUrl[] urls) => new(name + "-abc", "Project", name, state, null, urls, [], [], [], hidden);
        AspireUrl http = new("http", "http://localhost:5101", false), https = new("https", "https://api.dev.localhost:7101/scalar", false);

        Assert.Equal(new TunnelTarget("App.csproj#api", "api", new Uri("https://localhost:7101")), TunnelTargets.Aspire("App.csproj", Resource("api", "Running", false, http, https)));
        Assert.Null(TunnelTargets.Aspire("App.csproj", Resource("api", "Starting", false, http)));
        Assert.Null(TunnelTargets.Aspire("App.csproj", Resource("api", "Running", true, http)));
        Assert.Null(TunnelTargets.Aspire("App.csproj", Resource("cache", "Running", false, new AspireUrl("tcp", "tcp://localhost:6379", false), http with { IsInternal = true })));
        Assert.Null(TunnelTargets.Aspire("App.csproj", Resource(AspireDashboard.ResourceName, "Running", false, https)));
    }

    /// <summary>A cloudflared from before <c>--allowed-mail</c> refuses it: the tunnel must not open to anyone instead.</summary>
    [Fact]
    public async Task A_tool_that_cannot_restrict_access_opens_nothing()
    {
        using var fake = new FakeCloudflared { Mode = "old" };
        using var service = Service(fake);
        var error = await Assert.ThrowsAsync<TunnelException>(() => service.OpenAsync(s_listed, "Contoso.Web", s_local, null, TestContext.Current.CancellationToken));
        Assert.Contains("allowed-mail", error.Message, StringComparison.Ordinal);
        Assert.Empty(service.Open);
        Assert.Single(fake.Commands);
    }

    [Fact]
    public async Task A_refusal_a_missing_tool_and_a_service_that_never_connects_say_why()
    {
        using var fake = new FakeCloudflared { Mode = "refuse" };
        using var service = Service(fake);
        var refused = await Assert.ThrowsAsync<TunnelException>(() => service.OpenAsync(s_anyone, "Contoso.Web", s_local, null, TestContext.Current.CancellationToken));
        Assert.Contains("connection refused", refused.Message, StringComparison.Ordinal);
        Assert.False(refused.ToolMissing);

        fake.Mode = "silent";
        service.Timeout = TimeSpan.FromSeconds(3);
        var silent = await Assert.ThrowsAsync<TunnelException>(() => service.OpenAsync(s_anyone, "Contoso.Web", s_local, null, TestContext.Current.CancellationToken));
        Assert.Contains("3 seconds", silent.Message, StringComparison.Ordinal);

        service.Tool = _ => "codalus-no-such-tool";
        var missing = await Assert.ThrowsAsync<TunnelException>(() => service.OpenAsync(s_anyone, "Contoso.Web", s_local, null, TestContext.Current.CancellationToken));
        Assert.True(missing.ToolMissing);
        Assert.Empty(service.Open);
    }

    [Fact]
    public async Task A_tunnel_that_ends_by_itself_is_told_with_its_last_words()
    {
        using var fake = new FakeCloudflared();
        using var service = Service(fake);
        var ended = new TaskCompletionSource<TunnelEndedEventArgs>(TaskCreationOptions.RunContinuationsAsynchronously);
        service.Ended += (_, e) => ended.TrySetResult(e);
        var tunnel = await service.OpenAsync(s_anyone, "Contoso.Web", s_local, null, TestContext.Current.CancellationToken);
        fake.EndTunnels();
        var e = await ended.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        Assert.Same(tunnel, e.Tunnel);
        Assert.Equal("Serve tunnel error: connection with edge closed", e.Message);
        Assert.Empty(service.Open);
    }

    [Fact]
    public async Task Closing_everything_while_a_tunnel_connects_leaves_none_open()
    {
        using var fake = new FakeCloudflared();
        using var service = Service(fake);
        service.Log += (_, line) =>
        {
            if (Cloudflared.PublicUrl(line) is not null)
            {
                service.CloseAll();
            }
        };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.OpenAsync(s_anyone, "Contoso.Web", s_local, null, TestContext.Current.CancellationToken));
        Assert.Empty(service.Open);
    }

    [Fact]
    public void The_command_line_ignores_the_users_own_tunnel_and_trusts_only_this_machines_certificate()
    {
        Assert.Equal(
            ["tunnel", "--no-autoupdate", "--config", "empty.yml", "--output", "json", "--url", "https://localhost:7032", "--no-tls-verify"],
            Cloudflared.Arguments(s_local, [], "empty.yml"));
        Assert.DoesNotContain("--no-tls-verify", Cloudflared.Arguments(new Uri("http://localhost:5000"), [], "empty.yml"));
        Assert.DoesNotContain("--no-tls-verify", Cloudflared.Arguments(new Uri("https://contoso.example"), [], "empty.yml"));
    }

    [Theory]
    [InlineData("https://localhost:7032;http://localhost:5000", "https://localhost:7032/")]
    [InlineData("http://localhost:5000;https://localhost:7032", "https://localhost:7032/")]
    [InlineData("http://*:8080", "http://localhost:8080/")]
    [InlineData("http://0.0.0.0:8080/", "http://localhost:8080/")]
    [InlineData("http://192.0.2.7:8080", null)]
    [InlineData("http://localhost:0", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void The_https_address_on_this_machine_is_exposed(string? urls, string? expected) =>
        Assert.Equal(expected, TunnelAddresses.Choose(urls)?.ToString());

    [Theory]
    [InlineData("8080", "http://localhost:8080/")]
    [InlineData(" localhost:8080 ", "http://localhost:8080/")]
    [InlineData("https://localhost:8443/admin", "https://localhost:8443/")]
    [InlineData("0", null)]
    [InlineData("70000", null)]
    [InlineData("contoso.example:80", null)]
    [InlineData("web", null)]
    [InlineData("", null)]
    public void A_typed_port_is_this_machines(string text, string? expected) =>
        Assert.Equal(expected, TunnelAddresses.Parse(text)?.ToString());

    [Theory]
    [InlineData("ada@contoso.com, *@fabrikam.com", 2, null)]
    [InlineData("ada@contoso.com;ADA@contoso.com", 1, null)]
    [InlineData("ada", 1, "ada")]
    [InlineData("ada@contoso.com --hello-world", 2, "--hello-world")]
    [InlineData("--x@contoso.com", 1, "--x@contoso.com")]
    [InlineData("a*@contoso.com", 1, null)]
    [InlineData("*a@contoso.com", 1, "*a@contoso.com")]
    [InlineData("", 0, null)]
    public void Emails_are_checked_before_the_tool_gets_them(string text, int count, string? expected)
    {
        Assert.Equal(count, TunnelDefinition.ParseEmails(text, out var invalid).Count);
        Assert.Equal(expected, invalid);
    }

    [Fact]
    public void A_program_gets_its_own_address_and_those_of_the_ones_before_it()
    {
        var api = new OpenTunnel("1", s_anyone, "Contoso.Api", new Uri("http://localhost:5001"), new Uri("https://a.trycloudflare.com/"));
        var web = new OpenTunnel("2", s_anyone, "Contoso.Web", s_local, new Uri("https://b.trycloudflare.com/"));
        var variables = TunnelAddresses.Variables(web, [api]);
        Assert.Equal("https://b.trycloudflare.com/", variables["CODALUS_TUNNEL_URL"]);
        Assert.Equal("https://b.trycloudflare.com/", variables["VS_TUNNEL_URL"]);
        Assert.Equal("https://a.trycloudflare.com/", variables["CODALUS_TUNNEL_URL_Contoso_Api"]);
        Assert.Equal(4, variables.Count);
        Assert.Empty(TunnelAddresses.Variables(null, []));
    }
}
