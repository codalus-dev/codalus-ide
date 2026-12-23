using Codalus.Tests;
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
        var service = new TunnelService { Tool = () => FakeCloudflared.Setting };
        service.Environment[fake.Variable.Key] = fake.Variable.Value;
        return service;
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

        service.Tool = () => "codalus-no-such-tool";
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
