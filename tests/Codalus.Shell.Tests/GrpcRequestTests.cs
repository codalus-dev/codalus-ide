using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Codalus.Shell.ViewModels;
using Codalus.Shell.Views;

namespace Codalus.Shell.Tests;

/// <summary>M83 in the shell: gRPC requests of a .http file against samples/Grpc, their completion, the response window and the Endpoints Explorer.</summary>
public sealed class GrpcRequestTests
{
    [AvaloniaFact]
    public async Task A_grpc_service_is_listed_completed_called_and_stopped()
    {
        await using var f = ShellFixture.Create();
        var folder = f.CopySample("Grpc");
        var project = Path.Combine(folder, "Catalog");
        var http = Path.Combine(project, "Catalog.http");
        var port = Codalus.Tests.TestPorts.Free().ToString(System.Globalization.CultureInfo.InvariantCulture);
        foreach (var file in new[] { Path.Combine(project, "Properties", "launchSettings.json"), http })
        {
            await File.WriteAllTextAsync(file, (await File.ReadAllTextAsync(file, TestContext.Current.CancellationToken)).Replace("5262", port, StringComparison.Ordinal), TestContext.Current.CancellationToken);
        }

        f.Shell.Trust.Trust(Path.GetDirectoryName(folder)!);
        await f.Shell.OpenSolutionAsync(Path.Combine(folder, "Grpc.slnx"));
        await ShellFixture.PumpUntil(() => f.Shell.Solutions.Projects.Count == 1 && f.Shell.Solutions.Progress is { Completed: true }, seconds: 120);
        await ShellFixture.PumpUntil(() => f.Shell.Languages.Status(ShellHost.CSharpLanguageId) is { State: LanguageServices.Protocol.WorkspaceStates.Ready, Projects: 1 }, seconds: 180);
        f.Shell.Layout.ShowToolWindow(EndpointsExplorerViewModel.ToolWindowId, focus: true); // as the View command does: it finds them by itself
        await ShellFixture.PumpUntil(() => f.Shell.Endpoints.Rows.Any(r => r is { Method: "GRPC", Route: "/contoso.catalog.Catalog/GetProduct" }), seconds: 60);

        await f.Shell.StartWithoutDebuggingAsync();
        await ShellFixture.PumpUntil(() => f.Shell.Runs.Running.Count == 1, seconds: 180);
        try
        {
            var app = f.Shell.Runs.Running[0];
            // The line it writes once it listens; "Catalog " alone is also in the command line above it (run 53040718737).
            await ShellFixture.PumpUntil(() => app.Channel?.GetText().Contains(" started http", StringComparison.Ordinal) == true, seconds: 120);
            var editor = await f.Shell.OpenFileAsync(http, preview: false, null);
            await ShellFixture.PumpUntil(() => editor?.Controller is not null);
            var text = editor!.Model.Text;
            Assert.Equal([4, 13, 19, 26], editor.Controller!.HttpMargin.RequestLines);

            // A method, typed after the service's slash; then a field of its message.
            text.Insert(text.TextLength, "\n###\n\nGRPC {{Catalog_HostAddress}}/contoso.catalog.Catalog");
            editor.Controller.Editor.CaretOffset = text.TextLength;
            editor.Controller.Editor.TextArea.PerformTextInput("/");
            await ShellFixture.PumpUntil(() => editor.Controller.CompletionWindow?.CompletionList.CompletionData.Any(d => d.Text == "PriceProducts") == true, seconds: 60,
                () => "the Language output says: " + f.Shell.LanguageLog.GetText());
            editor.Controller.CompletionWindow!.Close();
            text.Insert(text.TextLength, "GetProduct\n\n{ }");
            editor.Controller.Editor.CaretOffset = text.TextLength - 1;
            editor.Controller.Editor.TextArea.PerformTextInput("i");
            await ShellFixture.PumpUntil(() => editor.Controller.CompletionWindow is not null, seconds: 60);
            editor.Controller.CompletionWindow!.CompletionList.RequestInsertion(EventArgs.Empty);
            await ShellFixture.PumpUntil(() => text.Text.EndsWith("{ \"id\": }", StringComparison.Ordinal));

            // An enum's field: its values are offered at once.
            text.Remove(text.Text.LastIndexOf("{ \"id\": }", StringComparison.Ordinal), "{ \"id\": }".Length);
            text.Replace(text.Text.LastIndexOf("/GetProduct", StringComparison.Ordinal), "/GetProduct".Length, "/AddProducts");
            text.Insert(text.TextLength, "{ }");
            editor.Controller.Editor.CaretOffset = text.TextLength - 1;
            editor.Controller.Editor.TextArea.PerformTextInput("c");
            await ShellFixture.PumpUntil(() => editor.Controller.CompletionWindow?.CompletionList.SelectedItem?.Text == "category", seconds: 60);
            editor.Controller.CompletionWindow!.CompletionList.RequestInsertion(EventArgs.Empty);
            await ShellFixture.PumpUntil(() => editor.Controller.CompletionWindow?.CompletionList.CompletionData.Any(d => d.Text == "CATEGORY_GAME") == true, seconds: 60);
            editor.Controller.CompletionWindow!.CompletionList.SelectedItem = editor.Controller.CompletionWindow.CompletionList.CompletionData.Single(d => d.Text == "CATEGORY_GAME");
            editor.Controller.CompletionWindow.CompletionList.RequestInsertion(EventArgs.Empty);
            await ShellFixture.PumpUntil(() => text.Text.EndsWith("{ \"category\": \"CATEGORY_GAME\"}", StringComparison.Ordinal));

            var response = f.Shell.HttpResponse;
            await f.Shell.SendHttpRequestAsync(http, text.Text, 4);
            await ShellFixture.PumpUntil(() => response is { History.Count: 1, IsRunning: false });
            Assert.True(response is { StatusText: "OK", IsStatusSuccess: true, HasError: false, HasTrailers: true, HasMessages: false, Method: "GRPC", Version: "gRPC" }, response.Summary);
            Assert.Contains("\"name\": \"Chess\"", response.Body.Text, StringComparison.Ordinal);

            await f.Shell.SendHttpRequestAsync(http, text.Text, 13);
            await ShellFixture.PumpUntil(() => response is { History.Count: 2, IsRunning: false });
            Assert.Equal("Messages: 2", response.Messages);

            // One that never answers: shown as running, the row the user picks stays, and Stop ends it.
            var waiting = f.Shell.SendHttpRequestAsync(http, text.Text, 26);
            await ShellFixture.PumpUntil(() => response is { History.Count: 3, IsRunning: true });
            await ShellFixture.PumpUntil(() => f.Window.GetVisualDescendants().OfType<HttpResponseView>().Any(v => v.IsEffectivelyVisible));
            response.StopCommand.Execute(null);
            await waiting;
            await ShellFixture.PumpUntil(() => !response.IsRunning);
            Assert.True(response is { History.Count: 3, StatusText: "CANCELLED", IsStatusError: true, HasError: true }, response.Summary);

            // Generate Request: the method's whole message.
            await f.Shell.GenerateRequestAsync(f.Shell.Endpoints.Endpoints.Single(e => e.Route == "/contoso.catalog.Catalog/AddProducts"));
            await ShellFixture.PumpUntil(() => ShellFixture.ReadText(http).ReplaceLineEndings("\n").Contains("GRPC {{Catalog_HostAddress}}/contoso.catalog.Catalog/AddProducts\n\n{\n  \"id\": 0,\n  \"name\": \"\",\n", StringComparison.Ordinal));
        }
        finally
        {
            f.Shell.StopRunning();
        }
    }
}
