using System.Text.Json;
using Codalus.Debugging;
using Codalus.Workbench.Debugging;

namespace Codalus.Debugging.Tests;

/// <summary>Snapshot points' captures (M68b): kept until the next session, exported and imported as JSON.</summary>
public sealed class DebugSnapshotsTests
{
    private static SnapshotEvent Capture(int number, string path = "/src/App/Orders.cs") =>
        new(path, 12, number, 7, "Main Thread", "2026-12-14T08:00:00.0000000+00:00", 4.5, Partial: number == 2,
            [
                new SnapshotFrame("App.Orders.Add", path, 12, 9, [new SnapshotValue("order", "{App.Order}", "App.Order", [new SnapshotValue("Code", "\"A-17\"", "string")])]),
                new SnapshotFrame("[External Code]", External: true),
            ],
            [new SnapshotValue("line * 2", "6", "int")]);

    [Fact]
    public async Task An_IDE_capture_reads_the_listed_expressions_before_the_values_members()
    {
        // netcoredbg reads a value's members by running its getters. A list's took the whole budget on Windows, and the
        // expression the user asked for wasn't read (CI run 51778943560). Here the time is up once they are read.
        var outOfTime = false;
        await using var adapter = new CompoundDebugAdapterTests.FakeAdapter([new DapThread(1, "Main Thread")])
        {
            VariablesOf = reference =>
            {
                outOfTime |= reference == 20;
                return reference switch
                {
                    9 => [new Variable("numbers", "{List<int>}", "List<int>", 20), new Variable("person", "{Person}", "Person", 30), new Variable("i", "0", "int")],
                    20 => [new Variable("Count", "5", "int")],
                    _ => [new Variable("Name", "\"Ada\"", "string")],
                };
            },
        };
        StackFrame[] frames = [Frame(1, "Main"), Frame(2, "Caller")];
        var locals = new SnapshotValue[]?[frames.Length];
        SnapshotValue[]? expressions = null;

        await DebugService.ReadCaptureAsync(
            adapter, frames, new SnapshotOptions(Depth: 1, Expressions: ["i * 2"]), locals, read => expressions = read, () => outOfTime, TestContext.Current.CancellationToken);

        Assert.Equal(["scopes 1", "variables 9", "evaluate i * 2 1", "variables 20"], adapter.Requests);
        Assert.Equal("i * 2", Assert.Single(expressions!).Value); // the fake answers with the expression
        Assert.Equal(["numbers", "person", "i"], locals[0]!.Select(v => v.Name));
        Assert.Equal("5", Assert.Single(locals[0]![0].Children!).Value);
        Assert.Null(locals[0]![1].Children); // the time was up: its members weren't read, nor the caller's values
        Assert.Null(locals[1]);
    }

    private static StackFrame Frame(int id, string name) => new(id, name, new Source("Program.cs", "/src/App/Program.cs"), 12, 9);

    [Fact]
    public void Captures_export_and_import_as_JSON_and_an_import_gives_way_to_the_next_capture()
    {
        var kept = new DebugSnapshots();
        var changes = 0;
        kept.Changed += (_, _) => changes++;
        kept.Add(new DebugSnapshot(Capture(1)));
        kept.Add(new DebugSnapshot(Capture(2), ByIde: true));
        var json = kept.Export();
        Assert.Contains("\n", json, StringComparison.Ordinal); // indented, to read and to diff

        var imported = new DebugSnapshots();
        imported.Import(json);
        Assert.True(imported.Imported);
        Assert.Equal(2, imported.All.Count);
        Assert.Equal("{App.Order}", imported.All[0].Capture.Frames[0].Locals![0].Value);
        Assert.Equal("\"A-17\"", imported.All[0].Capture.Frames[0].Locals![0].Children![0].Value);
        Assert.True(imported.All[1].Capture.Partial);
        Assert.Equal([false, true], imported.All.Select(s => s.ByIde));
        Assert.True(imported.All[0].Capture.Frames[1].External);
        Assert.Equal("6", imported.All[1].Capture.Expressions![0].Value);

        // A session's first capture replaces what was imported.
        imported.Add(new DebugSnapshot(Capture(1, "/src/App/Other.cs")));
        Assert.False(imported.Imported);
        Assert.Equal("/src/App/Other.cs", Assert.Single(imported.All).Capture.Path);

        kept.Clear();
        Assert.Empty(kept.All);
        Assert.Equal(3, changes);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("[{\"line\": 3}]")]
    [InlineData("not json")]
    public void A_file_that_is_not_an_export_is_refused_and_the_captures_stay(string json)
    {
        var kept = new DebugSnapshots();
        kept.Add(new DebugSnapshot(Capture(1)));
        Assert.ThrowsAny<JsonException>(() => kept.Import(json));
        Assert.Single(kept.All);
        Assert.False(kept.Imported);
    }

    [Fact]
    public void At_most_MaxKept_captures_are_kept_the_oldest_go_first()
    {
        var kept = new DebugSnapshots();
        for (var i = 1; i <= DebugSnapshots.MaxKept + 5; i++)
        {
            kept.Add(new DebugSnapshot(Capture(i)));
        }

        Assert.Equal(DebugSnapshots.MaxKept, kept.All.Count);
        Assert.Equal(6, kept.All[0].Capture.Capture);
    }
}
