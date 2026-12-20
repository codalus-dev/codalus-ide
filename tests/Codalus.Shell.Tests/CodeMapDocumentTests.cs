using Avalonia;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Codalus.Shell.Controls;
using Codalus.Shell.Views;
using Codalus.Workbench.CodeMaps;

namespace Codalus.Shell.Tests;

/// <summary>Code maps (M78a, ADR 0142): <c>.dgml</c> documents, generated and expanded from a language host.</summary>
public sealed class CodeMapDocumentTests
{
    private static readonly string[] s_relations = ["calls", "callers", "base", "derived", "references", "fields", "members", "containingType"];

    /// <summary>A language host that answers from a fixed solution: App.Web uses App.Core, both use System.Runtime.</summary>
    private sealed class StandInHost : ICodeMapHost
    {
        public List<string> Requests { get; } = [];

        public bool Running { get; set; } = true;

        public MapNode? Opened { get; private set; }

        public Task<CodeMapAnswer?> RequestAsync(string request, string? nodeId, string? relation, IReadOnlyList<CodeMapPosition>? positions, CancellationToken cancellationToken)
        {
            Requests.Add(request + (nodeId is null ? "" : " " + nodeId) + (relation is null ? "" : " " + relation));
            if (!Running)
            {
                return Task.FromResult<CodeMapAnswer?>(null);
            }

            return Task.FromResult<CodeMapAnswer?>(request switch
            {
                "solution" => new CodeMapAnswer(
                    [Assembly("App.Core"), Assembly("App.Web"), new MapNode("System.Runtime", "System.Runtime", "Assembly") { External = true }],
                    [
                        new MapLink("App.Web", ["App.Core"], "References", 3),
                        new MapLink("App.Web", ["App.Core"], "Calls", 2),
                        new MapLink("App.Core", ["System.Runtime"], "References", 1),
                        new MapLink("App.Web", ["System.Runtime"], "References", 1),
                    ]),
                "expand" when nodeId == "App.Core" => new CodeMapAnswer(
                    [new MapNode("App.Core|N:App.Core", "App.Core", "Namespace") { Parent = "App.Core", HasChildren = true }],
                    [new MapLink("App.Core|N:App.Core", ["System.Runtime"], "References", 1)]),
                "expand" when nodeId == "App.Core|N:App.Core" => new CodeMapAnswer(
                    [Type("App.Core|T:App.Core.Customer", "Customer"), Type("App.Core|T:App.Core.Order", "Order")],
                    [new MapLink("App.Core|T:App.Core.Order", ["App.Core", "App.Core|N:App.Core", "App.Core|T:App.Core.Customer"], "References", 2)]),
                "expand" when nodeId == "App.Web" => new CodeMapAnswer(
                    [new MapNode("App.Web|N:App.Web", "App.Web", "Namespace") { Parent = "App.Web", HasChildren = false }],
                    [new MapLink("App.Web|N:App.Web", ["App.Core", "App.Core|N:App.Core", "App.Core|T:App.Core.Order"], "Calls", 3)]),
                "related" when relation == "derived" => new CodeMapAnswer(
                    [
                        new MapNode("App.Core", "App.Core", "Assembly") { HasChildren = true },
                        new MapNode("App.Core|N:App.Core", "App.Core", "Namespace") { Parent = "App.Core", HasChildren = true },
                        Type("App.Core|T:App.Core.VipCustomer", "VipCustomer"),
                    ],
                    [new MapLink("App.Core|T:App.Core.VipCustomer", ["App.Core", "App.Core|N:App.Core", "App.Core|T:App.Core.Customer"], "InheritsFrom", 1)]),
                _ => new CodeMapAnswer([], []),
            });
        }

        public Task<LayoutResult?> LayoutAsync(LayoutRequest request, CancellationToken cancellationToken) => Task.FromResult<LayoutResult?>(null);

        public void OpenDeclaration(MapNode node) => Opened = node;

        private static MapNode Assembly(string name) => new(name, name, "Assembly") { HasChildren = true };

        private static MapNode Type(string id, string name) => new(id, name, "Class")
        {
            Parent = "App.Core|N:App.Core",
            HasChildren = true,
            Uri = "file:///src/App.Core/" + name + ".cs",
            Line = 4,
            Character = 17,
        };
    }

    [AvaloniaFact]
    public async Task A_map_generated_for_the_solution_expands_shows_related_types_and_saves_as_dgml()
    {
        await using var f = ShellFixture.Create();
        var host = new StandInHost();
        var savedAs = Path.Combine(f.UserData, "maps", "Solution.dgml");
        Directory.CreateDirectory(Path.GetDirectoryName(savedAs)!);
        var document = new CodeMapDocument(null, host, _ => Task.FromResult<string?>(savedAs));
        var savedPaths = new List<string>();
        document.SavedAs += (_, saved) => savedPaths.Add(saved);
        f.Shell.Layout.OpenDocument(document, focus: true);
        Assert.True(document.IsMapEmpty);

        // The solution's assemblies, the external one in a collapsed Externals group that its links end at.
        await document.GenerateForSolutionAsync();
        Assert.Equal([CodeMap.ExternalsId, "App.Core", "App.Web"], document.NodeVisuals.Select(n => n.Id).Order(StringComparer.Ordinal));
        // One line for the pair (QA of M78a: a line for each category bunched up), in the color of the larger.
        var webToCore = Assert.Single(document.LinkVisuals, l => l is { Source: "App.Web", Target: "App.Core" });
        Assert.Equal(("References", 5), (webToCore.Category, webToCore.Count));
        Assert.Equal([("References", 3), ("Calls", 2)], webToCore.Categories);
        Assert.Contains(document.LinkVisuals, l => l is { Source: "App.Core", Target: CodeMap.ExternalsId });
        Assert.All(document.NodeVisuals, n => Assert.NotEqual(default, n.Box));
        Assert.True(document.IsModified);
        Assert.Equal(["References", "Calls"], document.Legend.Select(l => l.Category));

        // Expanding App.Core asks for its children once; App.Web's link now ends at App.Core's namespace, still collapsed.
        await document.ToggleAsync("App.Core");
        await document.ToggleAsync("App.Core|N:App.Core");
        Assert.Equal(["solution", "expand App.Core", "expand App.Core|N:App.Core"], host.Requests);
        Assert.Contains(document.NodeVisuals, n => n is { Id: "App.Core", IsOpenGroup: true });
        Assert.Contains(document.LinkVisuals, l => l is { Source: "App.Core|T:App.Core.Order", Target: "App.Core|T:App.Core.Customer", Count: 2 });
        await document.ToggleAsync("App.Web");
        Assert.Contains(document.LinkVisuals, l => l is { Source: "App.Web|N:App.Web", Target: "App.Core|T:App.Core.Order", Category: "Calls" });
        Assert.Equal(["References", "Calls"], document.Legend.Select(l => l.Category));

        // A group's box holds its children's.
        var core = document.NodeVisuals.Single(n => n.Id == "App.Core").Box;
        var customer = document.NodeVisuals.Single(n => n.Id == "App.Core|T:App.Core.Customer").Box;
        Assert.True(core.Contains(customer), $"{customer} is outside {core}");

        // Hiding a category hides its links.
        document.Legend.Single(l => l.Category == "Calls").IsVisible = false;
        await ShellFixture.PumpUntil(() => document.LinkVisuals.All(l => l.Category != "Calls"));

        // Collapsing again needs no request: the links go back to the collapsed group.
        await document.ToggleAsync("App.Core|N:App.Core");
        Assert.Equal(4, host.Requests.Count);
        Assert.DoesNotContain(document.NodeVisuals, n => n.Id == "App.Core|T:App.Core.Customer");
        await document.ToggleAsync("App.Core|N:App.Core");
        Assert.Equal(4, host.Requests.Count);

        // Derived types of Customer; Go To Code opens a type's declaration.
        // Show Related is grayed out with nothing (or an external assembly) selected, as each of its items is.
        document.SelectedId = null;
        Assert.False(document.CanShowRelated);
        document.SelectedId = CodeMap.ExternalsId;
        Assert.False(document.CanShowRelated);
        document.SelectedId = "App.Core|T:App.Core.Customer";
        Assert.True(document.CanShowRelated);
        document.RelatedCommand.Execute("derived");
        await ShellFixture.PumpUntil(() => document.NodeVisuals.Any(n => n.Id == "App.Core|T:App.Core.VipCustomer"));
        Assert.Contains(document.LinkVisuals, l => l is { Source: "App.Core|T:App.Core.VipCustomer", Target: "App.Core|T:App.Core.Customer", Category: "InheritsFrom" });
        document.GoToCodeCommand.Execute(null);
        Assert.Equal(("App.Core|T:App.Core.Customer", 4, 17), (host.Opened?.Id, host.Opened?.Line, host.Opened?.Character));

        // Removing a type takes its links with it.
        document.RemoveCommand.Execute(null);
        await ShellFixture.PumpUntil(() => document.NodeVisuals.All(n => n.Id != "App.Core|T:App.Core.Customer"));
        Assert.DoesNotContain(document.LinkVisuals, l => l.Target == "App.Core|T:App.Core.Customer" || l.Source == "App.Core|T:App.Core.Customer");

        // Saved with File > Save (it was grayed out for a code map): an untitled map takes the picked name, and the
        // file reads back as the same map.
        Assert.True(f.Shell.Workbench.Commands.IsEnabled("file.save"));
        await f.ExecuteAsync("file.save");
        Assert.False(document.IsModified);
        Assert.Equal("Solution.dgml", document.Title);
        Assert.Equal(CodeMapDocument.IdFor(savedAs), document.Id);
        Assert.Equal([savedAs], savedPaths);
        var graph = DgmlGraph.Parse(await File.ReadAllTextAsync(savedAs, TestContext.Current.CancellationToken));
        Assert.Contains(graph.Nodes, n => n is { Id: "App.Core", Group: "Expanded" });
        Assert.Contains(graph.Nodes, n => n is { Id: CodeMap.ExternalsId, Group: "Collapsed" });
        // The hidden category is still saved: hiding is a view of the map, not an edit.
        Assert.Contains(graph.Links, l => l is { Source: "App.Web|N:App.Web", Target: "App.Core|T:App.Core.Order", Category: "Calls", Weight: 3 });
        Assert.DoesNotContain(graph.Nodes, n => n.Id == "App.Core|T:App.Core.Customer");

        // Refresh asks for the shown groups' links again, the Externals group through the solution's answer.
        await document.ToggleAsync(CodeMap.ExternalsId);
        Assert.Contains(document.NodeVisuals, n => n.Id == "System.Runtime");
        host.Requests.Clear();
        document.RefreshCommand.Execute(null);
        await ShellFixture.PumpUntil(() => host.Requests.Count >= 3 && !document.IsBusy);
        Assert.DoesNotContain(host.Requests, r => r.Contains(CodeMap.ExternalsId, StringComparison.Ordinal));
        Assert.Contains("solution", host.Requests);

        // Show on Code Map where the host finds nothing says so, and leaves the map as it was (QA of M78a: nothing
        // happened at all).
        var before = document.Map.Nodes.Count;
        await document.ShowAsync([new CodeMapPosition("file:///work/Empty.cs", 0, 0)]);
        Assert.Equal(before, document.Map.Nodes.Count);
        Assert.Contains("No type or member", document.Status, StringComparison.Ordinal);
    }

    [Fact]
    public void Show_Related_offers_what_fits_the_node()
    {
        // QA of M78a: a constructor offered Fields, Members and Derived Types.
        var constructor = new MapNode("Lib|M:Lib.Circle.#ctor(System.Double)", "Circle(double)", "Constructor") { Parent = "Lib|T:Lib.Circle" };
        Assert.Equal(["calls", "callers", "references", "containingType"], Relations(constructor));
        var type = new MapNode("Lib|T:Lib.Circle", "Circle", "Class") { Parent = "Lib|N:Lib" };
        Assert.Equal(["calls", "base", "derived", "references", "fields", "members"], Relations(type));
        var nested = new MapNode("Lib|T:Lib.Circle.Part", "Part", "Struct") { Parent = "Lib|T:Lib.Circle" };
        Assert.Contains("containingType", Relations(nested));
        var method = new MapNode("Lib|M:Lib.Shape.Area", "Area()", "Method") { Parent = "Lib|T:Lib.Shape" };
        Assert.Equal(["calls", "callers", "base", "derived", "references", "containingType"], Relations(method));
        Assert.Empty(Relations(new MapNode("Lib|N:Lib", "Lib", "Namespace") { Parent = "Lib" }));
        Assert.Empty(Relations(new MapNode("Lib", "Lib", "Assembly")));

        static List<string> Relations(MapNode node) =>
            [.. s_relations.Where(r => CodeMapDocument.CanRelate(node, r))];
    }

    [AvaloniaFact]
    public async Task Without_a_language_host_a_map_says_what_it_needs()
    {
        await using var f = ShellFixture.Create();
        var host = new StandInHost { Running = false };
        var document = new CodeMapDocument(null, host, _ => Task.FromResult<string?>(null));
        f.Shell.Layout.OpenDocument(document, focus: true);

        await document.GenerateForSolutionAsync();
        Assert.True(document.HasError);
        Assert.Contains("language service", document.Error, StringComparison.Ordinal);
        Assert.True(document.IsMapEmpty);
        Assert.False(document.IsBusy);

        // A cancelled Save As leaves the map open and unsaved.
        document.IsModified = true;
        await f.Shell.SaveActiveDocumentAsync();
        Assert.True(document.IsModified);
        Assert.False(document.HasError && document.Error!.Contains("cancel", StringComparison.OrdinalIgnoreCase));
        Assert.Same(document, f.Shell.Layout.ActiveDocument);

        // Generate Code Map for Solution without a solution says to open one.
        await f.Shell.GenerateCodeMapForSolutionAsync();
        Assert.Contains("Open a solution", f.Shell.StatusBar.Message, StringComparison.Ordinal);

        // Saving an untitled map starts in the solution's folder (it started wherever the IDE was run from).
        Assert.Null(f.Shell.CodeMapFolder);
        var solution = f.CopySample("BuildAndRun");
        f.Shell.Trust.Trust(Path.GetDirectoryName(solution)!);
        await f.Shell.OpenSolutionAsync(Path.Combine(solution, "BuildAndRun.slnx"));
        await ShellFixture.PumpUntil(() => f.Shell.Solutions.Solution is not null);
        Assert.Equal(Path.GetFullPath(solution).TrimEnd(Path.DirectorySeparatorChar), Path.GetFullPath(f.Shell.CodeMapFolder!).TrimEnd(Path.DirectorySeparatorChar));

        // Saved there, it joins Solution Items, so Solution Explorer shows it (there was no way back to it); under a
        // project's folder the project shows it already, and the solution isn't touched.
        var map = Path.Combine(solution, "Architecture.dgml");
        await File.WriteAllTextAsync(map, "<DirectedGraph xmlns=\"http://schemas.microsoft.com/vs/2009/dgml\" />", TestContext.Current.CancellationToken);
        await f.Shell.AddCodeMapToSolutionAsync(map);
        await ShellFixture.PumpUntil(() => f.Shell.Solutions.Solution!.Folders.Any(folder => folder.Id == "/Solution Items/" && folder.Files.Any(file => string.Equals(Path.GetFullPath(file), Path.GetFullPath(map), StringComparison.Ordinal))), 60);
        var slnx = Path.Combine(solution, "BuildAndRun.slnx");
        var before = await File.ReadAllTextAsync(slnx, TestContext.Current.CancellationToken);
        await ShellFixture.PumpUntil(() => f.Shell.Solutions.Projects.Count > 0, 60);
        var inProject = Path.Combine(Path.GetDirectoryName(f.Shell.Solutions.Projects.Values.First().Path)!, "Project.dgml");
        await f.Shell.AddCodeMapToSolutionAsync(inProject);
        Assert.Equal(before, await File.ReadAllTextAsync(slnx, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void In_high_contrast_each_link_category_has_its_own_dashes()
    {
        // QA of M78a: a high-contrast theme draws every link in its foreground, and the legend's swatches were plain
        // bars, so References, Calls, Implements and Inherits From looked the same.
        string[] categories = ["References", "Calls", "Implements", "InheritsFrom", "Contains"];
        var patterns = categories.Select(c => string.Join(",", GraphCanvas.CategoryDashes(c, highContrast: true) ?? [])).ToList();
        Assert.Equal(categories.Length, patterns.Distinct(StringComparer.Ordinal).Count());

        // Other themes tell them apart by color; Implements is dashed everywhere.
        Assert.Equal(["Implements"], categories.Where(c => GraphCanvas.CategoryDashes(c, highContrast: false) is not null));
    }

    [AvaloniaFact]
    public void The_keyboard_starts_at_the_top_left_node()
    {
        // Home picked the first node by id, Externals, at the bottom of the map.
        var canvas = new GraphCanvas();
        canvas.SetGraph(
            [
                new GraphNodeVisual("@Externals", "Externals", "folder", "Externals") { Box = new Rect(0, 200, 100, 28) },
                new GraphNodeVisual("Lib", "Lib", "assembly", "Assembly") { Box = new Rect(120, 100, 100, 28) },
                new GraphNodeVisual("App", "App", "assembly", "Assembly") { Box = new Rect(40, 0, 100, 28) },
            ],
            [],
            fit: false);
        canvas.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Home });
        Assert.Equal("App", canvas.SelectedNode?.Id);
        canvas.Select(null);
        canvas.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Down });
        Assert.Equal("App", canvas.SelectedNode?.Id);
    }

    [AvaloniaFact]
    public async Task A_dgml_file_opens_as_a_code_map_laid_out_where_it_was_and_keeps_what_it_does_not_read()
    {
        await using var f = ShellFixture.Create();
        var folder = Directory.CreateDirectory(Path.Combine(f.UserData, "dgml")).FullName;
        var path = Path.Combine(folder, "Classic.dgml");
        await File.WriteAllTextAsync(path, """
            <?xml version="1.0" encoding="utf-8"?>
            <DirectedGraph GraphDirection="LeftToRight" ZoomLevel="-1" xmlns="http://schemas.microsoft.com/vs/2009/dgml">
              <Nodes>
                <Node Id="Billing" Label="Billing" Group="Expanded" Bounds="0,0,300,140" />
                <Node Id="Invoice" Label="Invoice" Category="Class" Bounds="12,40,100,28" />
                <Node Id="Payment" Label="Payment" Category="Class" Bounds="180,40,100,28" />
                <Node Id="Ledger" Label="Ledger" Bounds="400,40,100,28" />
              </Nodes>
              <Links>
                <Link Source="Billing" Target="Invoice" Category="Contains" />
                <Link Source="Billing" Target="Payment" Category="Contains" />
                <Link Source="Invoice" Target="Payment" Category="Calls" />
                <Link Source="Payment" Target="Ledger" />
              </Links>
              <Categories>
                <Category Id="Contains" IsContainment="True" />
                <Category Id="Calls" Label="Calls" />
              </Categories>
              <Styles>
                <Style TargetType="Node" GroupLabel="Classes" ValueLabel="True">
                  <Condition Expression="HasCategory('Class')" />
                  <Setter Property="Background" Value="#FF1BA1E2" />
                </Style>
              </Styles>
            </DirectedGraph>
            """, TestContext.Current.CancellationToken);

        Assert.Null(await f.Shell.OpenFileAsync(path));
        var document = Assert.IsType<CodeMapDocument>(f.Shell.Layout.ActiveDocument);
        await ShellFixture.PumpUntil(() => document.NodeVisuals.Count == 4);
        Assert.False(document.IsModified);
        Assert.Equal("LeftToRight", document.Direction);
        Assert.Contains(document.NodeVisuals, n => n is { Id: "Billing", IsOpenGroup: true });
        Assert.Contains(document.LinkVisuals, l => l is { Source: "Invoice", Target: "Payment", Category: "Calls" });

        // Opening it again goes to the same tab.
        Assert.Null(await f.Shell.OpenFileAsync(path));
        Assert.Single(f.Shell.Layout.Documents.OfType<CodeMapDocument>());

        // Collapsed and saved: the group's link stands for its children's, and what the map doesn't use is kept.
        await document.ToggleAsync("Billing");
        Assert.Contains(document.LinkVisuals, l => l is { Source: "Billing", Target: "Ledger" });
        Assert.True(document.IsModified);
        await f.ExecuteAsync("file.save");
        var text = await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken);
        Assert.Contains("<Styles>", text, StringComparison.Ordinal);
        Assert.Contains("ZoomLevel=\"-1\"", text, StringComparison.Ordinal);
        var graph = DgmlGraph.Parse(text);
        Assert.Contains(graph.Nodes, n => n is { Id: "Billing", Group: "Collapsed" });
        Assert.Contains(graph.Nodes, n => n is { Id: "Invoice", Parent: "Billing" });

        // A file that isn't DGML says so instead of opening empty.
        var broken = Path.Combine(folder, "Broken.dgml");
        await File.WriteAllTextAsync(broken, "<Graph />", TestContext.Current.CancellationToken);
        Assert.Null(await f.Shell.OpenFileAsync(broken));
        var other = Assert.IsType<CodeMapDocument>(f.Shell.Layout.ActiveDocument);
        await ShellFixture.PumpUntil(() => other.HasError);
        Assert.Contains("couldn't be read as a code map", other.Error, StringComparison.Ordinal);
    }
}
