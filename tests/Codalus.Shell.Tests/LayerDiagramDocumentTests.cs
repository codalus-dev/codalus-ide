using Avalonia.Headless.XUnit;
using Codalus.DependencyValidation;
using Codalus.Projects.Protocol;
using Codalus.Shell.ViewModels;
using Codalus.Shell.Views;
using Codalus.Workbench.CodeMaps;

namespace Codalus.Shell.Tests;

/// <summary>Layer diagrams (M78b, ADR 0142): <c>.layerdiagram</c> documents, validated by the language host.</summary>
public sealed class LayerDiagramDocumentTests
{
    /// <summary>A language host that answers Validate and Generate Dependencies from what the test says.</summary>
    private sealed class StandInHost : ILayerDiagramHost
    {
        public List<string> Requests { get; } = [];

        public bool Running { get; set; } = true;

        public Func<LayerDiagram, LayerValidationAnswer> Answer { get; set; } = _ => new LayerValidationAnswer([], [], null);

        public (string Uri, int Line)? Opened { get; private set; }

        public Task<LayerValidationAnswer?> ValidateAsync(string diagram, string path, string mode, CancellationToken cancellationToken)
        {
            Requests.Add(mode);
            return Task.FromResult(Running ? Answer(LayerDiagram.Parse(diagram)) : null);
        }

        public Task<LayoutResult?> LayoutAsync(LayoutRequest request, CancellationToken cancellationToken) => Task.FromResult<LayoutResult?>(null);

        public void Open(string uri, int line, int character) => Opened = (uri, line);
    }

    [AvaloniaFact]
    public async Task Layers_are_added_linked_nested_and_given_dependencies_and_save_with_their_layout()
    {
        await using var f = ShellFixture.Create();
        var host = new StandInHost();
        var folder = Directory.CreateDirectory(Path.Combine(f.UserData, "layers")).FullName;
        var savedAs = Path.Combine(folder, "Architecture.layerdiagram");
        var document = new LayerDiagramDocument(null, host, _ => Task.FromResult<string?>(savedAs));
        f.Shell.Layout.OpenDocument(document, focus: true);
        await document.LoadAsync();
        Assert.True(document.IsDiagramEmpty);
        Assert.True(document.HasNoSelection);

        // Add Layer adds one beside the others, selected; names stay unique.
        var ui = document.AddLayer("UI");
        var business = document.AddLayer("Business");
        var data = document.AddLayer("Data");
        var rules = document.AddLayer("Business");
        Assert.Equal("Business2", rules.Name);
        Assert.Equal(rules.Id, document.SelectedId);
        Assert.Equal(4, document.NodeVisuals.Count);
        Assert.True(document.NodeVisuals.Single(n => n.Id == data.Id).Box.X > document.NodeVisuals.Single(n => n.Id == business.Id).Box.X);

        // Renamed and put inside Business: Business draws as a group around it.
        document.SelectedName = "Rules";
        Assert.Equal(["(the diagram)", "UI", "Business", "Data"], document.ParentChoices.Select(c => c.Name));
        document.SelectedParent = document.ParentChoices.Single(c => c.Name == "Business");
        await ShellFixture.PumpUntil(() => document.NodeVisuals.Any(n => n is { IsOpenGroup: true } && n.Id == business.Id));
        Assert.Equal([rules], business.Children);
        Assert.DoesNotContain(rules, document.Diagram.Layers);
        var group = document.NodeVisuals.Single(n => n.Id == business.Id).Box;
        Assert.True(group.Contains(document.NodeVisuals.Single(n => n.Id == rules.Id).Box));

        // A layer can't go inside itself or what's in it.
        document.SelectedId = business.Id;
        Assert.DoesNotContain(document.ParentChoices, c => c.Id == rules.Id || c.Id == business.Id);

        // Dependencies from the side pane: UI may use Business, Business may use Data both ways.
        document.SelectedId = ui.Id;
        document.SelectedTarget = document.TargetChoices.Single(c => c.Id == business.Id);
        document.AddDependencyCommand.Execute(null);
        Assert.Equal(["Business"], document.Dependencies.Select(d => d.Target));
        Assert.DoesNotContain(document.TargetChoices, c => c.Id == business.Id);
        document.SelectedId = business.Id;
        document.SelectedTarget = document.TargetChoices.Single(c => c.Id == data.Id);
        document.AddDependencyCommand.Execute(null);
        document.Dependencies.Single().BothWays = true;
        Assert.Contains(document.LinkVisuals, l => l is { Category: "Dependency" } && l.Source == ui.Id && l.Target == business.Id);
        Assert.Contains(document.LinkVisuals, l => l is { Category: "Bidirectional", BothWays: true } && l.Source == business.Id && l.Target == data.Id);

        // Links to code, from Add to Layer Diagram: to the selected layer, or to a new one named after it.
        document.AddLink(LayerReference.Create("App.Core.Data", "CodeSchema_Namespace", ArtifactId.ForNamespace("App.Core", "App.Core.Data")));
        Assert.Equal(["App.Core.Data"], business.References.Select(r => r.Name));
        Assert.Equal(["Namespace"], document.Links.Select(l => l.Kind));
        document.AddLink(LayerReference.Create("App.Core.Data", "CodeSchema_Namespace", ArtifactId.ForNamespace("App.Core", "App.Core.Data")));
        Assert.Single(business.References);
        Assert.Contains("already linked", document.Status, StringComparison.Ordinal);
        document.SelectedId = null;
        document.AddLink(LayerReference.Create("App.Web", "CodeSchema_Project", ArtifactId.ForAssembly("App.Web"), "App.Web/App.Web.csproj"));
        var web = Assert.Single(document.Diagram.Layers, l => l.Name == "App.Web");
        Assert.Equal(web.Id, document.SelectedId);

        // Namespace rules, semicolon-separated.
        document.SelectedId = data.Id;
        document.ForbiddenDependencies = "System.Web; System.Windows.Forms;";
        Assert.Equal(["System.Web", "System.Windows.Forms"], data.ForbiddenNamespaceDependencies);
        Assert.Equal("System.Web; System.Windows.Forms", document.ForbiddenDependencies);

        // Removing a layer takes the dependencies on it.
        document.SelectedId = web.Id;
        document.RemoveCommand.Execute(null);
        Assert.DoesNotContain(document.Diagram.AllLayers, l => l.Name == "App.Web");
        document.SelectedId = data.Id;
        document.RemoveCommand.Execute(null);
        Assert.Empty(business.Dependencies);
        Assert.DoesNotContain(document.LinkVisuals, l => l.Target == data.Id || l.Source == data.Id);

        // Saved with File > Save: the diagram and its layout, read back as they were.
        Assert.True(document.IsModified);
        await f.ExecuteAsync("file.save");
        Assert.False(document.IsModified);
        Assert.Equal("Architecture.layerdiagram", document.Title);
        var saved = LayerDiagram.Parse(await File.ReadAllTextAsync(savedAs, TestContext.Current.CancellationToken));
        Assert.Equal(["UI", "Business"], saved.Layers.Select(l => l.Name));
        Assert.Equal(["Rules"], saved.Find(business.Id)!.Children.Select(l => l.Name));
        Assert.Equal(business.Id, Assert.Single(saved.Find(ui.Id)!.Dependencies).Target);
        var layout = LayerDiagramLayout.Parse(await File.ReadAllTextAsync(savedAs + ".layout", TestContext.Current.CancellationToken));
        Assert.Equal(3, layout.Boxes.Count);
        Assert.Equal(document.Layout.Boxes[ui.Id].X, layout.Boxes[ui.Id].X, 3);

        // Opened again from the file: the layers where they were, nothing changed.
        Assert.Null(await f.Shell.OpenFileAsync(savedAs));
        Assert.Same(document, f.Shell.Layout.ActiveDocument);
        f.Shell.Layout.CloseDocument(document);
        Assert.Null(await f.Shell.OpenFileAsync(savedAs));
        var reopened = Assert.IsType<LayerDiagramDocument>(f.Shell.Layout.ActiveDocument);
        await ShellFixture.PumpUntil(() => reopened.NodeVisuals.Count == 3);
        Assert.False(reopened.IsModified);
        Assert.Equal(layout.Boxes[ui.Id].Y, reopened.NodeVisuals.Single(n => n.Id == ui.Id).Box.Y, 3);
    }

    [AvaloniaFact]
    public async Task Validate_lists_what_breaks_the_diagram_and_draws_it_red_and_generate_adds_the_dependencies_the_code_has()
    {
        await using var f = ShellFixture.Create();
        var host = new StandInHost();
        var document = new LayerDiagramDocument(null, host, _ => Task.FromResult<string?>(null));
        f.Shell.Layout.OpenDocument(document, focus: true);
        var ui = document.AddLayer("UI");
        var data = document.AddLayer("Data");
        host.Answer = d =>
        {
            // What the host was sent is the diagram as it is now, saved or not.
            Assert.Equal(["UI", "Data"], d.Layers.Select(l => l.Name));
            return new LayerValidationAnswer(
                [
                    new LayerViolationItem("DV0001", "'Form1' (UI) uses 'Db' (Data)", "file:///src/App.UI/Form1.cs", 11, 8, [ui.Id], [data.Id]),
                    new LayerViolationItem("DV0001", "'Form2' (UI) uses 'Db' (Data)", "file:///src/App.UI/Form2.cs", 3, 4, [ui.Id], [data.Id]),
                ],
                [new LayerDependencyItem(ui.Id, data.Id, 2)],
                null);
        };

        await document.ValidateAsync();
        Assert.Equal(["validate"], host.Requests);
        Assert.Equal("2 problems found.", document.Results);
        Assert.Equal(["Form1.cs (12)", "Form2.cs (4)"], document.Violations.Select(v => v.Where));
        Assert.Equal("UI → Data", document.Violations[0].Layers);
        var red = Assert.Single(document.LinkVisuals, l => l.Category == "Violation");
        Assert.Equal((ui.Id, data.Id, 2), (red.Source, red.Target, red.Count));
        Assert.True(document.NodeVisuals.Single(n => n.Id == ui.Id).Problem);
        Assert.False(document.NodeVisuals.Single(n => n.Id == data.Id).Problem);

        // Double-clicking a result opens its code.
        document.OpenViolationCommand.Execute(document.Violations[1]);
        Assert.Equal(("file:///src/App.UI/Form2.cs", 3), host.Opened);

        // Generate Dependencies draws the one the code has; again, it adds nothing.
        await document.GenerateDependenciesAsync();
        Assert.Equal(data.Id, Assert.Single(ui.Dependencies).Target);
        Assert.Equal("1 dependency was added.", document.Status);
        var dependency = Assert.Single(document.LinkVisuals, l => l.Category == "Dependency");
        Assert.Equal(2, dependency.Count);
        await document.GenerateDependenciesAsync();
        Assert.Single(ui.Dependencies);
        Assert.Equal("The diagram already shows every dependency the code has.", document.Status);

        // A clean validation says so.
        host.Answer = _ => new LayerValidationAnswer([], [], null);
        await document.ValidateAsync();
        Assert.Equal("The code follows the layer diagram.", document.Results);
        Assert.DoesNotContain(document.LinkVisuals, l => l.Category == "Violation");
        Assert.All(document.NodeVisuals, n => Assert.False(n.Problem));

        // A diagram the host can't read, and no host, say what's wrong.
        host.Answer = _ => new LayerValidationAnswer([], [], "The layer diagram isn't valid XML");
        await document.ValidateAsync();
        Assert.Contains("isn't valid XML", document.Error, StringComparison.Ordinal);
        host.Running = false;
        await document.ValidateAsync();
        Assert.Contains("needs a solution with C# or Visual Basic projects", document.Error, StringComparison.Ordinal);
        Assert.False(document.IsBusy);
    }

    [AvaloniaFact]
    public async Task A_file_that_is_not_a_layer_diagram_says_so()
    {
        await using var f = ShellFixture.Create();
        var path = Path.Combine(Directory.CreateDirectory(Path.Combine(f.UserData, "layers")).FullName, "Broken.layerdiagram");
        await File.WriteAllTextAsync(path, "<DirectedGraph />", TestContext.Current.CancellationToken);
        Assert.Null(await f.Shell.OpenFileAsync(path));
        var document = Assert.IsType<LayerDiagramDocument>(f.Shell.Layout.ActiveDocument);
        await ShellFixture.PumpUntil(() => document.HasError);
        Assert.Contains("couldn't be read as a layer diagram", document.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void Class_View_items_link_as_projects_namespaces_and_types_nested_in_their_types()
    {
        const string Project = "/src/App.Core/App.Core.csproj";
        var root = new SymbolBrowserNode(Project, null, "App.Core", "project", null, _ => Task.FromResult<IReadOnlyList<SymbolBrowserNode>>([]));
        var ns = Node("N:App.Core.Data", "App.Core.Data", "symbol-namespace");
        var order = Node("T:App.Core.Data.Order", "Order", "symbol-class");
        var line = Node("T:App.Core.Data.Order.Line", "Line", "symbol-struct");
        var box = Node("T:App.Core.Data.Box`1", "Box<T>", "symbol-class");
        var member = Node("M:App.Core.Data.Order.Total", "Total()", "symbol-method");
        var external = Node("A:System.Runtime|N:System", "System", "symbol-namespace");

        var project = ShellHost.ClassViewReference([root])!(null);
        Assert.Equal(("App.Core", "CodeSchema_Project", ArtifactKind.Assembly, "App.Core"), (project.Name, project.Category, project.Artifact!.Kind, project.Artifact.Assembly));

        var space = ShellHost.ClassViewReference([root, ns])!(null);
        Assert.Equal(("App.Core", "App.Core.Data", null), (space.Artifact!.Assembly, space.Artifact.Namespace, space.Artifact.Type));

        var nested = ShellHost.ClassViewReference([root, ns, order, line])!(null);
        Assert.Equal(("App.Core.Data", "Order+Line", "CodeSchema_Struct"), (nested.Artifact!.Namespace, nested.Artifact.Type, nested.Category));
        Assert.Equal("App.Core.Data.Order.Line", nested.Name);
        Assert.Equal("Box`1", ShellHost.ClassViewReference([root, ns, box])!(null).Artifact!.Type);

        // A namespace of a referenced assembly names that assembly; a member isn't linked.
        Assert.Equal("System.Runtime", ShellHost.ClassViewReference([root, external])!(null).Artifact!.Assembly);
        Assert.Null(ShellHost.ClassViewReference([root, ns, order, member]));
        Assert.Null(ShellHost.ClassViewReference([]));

        SymbolBrowserNode Node(string? id, string name, string icon) => new(Project, id, name, icon, null, null);
    }

    [Fact]
    public void Dependency_validation_goes_to_the_projects_the_diagram_links()
    {
        var core = Project("/src/App.Core/App.Core.csproj");
        var web = Project("/src/App.Web/App.Web.vbproj");
        var tests = Project("/src/App.Tests/App.Tests.fsproj");
        var diagram = new LayerDiagram();
        Assert.Empty(ShellHost.ValidationTargets(diagram, [core, web, tests]));
        var layer = new Layer { Name = "Core" };
        diagram.Layers.Add(layer);
        layer.References.Add(LayerReference.Create("App.Core", "CodeSchema_Project", ArtifactId.ForAssembly("App.Core"), "App.Core/App.Core.csproj"));
        Assert.Equal([core], ShellHost.ValidationTargets(diagram, [core, web, tests]));

        // A link that names no assembly is any project's code: every C# and Visual Basic project.
        layer.References.Add(LayerReference.Create("Shared", "CodeSchema_Namespace", ArtifactId.ForNamespace(null, "Shared")));
        Assert.Equal([core, web], ShellHost.ValidationTargets(diagram, [core, web, tests]));

        static ProjectInfo Project(string path) => new(path, Path.GetFileNameWithoutExtension(path), "loaded", null, ["net10.0"], "Library", [], [], [], true);
    }

    private static string RepoRoot =>
        typeof(LayerDiagramDocumentTests).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyMetadataAttribute), false)
            .Cast<System.Reflection.AssemblyMetadataAttribute>().Single(a => a.Key == "CodalusRepoRoot").Value!;

    [Fact]
    public void Add_Dependency_Validation_installs_the_analyzer_version_this_build_has()
    {
        var project = System.Xml.Linq.XDocument.Load(Path.Combine(RepoRoot, "src", "Codalus.DependencyValidation", "Codalus.DependencyValidation.csproj"));
        Assert.Equal(ShellHost.DependencyValidationVersion, project.Descendants("Version").Single().Value);
        Assert.Equal(ShellHost.DependencyValidationPackage, project.Descendants("PackageId").Single().Value);
    }
}
