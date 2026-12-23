using Avalonia.Headless.XUnit;
using Codalus.Shell.Infrastructure;
using Codalus.Shell.Views;

namespace Codalus.Shell.Tests;

/// <summary>
/// The command sweep closes the documents a command opened, unsaved or not: Generate Code Map opens a map with unsaved
/// changes, closing it asks to save, and the sweep cancels dialogs, so the map stayed open and the sweep failed (PR 856,
/// run 50699129567).
/// </summary>
public sealed class SweepClosesDocumentsTests
{
    [AvaloniaFact]
    public async Task A_new_document_with_unsaved_changes_closes_without_saving()
    {
        await using var f = ShellFixture.Create();
        var smoke = new SmokeTest(f.Window, f.Shell, f.CopySample("BuildAndRun"));
        f.Shell.NewEmptyCodeMap();
        var map = Assert.Single(f.Shell.Layout.Documents.OfType<CodeMapDocument>());
        map.Moved([]);
        Assert.True(map.AsksToSave);

        var saw = new List<string>();
        Assert.True(await smoke.CloseSweptDocumentAsync(map, saw));

        Assert.DoesNotContain(map, f.Shell.Layout.Documents);
        Assert.False(f.Shell.Dialogs.IsOpen);
        Assert.Null(map.Path);
    }
}
