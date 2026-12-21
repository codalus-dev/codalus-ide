namespace Codalus.DependencyValidation.Tests;

/// <summary>Each rule (M78b, ADR 0142) on a C# or Visual Basic project, against <see cref="Diagrams.Layered"/>.</summary>
public sealed class AnalyzerTests
{
    private const string Core = """
        namespace App.Core.Data
        {
            public class Repository
            {
                public Settings Settings { get; } = new Settings();
                public object Load() => new App.Core.Order();
            }
        }

        namespace App.Core
        {
            public class Order
            {
                public App.Core.Data.Repository Repository = new App.Core.Data.Repository();
                public string Read() => System.IO.File.ReadAllText("order.txt");
            }

            public class Settings { }

            public class Service
            {
                public Settings Settings = new Settings();
            }
        }

        namespace App.Core.Rules
        {
            public class Discount
            {
                public App.Core.Data.Repository Repository;
                public Order Order;
            }
        }

        namespace App.Core.Rules.Old
        {
            public class Legacy { }
        }
        """;

    [Fact]
    public async Task Code_that_uses_a_layer_the_diagram_doesnt_allow_is_reported_where_it_does()
    {
        var reports = await Run.AnalyzeAsync(Run.CSharp("App.Core", Core), ("Layers.layerdiagram", Diagrams.Layered));

        Assert.Equal(
        [
            // Data may not use Business: the creation of an Order (Settings is Data's, by its own link).
            "DV0001 6: 'App.Core.Data.Repository' (Data) uses 'App.Core.Order' (Business), and the layer diagram 'Layers.layerdiagram' has no dependency from Data to Business",
            // Business mustn't depend on System.IO.
            "DV1002 15: 'App.Core.Order' (Business) uses 'System.IO.File' in namespace 'System.IO', which layer Business must not depend on",
            // A namespace inside Rules' namespace is Rules' too: not a required one, and a forbidden one.
            "DV1001 37: 'App.Core.Rules.Old.Legacy' is in layer Rules, whose required namespaces (App.Core.Rules) don't include its namespace 'App.Core.Rules.Old'",
            "DV1003 37: 'App.Core.Rules.Old.Legacy' is in layer Rules, and its namespace 'App.Core.Rules.Old' is one the layer forbids",
        ], reports);
    }

    [Fact]
    public async Task Another_projects_code_is_checked_against_the_layers_of_what_it_uses()
    {
        var core = Run.CSharp("App.Core", Core);
        var ui = Run.CSharp("App.UI", """
            namespace App.UI
            {
                public class OrderPage
                {
                    public App.Core.Order Order = new App.Core.Order();
                    public App.Core.Data.Repository Repository;
                    public System.Collections.Generic.List<App.Core.Settings> Recent;

                    public object Load()
                    {
                        var repository = new App.Core.Data.Repository();
                        return repository.Load();
                    }
                }
            }
            """, Run.Reference(core));

        var reports = await Run.AnalyzeAsync(ui, ("Layers.layerdiagram", Diagrams.Layered));

        // UI may use Business, not Data: a field's type, a generic's type argument, and a local's: once for its line,
        // where `var` and `new` are both uses (QA, M78b), and once for the call on the next.
        Assert.Equal(
        [
            "DV0001 6: 'App.UI.OrderPage' (UI) uses 'App.Core.Data.Repository' (Data), and the layer diagram 'Layers.layerdiagram' has no dependency from UI to Data",
            "DV0001 7: 'App.UI.OrderPage' (UI) uses 'App.Core.Settings' (Data), and the layer diagram 'Layers.layerdiagram' has no dependency from UI to Data",
            "DV0001 11: 'App.UI.OrderPage' (UI) uses 'App.Core.Data.Repository' (Data), and the layer diagram 'Layers.layerdiagram' has no dependency from UI to Data",
            "DV0001 12: 'App.UI.OrderPage' (UI) uses 'App.Core.Data.Repository' (Data), and the layer diagram 'Layers.layerdiagram' has no dependency from UI to Data",
        ], reports);
    }

    [Fact]
    public async Task Visual_basic_code_is_checked_the_same_way()
    {
        var core = Run.VisualBasic("App.Core", """
            Namespace Global.App.Core.Data
                Public Class Repository
                    Public Function Load() As Object
                        Return New Global.App.Core.Order()
                    End Function
                End Class
            End Namespace

            Namespace Global.App.Core
                Public Class Order
                    Inherits Global.System.Object
                End Class
            End Namespace
            """);

        var reports = await Run.AnalyzeAsync(core, ("Layers.layerdiagram", Diagrams.Layered));

        // (Its project declares no App.Core.Rules: DV3001 says so.)
        Assert.Equal(["DV0001 4: 'App.Core.Data.Repository' (Data) uses 'App.Core.Order' (Business), and the layer diagram 'Layers.layerdiagram' has no dependency from Data to Business"], reports.Where(r => r.StartsWith("DV0001", StringComparison.Ordinal)));
        Assert.Contains("DV3001 1: Layer Rules links to 'App.Core.Rules', which can't be found in 'App.Core'", reports);
    }

    [Fact]
    public async Task A_bidirectional_dependency_allows_both_ways()
    {
        var diagram = Diagrams.Layered.Replace("""<dependencyFromLayerToLayer Id="d2" direction="Forward">""", """<dependencyFromLayerToLayer Id="d2" direction="Bidirectional">""");

        var reports = await Run.AnalyzeAsync(Run.CSharp("App.Core", Core), ("Layers.layerdiagram", diagram));

        Assert.DoesNotContain(reports, r => r.StartsWith("DV0001", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_project_with_the_package_and_no_diagram_says_so()
    {
        var reports = await Run.AnalyzeAsync(Run.CSharp("App.Core", Core));

        Assert.Equal(["DV2001 1: The project references Codalus.DependencyValidation but has no layer diagram: add one as an AdditionalFiles item, or remove the package"], reports);
    }

    [Fact]
    public async Task A_diagram_that_cant_be_read_and_links_to_code_that_isnt_there_are_reported_on_the_diagram()
    {
        var missing = Diagrams.Layered.Replace("Namespace=App.Core.Data)", "Namespace=App.Core.Storage)");

        var reports = await Run.AnalyzeAsync(Run.CSharp("App.Core", Core), ("Layers.layerdiagram", missing), ("Broken.layerdiagram", "<layerModel"));

        Assert.Contains("DV3001 1: Layer Data links to 'App.Core.Storage', which can't be found in 'App.Core'", reports);
        Assert.Contains(reports, r => r.StartsWith("DV9001 1: The layer diagram 'Broken.layerdiagram' couldn't be read: The layer diagram isn't valid XML", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Code_in_no_layer_isnt_checked()
    {
        var reports = await Run.AnalyzeAsync(
            Run.CSharp("Tools", "namespace Tools { public class Script { public object Run() => new System.IO.MemoryStream(); } }"),
            ("Layers.layerdiagram", Diagrams.Layered));

        Assert.Empty(reports);
    }
}
