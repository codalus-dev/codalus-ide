using Codalus.Workbench.Aspire;

namespace Codalus.Workbench.Tests;

/// <summary>
/// Where an AppHost's dashboard is (#759): its resource's login URL (Aspire 17's carries the token, Aspire 13's doesn't),
/// the browser token the IDE gives it unless the user sets one, and the line the AppHost prints, read whole however the
/// debugger cuts the output.
/// </summary>
public sealed class AspireDashboardTests
{
    private static AspireResource Dashboard(string state, params AspireUrl[] urls) =>
        new("aspire-dashboard-zxumygrf", "Executable", "aspire-dashboard", state, null, urls, [], [], [], IsHidden: true);

    [Fact]
    public void Aspire_17s_dashboard_resource_gives_its_https_login_url()
    {
        var resource = Dashboard(
            "Running",
            new AspireUrl("otlp-grpc", "https://localhost:21291", false),
            new AspireUrl("http", "http://localhost:15025/login?t=abc", false),
            new AspireUrl("https", "https://localhost:17112/login?t=abc", false));

        Assert.Equal("https://localhost:17112/login?t=abc", AspireDashboard.LoginUrl(resource, "abc"));
    }

    [Fact]
    public void Aspire_13s_dashboard_resource_gets_the_token_the_ide_gave_it()
    {
        var resource = Dashboard("Running", new AspireUrl("otlp-grpc", "http://localhost:19287", false), new AspireUrl("http", "http://localhost:15287", false));

        Assert.Equal("http://localhost:15287/login?t=0123abcd", AspireDashboard.LoginUrl(resource, "0123abcd"));
        Assert.Equal("http://localhost:15287", AspireDashboard.LoginUrl(resource, token: null));
    }

    [Fact]
    public void The_dashboard_is_found_only_once_it_runs_and_only_from_its_own_resource()
    {
        var url = new AspireUrl("https", "https://localhost:17112/login?t=abc", false);

        Assert.Null(AspireDashboard.LoginUrl(Dashboard("Starting", url), "abc"));
        Assert.Null(AspireDashboard.LoginUrl(Dashboard("Running"), "abc"));
        Assert.Null(AspireDashboard.LoginUrl(new AspireResource("frontend-abc", "Project", "frontend", "Running", null, [url], [], [], [], false), "abc"));
    }

    [Fact]
    public void The_ide_gives_the_dashboard_a_token_unless_the_user_set_one()
    {
        var environment = new Dictionary<string, string>(StringComparer.Ordinal);
        var token = AspireDashboard.PrepareToken(environment, _ => null);
        Assert.Matches("^[0-9a-f]{32}$", token);
        Assert.Equal(token, environment["ASPIRE_DASHBOARD_FRONTEND_BROWSERTOKEN"]);

        var profile = new Dictionary<string, string>(StringComparer.Ordinal) { ["DOTNET_DASHBOARD_FRONTEND_BROWSERTOKEN"] = "mine" };
        Assert.Equal("mine", AspireDashboard.PrepareToken(profile, _ => null));
        Assert.Equal("mine", profile["ASPIRE_DASHBOARD_FRONTEND_BROWSERTOKEN"]);

        // As the AppHost reads them: the profile's value over the IDE's environment, the ASPIRE_ name over the DOTNET_ one.
        var both = new Dictionary<string, string>(StringComparer.Ordinal) { ["ASPIRE_DASHBOARD_FRONTEND_BROWSERTOKEN"] = "profile" };
        Assert.Equal("profile", AspireDashboard.PrepareToken(both, _ => "inherited"));
        var older = new Dictionary<string, string>(StringComparer.Ordinal) { ["DOTNET_DASHBOARD_FRONTEND_BROWSERTOKEN"] = "profile" };
        Assert.Equal("inherited", AspireDashboard.PrepareToken(older, v => v == "ASPIRE_DASHBOARD_FRONTEND_BROWSERTOKEN" ? "inherited" : null));

        var inherited = new Dictionary<string, string>(StringComparer.Ordinal);
        Assert.Equal("outer", AspireDashboard.PrepareToken(inherited, v => v == "ASPIRE_DASHBOARD_FRONTEND_BROWSERTOKEN" ? "outer" : null));
    }

    [Fact]
    public void An_unsecured_dashboard_takes_no_token()
    {
        var environment = new Dictionary<string, string>(StringComparer.Ordinal) { ["ASPIRE_DASHBOARD_UNSECURED_ALLOW_ANONYMOUS"] = "true" };

        Assert.Null(AspireDashboard.PrepareToken(environment, _ => null));
        Assert.DoesNotContain("ASPIRE_DASHBOARD_FRONTEND_BROWSERTOKEN", environment.Keys);
    }

    [Theory]
    [InlineData("      Login to the dashboard at https://localhost:17112/login?t=abc", "https://localhost:17112/login?t=abc")]
    [InlineData("[AppHost] Aspire.Hosting.DistributedApplication: Information: Login to the dashboard at http://localhost:15025/login?t=abc\r", "http://localhost:15025/login?t=abc")]
    [InlineData("Login to the dashboard at http://localhost:15025/login?t=abc . The URL may need changes", "http://localhost:15025/login?t=abc")]
    [InlineData("      Now listening on: https://localhost:17112", null)]
    [InlineData("Login to the dashboard at ", null)]
    public void The_login_url_is_read_from_the_apphosts_line(string line, string? expected) =>
        Assert.Equal(expected, AspireDashboard.FromLine(line));

    [Fact]
    public void Output_cut_anywhere_is_read_in_whole_lines()
    {
        // The debugger's output events end wherever its reads do: here inside the marker, and inside the URL.
        const string output = "info: Aspire.Hosting.DistributedApplication[0]\r\n      Login to the dashboard at https://localhost:17112/login?t=abc\r\ninfo: Aspire.Hosting.DistributedApplication[0]\r\n      Aspire Dashboard\r\n";
        for (var first = 1; first < output.Length; first += 7)
        {
            for (var second = first + 1; second < output.Length; second += 11)
            {
                var lines = new OutputLines();
                List<string> read = [.. lines.Append(output[..first]), .. lines.Append(output[first..second]), .. lines.Append(output[second..])];
                Assert.Equal(["info: Aspire.Hosting.DistributedApplication[0]", "      Login to the dashboard at https://localhost:17112/login?t=abc", "info: Aspire.Hosting.DistributedApplication[0]", "      Aspire Dashboard"], read);
                Assert.Equal("https://localhost:17112/login?t=abc", read.Select(AspireDashboard.FromLine).Single(u => u is not null));
            }
        }
    }

    [Fact]
    public void A_line_without_end_keeps_only_its_last_characters()
    {
        var lines = new OutputLines();
        for (var i = 0; i < 10; i++)
        {
            Assert.Empty(lines.Append(new string('x', 4000)));
        }

        Assert.Equal(OutputLines.MaxPending + 3, Assert.Single(lines.Append("end\n")).Length);
    }
}
