using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Codalus.LanguageServices.Protocol;
using Codalus.Shell.Controls;
using Codalus.Shell.ViewModels;
using Codalus.Shell.Views;
using Codalus.Workbench.CodeMaps;
using Range = Codalus.LanguageServices.Protocol.Range;

namespace Codalus.Shell.Tests;

/// <summary>The Class Designer (M78c, D71): class diagram documents, Class Details and the Toolbox's items.</summary>
public sealed class ClassDiagramDocumentTests
{
    private static ClassDiagramMember Member(string id, string name, string kind, string type, string? association = null, string? collection = null, string accessibility = "public") =>
        new(id, name, kind, type, string.Empty, accessibility, false, false, null, association, collection, "file:///src/App/Shapes.cs", new Range(new Position(3, 4), new Position(3, 10)));

    private static ClassDiagramType Type(string name, string kind, string keyword, string? baseType = null, string[]? interfaces = null, ClassDiagramMember[]? members = null, bool source = true) =>
        new(name, name[(name.LastIndexOf('.') + 1)..], kind, keyword, "public", baseType, interfaces ?? [], members ?? [], source ? "file:///src/App/Shapes.cs" : null, source ? new Range(new Position(1, 0), new Position(1, 5)) : null, source ? "/src/App/App.csproj" : null, source ? "Shapes.cs" : null, "C#", source, null, null);

    /// <summary>A language host that answers from the types the test gives, and the shell's undo that the test decides.</summary>
    private sealed class StandInHost : IClassDiagramHost
    {
        public Dictionary<string, ClassDiagramType> Types { get; } = new(StringComparer.Ordinal);

        public List<ClassDiagramEditParams> Edits { get; } = [];

        public Func<ClassDiagramEditParams, ClassDiagramEditResult> Answer { get; set; } = e => new ClassDiagramEditResult(new WorkspaceEdit([]), null, e.MemberId ?? e.TypeName);

        public List<(string Title, bool Redo)> Undos { get; } = [];

        public bool UndoAllowed { get; set; } = true;

        public List<string> Errors { get; } = [];

        public (string Uri, Range Range)? Opened { get; private set; }

        public Task<ClassDiagramResult?> RequestAsync(ClassDiagramParams request, CancellationToken cancellationToken)
        {
            var names = request.Names ?? [];
            return Task.FromResult<ClassDiagramResult?>(request.Request == ClassDiagramParams.Types
                ? new ClassDiagramResult([.. names.Where(Types.ContainsKey).Select(n => Types[n])], [.. names.Where(n => !Types.ContainsKey(n))], [])
                : new ClassDiagramResult([], [], [.. Types.Keys]));
        }

        public Task<ClassDiagramEditResult?> EditAsync(ClassDiagramEditParams edit, CancellationToken cancellationToken)
        {
            Edits.Add(edit);
            return Task.FromResult<ClassDiagramEditResult?>(Answer(edit));
        }

        public Task<WorkspaceTransaction?> ApplyAsync(string title, WorkspaceEdit edit) => Task.FromResult<WorkspaceTransaction?>(new WorkspaceTransaction(title, []));

        public Task<bool> UndoAsync(WorkspaceTransaction transaction, bool redo)
        {
            Undos.Add((transaction.Title, redo));
            return Task.FromResult(UndoAllowed);
        }

        public Task<NewTypeChoice?> AskNewTypeAsync(string kind, string? project) => Task.FromResult<NewTypeChoice?>(new NewTypeChoice("Triangle", "public", project ?? "/src/App/App.csproj", null));

        public void Open(string uri, Range range) => Opened = (uri, range);

        public Task<CodeMapSymbol?> ClassViewSymbolAsync(string project, string id) => Task.FromResult<CodeMapSymbol?>(null);

        public void ShowError(string message) => Errors.Add(message);
    }

    private static StandInHost Shapes()
    {
        var host = new StandInHost();
        host.Types["App.Shape"] = Type("App.Shape", "Class", "abstractClass", members: [Member("M:App.Shape.Area", "Area", "Method", "double")]);
        host.Types["App.Point"] = Type("App.Point", "Struct", "struct", members: [Member("F:App.Point.X", "X", "Field", "int"), Member("F:App.Point.Y", "Y", "Field", "int")]);
        host.Types["App.Circle"] = Type("App.Circle", "Class", "sealedClass", "App.Shape", ["System.IDisposable"],
        [
            Member("P:App.Circle.Radius", "Radius", "Property", "double"),
            Member("P:App.Circle.Center", "Center", "Property", "Point", association: "App.Point"),
            Member("M:App.Circle.Area", "Area", "Method", "double"),
            Member("M:App.Circle.Dispose", "Dispose", "Method", "void"),
        ]);
        return host;
    }

    [AvaloniaFact]
    public async Task Types_are_drawn_with_their_lines_and_the_diagram_changes_undo_and_save_as_a_cd_file()
    {
        await using var f = ShellFixture.Create();
        var host = Shapes();
        var folder = Directory.CreateDirectory(Path.Combine(f.UserData, "diagrams")).FullName;
        var savedAs = Path.Combine(folder, "Shapes.cd");
        var document = new ClassDiagramDocument(null, host, _ => Task.FromResult<string?>(savedAs));
        f.Shell.Layout.OpenDocument(document, focus: true);
        await document.LoadAsync();
        Assert.True(document.IsDiagramEmpty);

        // Added one by one, side by side: the base class line and the interface outside the diagram as a lollipop.
        await document.AddTypesAsync(["App.Shape", "App.Circle", "App.Gone"]);
        Assert.Equal(["App.Shape", "App.Circle", "App.Gone"], document.ShapeVisuals.Select(s => s.Id));
        var circle = document.ShapeVisuals.Single(s => s.Id == "App.Circle");
        Assert.Equal("Sealed Class", circle.Keyword);
        Assert.Equal(["IDisposable"], circle.Lollipop);
        Assert.Equal(["Properties", "Methods"], circle.Compartments.Select(c => c.Id));
        Assert.Equal(["Radius : double", "Center : Point"], circle.Compartments[0].Members.Select(m => m.Text));
        var line = Assert.Single(document.LineVisuals);
        Assert.Equal(("App.Circle", "App.Shape", "Inheritance"), (line.From, line.To, line.Kind));
        Assert.True(document.ShapeVisuals.Single(s => s.Id == "App.Gone").Missing);
        Assert.True(document.CanUndo);

        // Show as Association: the property becomes a line to its type, which joins the diagram with it, as one step.
        await document.ShowAsAssociationAsync("App.Circle", "P:App.Circle.Center", collection: false);
        Assert.Contains(document.ShapeVisuals, s => s.Id == "App.Point");
        Assert.Contains(document.LineVisuals, l => l is { Kind: "Association", To: "App.Point", Label: "Center" });
        Assert.DoesNotContain(document.ShapeVisuals.Single(s => s.Id == "App.Circle").Compartments[0].Members, m => m.Name == "Center");
        await document.UndoAsync();
        Assert.DoesNotContain(document.ShapeVisuals, s => s.Id == "App.Point");
        Assert.Equal("Undid Show as Association.", document.Status);
        await document.RedoAsync();
        Assert.Contains(document.ShapeVisuals, s => s.Id == "App.Point");

        // Hide, a collapsed compartment and a collapsed shape; the format of the members.
        document.HideMember("App.Circle", "M:App.Circle.Dispose");
        document.ToggleCompartment("App.Circle", "Properties");
        document.ToggleShape("App.Shape");
        Assert.DoesNotContain(document.ShapeVisuals.Single(s => s.Id == "App.Circle").Compartments.Single(c => c.Id == "Methods").Members, m => m.Name == "Dispose");
        Assert.True(document.ShapeVisuals.Single(s => s.Id == "App.Circle").Compartments.Single(c => c.Id == "Properties").Collapsed);
        Assert.True(document.ShapeVisuals.Single(s => s.Id == "App.Shape").Collapsed);
        document.MemberFormat = ClassMemberFormat.Name;
        Assert.Equal(["Area"], document.ShapeVisuals.Single(s => s.Id == "App.Circle").Compartments.Single(c => c.Id == "Methods").Members.Select(m => m.Text));
        document.ShowMember("App.Circle", "M:App.Circle.Dispose");
        Assert.False(document.HasHiddenMembers("App.Circle"));

        // Remove from Diagram leaves the code as it is; Lay Out puts the base above what derives from it.
        document.Remove(["App.Gone"]);
        Assert.DoesNotContain(document.ShapeVisuals, s => s.Id == "App.Gone");
        Assert.Empty(host.Edits);
        document.LayOut();
        Assert.True(document.Diagram.Find("App.Shape")!.Y < document.Diagram.Find("App.Circle")!.Y);

        // Saved as the classic IDE's .cd, with the Windows line endings, and read back as it was.
        await document.SaveAsync();
        Assert.Equal(savedAs, document.Path);
        Assert.False(document.IsModified);
        var text = await File.ReadAllTextAsync(savedAs);
        Assert.Contains("<ClassDiagram MajorVersion=\"1\" MinorVersion=\"1\">", text, StringComparison.Ordinal);
        Assert.Contains("\r\n", text, StringComparison.Ordinal);
        Assert.Contains("<Class Name=\"App.Circle\"", text, StringComparison.Ordinal);
        Assert.Contains("<ShowAsAssociation>", text, StringComparison.Ordinal);
        var reopened = new ClassDiagramDocument(savedAs, host, _ => Task.FromResult<string?>(null));
        await reopened.LoadAsync();

        // Its shapes have their size with no view drawing it: they had no height until one did, and were compared with ones
        // that had been drawn or not, as the save's timing had it (Linux CI, run 51348105229).
        Assert.All(reopened.ShapeVisuals, s => Assert.Equal(ClassDiagramCanvas.HeightOf(s), s.Box.Height));
        Assert.Equal(document.ShapeVisuals.Select(s => (s.Id, s.Box)), reopened.ShapeVisuals.Select(s => (s.Id, s.Box)));
        Assert.True(reopened.ShapeVisuals.Single(s => s.Id == "App.Shape").Collapsed);
    }

    [AvaloniaFact]
    public async Task A_change_to_the_code_is_one_step_whose_undo_puts_the_code_back_or_says_why_it_cannot()
    {
        await using var f = ShellFixture.Create();
        var host = Shapes();
        var document = new ClassDiagramDocument(null, host, _ => Task.FromResult<string?>(null));
        f.Shell.Layout.OpenDocument(document, focus: true);
        await document.AddTypesAsync(["App.Shape", "App.Circle"]);

        // Renaming a type renames its shape with it: the host answers the new full name.
        host.Answer = e => new ClassDiagramEditResult(new WorkspaceEdit([]), null, "App.Ring");
        host.Types["App.Ring"] = host.Types["App.Circle"] with { Name = "App.Ring", Label = "Ring" };
        await document.RenameAsync("App.Circle", null, "Ring");
        var rename = Assert.Single(host.Edits);
        Assert.Equal((ClassDiagramEditParams.Rename, "App.Circle", "Ring"), (rename.Edit, rename.TypeName, rename.Name));
        Assert.NotNull(document.Diagram.Find("App.Ring"));
        Assert.Null(document.Diagram.Find("App.Circle"));

        // Undo puts the code back first (the shell's transaction), then the shape.
        await document.UndoAsync();
        Assert.Equal([("Rename", false)], host.Undos);
        Assert.NotNull(document.Diagram.Find("App.Circle"));
        await document.RedoAsync();
        Assert.Equal(("Rename", true), host.Undos[^1]);
        Assert.NotNull(document.Diagram.Find("App.Ring"));

        // A file changed since: the shell refuses (and says why), and the step stays to undo later.
        host.UndoAllowed = false;
        await document.UndoAsync();
        Assert.NotNull(document.Diagram.Find("App.Ring"));
        Assert.True(document.CanUndo);
        host.UndoAllowed = true;

        // What the host can't do is shown, and nothing is recorded; the name it doesn't change isn't asked for.
        host.Edits.Clear();
        host.Answer = _ => new ClassDiagramEditResult(null, "'1x' isn't a valid name in C#.", null);
        await document.AddMemberAsync("App.Ring", "Property", "1x");
        Assert.Equal(["'1x' isn't a valid name in C#."], host.Errors);
        await document.RenameAsync("App.Ring", null, "Ring");
        Assert.Single(host.Edits);

        // Delete Code removes the type's shape with it; Inheritance on an interface adds it, on a class sets the base.
        host.Answer = e => new ClassDiagramEditResult(new WorkspaceEdit([]), null, null);
        await document.ConnectAsync("Inheritance", "App.Ring", "App.Shape");
        Assert.Equal((ClassDiagramEditParams.SetBase, "App.Shape"), (host.Edits[^1].Edit, host.Edits[^1].Type));
        await document.RemoveInheritanceAsync("App.Ring", "App.Shape");
        Assert.Equal((ClassDiagramEditParams.SetBase, (string?)null), (host.Edits[^1].Edit, host.Edits[^1].Type));
        await document.DeleteCodeAsync("App.Ring", null);
        Assert.Null(document.Diagram.Find("App.Ring"));

        // A new type from the Toolbox: the dialog's choice, its shape where it was dropped.
        host.Answer = e => new ClassDiagramEditResult(new WorkspaceEdit([]), null, "App.Triangle");
        host.Types["App.Triangle"] = Type("App.Triangle", "Class", "class");
        await document.UseToolboxItemAsync("Class", new Avalonia.Point(480, 96));
        var created = host.Edits[^1];
        Assert.Equal((ClassDiagramEditParams.NewType, "Class", "Triangle", "public"), (created.Edit, created.Kind, created.Name, created.Accessibility));
        Assert.Equal((5.0, 1.0), (document.Diagram.Find("App.Triangle")!.X, document.Diagram.Find("App.Triangle")!.Y));

        // Inheritance from the Toolbox is armed until it joins two shapes.
        await document.UseToolboxItemAsync(ClassDiagramDocument.ConnectInheritance, null);
        Assert.Equal(ClassDiagramDocument.ConnectInheritance, document.ArmedTool);

        // Without a language host, a change says what's needed.
        host.Answer = _ => throw new InvalidOperationException("no host");
        host.Errors.Clear();
        await document.SetTypeAsync("App.Shape", "M:App.Shape.Area", "float");
        Assert.Contains("no host", Assert.Single(host.Errors), StringComparison.Ordinal);
        Assert.False(document.IsBusy);

        // Double-click opens the member's code.
        document.Open("App.Shape", "M:App.Shape.Area");
        Assert.Equal(3, host.Opened!.Value.Range.Start.Line);
    }

    [AvaloniaFact]
    public async Task Class_Details_lists_the_selected_types_members_and_changes_the_code_from_its_rows()
    {
        await using var f = ShellFixture.Create();
        var host = Shapes();
        var document = new ClassDiagramDocument(null, host, _ => Task.FromResult<string?>(null));
        f.Shell.Layout.OpenDocument(document, focus: true);
        await document.AddTypesAsync(["App.Shape", "App.Circle"]);
        var details = f.Shell.ClassDetails;
        Assert.Same(document, details.Document);
        Assert.False(details.HasType);

        document.Select("App.Circle", null);
        await ShellFixture.PumpUntil(() => details.HasType);
        Assert.Equal("Circle — Sealed Class", details.Title);
        Assert.Equal(["Methods", "Properties", "Fields", "Events"], details.Groups.Select(g => g.Id));
        var radius = details.Groups.Single(g => g.Id == "Properties").Rows.First();
        Assert.Equal(("Radius", "double", "public"), (radius.Name, radius.Type, radius.Access!.Value));

        // Each column changes the code; the code read again keeps the row (a box being edited keeps the focus).
        radius.Type = "float";
        await ShellFixture.PumpUntil(() => host.Edits.Count == 1);
        Assert.Equal((ClassDiagramEditParams.SetType, "P:App.Circle.Radius", "float"), (host.Edits[0].Edit, host.Edits[0].MemberId, host.Edits[0].Type));
        radius.Access = radius.AccessOptions.Single(a => a.Value == "internal");
        radius.Summary = "The radius.";
        radius.Name = "Size";
        await ShellFixture.PumpUntil(() => host.Edits.Count == 4);
        Assert.Equal([ClassDiagramEditParams.SetType, ClassDiagramEditParams.SetAccessibility, ClassDiagramEditParams.SetSummary, ClassDiagramEditParams.Rename], host.Edits.Select(e => e.Edit));
        await ShellFixture.PumpUntil(() => !document.IsBusy);
        details.Rebuild();
        Assert.Same(radius, details.Groups.Single(g => g.Id == "Properties").Rows.First());
        Assert.Equal("double", radius.Type); // what the code has (the stand-in host changed nothing)

        // Hide takes it off the shape, not out of the code; the add row adds a member of its group's kind.
        radius.Hidden = true;
        Assert.True(document.HasHiddenMembers("App.Circle"));
        details.Groups.Single(g => g.Id == "Fields").NewName = "count";
        await ShellFixture.PumpUntil(() => host.Edits.Count == 5);
        Assert.Equal((ClassDiagramEditParams.AddMember, "Field", "count"), (host.Edits[^1].Edit, host.Edits[^1].Kind, host.Edits[^1].Name));
        Assert.Equal(string.Empty, details.Groups.Single(g => g.Id == "Fields").NewName);

        // Another document: nothing to show.
        f.Shell.NewEmptyCodeMap();
        Assert.Null(details.Document);
        Assert.False(details.HasType);
    }

    [AvaloniaFact]
    public async Task A_projects_diagram_is_laid_out_without_shapes_on_each_other_before_the_canvas_measures_them()
    {
        // No view: the canvas hasn't sized the boxes, as when View Class Diagram lays out before the first render (QA).
        var document = new ClassDiagramDocument(null, Shapes(), _ => Task.FromResult<string?>(null));
        await document.AddProjectAsync("/src/App/App.csproj");
        var boxes = document.ShapeVisuals.Select(v => (v.Id, Box: new Avalonia.Rect(v.Box.X, v.Box.Y, v.Box.Width, ClassDiagramCanvas.HeightOf(v)))).ToList();
        Assert.True(boxes.Count >= 3);
        foreach (var (a, b) in boxes.SelectMany((a, i) => boxes.Skip(i + 1).Select(b => (a, b))))
        {
            Assert.False(a.Box.Intersects(b.Box), $"{a.Id} {a.Box} and {b.Id} {b.Box} overlap");
        }
    }

    [AvaloniaFact]
    public async Task Enter_in_a_Class_Details_box_changes_the_code()
    {
        await using var f = ShellFixture.Create();
        var host = Shapes();
        var document = new ClassDiagramDocument(null, host, _ => Task.FromResult<string?>(null));
        f.Shell.Layout.OpenDocument(document, focus: true);
        await document.AddTypesAsync(["App.Shape", "App.Circle"]);
        document.Select("App.Circle", null);
        f.Shell.ShowClassDetails();
        await ShellFixture.PumpUntil(() => f.Window.GetVisualDescendants().OfType<ClassDetailsView>().Any(v => v.GetVisualDescendants().OfType<TextBox>().Any(b => Equals(b.Tag, "NewName"))));
        var view = f.Window.GetVisualDescendants().OfType<ClassDetailsView>().Single();
        Assert.All(view.GetVisualDescendants().OfType<Expander>(), e => Assert.Contains("section", e.Classes)); // QA: the default header's dark bar

        // The add row: a name and Enter add the member, as the box says (QA: Enter moved the focus to a list that can't
        // take it, so the box kept it and nothing was committed).
        var add = view.GetVisualDescendants().OfType<TextBox>().First(b => Equals(b.Tag, "NewName"));
        Assert.True(add.Focus());
        f.Window.KeyTextInput("Perimeter");
        f.Window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        await ShellFixture.PumpUntil(() => host.Edits.Count == 1);
        Assert.Equal((ClassDiagramEditParams.AddMember, "Method", "Perimeter"), (host.Edits[0].Edit, host.Edits[0].Kind, host.Edits[0].Name));

        // A row's name: Enter renames.
        await ShellFixture.PumpUntil(() => !document.IsBusy);
        var name = view.GetVisualDescendants().OfType<TextBox>().First(b => Equals(b.Tag, "Name") && b.DataContext is ClassDetailsRowViewModel { Name: "Radius" });
        Assert.True(name.Focus());
        name.SelectAll();
        f.Window.KeyTextInput("Size");
        f.Window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        await ShellFixture.PumpUntil(() => host.Edits.Count >= 2, describe: () => $"edits: {string.Join(", ", host.Edits.Select(e => e.Edit + " " + e.Name))}; box '{name.Text}', focused {name.IsFocused}");
        Assert.Equal((ClassDiagramEditParams.Rename, "Size"), (host.Edits[1].Edit, host.Edits[1].Name));
    }

    [AvaloniaFact]
    public async Task The_Toolbox_has_the_Class_Designers_items_while_a_class_diagram_is_active()
    {
        await using var f = ShellFixture.Create();
        var host = Shapes();
        var toolbox = f.Shell.Toolbox;
        Assert.False(toolbox.IsAvailable);
        var document = new ClassDiagramDocument(null, host, _ => Task.FromResult<string?>(null));
        f.Shell.Layout.OpenDocument(document, focus: true);
        Assert.True(toolbox.IsAvailable);
        Assert.True(toolbox.ClassDesigner);
        Assert.Equal(["Class", "Enum", "Interface", "Abstract Class", "Struct", "Record", "Delegate", "Module", "Inheritance", "Association"], toolbox.Items.Select(i => i.Name));
        Assert.All(toolbox.Items, i => Assert.True(i.IsClassDesigner));

        // Armed in the Toolbox, armed on the diagram; used, the Toolbox goes back to the Pointer.
        toolbox.Armed = toolbox.Items.Single(i => i.Name == "Association");
        Assert.Equal(ClassDiagramDocument.ConnectAssociation, document.ArmedTool);
        document.UseTool();
        Assert.Null(toolbox.Armed);

        // Another document: the Windows Forms items are back, and the Toolbox says what it's for.
        f.Shell.NewEmptyCodeMap();
        Assert.False(toolbox.ClassDesigner);
        Assert.False(toolbox.IsAvailable);
        Assert.Contains("class diagram", toolbox.Message, StringComparison.Ordinal);
        Assert.Contains(toolbox.Items, i => i.Type == "System.Windows.Forms.Button");
    }

    [AvaloniaFact]
    public async Task The_view_draws_the_diagram_and_Edit_Undo_reaches_it()
    {
        await using var f = ShellFixture.Create();
        var host = Shapes();
        var document = new ClassDiagramDocument(null, host, _ => Task.FromResult<string?>(null));
        f.Shell.Layout.OpenDocument(document, focus: true);
        await document.AddTypesAsync(["App.Shape", "App.Circle"]);
        Dispatcher.UIThread.RunJobs();
        var view = f.Window.GetVisualDescendants().OfType<ClassDiagramView>().Single();
        await ShellFixture.PumpUntil(() => view.DiagramCanvas.Shapes.Count == 2);
        Assert.Single(view.DiagramCanvas.Lines);

        // Selected on the canvas: the document (and Class Details) follow; Edit ▸ Undo undoes the diagram's last step.
        view.DiagramCanvas.Select("App.Circle", "P:App.Circle.Radius");
        Assert.Equal(("App.Circle", "P:App.Circle.Radius"), (document.SelectedShape, document.SelectedMemberId));
        Assert.True(view.DiagramCanvas.Focus());
        ShellFixture.Pump();
        await f.RunAsync("edit.undo");
        await ShellFixture.PumpUntil(() => document.Diagram.Shapes.Count == 0);
        await f.RunAsync("edit.redo");
        await ShellFixture.PumpUntil(() => document.Diagram.Shapes.Count == 2);

        // The keys too, on the focused diagram (Edit's keys stay with the focused control).
        f.Window.KeyPressQwerty(PhysicalKey.Z, OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control);
        await ShellFixture.PumpUntil(() => document.Diagram.Shapes.Count == 0);
        f.Window.KeyPressQwerty(PhysicalKey.Y, OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control);
        await ShellFixture.PumpUntil(() => document.Diagram.Shapes.Count == 2);

        // F12, as the shape's menu says, opens the selected type's code (QA: only Enter did).
        view.DiagramCanvas.Select("App.Circle", null);
        Assert.True(view.DiagramCanvas.Focus());
        f.Window.KeyPressQwerty(PhysicalKey.F12, RawInputModifiers.None);
        await ShellFixture.PumpUntil(() => host.Opened is not null);
    }

    [AvaloniaFact]
    public async Task A_new_diagram_is_named_after_no_open_document()
    {
        // QA: New Class Diagram opened a second tab called ClassDiagram1.cd, next to the one View Class Diagram had saved.
        await using var f = ShellFixture.Create();
        f.Shell.Layout.OpenDocument(new ClassDiagramDocument(Path.Combine(f.UserData, "ClassDiagram1.cd"), Shapes(), _ => Task.FromResult<string?>(null)), focus: true);
        Assert.Equal("ClassDiagram2.cd", f.Shell.NewEmptyClassDiagram().Title);
        Assert.Equal("ClassDiagram3.cd", f.Shell.NewEmptyClassDiagram().Title);
    }

    [AvaloniaFact]
    public async Task Ctrl_S_saves_the_diagram()
    {
        // File → Save was grayed and Ctrl+S did nothing in a class diagram (M78c QA).
        await using var f = ShellFixture.Create();
        var path = Path.Combine(f.UserData, "Shapes.cd");
        var document = new ClassDiagramDocument(path, Shapes(), _ => Task.FromResult<string?>(null));
        f.Shell.Layout.OpenDocument(document, focus: true);
        await document.AddTypesAsync(["App.Shape", "App.Circle"]);
        Assert.True(document.IsModified);
        Assert.True(f.Shell.Workbench.Commands.IsEnabled("file.save"));
        f.Press(Key.S, ShellFixture.Primary);
        await ShellFixture.PumpUntil(() => !document.IsModified);
        Assert.Contains("App.Circle", await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken), StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public async Task The_save_before_a_build_leaves_a_new_diagram_and_Save_All_asks_where_to_save_it()
    {
        // Smoke (Linux CI, run 50756707360): a build saved everything, and an untitled class diagram's Save As waited for
        // an answer, so the build never started. The build reads only files on disk; File → Save All still asks.
        await using var f = ShellFixture.Create();
        var asked = 0;
        var untitled = new ClassDiagramDocument(null, Shapes(), _ => { asked++; return Task.FromResult<string?>(null); });
        var path = Path.Combine(f.UserData, "Shapes.cd");
        var saved = new ClassDiagramDocument(path, Shapes(), _ => Task.FromResult<string?>(null));
        f.Shell.Layout.OpenDocument(untitled, focus: true);
        f.Shell.Layout.OpenDocument(saved, focus: true);
        await untitled.AddTypesAsync(["App.Shape"]);
        await saved.AddTypesAsync(["App.Shape"]);
        Assert.True(untitled.IsUntitled && untitled.IsModified && saved.IsModified && !saved.IsUntitled);

        await f.Shell.SaveAllAsync(includeUntitled: false);
        Assert.Equal(0, asked);
        Assert.False(saved.IsModified);
        Assert.True(File.Exists(path));

        await f.Shell.SaveAllAsync();
        Assert.Equal(1, asked);
    }

    [AvaloniaFact]
    public void A_big_diagram_opens_at_a_readable_zoom_and_Zoom_to_Fit_shows_all_of_it()
    {
        // QA at 200 % scale: the fit made on opening drew every name a few pixels high.
        var canvas = new ClassDiagramCanvas();
        var window = new Window { Width = 400, Height = 300, Content = canvas };
        window.Show();
        ShellFixture.Pump();
        var shapes = Enumerable.Range(0, 12).Select(i => new ClassShapeVisual("App.T" + i, "T" + i, "Class", "symbol-class")
        {
            Box = new Rect((i % 4) * 400, (i / 4) * 300, 220, 0),
        });
        canvas.SetDiagram(shapes, [], fit: true);
        ShellFixture.Pump();
        Assert.True(canvas.Zoom >= ClassDiagramCanvas.ReadableZoom, $"opened at {canvas.Zoom:P0}");
        canvas.ZoomToFit();
        Assert.True(canvas.Zoom < ClassDiagramCanvas.ReadableZoom, $"Zoom to Fit at {canvas.Zoom:P0}");
        window.Close();
    }

    [AvaloniaFact]
    public async Task With_the_CSharp_host_a_diagram_changes_the_code_and_one_undo_puts_every_file_back()
    {
        await using var f = ShellFixture.Create();
        var folder = await f.OpenLanguageFeaturesAsync();
        var shapes = Path.Combine(folder, "src", "Lib", "Shapes.cs");
        var program = Path.Combine(folder, "src", "App", "Program.cs");
        var squarePart = Path.Combine(folder, "src", "Lib", "Square.Part.cs");
        var before = (Shapes: File.ReadAllText(shapes), Program: File.ReadAllText(program), Part: File.ReadAllText(squarePart));

        // A code file's types, with the lines the code has: Circle and Square derive from Shape, which implements IShape.
        var document = f.Shell.NewEmptyClassDiagram();
        await document.AddSymbolsAsync([new CodeMapSymbol(new TextDocumentIdentifier(DocumentUris.FromPath(shapes)), new Position(0, 0))]);
        Assert.Equal(["Lib.Circle", "Lib.Geometry", "Lib.IShape", "Lib.Shape", "Lib.Square"], document.Diagram.Shapes.Select(s => s.Name).Order(StringComparer.Ordinal));
        Assert.Contains(document.LineVisuals, l => l is { From: "Lib.Circle", To: "Lib.Shape", Kind: "Inheritance" });
        Assert.Contains(document.LineVisuals, l => l is { From: "Lib.Shape", To: "Lib.IShape", Kind: "Realization" });
        Assert.Contains(document.Types["Lib.Square"].Members, m => m.Name == "Side"); // from its other part's file

        // Renamed on the diagram: the type and its use in another project's file, in one step.
        await document.RenameAsync("Lib.Circle", null, "Ring");
        Assert.NotNull(document.Diagram.Find("Lib.Ring"));
        Assert.True(File.Exists(shapes), "Shapes.cs isn't named after Circle, so it keeps its name: " + string.Join(", ", Directory.EnumerateFiles(Path.GetDirectoryName(shapes)!).Select(Path.GetFileName)));
        Assert.Contains("class Ring(double radius)", File.ReadAllText(shapes), StringComparison.Ordinal);
        Assert.Contains("new Ring(2)", File.ReadAllText(program), StringComparison.Ordinal);

        // A member added to the partial type, from Class Details' add row.
        document.Select("Lib.Square", null);
        var details = f.Shell.ClassDetails;
        await ShellFixture.PumpUntil(() => details.HasType);
        details.Groups.Single(g => g.Id == "Properties").NewName = "Height";
        await ShellFixture.PumpUntil(() => document.Types["Lib.Square"].Members.Any(m => m.Name == "Height") && !document.IsBusy);

        // One undo per step puts every file back as it was; redo makes the change again.
        await document.UndoAsync();
        await document.UndoAsync();
        Assert.Equal(before, (File.ReadAllText(shapes), File.ReadAllText(program), File.ReadAllText(squarePart)));
        Assert.NotNull(document.Diagram.Find("Lib.Circle"));
        await document.RedoAsync();
        Assert.Contains("new Ring(2)", File.ReadAllText(program), StringComparison.Ordinal);
        await document.UndoAsync();

        // A new type from the Toolbox: the dialog, like the classic IDE's, makes its file in the project.
        f.Shell.PluginDialogs.Opened += (_, dialog) => Dispatcher.UIThread.Post(() => _ = dialog.PressAsync("ok"));
        await document.NewTypeAsync("Interface", new Avalonia.Point(40, 400));
        var created = Path.Combine(folder, "src", "Lib", "Interface1.cs");
        Assert.True(File.Exists(created));
        Assert.Contains("public interface Interface1", File.ReadAllText(created), StringComparison.Ordinal);
        await ShellFixture.PumpUntil(() => document.Types.ContainsKey("Lib.Interface1"));
        await document.UndoAsync();
        Assert.False(File.Exists(created));
        Assert.Null(document.Diagram.Find("Lib.Interface1"));
    }

    [AvaloniaFact]
    public async Task A_member_added_to_a_type_whose_file_is_open_goes_into_its_editor_and_one_undo_takes_it_out()
    {
        // Smoke (Linux CI, run 50756707360): Calculator.cs was open from an earlier step, so the new method went into its
        // editor, unsaved, while the step read the disk. The editor's text is the file's, and the diagram adds no tab.
        await using var f = ShellFixture.Create();
        var folder = await f.OpenLanguageFeaturesAsync();
        var shapes = Path.Combine(folder, "src", "Lib", "Shapes.cs");
        var onDisk = File.ReadAllText(shapes);
        await f.Shell.OpenFileAsync(shapes);
        var (before, _) = await f.Shell.CurrentTextAsync(shapes);

        var document = f.Shell.NewEmptyClassDiagram();
        await document.AddSymbolsAsync([new CodeMapSymbol(new TextDocumentIdentifier(DocumentUris.FromPath(shapes)), new Position(0, 0))]);
        var open = f.Shell.Layout.Documents.ToList();
        document.Select("Lib.Circle", null);
        f.Shell.ShowClassDetails();
        await ShellFixture.PumpUntil(() => f.Shell.ClassDetails.HasType);
        f.Shell.ClassDetails.Groups.Single(g => g.Id == "Methods").NewName = "Grow";
        await ShellFixture.PumpUntil(() => !document.IsBusy && document.Types["Lib.Circle"].Members.Any(m => m.Name == "Grow"));

        var (after, _) = await f.Shell.CurrentTextAsync(shapes);
        Assert.Contains("Grow", after, StringComparison.Ordinal);
        Assert.Equal(onDisk, File.ReadAllText(shapes)); // the open file's editor has it, unsaved, as a rename does
        Assert.Equal(open, f.Shell.Layout.Documents.ToList()); // no other tab

        await document.UndoAsync();
        Assert.Equal(before, (await f.Shell.CurrentTextAsync(shapes)).Text);
    }

    [Theory]
    [InlineData("Circle", true)]
    [InlineData("_shape2", true)]
    [InlineData("Größe", true)]
    [InlineData("2D", false)]
    [InlineData("A B", false)]
    [InlineData("", false)]
    public void A_new_types_name_is_an_identifier(string name, bool valid) => Assert.Equal(valid, ShellHost.IsTypeName(name));

    [Theory]
    [InlineData("architecture.newClassDiagram", "symbol-class")]
    [InlineData("architecture.viewClassDiagram", "symbol-class")]
    [InlineData("architecture.addToClassDiagram", "link-add")]
    public void The_class_diagram_commands_have_icons_in_the_Architecture_menu(string command, string icon) =>
        Assert.Equal(icon, CommandIcons.For(command)?.Kind); // QA: the menu showed them without

    [Fact]
    public void View_Class_Diagram_takes_the_next_free_name()
    {
        var folder = Directory.CreateTempSubdirectory("codalus-cd-").FullName;
        try
        {
            Assert.Equal("ClassDiagram1.cd", ShellHost.NextClassDiagramName(folder));
            File.WriteAllText(Path.Combine(folder, "ClassDiagram1.cd"), string.Empty);
            Assert.Equal("ClassDiagram2.cd", ShellHost.NextClassDiagramName(folder));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
