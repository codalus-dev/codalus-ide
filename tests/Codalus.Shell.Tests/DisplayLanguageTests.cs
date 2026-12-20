using Avalonia.Controls;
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

    /// <summary>Add New Item's subtitle ("Adds to App") was an English format in its view (the QA pass, in German).</summary>
    [AvaloniaFact]
    public async Task Add_new_items_subtitle_says_where_the_item_goes_in_the_display_language()
    {
        var f = ShellFixture.Create();
        await using var _ = f;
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
        }
        finally
        {
            Localizer.Load("en", ShellHost.Catalog);
        }
    }
}

[CollectionDefinition(DisplayLanguageTests.Name, DisableParallelization = true)]
public sealed class DisplayLanguageTestsAlone;
