using Avalonia.Headless.XUnit;
using Codalus.Shell.ViewModels;
using Codalus.Workbench.Aspire;

namespace Codalus.Shell.Tests;

/// <summary>
/// The Aspire window once the AppHost stops: its resources stay listed, but those it left running, starting or waiting
/// say Exited (stopping the AppHost ends them) instead of their last state, Running, under "has stopped".
/// </summary>
public sealed class AspireStoppedTests
{
    [AvaloniaFact]
    public void Resources_left_running_say_exited_once_the_apphost_stops()
    {
        using var window = new AspireViewModel(_ => { });
        using var client = new AspireResourceClient(new Uri("http://localhost:1"), "key", new NoService());
        window.Attach("AppHost", client);
        window.Apply(new AspireResourceChange(
            [
                new AspireResource("api-abc", "Project", "api", "Running", "success", [], [], [], [], false),
                new AspireResource("web-abc", "Project", "web", "Starting", null, [], [], [], [], false),
                new AspireResource("migrate-abc", "Executable", "migrate", "Finished", null, [], [], [], [], false),
                new AspireResource("cache-abc", "Container", "cache", "NotStarted", null, [], [], [], [], false),
            ],
            null,
            null));
        window.Selected = window.Resources.Single(r => r.Name == "api");

        window.Detach();

        Assert.Equal(["Exited", "Exited", "Finished", "NotStarted"], window.Resources.Select(r => r.Resource.State));
        Assert.All(window.Resources, r => Assert.Equal("○", r.StateGlyph));
        Assert.Equal("Exited", window.Selected?.Resource.State);
        Assert.Equal("Project · Exited", window.Selected?.Detail);
    }

    private sealed class NoService : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new HttpRequestException("No resource service in this test.");
    }
}
