using Avalonia.Headless.XUnit;
using Codalus.LanguageServices.Protocol;

namespace Codalus.Shell.Tests;

/// <summary>
/// Deferred work: a workspace edit's renamed and deleted files (Rename File to Match Type, LSP's file operations), after
/// its text edits; an open file is saved, renamed and reopened; a deleted one is closed.
/// </summary>
public sealed class WorkspaceEditTests
{
    [AvaloniaFact]
    public async Task Renamed_and_deleted_files_follow_the_text_edits()
    {
        await using var f = ShellFixture.Create();
        var folder = Path.Combine(Path.GetTempPath(), "codalus-edits-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var widget = Path.Combine(folder, "Widget.cs");
            var obsolete = Path.Combine(folder, "Obsolete.cs");
            await File.WriteAllTextAsync(widget, "class Gadget { }\n", TestContext.Current.CancellationToken);
            await File.WriteAllTextAsync(obsolete, "// old\n", TestContext.Current.CancellationToken);
            var open = await f.Shell.OpenFileAsync(widget, preview: false, null);
            await ShellFixture.PumpUntil(() => open?.Controller is not null);

            // The edit changes the open file's text, renames it to Gadget.cs, and deletes Obsolete.cs (closed).
            var gadget = Path.Combine(folder, "Gadget.cs");
            var edit = new WorkspaceEdit([new TextDocumentEdit(new OptionalVersionedTextDocumentIdentifier(DocumentUris.FromPath(widget), null),
                [new TextEdit(new LanguageServices.Protocol.Range(new Position(0, 0), new Position(0, 0)), "// moved\n")])])
            {
                ResourceOperations =
                [
                    new ResourceOperation(ResourceOperationKinds.Rename, DocumentUris.FromPath(widget), DocumentUris.FromPath(gadget)),
                    new ResourceOperation(ResourceOperationKinds.Delete, DocumentUris.FromPath(obsolete)),
                ],
            };
            Assert.True(await f.Shell.ApplyWorkspaceEditAsync(edit));

            Assert.False(File.Exists(widget));
            Assert.Equal("// moved\nclass Gadget { }\n", await File.ReadAllTextAsync(gadget, TestContext.Current.CancellationToken));
            Assert.False(File.Exists(obsolete));
            Assert.DoesNotContain(f.Shell.Editors, e => e.Model.Path == widget);
            Assert.Contains(f.Shell.Editors, e => e.Model.Path == gadget);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [AvaloniaFact]
    public async Task One_undo_puts_back_every_file_of_an_edit_and_redo_does_it_again()
    {
        await using var f = ShellFixture.Create();
        var folder = Path.Combine(Path.GetTempPath(), "codalus-undo-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var shapes = Path.Combine(folder, "Shapes.cs");
            var square = Path.Combine(folder, "Square.cs");
            var obsolete = Path.Combine(folder, "Obsolete.cs");
            var line = Path.Combine(folder, "Line.cs");
            var box = Path.Combine(folder, "Box.cs");
            var ct = TestContext.Current.CancellationToken;
            await File.WriteAllTextAsync(shapes, "class Shape { }\n", ct);
            await File.WriteAllTextAsync(square, "class Square : Shape { }\n", ct);
            await File.WriteAllTextAsync(obsolete, "// old\n", ct);
            var open = await f.Shell.OpenFileAsync(shapes, preview: false, null);
            await ShellFixture.PumpUntil(() => open?.Controller is not null);

            // Shapes.cs is open, Square.cs closed and renamed to Box.cs, Line.cs created, Obsolete.cs deleted.
            static TextDocumentEdit Insert(string path, string text) =>
                new(new OptionalVersionedTextDocumentIdentifier(DocumentUris.FromPath(path), null), [new TextEdit(new LanguageServices.Protocol.Range(new Position(0, 0), new Position(0, 0)), text)]);
            var edit = new WorkspaceEdit([Insert(shapes, "// shapes\n"), Insert(square, "// box\n"), Insert(line, "class Line { }\n")])
            {
                ResourceOperations =
                [
                    new ResourceOperation(ResourceOperationKinds.Rename, DocumentUris.FromPath(square), DocumentUris.FromPath(box)),
                    new ResourceOperation(ResourceOperationKinds.Delete, DocumentUris.FromPath(obsolete)),
                ],
            };
            var transaction = await f.Shell.ApplyWorkspaceTransactionAsync("Add Line", edit);
            Assert.NotNull(transaction);
            Assert.Equal("// shapes\nclass Shape { }\n", open!.Model.Text.Text);
            Assert.Equal("// box\nclass Square : Shape { }\n", await File.ReadAllTextAsync(box, ct));
            Assert.True(File.Exists(line));
            Assert.False(File.Exists(square) || File.Exists(obsolete));

            Assert.True(await f.Shell.UndoWorkspaceTransactionAsync(transaction));
            Assert.Equal("class Shape { }\n", f.Shell.Editors.Single(e => e.Model.Path == shapes).Model.Text.Text);
            Assert.Equal("class Square : Shape { }\n", await File.ReadAllTextAsync(square, ct));
            Assert.Equal("// old\n", await File.ReadAllTextAsync(obsolete, ct));
            Assert.False(File.Exists(line) || File.Exists(box));

            Assert.True(await f.Shell.UndoWorkspaceTransactionAsync(transaction, redo: true));
            Assert.Equal("// shapes\nclass Shape { }\n", f.Shell.Editors.Single(e => e.Model.Path == shapes).Model.Text.Text);
            Assert.Equal("// box\nclass Square : Shape { }\n", await File.ReadAllTextAsync(box, ct));
            Assert.Equal("class Line { }\n", await File.ReadAllTextAsync(line, ct));
            Assert.False(File.Exists(square) || File.Exists(obsolete));

            // A file changed since: nothing is undone, and the user is told which.
            await File.WriteAllTextAsync(line, "class Line { int Length; }\n", ct);
            Assert.False(await f.Shell.UndoWorkspaceTransactionAsync(transaction));
            Assert.Equal("// shapes\nclass Shape { }\n", f.Shell.Editors.Single(e => e.Model.Path == shapes).Model.Text.Text);
            Assert.True(File.Exists(box));
            Assert.Contains(f.Shell.Workbench.Notifications.Items, n => n.Message.Contains("Line.cs", StringComparison.Ordinal));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Theory]
    [InlineData("abc", "abc", 3, 0, 0)]
    [InlineData("abXc", "abc", 2, 1, 0)]
    [InlineData("abc", "abYYc", 2, 0, 2)]
    [InlineData("aaa", "aa", 2, 1, 0)]
    [InlineData("", "x", 0, 0, 1)]
    public void Only_the_differing_span_is_replaced(string before, string after, int offset, int removed, int inserted) =>
        Assert.Equal((offset, removed, inserted), ShellHost.DifferingSpan(before, after));
}
