using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Codalus.Shell.Editor;
using Codalus.Shell.ViewModels;
using Codalus.Shell.Views;

namespace Codalus.Shell.Tests;

/// <summary>
/// Fix All (#829): the preview's scopes, each computed when picked with its progress, Apply waiting for it; and a fix
/// applied to every occurrence in its document and its project from the quick actions and from Fix All Occurrences.
/// </summary>
public sealed class FixAllShellTests
{
    [AvaloniaFact]
    public async Task Picking_a_scope_previews_it_with_progress_and_apply_waits_for_the_latest()
    {
        await using var f = ShellFixture.Create();
        var calls = new List<(string Id, IProgress<DialogProgress> Progress, CancellationToken Token, TaskCompletionSource<DialogPreview> Done)>();
        Task<DialogPreview> Preview(string id, IProgress<DialogProgress> progress, CancellationToken token)
        {
            var done = new TaskCompletionSource<DialogPreview>(TaskCreationOptions.RunContinuationsAsynchronously);
            calls.Add((id, progress, token, done));
            return done.Task;
        }

        var dialogs = f.Shell.Dialogs;
        var shown = dialogs.ShowAsync(new DialogRequest("Make member readonly", "Changes in 1 file:", ["Apply", "Cancel"])
        {
            Details = [new DetailLine("Counter.cs", "header"), new DetailLine("+ public readonly int First()", "added")],
            Scope = new DialogScope("Apply to:", [new("occurrence", "This occurrence"), new("document", "Document"), new("project", "Project")], "occurrence", Preview),
        });
        await ShellFixture.PumpUntil(() => dialogs.IsOpen);
        ShellFixture.Pump();

        // The scope's combo box shows above the changes, on this occurrence; nothing is computed for it.
        var view = f.Window.GetVisualDescendants().OfType<DialogView>().Single();
        var combo = view.GetVisualDescendants().OfType<ComboBox>().Single(c => c.Name == "Scope");
        Assert.True(combo.IsEffectivelyVisible);
        Assert.Equal("occurrence", dialogs.SelectedScope?.Id);
        Assert.Empty(calls);
        var apply = dialogs.Buttons.Single(b => b.IsDefault).Command;
        Assert.True(apply.CanExecute(null));
        var frame = view.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "Frame");
        var previewSize = frame.Bounds.Size;

        // Another scope: computing, Apply waits (Enter does nothing), the progress shows.
        dialogs.SelectedScope = dialogs.Scopes.Single(s => s.Id == "project");
        Assert.True(dialogs.IsComputing);
        Assert.False(apply.CanExecute(null));
        dialogs.Accept();
        Assert.True(dialogs.IsOpen);
        calls[^1].Progress.Report(new DialogProgress("Looking for occurrences: 3 of 12 files", 0.25));
        await ShellFixture.PumpUntil(() => dialogs.ProgressText.Length > 0);
        Assert.Equal(25, dialogs.ProgressValue);
        Assert.False(dialogs.IsProgressIndeterminate);
        Assert.True(view.GetVisualDescendants().OfType<ProgressBar>().Single(p => p.Name == "ScopeProgress").IsEffectivelyVisible);

        // Picking again before it's done cancels it; its late answer is dropped.
        var project = calls[^1];
        dialogs.SelectedScope = dialogs.Scopes.Single(s => s.Id == "document");
        Assert.True(project.Token.IsCancellationRequested);
        project.Done.SetResult(new DialogPreview("Changes in 12 files:", []));
        ShellFixture.Pump();
        Assert.True(dialogs.IsComputing);
        Assert.NotEqual("Changes in 12 files:", dialogs.Message);

        // Nothing to do in it: said, and Apply stays off.
        calls[^1].Done.SetResult(new DialogPreview("Nothing to fix here.", []) { CanApply = false });
        await ShellFixture.PumpUntil(() => !dialogs.IsComputing);
        Assert.Equal("Nothing to fix here.", dialogs.Message);
        Assert.False(dialogs.HasChanges);
        Assert.False(apply.CanExecute(null));
        dialogs.Accept();
        Assert.True(dialogs.IsOpen);

        // The dialog keeps the preview's size: picking a scope doesn't shrink and grow it under the pointer.
        ShellFixture.Pump();
        Assert.Equal(previewSize, frame.Bounds.Size);

        // The project again: its changes, and Apply answers with the scope.
        dialogs.SelectedScope = dialogs.Scopes.Single(s => s.Id == "project");
        calls[^1].Done.SetResult(new DialogPreview("Changes in 2 files:", [new DetailLine("Gauge.cs", "header")]));
        await ShellFixture.PumpUntil(() => !dialogs.IsComputing);
        Assert.Equal("Changes in 2 files:", dialogs.Message);
        Assert.True(apply.CanExecute(null));
        dialogs.Accept();
        var result = await shown;
        Assert.Equal(("Apply", "project"), (result.Button, result.Scope));
        Assert.Equal(["project", "document", "project"], calls.Select(c => c.Id));
    }

    [AvaloniaFact]
    public async Task A_failing_preview_says_why_and_closing_cancels_the_one_running()
    {
        await using var f = ShellFixture.Create();
        CancellationToken running = default;
        var dialogs = f.Shell.Dialogs;
        var shown = dialogs.ShowAsync(new DialogRequest("Fix", string.Empty, ["Apply", "Cancel"])
        {
            // No details: the selected scope is computed as the dialog opens (Fix All Occurrences).
            Scope = new DialogScope("Apply to:", [new("occurrence", "This occurrence"), new("document", "Document"), new("solution", "Solution")], "document", async (id, _, token) =>
            {
                if (id == "document")
                {
                    await Task.Yield();
                    throw new InvalidOperationException("The language host stopped.");
                }

                running = token;
                await Task.Delay(Timeout.Infinite, token);
                return new DialogPreview(string.Empty, []);
            }),
        });
        await ShellFixture.PumpUntil(() => dialogs.IsOpen && !dialogs.IsComputing && dialogs.Message.Length > 0);
        Assert.Contains("The language host stopped.", dialogs.Message, StringComparison.Ordinal);
        Assert.False(dialogs.Buttons.Single(b => b.IsDefault).Command.CanExecute(null));

        dialogs.SelectedScope = dialogs.Scopes.Single(s => s.Id == "solution");
        await ShellFixture.PumpUntil(() => running.CanBeCanceled);
        dialogs.Cancel();
        Assert.Null((await shown).Button);
        Assert.True(running.IsCancellationRequested);
        Assert.False(dialogs.IsComputing);
    }

    [AvaloniaFact]
    public async Task A_fix_applies_to_every_occurrence_in_its_document_and_its_project()
    {
        await using var f = ShellFixture.Create();
        const string Struct = "internal struct {0}\n{{\n    private int _value;\n\n    public int {1}() => _value + 1;\n\n    public int {2}() => _value + 2;\n}}\n";
        var folder = await f.OpenLanguageFeaturesAsync(folder =>
        {
            var app = Path.Combine(folder, "src", "App");
            File.WriteAllText(Path.Combine(app, "Counters.cs"), string.Format(System.Globalization.CultureInfo.InvariantCulture, Struct, "Counter", "First", "Second") + "\n" + string.Format(System.Globalization.CultureInfo.InvariantCulture, Struct, "Other", "Third", "Fourth"));
            File.WriteAllText(Path.Combine(app, "Gauges.cs"), string.Format(System.Globalization.CultureInfo.InvariantCulture, Struct, "Gauge", "Read", "Peek"));
            File.WriteAllText(Path.Combine(app, "Meters.cs"), string.Format(System.Globalization.CultureInfo.InvariantCulture, Struct, "Meter", "Measure", "Sample"));
        });
        var app = Path.Combine(folder, "src", "App");
        var dialogs = f.Shell.Dialogs;

        // Fix All Occurrences at a member: the preview opens on the document, computed, and fixes both structs there.
        var counters = await OpenAsync(f, Path.Combine(app, "Counters.cs"));
        MoveCaret(counters, "Second()", 1);
        await WaitForFixAsync(f, counters);
        var fixing = f.Shell.FixAllOccurrencesAsync();
        await ShellFixture.PumpUntil(() => f.Shell.Palette.IsOpen || dialogs.IsOpen && dialogs.HasChanges && !dialogs.IsComputing, seconds: 60,
            describe: () => $"dialog open {dialogs.IsOpen}, computing {dialogs.IsComputing}, message '{dialogs.Message}'; status '{f.Shell.StatusBar.Message}'; task {fixing.Status} {fixing.Exception?.GetBaseException()}");
        if (f.Shell.Palette.IsOpen)
        {
            // Other fixes on the line can fix all too ("Use block body"): the palette asks which.
            Assert.All(f.Shell.Palette.Rows, r => Assert.DoesNotContain("Configure", r.Label, StringComparison.Ordinal));
            f.Shell.Palette.Accept(f.Shell.Palette.Rows.First(r => r.Label.Contains("readonly", StringComparison.Ordinal)));
            await ShellFixture.PumpUntil(() => dialogs.IsOpen && dialogs.HasChanges && !dialogs.IsComputing, seconds: 60,
                describe: () => $"dialog open {dialogs.IsOpen}, computing {dialogs.IsComputing}, message '{dialogs.Message}'");
        }

        Assert.Equal("document", dialogs.SelectedScope?.Id);
        Assert.Contains(dialogs.Scopes, s => s.Id == "project");
        Assert.Equal("Changes in 1 file:", dialogs.Message);
        Assert.False(dialogs.HasNotes); // the file is open: no note about Undo
        dialogs.Accept();
        await fixing;
        foreach (var member in new[] { "First", "Second", "Third", "Fourth" })
        {
            Assert.Contains($"public readonly int {member}()", counters.Model.Text.Text, StringComparison.Ordinal);
        }

        Assert.DoesNotContain("readonly int Read", await File.ReadAllTextAsync(Path.Combine(app, "Gauges.cs"), TestContext.Current.CancellationToken), StringComparison.Ordinal);

        // The quick actions: the preview opens on this occurrence; the project fixes the open Gauges.cs and the closed
        // Meters.cs, which is changed on disk, as the note says.
        var gauges = await OpenAsync(f, Path.Combine(app, "Gauges.cs"));
        MoveCaret(gauges, "Read()", 1);
        await WaitForFixAsync(f, gauges);
        var quick = f.Shell.ShowCodeActionsAsync();
        await ShellFixture.PumpUntil(() => f.Shell.Palette.IsOpen, seconds: 60);
        f.Shell.Palette.Accept(f.Shell.Palette.Rows.First(r => r.Label.Contains("readonly", StringComparison.Ordinal)));
        await ShellFixture.PumpUntil(() => dialogs.IsOpen && dialogs.HasChanges, seconds: 60);
        Assert.Equal(ShellHost.FixAllOccurrence, dialogs.SelectedScope?.Id);
        dialogs.SelectedScope = dialogs.Scopes.Single(s => s.Id == "project");
        dialogs.Accept(); // too soon: still computing
        Assert.True(dialogs.IsOpen);
        await ShellFixture.PumpUntil(() => !dialogs.IsComputing, seconds: 120, describe: () => $"progress '{dialogs.ProgressText}'");
        Assert.Equal("Changes in 2 files:", dialogs.Message);
        Assert.Contains(dialogs.Notes, n => n.Text.Contains("isn't open", StringComparison.Ordinal));
        dialogs.Accept();
        await quick;
        Assert.Contains("public readonly int Read()", gauges.Model.Text.Text, StringComparison.Ordinal);
        Assert.Contains("public readonly int Peek()", gauges.Model.Text.Text, StringComparison.Ordinal);
        var meters = await File.ReadAllTextAsync(Path.Combine(app, "Meters.cs"), TestContext.Current.CancellationToken);
        Assert.Contains("public readonly int Measure()", meters, StringComparison.Ordinal);
        Assert.Contains("public readonly int Sample()", meters, StringComparison.Ordinal);

        // A fix the host no longer has (newer lists replaced its own, as after a restart): out of date, not "nothing to fix".
        MoveCaret(gauges, "Read()", 1);
        var stale = f.Shell.ShowCodeActionsAsync();
        await ShellFixture.PumpUntil(() => f.Shell.Palette.IsOpen, seconds: 60);
        f.Shell.Palette.Accept(f.Shell.Palette.Rows.First(r => r.Label.Contains("block body", StringComparison.Ordinal)));
        await ShellFixture.PumpUntil(() => dialogs.IsOpen && dialogs.HasChanges, seconds: 60);
        var client = f.Shell.Languages.RunningClient(ShellHost.CSharpLanguageId)!;
        var caret = gauges.Model.PositionAt(gauges.Editor.CaretOffset);
        for (var i = 0; i < 5; i++)
        {
            var listing = client.CodeActionsAsync(gauges.Model.Uri, new LanguageServices.Protocol.Range(caret, caret), [], CancellationToken.None);
            await ShellFixture.PumpUntil(() => listing.IsCompleted, seconds: 60);
        }

        dialogs.SelectedScope = dialogs.Scopes.Single(s => s.Id == "document");
        await ShellFixture.PumpUntil(() => !dialogs.IsComputing, seconds: 60);
        Assert.Contains("out of date", dialogs.Message, StringComparison.Ordinal);
        Assert.False(dialogs.Buttons.Single(b => b.IsDefault).Command.CanExecute(null));
        dialogs.Cancel();
        await stale;
    }

    /// <summary>Waits until the host offers "Make member readonly" at the caret (its analyzers ran on the file; IDE0251 is silent, so it isn't published).</summary>
    private static async Task WaitForFixAsync(ShellFixture f, CodeEditorController editor)
    {
        var caret = editor.Model.PositionAt(editor.Editor.CaretOffset);
        var titles = string.Empty;
        var started = System.Diagnostics.Stopwatch.StartNew();
        while (started.Elapsed < TimeSpan.FromSeconds(60))
        {
            var client = f.Shell.Languages.RunningClient(ShellHost.CSharpLanguageId);
            if (client is not null)
            {
                var listing = client.CodeActionsAsync(editor.Model.Uri, new LanguageServices.Protocol.Range(caret, caret), [], CancellationToken.None);
                await ShellFixture.PumpUntil(() => listing.IsCompleted, seconds: 60);
                var actions = await listing;
                titles = string.Join(", ", actions.Select(a => a.Title));
                if (actions.Any(a => a.Title.Contains("readonly", StringComparison.Ordinal)))
                {
                    return;
                }
            }

            await Task.Delay(250, TestContext.Current.CancellationToken);
            ShellFixture.Pump();
        }

        Assert.Fail($"No 'readonly' fix at the caret: {titles}");
    }

    private static async Task<CodeEditorController> OpenAsync(ShellFixture f, string path)
    {
        var document = await f.Shell.OpenFileAsync(path);
        Assert.NotNull(document);
        await ShellFixture.PumpUntil(() => document.Controller is not null);
        return document.Controller!;
    }

    private static void MoveCaret(CodeEditorController editor, string marker, int delta = 0)
    {
        var offset = editor.Model.Text.Text.IndexOf(marker, StringComparison.Ordinal);
        Assert.True(offset >= 0, marker);
        editor.Editor.CaretOffset = offset + delta;
        editor.Editor.TextArea.Focus();
        ShellFixture.Pump();
    }
}
