using Avalonia.Headless.XUnit;

namespace Codalus.Shell.Tests;

/// <summary>
/// A file renamed or moved in the IDE takes its open tab with it: the tab stayed on the old path, shown as deleted, and
/// the file stayed open in the language service with no project, so its errors filled the Error List (found by hand,
/// renaming a Godot game's open script).
/// </summary>
public class RenameOpenFileTests
{
    [AvaloniaFact]
    public async Task An_open_file_follows_its_rename_with_its_unsaved_changes_and_caret()
    {
        await using var f = ShellFixture.Create();
        var folder = Path.Combine(f.UserData, "App");
        Directory.CreateDirectory(Path.Combine(folder, "docs"));
        var notes = Path.Combine(folder, "notes.txt");
        File.WriteAllText(notes, "first\nsecond\n");
        var readme = Path.Combine(folder, "docs", "readme.md");
        File.WriteAllText(readme, "# Readme\n");
        f.Shell.Trust.Trust(folder);
        await f.Shell.OpenFolderAsync(folder);

        var readmeTab = await f.Shell.OpenFileAsync(readme);
        var notesTab = await f.Shell.OpenFileAsync(notes, at: new(1, 3));
        Assert.NotNull(readmeTab);
        Assert.NotNull(notesTab);
        await ShellFixture.PumpUntil(() => notesTab!.Controller is not null);
        notesTab!.Model.Text.Insert(0, "unsaved ");

        // The file: the tab now shows the new path, unsaved still, its caret where it was, and the active tab still.
        var renamed = Path.Combine(folder, "renamed.txt");
        await f.Shell.Solutions.RenameAsync(notes, renamed, TestContext.Current.CancellationToken);
        await ShellFixture.PumpUntil(() => f.Shell.Editors.Any(e => e.Model.Path == renamed) && !f.Shell.Editors.Any(e => e.Model.Path == notes), 30,
            () => string.Join(", ", f.Shell.Editors.Select(e => e.Title)));
        var moved = f.Shell.Editors.Single(e => e.Model.Path == renamed);
        Assert.Equal("unsaved first\nsecond\n", moved.Model.Text.Text);
        Assert.True(moved.Model.IsModified);
        Assert.Equal("renamed.txt ●", moved.Title);
        Assert.Same(moved, f.Shell.ActiveEditor);
        Assert.Equal(["readme.md", "renamed.txt ●"], Tabs()); // in its place
        Assert.Equal("first\nsecond\n", File.ReadAllText(renamed));
        Assert.False(f.Shell.Dialogs.IsOpen); // the old tab closed without asking to save
        await ShellFixture.PumpUntil(() => moved.Controller is not null);
        Assert.Equal(2, moved.Controller!.Caret.Line);

        // A folder: the files open inside it follow it, unchanged ones unchanged, and a tab behind the active one stays
        // behind, in its place, pinned as it was.
        f.Shell.Layout.SetPinned(readmeTab!, true);
        var guide = Path.Combine(folder, "guide");
        await f.Shell.Solutions.RenameAsync(Path.Combine(folder, "docs"), guide, TestContext.Current.CancellationToken);
        var movedReadme = Path.Combine(guide, "readme.md");
        await ShellFixture.PumpUntil(() => f.Shell.Editors.Any(e => e.Model.Path == movedReadme) && !f.Shell.Editors.Any(e => e.Model.Path == readme), 30,
            () => string.Join(", ", f.Shell.Editors.Select(e => e.Title)));
        var readmeMoved = f.Shell.Editors.Single(e => e.Model.Path == movedReadme);
        Assert.False(readmeMoved.Model.IsModified);
        Assert.Equal("readme.md", readmeMoved.Title);
        Assert.True(readmeMoved.IsPinned);
        Assert.Equal(["readme.md", "renamed.txt ●"], Tabs());
        Assert.Same(moved, f.Shell.ActiveEditor);

        string[] Tabs() => [.. ((Dock.Model.Core.IDock)moved.Owner!).VisibleDockables!.OfType<Editor.CodeEditorDocument>().Select(d => d.Title)];
    }
}
