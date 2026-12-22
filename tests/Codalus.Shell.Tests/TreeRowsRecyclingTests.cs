using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Codalus.Shell.ViewModels;
using Codalus.Shell.Views;

namespace Codalus.Shell.Tests;

/// <summary>
/// A tree's rows keep their controls as the list scrolls (<see cref="TreeRowItem.KeepRowControls"/>): Avalonia 12 takes a
/// row that scrolls out of view off the panel with its content and template cleared, and every row that came into view was
/// built from the template again. The Solution Explorer here, whose template the other trees' are like.
/// </summary>
public sealed class TreeRowsRecyclingTests
{
    [AvaloniaFact]
    public async Task A_row_that_comes_into_view_shows_its_item_in_the_controls_of_a_row_that_left()
    {
        await using var f = ShellFixture.Create();
        var folder = Path.Combine(f.UserData, "Plain");
        Directory.CreateDirectory(folder);
        for (var i = 0; i < 300; i++)
        {
            await File.WriteAllTextAsync(Path.Combine(folder, $"File{i:000}.txt"), "text\n", TestContext.Current.CancellationToken);
        }

        f.Shell.Trust.Trust(folder);
        await f.Shell.OpenFolderWorkspaceAsync(folder);
        var explorer = f.Shell.Explorer;
        await ShellFixture.PumpUntil(() => explorer.IsFolderView && explorer.Rows.Count > 300, seconds: 60, describe: () => $"{explorer.Rows.Count} rows");
        f.Shell.Layout.ShowToolWindow(SolutionExplorerViewModel.ToolWindowId, focus: false);
        await ShellFixture.PumpUntil(() => f.Window.GetVisualDescendants().OfType<SolutionExplorerView>().Any(v => v.IsEffectivelyVisible));
        var list = f.Window.GetVisualDescendants().OfType<SolutionExplorerView>().First(v => v.IsEffectivelyVisible).FindControl<TreeRowsList>("List")!;
        await ShellFixture.PumpUntil(() => list.GetRealizedContainers().Any());
        var rows = explorer.Rows.ToList();

        // What each row in view shows: its own item, in its controls.
        List<Control> Shown(string where)
        {
            var controls = new List<Control>();
            var realized = list.GetRealizedContainers().OfType<TreeRowItem>().ToList();
            Assert.NotEmpty(realized);
            foreach (var row in realized)
            {
                var item = Assert.IsType<ExplorerRowViewModel>(row.DataContext);
                var built = row.RowControls;
                Assert.True(built is not null, $"{where}: {item.Name} has no controls");
                Assert.Same(item, built.DataContext);
                Assert.True(built.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Inlines?.OfType<Avalonia.Controls.Documents.Run>().Any(r => r.Text == item.Name) == true), $"{where}: {item.Name}'s controls don't show its name");
                controls.Add(built);
            }

            return controls;
        }

        void Reveal(int index)
        {
            list.ScrollIntoView(rows[index]);
            Dispatcher.UIThread.RunJobs(DispatcherPriority.Render);
            Assert.NotNull(list.ContainerFromItem(rows[index]));
        }

        // Far away and back, twice: by then the list has every row it needs, in view or set aside.
        var built = new HashSet<Control>(Shown("at first"));
        foreach (var index in new[] { rows.Count - 1, 0, rows.Count / 2, 0 })
        {
            Reveal(index);
            built.UnionWith(Shown($"row {index}"));
        }

        // From here on no row's controls are built again: the rows that come into view take those of the rows that left.
        foreach (var index in new[] { rows.Count - 1, rows.Count / 3, 0, rows.Count / 2 })
        {
            Reveal(index);
            var shown = Shown($"row {index}, again");
            Assert.True(shown.All(built.Contains), $"row {index}: {shown.Count(c => !built.Contains(c))} of {shown.Count} rows in view were built again");
        }
    }
}
