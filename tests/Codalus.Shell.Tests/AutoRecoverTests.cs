using Avalonia.Headless.XUnit;

namespace Codalus.Shell.Tests;

/// <summary>
/// AutoRecover keeps only changes the user still has: a change closed with Don't Save, or undone back to the file's text,
/// was "recovered" at the next start after the IDE was killed (found by hand), because only a save or a clean exit
/// deleted a document's backup.
/// </summary>
public class AutoRecoverTests
{
    [AvaloniaFact]
    public async Task A_change_closed_without_saving_or_undone_leaves_no_backup()
    {
        await using var f = ShellFixture.Create();
        var folder = Path.Combine(f.UserData, "App");
        Directory.CreateDirectory(folder);
        var notes = Path.Combine(folder, "notes.txt");
        var todo = Path.Combine(folder, "todo.txt");
        File.WriteAllText(notes, "notes\n");
        File.WriteAllText(todo, "todo\n");
        f.Shell.Trust.Trust(folder);
        await f.Shell.OpenFolderAsync(folder);
        var backups = Path.Combine(f.UserData, "state", "backups");
        string[] Backups() => Directory.Exists(backups) ? [.. Directory.EnumerateFiles(backups)] : [];

        var todoTab = await f.Shell.OpenFileAsync(todo);
        var notesTab = await f.Shell.OpenFileAsync(notes);
        Assert.NotNull(todoTab);
        Assert.NotNull(notesTab);
        await ShellFixture.PumpUntil(() => notesTab!.Controller is not null);
        todoTab!.Model.Text.Insert(0, "kept ");
        notesTab!.Model.Text.Insert(0, "discarded ");
        f.Shell.BackUpModifiedDocuments();
        await ShellFixture.PumpUntil(() => Backups().Length == 2);

        // Don't Save: the backup of notes.txt goes; todo.txt's, still modified, stays.
        var closing = f.Shell.CloseDocumentsAsync([notesTab]);
        await ShellFixture.PumpUntil(() => f.Shell.Dialogs.IsOpen);
        f.Shell.Dialogs.Buttons.Single(b => b.Label == ShellHost.DontSaveButton).Command.Execute(null);
        await closing;
        Assert.DoesNotContain(f.Shell.Editors, e => e.Model.Path == notes);
        Assert.Single(Backups());
        Assert.Contains("kept todo", File.ReadAllText(Backups()[0]), StringComparison.Ordinal);

        // Undone back to the file's text: the next round deletes its backup.
        todoTab.Model.Text.UndoStack.Undo();
        Assert.False(todoTab.Model.IsModified);
        f.Shell.BackUpModifiedDocuments();
        Assert.Empty(Backups());

        // A round's write that lands after a save doesn't bring the backup back.
        todoTab.Model.Text.Insert(0, "again ");
        f.Shell.BackUpModifiedDocuments();
        await f.Shell.SaveActiveDocumentAsync(); // todo.txt, the active tab since notes.txt closed
        await Task.Delay(500, TestContext.Current.CancellationToken);
        Assert.Empty(Backups());
        Assert.Equal("again todo\n", File.ReadAllText(todo));
    }
}
