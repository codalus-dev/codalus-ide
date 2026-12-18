using System.Text.Json;
using Codalus.Plugins.DotNetTest;

namespace Codalus.Plugins.Tests;

/// <summary>The .NET test plugin's per-test files (M74b): what a Microsoft.Testing.Platform node update says a test wrote.</summary>
public sealed class DotNetTestAttachmentTests
{
    [Fact]
    public void A_nodes_attachments_are_reported_once_each_with_their_names()
    {
        var picture = Path.GetFullPath("/out/Window 1 - Orders.png");
        var log = Path.GetFullPath("/out/log.txt");
        var node = JsonSerializer.Deserialize<JsonElement>(JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["uid"] = "Tests.Orders.Shows_the_total",
            ["execution-state"] = "failed",
            ["attachments.0.uri"] = picture,
            ["attachments.0.display-name"] = "Window 1 - Orders.png",
            ["attachments.0.description"] = null,
            ["attachments.1.uri"] = log,
            ["attachments.1.display-name"] = null,
            ["attachments.2.uri"] = "relative.txt", // not a full path: not a file the IDE can open
        }));
        var test = new RunnerTest("Tests.Orders.Shows_the_total", "/src/P.csproj", null, "Tests.Orders.Shows_the_total", "Shows_the_total", "Tests.Orders", "Shows_the_total", null, null, [], new object());
        var reporter = new Recorder();
        var reported = new HashSet<(string Uid, string Path)>();

        MtpRunner.ReportAttachments(node, test, reported, reporter);
        MtpRunner.ReportAttachments(node, test, reported, reporter); // a later update repeats them

        Assert.Equal([(picture, (string?)"Window 1 - Orders.png"), (log, null)], reporter.Files);
    }

    private sealed class Recorder : IRunReporter
    {
        public List<(string Path, string? Name)> Files { get; } = [];

        public void Attachment(RunnerTest test, string path, string? displayName) => Files.Add((path, displayName));

        public void Discovered(RunnerTest test)
        {
        }

        public void Started(RunnerTest test)
        {
        }

        public void Finished(RunnerTest test, RunnerOutcome outcome, TimeSpan? duration, IReadOnlyList<TestMessage> messages, string? output)
        {
        }

        public void Output(string text)
        {
        }

        public void CoverageFile(string path)
        {
        }
    }
}
