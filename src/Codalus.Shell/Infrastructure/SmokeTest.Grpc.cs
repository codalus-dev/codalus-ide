using Avalonia.VisualTree;
using Codalus.Shell.Views;

namespace Codalus.Shell.Infrastructure;

/// <summary>gRPC requests (M83, ADR 0167) in the shipped app: a call over HTTP/2 with messages described by the .proto file.</summary>
internal sealed partial class SmokeTest
{
    private async Task GrpcStepAsync()
    {
        var target = Path.Combine(Work, "Grpc");
        Copy(Path.Combine(samples, "Grpc"), target);
        var http = Path.Combine(target, "Catalog", "Catalog.http");
        using (var socket = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0))
        {
            socket.Start();
            var port = ((System.Net.IPEndPoint)socket.LocalEndpoint).Port.ToString(System.Globalization.CultureInfo.InvariantCulture);
            foreach (var file in new[] { Path.Combine(target, "Catalog", "Properties", "launchSettings.json"), http })
            {
                await File.WriteAllTextAsync(file, (await File.ReadAllTextAsync(file).ConfigureAwait(true)).Replace("5262", port, StringComparison.Ordinal)).ConfigureAwait(true);
            }
        }

        await shell.OpenSolutionAsync(Path.Combine(target, "Grpc.slnx")).ConfigureAwait(true);
        await WaitAsync(() => shell.Solutions.Projects.Count == 1 && shell.Solutions.Progress is { Completed: true }, "the Grpc solution is open", 300).ConfigureAwait(true);
        await shell.ShowEndpointsAsync().ConfigureAwait(true);
        await WaitAsync(() => shell.Endpoints.Endpoints.Any(e => e is { HttpMethod: "GRPC", Route: "/contoso.catalog.Catalog/GetProduct" }),
            "the Endpoints Explorer lists the gRPC methods: " + (shell.Endpoints.Status ?? string.Join(", ", shell.Endpoints.Endpoints.Select(e => e.Route))), 240).ConfigureAwait(true);
        var editor = await OpenAsync(http).ConfigureAwait(true);
        Check(editor.HttpMargin.RequestLines.Count == 4, "the .http file shows four send glyphs");
        // The calls below would also work by the server's reflection, which hid a compiler that wasn't found on macOS (nightly 53103858732).
        var (described, errors) = await shell.Http.Schemas!.FindAsync(http, "contoso.catalog.Catalog", CancellationToken.None).ConfigureAwait(true);
        Check(described is not null, "the .proto file describes the service: " + string.Join(' ', errors));
        await shell.StartWithoutDebuggingAsync().ConfigureAwait(true);
        try
        {
            await WaitAsync(() => shell.Runs.Running.Count == 1 && shell.Runs.Running[0].Channel?.GetText().Contains("Now listening on", StringComparison.Ordinal) == true, "the gRPC service listens", 240).ConfigureAwait(true);
            foreach (var (line, expected) in new[] { (0, "\"name\": \"Chess\""), (1, "\"Chess\"") })
            {
                await shell.SendHttpRequestAsync(http, editor.Model.Text.Text, editor.HttpMargin.RequestLines[line]).ConfigureAwait(true);
                await WaitAsync(() => !shell.HttpResponse.IsRunning, "the call ended").ConfigureAwait(true);
                var exchange = shell.HttpResponse.Selected?.Exchange;
                Check(shell.HttpResponse.StatusText == "OK" && shell.HttpResponse.Body.Text.Contains(expected, StringComparison.Ordinal),
                    $"the service answers with {expected}: {shell.HttpResponse.StatusText} {exchange?.Error} {exchange?.Response?.Body}");
            }

            await WaitAsync(() => window.GetVisualDescendants().OfType<HttpResponseView>().Any(), "the HTTP Response window renders").ConfigureAwait(true);
            Screenshot("smoke-test-web-grpc.png");
        }
        finally
        {
            shell.StopRunning();
        }
    }
}
