using Codalus.Shell.Docking;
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
}

[CollectionDefinition(DisplayLanguageTests.Name, DisableParallelization = true)]
public sealed class DisplayLanguageTestsAlone;
