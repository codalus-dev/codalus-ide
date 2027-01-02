using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Codalus.Shell.Docking;
using Codalus.Shell.Views;
using Codalus.Workbench.Localization;

namespace Codalus.Shell.Tests;

/// <summary>
/// Text the shell takes from a library and shows as its own follows the display language. Each test loads the
/// pseudo-language for the whole process, so they run alone and load English again after.
/// </summary>
[Collection(DisplayLanguageTests.Name)]
public sealed class DisplayLanguageTests
{
    public const string Name = "Tests that load a display language";

    /// <summary>Dock's placeholder for an empty document area was its own English (the QA pass, in qps-ploc).</summary>
    [Fact]
    public void An_empty_document_group_says_so_in_the_display_language()
    {
        try
        {
            Localizer.Load(Localizer.PseudoLocale, ShellHost.Catalog);
            var factory = new ShellDockFactory();
            var documents = factory.CreateDocumentDock();
            factory.InitDockable(documents, null);
            Assert.Equal(Localizer.Pseudo("No documents open"), documents.EmptyContent);
        }
        finally
        {
            Localizer.Load("en", ShellHost.Catalog);
        }
    }

    /// <summary>
    /// A missing Helm or kubectl was reported in English whatever the display language (the M79b QA pass, in German):
    /// the Kubernetes services' messages come from the catalog too.
    /// </summary>
    [Fact]
    public async Task A_missing_kubernetes_tool_is_reported_in_the_display_language()
    {
        var ct = TestContext.Current.CancellationToken;
        try
        {
            Localizer.Load(Localizer.PseudoLocale, ShellHost.Catalog);
            var kubectl = await Assert.ThrowsAsync<Codalus.Workbench.Kubernetes.KubectlException>(
                () => new Codalus.Workbench.Kubernetes.Kubectl(["codalus-no-such-kubectl"]).ConfigAsync(ct));
            var helm = Codalus.Workbench.Kubernetes.KubeRender.Helm("codalus-no-such-helm");
            var expected = Localizer.Format("msg.kubernetes.toolNotFound", "{0} wasn't found ({1}). Install {0} and make sure it is on the search path, or set '{2}'.", "kubectl", "\u0001", "kubernetes.kubectl");
            Assert.StartsWith(expected[..expected.IndexOf('\u0001', StringComparison.Ordinal)], kubectl.Message, StringComparison.Ordinal);
            Assert.DoesNotContain("Install", kubectl.Message, StringComparison.Ordinal);
            Assert.Equal("Helm", helm.Name);
            Assert.Equal("kubernetes.helm", helm.Setting);
        }
        finally
        {
            Localizer.Load("en", ShellHost.Catalog);
        }
    }

    /// <summary>
    /// Add New Item's subtitle ("Adds to App") was an English format in its view, and its title, longer in another
    /// language, ran under the search box beside it in a narrow window (the QA pass, in German at 200 %).
    /// </summary>
    [AvaloniaFact]
    public async Task Add_new_items_header_says_where_the_item_goes_in_the_display_language_and_fits()
    {
        var f = ShellFixture.Create();
        await using var _ = f;
        f.Window.Width = 800;
        f.Window.Height = 500;
        var folder = f.CopySample("SharedProjects");
        f.Shell.Trust.Trust(Path.GetDirectoryName(folder)!);
        await f.Shell.OpenSolutionAsync(Path.Combine(folder, "SharedProjects.slnx"));
        await ShellFixture.PumpUntil(() => f.Shell.Solutions.Projects.Count == 2 && f.Shell.Solutions.Progress is { Completed: true }, seconds: 300);
        try
        {
            Localizer.Load(Localizer.PseudoLocale, ShellHost.Catalog);
            Assert.NotNull(f.Shell.OpenAddNewItem(Path.Combine(folder, "App", "App.csproj")));
            TextBlock? subtitle = null;
            await ShellFixture.PumpUntil(() => (subtitle = f.Window.GetVisualDescendants().OfType<AddNewItemView>().SelectMany(v => v.GetVisualDescendants()).OfType<TextBlock>().FirstOrDefault(t => t.Name == "AddsToText")) is { Text.Length: > 0 });
            var text = subtitle!.Text!;
            Assert.True(text.StartsWith('[') && text.Contains("App", StringComparison.Ordinal) && !text.Contains("Adds to", StringComparison.Ordinal), $"The subtitle isn't in the display language: {text}");

            // The title and the subtitle end before the search box, trimmed where they're longer than their room.
            var view = f.Window.GetVisualDescendants().OfType<AddNewItemView>().Single();
            var search = view.GetVisualDescendants().OfType<TextBox>().Single(t => t.Name == "SearchBox");
            var searchLeft = search.TranslatePoint(default, view)!.Value.X;
            foreach (var name in (string[])["TitleText", "AddsToText"])
            {
                var block = view.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Name == name);
                var ink = Math.Min(block.TextLayout.WidthIncludingTrailingWhitespace, block.TextTrimming == TextTrimming.None ? double.MaxValue : block.Bounds.Width);
                var right = block.TranslatePoint(default, view)!.Value.X + ink;
                Assert.True(right <= searchLeft, $"{name} ({block.Text}) runs to {right} px, under the search box at {searchLeft} px.");
            }
        }
        finally
        {
            Localizer.Load("en", ShellHost.Catalog);
        }
    }

    /// <summary>
    /// A binding's format comes from the catalogue too (StringFormat={l:T key}): External Tools' "Command: {0}" was
    /// English in every language, as were 27 other formats of the views.
    /// </summary>
    [AvaloniaFact]
    public async Task A_bindings_format_is_in_the_display_language()
    {
        var f = ShellFixture.Create();
        await using var _ = f;
        try
        {
            Localizer.Load(Localizer.PseudoLocale, ShellHost.Catalog);
            var tools = f.Shell.OpenExternalTools();
            tools.Add();
            var id = tools.Selected!.CommandId;
            TextBlock? line = null;
            await ShellFixture.PumpUntil(() => (line = f.Window.GetVisualDescendants().OfType<ExternalToolsView>().SelectMany(v => v.GetVisualDescendants()).OfType<TextBlock>()
                .FirstOrDefault(t => t.Text?.Contains(id, StringComparison.Ordinal) == true)) is not null);
            var text = line!.Text!;
            Assert.True(text.StartsWith('[') && !text.Contains("Command:", StringComparison.Ordinal), $"The format isn't in the display language: {text}");

            // A new tool's title is in the display language and its id isn't, and its command shows under the window's
            // name there, which the window's hint tells users to search Keyboard Shortcuts for.
            Assert.StartsWith("[", tools.Selected.Title, StringComparison.Ordinal);
            Assert.Equal("externalTools.run.newtool", id);
            await f.Shell.SaveExternalToolsAsync([tools.Selected.Tool with { Command = "dotnet" }]);
            var command = f.Shell.Workbench.Commands.Find(id)!;
            Assert.Equal(Localizer.Get("externalTools.externalTools", "External Tools"), command.Category);
            Assert.StartsWith("[", command.Category, StringComparison.Ordinal);
        }
        finally
        {
            Localizer.Load("en", ShellHost.Catalog);
        }
    }

    /// <summary>
    /// The user guide names commands in English: a command keeps that name beside its translated one, for the palette and
    /// the other searches, a tool window's command too (its title is translated where the window registers).
    /// </summary>
    [Fact]
    public void Commands_and_tool_windows_keep_their_english_names()
    {
        try
        {
            Localizer.Load(Localizer.PseudoLocale, ShellHost.Catalog);
            var commands = new Codalus.Workbench.Commands.CommandRegistry(new Codalus.Workbench.Context.ContextKeyService());
            commands.Declare(new Codalus.Workbench.Commands.CommandDescriptor("git.continue", "Continue", Codalus.Workbench.Commands.ContributionSource.Shell) { Category = "Git" });
            var command = commands.Find("git.continue")!;
            Assert.StartsWith("[", command.DisplayTitle, StringComparison.Ordinal);
            Assert.Equal("Git: Continue", command.EnglishTitle);

            var windows = new Codalus.Workbench.ToolWindows.ToolWindowRegistry();
            windows.Register(new("taskList", "Task List", Codalus.Workbench.ToolWindows.ToolWindowLocation.Bottom, Codalus.Workbench.ToolWindows.ToolWindowKind.BuiltIn, Codalus.Workbench.Commands.ContributionSource.Shell));
            var window = windows.Find("taskList")!;
            Assert.Equal(("Task List", Localizer.Pseudo("Task List")), (window.EnglishTitle, window.Title));
            commands.Declare(new Codalus.Workbench.Commands.CommandDescriptor("workbench.view.taskList", window.Title, Codalus.Workbench.Commands.ContributionSource.Shell) { Category = "View", EnglishTitle = "View: " + window.EnglishTitle });
            Assert.Equal("View: Task List", commands.Find("workbench.view.taskList")!.EnglishTitle);
        }
        finally
        {
            Localizer.Load("en", ShellHost.Catalog);
        }
    }
}

[CollectionDefinition(DisplayLanguageTests.Name, DisableParallelization = true)]
public sealed class DisplayLanguageTestsAlone;
