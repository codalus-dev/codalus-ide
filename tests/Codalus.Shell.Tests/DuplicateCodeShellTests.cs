using System.Text.Json;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Codalus.Shell.Controls;
using Codalus.Shell.ViewModels;
using Codalus.Shell.Views;

namespace Codalus.Shell.Tests;

/// <summary>Analyze → Find Duplicate Code (M86) with the real C# language service: the window, its options, comparing, Extract Method and the agents' tool.</summary>
public sealed class DuplicateCodeShellTests
{
    private static string Total(string name, string sum, string last) => $$"""

            public static decimal {{name}}(int[] prices)
            {
                decimal {{sum}} = 0;
                var count = 0;
                foreach (var price in prices)
                {
                    {{sum}} += price;
                    count++;
                }

                System.Console.WriteLine({{sum}});
                System.Console.WriteLine(count);
                return {{last}};
            }

        """;

    private static async Task<(ShellFixture Fixture, string Folder)> OpenAsync()
    {
        var f = ShellFixture.Create();
        var folder = f.CopySample("LanguageFeatures");
        await File.WriteAllTextAsync(Path.Combine(folder, "src", "Lib", "Orders.cs"), "namespace Lib;\n\npublic static class Orders\n{" + Total("Net", "sum", "sum") + Total("Gross", "total", "total * 2") + "}\n");
        await File.WriteAllTextAsync(Path.Combine(folder, "src", "App", "Cart_1.cs"), "namespace App;\n\npublic static class Cart_1\n{" + Total("Net", "sum", "sum") + "}\n");
        f.Shell.Trust.Trust(Path.GetDirectoryName(folder)!);
        await f.Shell.OpenSolutionAsync(Path.Combine(folder, "LanguageFeatures.slnx"));
        await ShellFixture.PumpUntil(() => f.Shell.Languages.Status(ShellHost.CSharpLanguageId) is { State: "ready", Projects: 2 }, seconds: 180);
        return (f, folder);
    }

    [AvaloniaFact]
    public async Task The_window_lists_the_groups_with_their_code_and_searches_again_when_an_option_changes()
    {
        var (f, _) = await OpenAsync();
        await using var fixture = f;
        var window = f.Shell.DuplicateCode;
        Assert.True(window.ShowsEmpty);

        await f.Shell.FindDuplicateCodeAsync(DuplicateCodeScope.Solution);
        Assert.True(f.Shell.Layout.IsVisible(DuplicateCodeViewModel.ToolWindowId));
        Assert.Null(window.Message);
        var group = Assert.Single(window.Rows, r => r.Place is null);
        Assert.Equal(["Cart_1.Net", "Orders.Net", "Orders.Gross"], window.Rows.Where(r => r.Place is not null).Select(r => r.Label));
        Assert.Contains("Orders.cs:", window.Rows[2].Detail, StringComparison.Ordinal);
        Assert.Same(group, window.Selected);
        Assert.Contains(window.Code, l => l.Text == "decimal sum = 0;" && l.Number == "7");
        Assert.Contains(window.Code, l => l.Text == "    sum += price;");

        // The view draws the code with its line numbers.
        await ShellFixture.PumpUntil(() => f.Window.GetVisualDescendants().OfType<DuplicateCodeView>().Any(v => v.GetVisualDescendants().OfType<CodeLine>().Any()));

        // Collapsing and searching the list.
        window.SetExpanded(group, false);
        Assert.Single(window.Rows);
        window.SetExpanded(window.Rows[0], true);
        window.FilterText = "nothing like this";
        Assert.True(window.ShowsEmpty);
        Assert.Equal("Nothing matches the search.", window.EmptyText);
        window.FilterText = string.Empty;

        // Larger copies only: searched again, none that large.
        window.MinimumStatements = 25;
        await ShellFixture.PumpUntil(() => !window.IsRunning && window.ShowsEmpty);
        Assert.Contains("25", window.EmptyText, StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public async Task A_selection_s_copies_open_and_compare_side_by_side()
    {
        var (f, folder) = await OpenAsync();
        await using var fixture = f;
        var document = await f.Shell.OpenFileAsync(Path.Combine(folder, "src", "App", "Cart_1.cs"));
        await ShellFixture.PumpUntil(() => document!.Controller is not null);
        var editor = document!.Controller!.Editor;
        editor.Select(editor.Text.IndexOf("decimal sum = 0", StringComparison.Ordinal), 60);

        await f.Shell.FindDuplicateCodeAsync(DuplicateCodeScope.Selection);
        var window = f.Shell.DuplicateCode;
        Assert.Contains("Cart_1.cs:7–", window.Summary, StringComparison.Ordinal);
        window.Selected = window.Rows.Single(r => r.Label == "Orders.Gross");
        await window.OpenSelectedAsync();
        await ShellFixture.PumpUntil(() => f.Shell.ActiveEditor?.Model.Path.EndsWith("Orders.cs", StringComparison.Ordinal) == true);

        await window.CompareAsync(window.Others.Single(p => p.Member == "Orders.Net"));
        var diff = Assert.IsType<DiffDocument>(f.Shell.Layout.ActiveDocument);
        Assert.Equal("Orders.Gross:22 ↔ Orders.Net:7", diff.Title);
        Assert.Contains("decimal total = 0;", diff.ViewModel.OldText, StringComparison.Ordinal);
        Assert.Contains("decimal sum = 0;", diff.ViewModel.NewText, StringComparison.Ordinal);

        await window.CompareAsync(window.Others.Single(p => p.Member == "Cart_1.Net"));
        diff = Assert.IsType<DiffDocument>(f.Shell.Layout.ActiveDocument);
        Assert.Equal(("Orders.cs", "Cart_1.cs"), (diff.ViewModel.OldSide.Name, diff.ViewModel.NewSide.Name));
    }

    [AvaloniaFact]
    public async Task Extract_Method_asks_for_a_name_previews_and_calls_the_method_at_the_type_s_places()
    {
        var (f, folder) = await OpenAsync();
        await using var fixture = f;
        var path = Path.Combine(folder, "src", "Lib", "Orders.cs");
        await f.Shell.FindDuplicateCodeAsync(DuplicateCodeScope.Solution);
        var window = f.Shell.DuplicateCode;
        window.Selected = window.Rows.Single(r => r.Label == "Orders.Gross");

        // The method of the same name is refused; another type's place is said to stay.
        var extracting = window.ExtractAsync();
        await ShellFixture.PumpUntil(() => f.Shell.Dialogs.IsOpen, seconds: 60);
        Assert.Contains("called in 2 of the 3 places", f.Shell.Dialogs.Message, StringComparison.Ordinal);
        f.Shell.Dialogs.InputText = "Net";
        Press("Preview Changes");
        await ShellFixture.PumpUntil(() => f.Shell.Dialogs.IsOpen && f.Shell.Dialogs.Message.Contains("already has a member called Net", StringComparison.Ordinal), seconds: 60);
        f.Shell.Dialogs.InputText = "Sum";
        Press("Preview Changes");
        await ShellFixture.PumpUntil(() => f.Shell.Dialogs.IsOpen && f.Shell.Dialogs.Buttons.Any(b => b.Label == "Apply"), seconds: 60);
        Press("Apply");
        await extracting;

        // The file was opened for it, so Undo takes the change back.
        var document = f.Shell.ActiveEditor!;
        Assert.Equal(path, document.Model.Path);
        Assert.True(document.Model.Text.UndoStack.CanUndo);
        var text = document.Model.Text.Text;
        Assert.Contains("return Sum(prices);", text, StringComparison.Ordinal);
        Assert.Contains("decimal total = Sum(prices);", text, StringComparison.Ordinal);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(text, "decimal Sum\\("));

        // It searched again: the method that is left, and the other type's copy.
        Assert.Equal(["Cart_1.Net", "Orders.Sum"], window.Rows.Where(r => r.Place is not null).Select(r => r.Label));

        // Edited since: it says so instead of changing the wrong lines.
        document.Model.Text.Insert(0, "// a line more\n");
        extracting = window.ExtractAsync();
        await ShellFixture.PumpUntil(() => f.Shell.Dialogs.IsOpen);
        Assert.Contains("Orders.cs changed since the search", f.Shell.Dialogs.Message, StringComparison.Ordinal);
        Press("OK");
        await extracting;

        void Press(string label) => f.Shell.Dialogs.Buttons.Single(b => b.Label == label).Command.Execute(null);
    }

    [AvaloniaFact]
    public async Task Agents_get_the_groups_as_text_without_the_excluded_files()
    {
        var (f, folder) = await OpenAsync();
        await using var fixture = f;
        async Task<string> FindAsync(string json) => (await f.Shell.IdeToolAsync("find_duplicate_code", JsonElement.Parse(json), "Claude", CancellationToken.None)).Text;

        Assert.StartsWith("Groups of duplicate code: 1", await FindAsync("{}"), StringComparison.Ordinal);
        var lines = await FindAsync("""{"path":"src/App/Cart_1.cs","line":7,"endLine":9}""");
        Assert.Contains("the same but for names or values:", lines, StringComparison.Ordinal);
        Assert.Contains("  src/App/Cart_1.cs:7-17 Cart_1.Net", lines, StringComparison.Ordinal);
        Assert.Contains("  src/Lib/Orders.cs:", lines, StringComparison.Ordinal);
        Assert.StartsWith("No duplicate code", await FindAsync("""{"path":"src/App/Cart_1.cs"}"""), StringComparison.Ordinal);

        await File.WriteAllTextAsync(Path.Combine(folder, ".codalusignore"), "src/Lib/Orders.cs\n");
        Assert.StartsWith("No duplicate code", await FindAsync("{}"), StringComparison.Ordinal);
    }
}
