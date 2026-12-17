using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Codalus.Shell.ViewModels;
using Codalus.Shell.Views;
using Codalus.Workbench.Aspire;

namespace Codalus.Shell.Tests;

/// <summary>
/// Open Dashboard in the Aspire window (#759): the dashboard is found from its own resource in the resource service,
/// hidden from the list, whatever became of the AppHost's output; the button says why it is disabled; and it is
/// disabled again once the AppHost, and its dashboard with it, has stopped.
/// </summary>
public sealed class AspireDashboardButtonTests
{
    private sealed class NoService : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new HttpRequestException("No resource service in this test.");
    }

    private static AspireResource Dashboard(string state, string url) =>
        new("aspire-dashboard-zxumygrf", "Executable", "aspire-dashboard", state, null, [new AspireUrl("https", url, false)], [], [], [], IsHidden: true);

    private static AspireResource Frontend() =>
        new("frontend-abc", "Project", "frontend", "Running", null, [new AspireUrl("https", "https://localhost:7022", false)], [], [], [], false);

    [AvaloniaFact]
    public void The_dashboard_comes_from_its_resource_and_ends_with_the_apphost()
    {
        List<Uri> opened = [];
        using var window = new AspireViewModel(opened.Add);
        Assert.False(window.HasDashboard);
        Assert.Contains("F5", window.DashboardTip, StringComparison.Ordinal);

        using var client = new AspireResourceClient(new Uri("http://localhost:1"), "key", new NoService());
        window.Attach("AppHost", client, dashboardToken: "0123abcd");
        Assert.False(window.HasDashboard);
        Assert.DoesNotContain("F5", window.DashboardTip, StringComparison.Ordinal);

        // Aspire 13 lists the dashboard without its token: the one the IDE gave it is added.
        window.Apply(new AspireResourceChange([Frontend(), Dashboard("Starting", "https://localhost:17112")], null, null));
        Assert.False(window.HasDashboard);
        window.Apply(new AspireResourceChange(null, Dashboard("Running", "https://localhost:17112"), null));
        Assert.Equal("https://localhost:17112/login?t=0123abcd", window.DashboardUrl);
        Assert.Equal(["frontend"], window.Resources.Select(r => r.Name));

        window.OpenDashboard();
        Assert.Equal("https://localhost:17112/login?t=0123abcd", Assert.Single(opened).AbsoluteUri);

        window.Detach();
        Assert.False(window.HasDashboard);
        Assert.Contains("F5", window.DashboardTip, StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public void Open_dashboard_says_why_it_is_disabled()
    {
        using var window = new AspireViewModel(_ => { });
        var view = new AspireView { DataContext = window };
        var host = new Window { Content = view, Width = 900, Height = 500 };
        host.Show();
        try
        {
            var button = view.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "Dashboard");
            Assert.False(button.IsEffectivelyEnabled);
            Assert.True(ToolTip.GetShowOnDisabled(button));
            Assert.Equal(window.DashboardTip, ToolTip.GetTip(button));

            using var client = new AspireResourceClient(new Uri("http://localhost:1"), "key", new NoService());
            window.Attach("AppHost", client, dashboardToken: null);
            window.Apply(new AspireResourceChange([Dashboard("Running", "https://localhost:17112/login?t=theirs")], null, null));
            Assert.True(button.IsEffectivelyEnabled);
            Assert.Equal("https://localhost:17112/login?t=theirs", window.DashboardUrl);
            Assert.Equal(window.DashboardTip, ToolTip.GetTip(button));
        }
        finally
        {
            host.Close();
        }
    }
}
