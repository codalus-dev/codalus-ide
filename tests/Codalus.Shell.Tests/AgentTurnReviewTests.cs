using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Codalus.Shell.Views;
using Codalus.Shell.ViewModels;

namespace Codalus.Shell.Tests;

/// <summary>An agent turn's review in the diff (M88, ADR 0144): Keep and Undo for each change, instead of staging.</summary>
public sealed class AgentTurnReviewTests
{
    [AvaloniaFact]
    public async Task Keep_takes_a_change_into_the_left_side_and_undo_takes_it_out_of_the_right_side()
    {
        var left = "a\nb\nc\nd\n";
        var right = "a\nB\nc\nD\n";
        var asked = new List<(DiffAction Action, string Text)>();
        var vm = new DiffViewModel(Path.Combine(Path.GetTempPath(), "Turn.cs"), "agentTurn:test", "Before", () => Task.FromResult(left), "Claude", () => Task.FromResult(right))
        {
            TurnReview = (action, text) =>
            {
                asked.Add((action, text));
                if (action == DiffAction.Keep)
                {
                    left = text;
                }
                else
                {
                    right = text;
                }

                return Task.FromResult(true);
            },
        };
        await vm.LoadAsync();

        // Review controls, never staging ones.
        Assert.True(vm.IsTurnReview);
        Assert.True(vm.ShowStagingControls);
        Assert.True(vm.Allows(DiffAction.Keep) && vm.Allows(DiffAction.UndoTurn));
        Assert.False(vm.Allows(DiffAction.Stage) || vm.Allows(DiffAction.Discard) || vm.Allows(DiffAction.Unstage));
        Assert.Equal(2, vm.Changes.Count);

        // Undo the first change: the right side without it; the sides are read again.
        var first = vm.Changes[0];
        Assert.True(await vm.ApplyAsync(DiffAction.UndoTurn, [.. Enumerable.Range(first.FirstRow, first.LastRow - first.FirstRow + 1)]));
        Assert.Equal((DiffAction.UndoTurn, "a\nb\nc\nD\n"), asked[^1]);
        Assert.Single(vm.Changes);

        // Keep the other: the left side takes it, and nothing is left to review.
        var second = vm.Changes[0];
        Assert.True(await vm.ApplyAsync(DiffAction.Keep, [.. Enumerable.Range(second.FirstRow, second.LastRow - second.FirstRow + 1)]));
        Assert.Equal((DiffAction.Keep, "a\nb\nc\nD\n"), asked[^1]);
        Assert.Empty(vm.Changes);
    }

    [AvaloniaFact]
    public async Task A_reviews_changes_each_have_keep_and_undo_buttons_in_the_margin()
    {
        // Found in QA: the margin was made only for a Git diff, so a review had its buttons on the toolbar alone.
        await using var f = ShellFixture.Create();
        var vm = new DiffViewModel(Path.Combine(f.UserData, "Turn.cs"), "agentTurn:margin", "Before", () => Task.FromResult("a\n"), "Claude", () => Task.FromResult("A\n"))
        {
            TurnReview = (_, _) => Task.FromResult(true),
        };
        var document = new DiffDocument(vm, f.Shell.EditorFont, f.Shell.DiffServices);
        await vm.LoadAsync();
        f.Shell.Layout.OpenDocument(document, focus: true);
        await ShellFixture.PumpUntil(() => f.Window.GetVisualDescendants().OfType<DiffView>().Any());
        Assert.Contains(f.Window.GetVisualDescendants().OfType<DiffStagingMargin>(), m => m.IsEffectivelyVisible);
    }
}
