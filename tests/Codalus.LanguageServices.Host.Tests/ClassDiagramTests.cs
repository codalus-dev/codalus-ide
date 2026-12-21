using Codalus.LanguageServices.Host.Features;
using Codalus.LanguageServices.Protocol;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;

namespace Codalus.LanguageServices.Host.Tests;

/// <summary>
/// <c>codalus/classDiagram</c> and <c>codalus/classDiagramEdit</c> (M78c) on a C# project and a Visual Basic one: the
/// types a class diagram draws, as the code has them, and each of its edits as the code it writes, in both languages.
/// </summary>
public sealed class ClassDiagramTests
{
    private const string Shapes = """
        using System;
        using System.Collections.Generic;

        namespace App.Core.Shapes
        {
            /// <summary>Something drawn, with an <see cref="Area"/>.</summary>
            public interface IShape
            {
                double Area();
            }

            public abstract class Shape : IShape
            {
                public abstract double Area();
            }

            public struct Point
            {
                public double X;
                public double Y;
            }

            /// <summary>A round shape.</summary>
            public class Circle : Shape, IDisposable
            {
                private double _radius;

                public Circle(double radius)
                {
                    _radius = radius;
                }

                /// <summary>Where it is.</summary>
                public Point Center { get; set; }

                public List<Point> Neighbors { get; } = new();

                public event EventHandler? Moved;

                public override double Area() => Math.PI * _radius * _radius;

                public void Dispose()
                {
                }

                public class Handle
                {
                }
            }

            public enum Color
            {
                Red,
                Green = 5,
            }

            public delegate bool Filter(Shape shape, int limit);

            public class Repository<T>
            {
                public T? Find(int id) => default;
            }

            public static class Drawing
            {
                public static void Draw(IShape shape)
                {
                    shape.Area();
                }
            }
        }
        """;

    private const string Square = """
        namespace App.Core.Shapes;

        public sealed record Square(double Side);
        """;

    private const string Legacy = """
        Imports System

        Namespace Importing
            ''' <summary>Reads old files.</summary>
            Public Class Importer
                Private _count As Integer

                Public Property Name As String

                Public Function Read(path As String) As Integer
                    Return path.Length
                End Function

                Public Sub Reset()
                    _count = 0
                End Sub
            End Class

            Public Interface ISource
                Function Open() As Boolean
            End Interface

            Public Class BaseImporter
            End Class

            Public Module Helpers
                Public Sub Log(text As String)
                End Sub
            End Module
        End Namespace
        """;

    private static readonly string s_folder = Path.Combine(Path.GetTempPath(), "codalus-classdiagram");
    private static readonly string s_coreProject = Path.Combine(s_folder, "App.Core", "App.Core.csproj");
    private static readonly string s_shapes = Path.Combine(s_folder, "App.Core", "Shapes", "Shapes.cs");
    private static readonly string s_square = Path.Combine(s_folder, "App.Core", "Shapes", "Square.cs");
    private static readonly string s_legacyProject = Path.Combine(s_folder, "App.Legacy", "App.Legacy.vbproj");
    private static readonly string s_legacy = Path.Combine(s_folder, "App.Legacy", "Importer.vb");

    private static Solution Solution(AdhocWorkspace workspace)
    {
        var framework = WorkspaceManager.FrameworkReferences(System.Runtime.InteropServices.RuntimeEnvironment.GetRuntimeDirectory());
        var core = ProjectId.CreateNewId("App.Core");
        var legacy = ProjectId.CreateNewId("App.Legacy");
        return workspace.CurrentSolution
            .AddProject(ProjectInfo.Create(core, VersionStamp.Default, "App.Core", "App.Core", LanguageNames.CSharp, filePath: s_coreProject,
                metadataReferences: framework,
                compilationOptions: new Microsoft.CodeAnalysis.CSharp.CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable),
                parseOptions: new Microsoft.CodeAnalysis.CSharp.CSharpParseOptions(Microsoft.CodeAnalysis.CSharp.LanguageVersion.Latest))
                .WithDefaultNamespace("App.Core"))
            .AddDocument(DocumentId.CreateNewId(core), "Shapes.cs", SourceText.From(Shapes), ["Shapes"], s_shapes)
            .AddDocument(DocumentId.CreateNewId(core), "Square.cs", SourceText.From(Square), ["Shapes"], s_square)
            .AddProject(ProjectInfo.Create(legacy, VersionStamp.Default, "App.Legacy", "App.Legacy", LanguageNames.VisualBasic, filePath: s_legacyProject,
                metadataReferences: framework, projectReferences: [new ProjectReference(core)],
                compilationOptions: new Microsoft.CodeAnalysis.VisualBasic.VisualBasicCompilationOptions(OutputKind.DynamicallyLinkedLibrary, rootNamespace: "App.Legacy"))
                .WithDefaultNamespace("App.Legacy"))
            .AddDocument(DocumentId.CreateNewId(legacy), "Importer.vb", SourceText.From(Legacy), filePath: s_legacy);
    }

    private static async Task<ClassDiagramResult> RunAsync(ClassDiagramParams p)
    {
        using var workspace = new AdhocWorkspace();
        return await ClassDiagramFeature.RunAsync(Solution(workspace), p, TestContext.Current.CancellationToken);
    }

    private static async Task<ClassDiagramType> TypeAsync(string name) => Assert.Single((await RunAsync(new ClassDiagramParams(ClassDiagramParams.Types, [name]))).Types);

    /// <summary>The edit, and each file's text after it (a deleted file: null), as the shell would apply it.</summary>
    private static async Task<(ClassDiagramEditResult Result, Dictionary<string, string?> Files)> EditAsync(ClassDiagramEditParams p)
    {
        using var workspace = new AdhocWorkspace();
        var solution = Solution(workspace);
        var result = await ClassDiagramEditFeature.RunAsync(solution, p, _ => null, TestContext.Current.CancellationToken);
        var files = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var change in result.Edit?.DocumentChanges ?? [])
        {
            var path = DocumentUris.ToPath(change.TextDocument.Uri)!;
            var document = solution.Projects.SelectMany(x => x.Documents).FirstOrDefault(d => d.FilePath == path);
            var text = document is null ? SourceText.From(string.Empty) : await document.GetTextAsync(TestContext.Current.CancellationToken);
            var changes = change.Edits.Select(e => new TextChange(Positions.ToSpan(text, e.Range), e.NewText));
            files[path] = text.WithChanges(changes).ToString();
        }

        foreach (var operation in result.Edit?.ResourceOperations ?? [])
        {
            var old = DocumentUris.ToPath(operation.Uri)!;
            if (operation.Kind == ResourceOperationKinds.Delete)
            {
                files[old] = null;
            }
            else if (operation.Kind == ResourceOperationKinds.Rename)
            {
                files[DocumentUris.ToPath(operation.NewUri!)!] = files.GetValueOrDefault(old) ?? (await solution.Projects.SelectMany(x => x.Documents).First(d => d.FilePath == old).GetTextAsync(TestContext.Current.CancellationToken)).ToString();
                files[old] = null;
            }
        }

        return (result, files);
    }

    private static async Task<string> EditedAsync(ClassDiagramEditParams p, string path)
    {
        var (result, files) = await EditAsync(p);
        Assert.Null(result.Error);
        var edited = Assert.Contains(path, (IDictionary<string, string?>)files)!.ReplaceLineEndings("\n");
        return edited;
    }

    // ------------------------------------------------------------------ the types

    [Fact]
    public async Task A_class_is_described_with_its_members_bases_and_associations()
    {
        var circle = await TypeAsync("App.Core.Shapes.Circle");

        Assert.Equal(("Circle", "Class", "class", "public", "App.Core.Shapes.Shape"), (circle.Label, circle.Kind, circle.Keyword, circle.Accessibility, circle.BaseType));
        Assert.Equal(["System.IDisposable"], circle.Interfaces);
        Assert.Equal(("C#", true, "A round shape.", s_coreProject, @"Shapes\Shapes.cs"), (circle.Language, circle.IsSource, circle.Summary, circle.Project, circle.FileName));
        Assert.Equal(DocumentUris.FromPath(s_shapes), circle.Uri);

        Assert.Equal(
            ["Field _radius : double private", "Constructor Circle(double radius) public", "Property Center : Point public", "Property Neighbors : List<Point> public",
             "Event Moved : EventHandler? public", "Method Area() : double public", "Method Dispose() public", "NestedType Handle public"],
            circle.Members.Select(m => $"{m.Kind} {m.Name}{(m.Kind is "Method" or "Constructor" ? $"({m.Parameters})" : string.Empty)}{(m.Type.Length > 0 ? " : " + m.Type : string.Empty)} {m.Accessibility}"));
        var center = Assert.Single(circle.Members, m => m.Name == "Center");
        Assert.Equal(("App.Core.Shapes.Point", (string?)null, "Where it is."), (center.Association, center.CollectionItem, center.Summary));
        Assert.Equal("App.Core.Shapes.Point", Assert.Single(circle.Members, m => m.Name == "Neighbors").CollectionItem);
        Assert.Equal("M:App.Core.Shapes.Circle.Area", Assert.Single(circle.Members, m => m.Name == "Area").Id);
        Assert.NotNull(center.Range);
    }

    [Fact]
    public async Task Each_kind_of_type_says_what_it_is()
    {
        var result = await RunAsync(new ClassDiagramParams(ClassDiagramParams.Types,
            ["App.Core.Shapes.IShape", "App.Core.Shapes.Shape", "App.Core.Shapes.Point", "App.Core.Shapes.Color", "App.Core.Shapes.Filter", "App.Core.Shapes.Repository<T>", "App.Core.Shapes.Drawing", "App.Core.Shapes.Square", "App.Core.Shapes.Circle.Handle", "App.Core.Nothing"]));

        Assert.Equal(
            ["IShape Interface interface", "Shape Class abstractClass", "Point Struct struct", "Color Enum enum", "Filter Delegate delegate", "Repository<T> Class class", "Drawing Class staticClass", "Square Class record", "Handle Class class"],
            result.Types.Select(t => $"{t.Label} {t.Kind} {t.Keyword}"));
        Assert.Equal(["App.Core.Nothing"], result.Missing);
        Assert.Equal(["Value Red 0", "Value Green 5"], result.Types.Single(t => t.Label == "Color").Members.Select(m => $"{m.Kind} {m.Name} {m.Type}"));
        Assert.Equal("(Shape shape, int limit) : bool", result.Types.Single(t => t.Label == "Filter").Signature);
        Assert.Equal("App.Core.Shapes.Repository<T>", result.Types.Single(t => t.Label == "Repository<T>").Name);
        Assert.Equal("Something drawn, with an Area.", result.Types.Single(t => t.Label == "IShape").Summary);
        Assert.Equal(@"Shapes\Square.cs", result.Types.Single(t => t.Label == "Square").FileName);
    }

    [Fact]
    public async Task A_visual_basic_type_is_described_in_its_language()
    {
        var importer = await TypeAsync("App.Legacy.Importing.Importer");

        Assert.Equal(("Visual Basic", "class", "Reads old files."), (importer.Language, importer.Keyword, importer.Summary));
        Assert.Equal(
            ["Field _count : Integer private", "Property Name : String public", "Method Read(path As String) : Integer public", "Method Reset() public"],
            importer.Members.Select(m => $"{m.Kind} {m.Name}{(m.Kind == "Method" ? $"({m.Parameters})" : string.Empty)}{(m.Type.Length > 0 ? " : " + m.Type : string.Empty)} {m.Accessibility}"));
        Assert.Equal("module", (await TypeAsync("App.Legacy.Importing.Helpers")).Keyword);
    }

    [Fact]
    public async Task A_type_only_in_metadata_is_described_but_not_as_source()
    {
        var exception = await TypeAsync("System.Exception");

        Assert.False(exception.IsSource);
        Assert.Null(exception.Uri);
        Assert.Contains(exception.Members, m => m.Name == "Message" && m.Kind == "Property");
    }

    [Fact]
    public async Task A_files_types_and_a_projects_types_are_found()
    {
        var file = await RunAsync(new ClassDiagramParams(ClassDiagramParams.SymbolsRequest, Symbols: [new CodeMapSymbol(new TextDocumentIdentifier(DocumentUris.FromPath(s_shapes)), new Position(0, 0))]));
        Assert.Equal(["App.Core.Shapes.IShape", "App.Core.Shapes.Shape", "App.Core.Shapes.Point", "App.Core.Shapes.Circle", "App.Core.Shapes.Color", "App.Core.Shapes.Filter", "App.Core.Shapes.Repository<T>", "App.Core.Shapes.Drawing"], file.Names);

        var inCircle = await RunAsync(new ClassDiagramParams(ClassDiagramParams.SymbolsRequest, Symbols: [new CodeMapSymbol(new TextDocumentIdentifier(DocumentUris.FromPath(s_shapes)), At(Shapes, "_radius = radius"))]));
        Assert.Equal(["App.Core.Shapes.Circle"], inCircle.Names);

        var project = await RunAsync(new ClassDiagramParams(ClassDiagramParams.ProjectRequest, Project: s_legacyProject));
        Assert.Equal(["App.Legacy.Importing.BaseImporter", "App.Legacy.Importing.Helpers", "App.Legacy.Importing.Importer", "App.Legacy.Importing.ISource"], project.Names);
    }

    [Fact]
    public void Names_as_a_class_diagram_writes_them_are_metadata_names()
    {
        Assert.Equal(["A.B.C", "A.B+C", "A+B+C"], ClassDiagramFeature.MetadataNames("A.B.C"));
        Assert.Equal(["Contoso.Map`2", "Contoso+Map`2"], ClassDiagramFeature.MetadataNames("Contoso.Map<K, V>"));
    }

    private static Position At(string code, string marker)
    {
        var index = code.IndexOf(marker, StringComparison.Ordinal);
        var before = code[..index].ReplaceLineEndings("\n");
        var line = before.Count(c => c == '\n');
        return new Position(line, before.Length - (before.LastIndexOf('\n') + 1));
    }

    // ------------------------------------------------------------------ edits in C#

    [Fact]
    public async Task Members_are_added_to_a_class_each_as_its_kind_is_written()
    {
        var method = await EditAsync(new ClassDiagramEditParams(ClassDiagramEditParams.AddMember, "App.Core.Shapes.Circle", Kind: "Method", Name: "Scale", Type: "double"));
        Assert.Null(method.Result.Error);
        Assert.Equal("M:App.Core.Shapes.Circle.Scale", method.Result.Result);
        Assert.Contains("""
                    public double Scale()
                    {
                        throw new NotImplementedException();
                    }
            """, method.Files[s_shapes]!.ReplaceLineEndings("\n"), StringComparison.Ordinal);

        // With nullable reference types on, a member of a reference type can hold null: it adds no warning (QA: an
        // Association added `IShape IShape { get; set; }`, CS8618). Each comes after a blank line, as code is written.
        var label = await EditedAsync(new ClassDiagramEditParams(ClassDiagramEditParams.AddMember, "App.Core.Shapes.Circle", Kind: "Property", Name: "Label", Type: "string"), s_shapes);
        Assert.Contains("\n\n        public string? Label { get; set; }\n", label, StringComparison.Ordinal);
        Assert.Contains("        public IShape? Other { get; set; }\n",
            await EditedAsync(new ClassDiagramEditParams(ClassDiagramEditParams.AddMember, "App.Core.Shapes.Circle", Kind: "Property", Name: "Other", Type: "App.Core.Shapes.IShape"), s_shapes), StringComparison.Ordinal);
        Assert.Contains("\n\n        private int _count;\n",
            await EditedAsync(new ClassDiagramEditParams(ClassDiagramEditParams.AddMember, "App.Core.Shapes.Circle", Kind: "Field", Name: "_count"), s_shapes), StringComparison.Ordinal);
        Assert.Contains("        public event EventHandler? Resized;\n",
            await EditedAsync(new ClassDiagramEditParams(ClassDiagramEditParams.AddMember, "App.Core.Shapes.Circle", Kind: "Event", Name: "Resized"), s_shapes), StringComparison.Ordinal);
        Assert.Contains("        Blue\n",
            await EditedAsync(new ClassDiagramEditParams(ClassDiagramEditParams.AddMember, "App.Core.Shapes.Color", Kind: "Value", Name: "Blue"), s_shapes), StringComparison.Ordinal);

        // An interface's member has no body and no access level.
        Assert.Contains("        double Perimeter();\n",
            await EditedAsync(new ClassDiagramEditParams(ClassDiagramEditParams.AddMember, "App.Core.Shapes.IShape", Kind: "Method", Name: "Perimeter", Type: "double"), s_shapes), StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_edit_that_cant_be_made_says_why()
    {
        Assert.Equal("class isn't a name C# allows.", (await EditAsync(new ClassDiagramEditParams(ClassDiagramEditParams.AddMember, "App.Core.Shapes.Circle", Kind: "Method", Name: "class"))).Result.Error);
        Assert.Equal("Circle already has a member named Center.", (await EditAsync(new ClassDiagramEditParams(ClassDiagramEditParams.AddMember, "App.Core.Shapes.Circle", Kind: "Property", Name: "Center"))).Result.Error);
        Assert.Equal("int[[ isn't a type in C#.", (await EditAsync(new ClassDiagramEditParams(ClassDiagramEditParams.AddMember, "App.Core.Shapes.Circle", Kind: "Field", Name: "_x", Type: "int[["))).Result.Error);
        Assert.Equal("Exception is only in a referenced assembly: its code can't be changed here.", (await EditAsync(new ClassDiagramEditParams(ClassDiagramEditParams.AddMember, "System.Exception", Kind: "Method", Name: "Run"))).Result.Error);
        Assert.Equal("Shape can't inherit from Circle, which already inherits from it.", (await EditAsync(new ClassDiagramEditParams(ClassDiagramEditParams.SetBase, "App.Core.Shapes.Shape", Type: "App.Core.Shapes.Circle"))).Result.Error);
        Assert.Equal("The type App.Core.Shapes.Gone isn't in the solution any more.", (await EditAsync(new ClassDiagramEditParams(ClassDiagramEditParams.Rename, "App.Core.Shapes.Gone", Name: "Here"))).Result.Error);
    }

    [Fact]
    public async Task A_member_is_renamed_retyped_given_an_access_level_and_deleted()
    {
        var renamed = await EditAsync(new ClassDiagramEditParams(ClassDiagramEditParams.Rename, "App.Core.Shapes.Circle", "M:App.Core.Shapes.Circle.Area", Name: "Surface"));
        Assert.Null(renamed.Result.Error);
        Assert.Equal("M:App.Core.Shapes.Circle.Surface", renamed.Result.Result);
        var text = renamed.Files[s_shapes]!;
        Assert.Contains("double Surface();", text, StringComparison.Ordinal);
        Assert.Contains("shape.Surface();", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Area", text, StringComparison.Ordinal);

        Assert.Contains("        public float Center { get; set; }\n",
            await EditedAsync(new ClassDiagramEditParams(ClassDiagramEditParams.SetType, "App.Core.Shapes.Circle", "P:App.Core.Shapes.Circle.Center", Type: "float"), s_shapes), StringComparison.Ordinal);
        Assert.Contains("        public void Find(int id) => default;\n",
            await EditedAsync(new ClassDiagramEditParams(ClassDiagramEditParams.SetType, "App.Core.Shapes.Repository<T>", "M:App.Core.Shapes.Repository`1.Find(System.Int32)", Type: ""), s_shapes), StringComparison.Ordinal);
        Assert.Contains("        protected internal double _radius;\n",
            await EditedAsync(new ClassDiagramEditParams(ClassDiagramEditParams.SetAccessibility, "App.Core.Shapes.Circle", "F:App.Core.Shapes.Circle._radius", Accessibility: "protected internal"), s_shapes), StringComparison.Ordinal);
        Assert.Contains("    internal class Circle : Shape, IDisposable\n",
            await EditedAsync(new ClassDiagramEditParams(ClassDiagramEditParams.SetAccessibility, "App.Core.Shapes.Circle", Accessibility: "internal"), s_shapes), StringComparison.Ordinal);

        var deleted = await EditedAsync(new ClassDiagramEditParams(ClassDiagramEditParams.Delete, "App.Core.Shapes.Circle", "E:App.Core.Shapes.Circle.Moved"), s_shapes);
        Assert.DoesNotContain("Moved", deleted, StringComparison.Ordinal);
        Assert.Contains("public List<Point> Neighbors { get; } = new();\n\n        public override double Area()", deleted, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_type_renamed_renames_its_file_when_the_file_is_named_after_it()
    {
        var (result, files) = await EditAsync(new ClassDiagramEditParams(ClassDiagramEditParams.Rename, "App.Core.Shapes.Square", Name: "Tile"));

        Assert.Equal("App.Core.Shapes.Tile", result.Result);
        Assert.Null(files[s_square]);
        Assert.Contains("public sealed record Tile(double Side);", files[Path.Combine(Path.GetDirectoryName(s_square)!, "Tile.cs")], StringComparison.Ordinal);

        // A file of several types, not named after the one renamed, keeps its name (QA M78c: Roslyn renamed Shapes.cs to Ring.cs).
        var (ring, ringFiles) = await EditAsync(new ClassDiagramEditParams(ClassDiagramEditParams.Rename, "App.Core.Shapes.Circle", Name: "Ring"));
        Assert.Equal("App.Core.Shapes.Ring", ring.Result);
        Assert.Contains("public class Ring : Shape, IDisposable", ringFiles[s_shapes], StringComparison.Ordinal);
        Assert.DoesNotContain(ringFiles.Keys, k => k.EndsWith("Ring.cs", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_summary_is_written_replaced_and_removed()
    {
        Assert.Contains("""
                /// <summary>
                /// A corner &amp; its
                /// coordinates.
                /// </summary>
                public struct Point
            """, await EditedAsync(new ClassDiagramEditParams(ClassDiagramEditParams.SetSummary, "App.Core.Shapes.Point", Text: "A corner & its\ncoordinates."), s_shapes), StringComparison.Ordinal);

        var replaced = await EditedAsync(new ClassDiagramEditParams(ClassDiagramEditParams.SetSummary, "App.Core.Shapes.Circle", Text: "A disc."), s_shapes);
        Assert.Contains("    /// <summary>\n    /// A disc.\n    /// </summary>\n    public class Circle", replaced, StringComparison.Ordinal);
        Assert.DoesNotContain("A round shape.", replaced, StringComparison.Ordinal);

        var removed = await EditedAsync(new ClassDiagramEditParams(ClassDiagramEditParams.SetSummary, "App.Core.Shapes.Circle", "P:App.Core.Shapes.Circle.Center", Text: ""), s_shapes);
        Assert.Contains("        public List<Point> Neighbors", removed, StringComparison.Ordinal);
        Assert.DoesNotContain("Where it is.", removed, StringComparison.Ordinal);
        Assert.Contains("        public Point Center { get; set; }", removed, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Inheritance_and_interfaces_are_drawn_into_the_base_list()
    {
        Assert.Contains("    public class Circle : IDisposable\n",
            await EditedAsync(new ClassDiagramEditParams(ClassDiagramEditParams.SetBase, "App.Core.Shapes.Circle", Type: null), s_shapes), StringComparison.Ordinal);
        Assert.Contains("    public class Repository<T> : Shape\n",
            await EditedAsync(new ClassDiagramEditParams(ClassDiagramEditParams.SetBase, "App.Core.Shapes.Repository<T>", Type: "App.Core.Shapes.Shape"), s_shapes), StringComparison.Ordinal);
        Assert.Contains("    public class Repository<T> : IShape\n",
            await EditedAsync(new ClassDiagramEditParams(ClassDiagramEditParams.AddInterface, "App.Core.Shapes.Repository<T>", Type: "App.Core.Shapes.IShape"), s_shapes), StringComparison.Ordinal);
        Assert.Contains("    public class Circle : Shape\n",
            await EditedAsync(new ClassDiagramEditParams(ClassDiagramEditParams.RemoveInterface, "App.Core.Shapes.Circle", Type: "System.IDisposable"), s_shapes), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_type_deleted_takes_its_file_when_nothing_else_is_in_it()
    {
        var (result, files) = await EditAsync(new ClassDiagramEditParams(ClassDiagramEditParams.Delete, "App.Core.Shapes.Square"));
        Assert.Null(result.Error);
        Assert.Null(files[s_square]);

        var kept = await EditedAsync(new ClassDiagramEditParams(ClassDiagramEditParams.Delete, "App.Core.Shapes.Drawing"), s_shapes);
        Assert.DoesNotContain("Drawing", kept, StringComparison.Ordinal);
        Assert.Contains("class Repository<T>", kept, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_new_type_gets_a_file_of_its_own_in_the_projects_namespace_style()
    {
        var file = Path.Combine(s_folder, "App.Core", "Shapes", "Triangle.cs");
        var (result, files) = await EditAsync(new ClassDiagramEditParams(ClassDiagramEditParams.NewType, Kind: "AbstractClass", Name: "Triangle", Accessibility: "public", Project: s_coreProject, File: file));

        Assert.Null(result.Error);
        Assert.Equal("App.Core.Shapes.Triangle", result.Result);
        Assert.Equal("namespace App.Core.Shapes;\n\npublic abstract class Triangle\n{\n}\n", files[file]!.ReplaceLineEndings("\n"));

        var record = await EditedAsync(new ClassDiagramEditParams(ClassDiagramEditParams.NewType, Kind: "Record", Name: "Line", Accessibility: "internal", Project: s_coreProject, File: s_shapes), s_shapes);
        Assert.Contains("    internal record Line\n    {\n    }\n}", record, StringComparison.Ordinal);

        Assert.Equal("Circle isn't a name C# allows.".Replace("Circle", "1st", StringComparison.Ordinal),
            (await EditAsync(new ClassDiagramEditParams(ClassDiagramEditParams.NewType, Kind: "Class", Name: "1st", Project: s_coreProject, File: file))).Result.Error);
        Assert.Equal("App.Core.Shapes.Circle is already a type in the solution.",
            (await EditAsync(new ClassDiagramEditParams(ClassDiagramEditParams.NewType, Kind: "Class", Name: "Circle", Project: s_coreProject, File: Path.Combine(s_folder, "App.Core", "Shapes", "Circle.cs")))).Result.Error);
    }

    // ------------------------------------------------------------------ edits in Visual Basic

    [Fact]
    public async Task Visual_basic_members_are_written_in_visual_basic()
    {
        var method = await EditedAsync(new ClassDiagramEditParams(ClassDiagramEditParams.AddMember, "App.Legacy.Importing.Importer", Kind: "Method", Name: "Import"), s_legacy);
        Assert.Contains("""
                    Public Sub Import()
                        Throw New NotImplementedException
                    End Sub
            """, method, StringComparison.Ordinal);

        Assert.Contains("        Public Property Path As String\n",
            await EditedAsync(new ClassDiagramEditParams(ClassDiagramEditParams.AddMember, "App.Legacy.Importing.Importer", Kind: "Property", Name: "Path", Type: "String"), s_legacy), StringComparison.Ordinal);

        var sub = await EditedAsync(new ClassDiagramEditParams(ClassDiagramEditParams.SetType, "App.Legacy.Importing.Importer", "M:App.Legacy.Importing.Importer.Read(System.String)", Type: ""), s_legacy);
        Assert.Contains("        Public Sub Read(path As String)\n", sub, StringComparison.Ordinal);
        Assert.Contains("        End Sub\n\n        Public Sub Reset()", sub, StringComparison.Ordinal);

        Assert.Contains("        Public Function Reset() As Long\n",
            await EditedAsync(new ClassDiagramEditParams(ClassDiagramEditParams.SetType, "App.Legacy.Importing.Importer", "M:App.Legacy.Importing.Importer.Reset", Type: "Long"), s_legacy), StringComparison.Ordinal);

        Assert.Contains("        ''' <summary>\n        ''' The count.\n        ''' </summary>\n        Private _count As Integer",
            await EditedAsync(new ClassDiagramEditParams(ClassDiagramEditParams.SetSummary, "App.Legacy.Importing.Importer", "F:App.Legacy.Importing.Importer._count", Text: "The count."), s_legacy), StringComparison.Ordinal);

        Assert.Contains("        Friend Property Name As String\n",
            await EditedAsync(new ClassDiagramEditParams(ClassDiagramEditParams.SetAccessibility, "App.Legacy.Importing.Importer", "P:App.Legacy.Importing.Importer.Name", Accessibility: "internal"), s_legacy), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Visual_basic_inherits_and_implements()
    {
        var text = await EditedAsync(new ClassDiagramEditParams(ClassDiagramEditParams.SetBase, "App.Legacy.Importing.Importer", Type: "App.Legacy.Importing.BaseImporter"), s_legacy);
        Assert.Contains("    Public Class Importer\n        Inherits BaseImporter\n", text, StringComparison.Ordinal);

        text = await EditedAsync(new ClassDiagramEditParams(ClassDiagramEditParams.AddInterface, "App.Legacy.Importing.Importer", Type: "App.Legacy.Importing.ISource"), s_legacy);
        Assert.Contains("    Public Class Importer\n        Implements ISource\n", text, StringComparison.Ordinal);

        // Another project's type, imported.
        text = await EditedAsync(new ClassDiagramEditParams(ClassDiagramEditParams.AddInterface, "App.Legacy.Importing.Importer", Type: "App.Core.Shapes.IShape"), s_legacy);
        Assert.Contains("Imports App.Core.Shapes\n", text, StringComparison.Ordinal);
        Assert.Contains("        Implements IShape\n", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_new_visual_basic_module_goes_in_a_folders_namespace()
    {
        var file = Path.Combine(s_folder, "App.Legacy", "Tools", "Paths.vb");
        var (result, files) = await EditAsync(new ClassDiagramEditParams(ClassDiagramEditParams.NewType, Kind: "Module", Name: "Paths", Accessibility: "internal", Project: s_legacyProject, File: file));

        Assert.Null(result.Error);
        Assert.Equal("App.Legacy.Tools.Paths", result.Result);
        Assert.Equal("Namespace Tools\n\n    Friend Module Paths\n    End Module\nEnd Namespace\n", files[file]!.ReplaceLineEndings("\n"));
        Assert.Equal("Visual Basic has no records: add a class.",
            (await EditAsync(new ClassDiagramEditParams(ClassDiagramEditParams.NewType, Kind: "Record", Name: "Entry", Project: s_legacyProject, File: file))).Result.Error);
    }
}
