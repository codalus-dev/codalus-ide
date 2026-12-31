using Codalus.LanguageServices.Host.Features;
using Codalus.LanguageServices.Protocol;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Codalus.LanguageServices.Host.Tests;

/// <summary>
/// The generated files of a project's other target frameworks than the one it's loaded for (#943): the same generator
/// writes something else for each, both are at hand, and the solution still holds the project once. Generated assemblies,
/// in a temp folder.
/// </summary>
public sealed class OtherFrameworkTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "codalus-otherframework-" + Guid.NewGuid().ToString("N"));
    private readonly WorkspaceManager _workspace = new();
    private int _builds;

    public OtherFrameworkTests()
    {
        Directory.CreateDirectory(Path.Combine(_root, "App"));
        Directory.CreateDirectory(Path.Combine(_root, "Generator"));
        File.WriteAllText(Code, "class App { }");
        File.WriteAllText(Path.Combine(_root, "App", "Only11.cs"), "class Only11 { }");
        Build("made");
    }

    public void Dispose()
    {
        _workspace.Dispose();
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string Code => Path.Combine(_root, "App", "App.cs");

    private string GeneratorPath => Path.Combine(_root, "Generator", "Generator.dll");

    [Fact]
    public async Task Each_framework_has_its_own_generated_files()
    {
        _workspace.UpdateProjects([App("net10.0")]);
        var active = Assert.Single(await _workspace.CurrentSolution.Projects.Single(p => p.Name == "App").GetSourceGeneratedDocumentsAsync(Ct));
        var (uri, text) = await GeneratedAsync("net11.0");

        Assert.Equal("// made: App, Only11 (NET11_0)", text);
        Assert.Equal("// made: App (NET10_0)", (await active.GetTextAsync(Ct)).ToString());
        Assert.NotEqual(WorkspaceManager.UriOf(active), uri);

        // Its address finds it, as the other's does, and the solution has the project once, for its own framework.
        Assert.Equal(text, await TextAsync(uri));
        Assert.Equal("// made: App (NET10_0)", await TextAsync(WorkspaceManager.UriOf(active)));
        var app = Assert.Single(_workspace.CurrentSolution.Projects, p => p.Name == "App");
        Assert.DoesNotContain(app.Documents, d => d.Name == "Only11.cs");
    }

    [Fact]
    public async Task Frameworks_that_share_an_output_folder_keep_their_files_apart()
    {
        _workspace.UpdateProjects([App("net10.0", output: "bin")]);
        var active = Assert.Single(await _workspace.CurrentSolution.Projects.Single(p => p.Name == "App").GetSourceGeneratedDocumentsAsync(Ct));
        var (uri, _) = await GeneratedAsync("net11.0", output: "bin");

        Assert.NotEqual(WorkspaceManager.UriOf(active), uri);
        Assert.Equal("// made: App, Only11 (NET11_0)", await TextAsync(uri));
        Assert.Equal("// made: App (NET10_0)", await TextAsync(WorkspaceManager.UriOf(active)));
    }

    [Fact]
    public async Task An_edit_reaches_the_other_framework()
    {
        _workspace.UpdateProjects([App("net10.0")]);
        var (uri, _) = await GeneratedAsync("net11.0");

        _workspace.Open(Code, "class Order { }", 1);
        Assert.Equal("// made: Order, Only11 (NET11_0)", await TextAsync(uri));
        Assert.Equal("// made: Order, Only11 (NET11_0)", (await GeneratedAsync("net11.0")).Text);
    }

    [Fact]
    public async Task What_its_file_declares_is_counted_in_its_own_framework()
    {
        // The lenses over a file of the framework that isn't active stayed empty: they looked for it in the solution.
        Build(@"\npublic class Made { }\n// made");
        await File.WriteAllTextAsync(Path.Combine(_root, "App", "Only11.cs"), "class Only11 : Made { Made made; }", Ct);
        _workspace.UpdateProjects([App("net10.0")]);
        var (uri, _) = await GeneratedAsync("net11.0");
        var document = (await _workspace.FindAsync(_workspace.CurrentSolution, uri, Ct))!;
        Assert.Equal("net11.0", _workspace.FrameworkOf(document.Project));
        Assert.Equal("net10.0", _workspace.FrameworkOf(_workspace.CurrentSolution.Projects.Single(p => p.Name == "App")));

        var titles = new List<string>();
        foreach (var lens in await CodeLensFeature.LensesAsync(document, Ct))
        {
            titles.Add((await CodeLensFeature.ResolveAsync(_workspace.CurrentSolution, lens, Ct, _workspace.FindAsync)).Command!.Title);
        }

        Assert.Equal(["2 references", "1 implementation"], titles);
    }

    [Fact]
    public async Task A_generator_built_again_runs_for_the_other_framework_too()
    {
        _workspace.UpdateProjects([App("net10.0")]);
        var (uri, _) = await GeneratedAsync("net11.0");

        Build("built again");
        Assert.Equal("// built again: App, Only11 (NET11_0)", await TextAsync(uri));
    }

    [Fact]
    public async Task A_generator_only_the_other_framework_has_is_noticed_when_its_built()
    {
        File.Delete(GeneratorPath);
        _workspace.UpdateProjects([App("net10.0", generator: false)]);
        Assert.Empty(await (await _workspace.FrameworkProjectAsync(App("net11.0"), Ct))!.GetSourceGeneratedDocumentsAsync(Ct));
        var reloaded = 0;
        _workspace.AnalyzersReloaded += (_, _) => reloaded++;

        Build("made");
        _workspace.RefreshAnalyzers();
        Assert.True(reloaded > 0);
        Assert.Equal("// made: App, Only11 (NET11_0)", (await GeneratedAsync("net11.0")).Text);
    }

    [Fact]
    public async Task Switching_to_the_other_framework_keeps_its_addresses()
    {
        _workspace.UpdateProjects([App("net10.0")]);
        var ten = await GeneratedAsync("net10.0"); // the generators of the loaded project have run
        var eleven = await GeneratedAsync("net11.0");

        _workspace.UpdateProjects([App("net11.0")]);
        Assert.Equal(eleven, await GeneratedAsync("net11.0")); // the solution's own now
        Assert.Equal(eleven.Text, await TextAsync(eleven.Uri));
        Assert.Equal(ten, await GeneratedAsync("net10.0"));
        Assert.Equal(ten.Text, await TextAsync(ten.Uri));
    }

    [Fact]
    public async Task Switching_keeps_what_references_the_project_and_its_open_files()
    {
        var user = Path.Combine(_root, "User", "User.csproj");
        Directory.CreateDirectory(Path.GetDirectoryName(user)!);
        await File.WriteAllTextAsync(Path.Combine(_root, "User", "User.cs"), "class User : Edited { }", Ct);
        ProjectData User(string framework) => new(user, "User", "C#", "net11.0",
            ["/target:library", "/out:obj/User.dll", $"/reference:{typeof(object).Assembly.Location}", $"/reference:{App(framework).OutputPath}", "User.cs"], Path.Combine(_root, "User", "bin", "User.dll"), null, [App(framework).Path]);
        _workspace.UpdateProjects([App("net10.0"), User("net10.0")]);
        _workspace.Open(Code, "public class Edited { }", 1);
        await AssertCompiles();

        _workspace.UpdateProjects([App("net11.0")]);
        await AssertCompiles();
        _workspace.Change(Code, 2, [new TextDocumentContentChangeEvent(null, "public class Edited { int changed; }")]);
        await AssertCompiles();
        Assert.Equal("// made: Edited, Only11 (NET11_0)", (await GeneratedAsync("net11.0")).Text);

        async Task AssertCompiles()
        {
            var project = _workspace.CurrentSolution.Projects.Single(p => p.Name == "User");
            Assert.Single(project.ProjectReferences);
            Assert.Empty((await project.GetCompilationAsync(Ct))!.GetDiagnostics(Ct).Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error));
        }
    }

    [Fact]
    public async Task A_project_that_isnt_loaded_has_none()
    {
        Assert.Null(await _workspace.FrameworkProjectAsync(App("net11.0"), Ct));
        _workspace.UpdateProjects([App("net10.0")]);
        var (uri, _) = await GeneratedAsync("net11.0");

        _workspace.RemoveProjects([Path.Combine(_root, "App", "App.csproj")]);
        Assert.Null(await _workspace.FrameworkProjectAsync(App("net11.0"), Ct));
        Assert.Null(await _workspace.FindAsync(_workspace.CurrentSolution, uri, Ct));
    }

    private async Task<(string Uri, string Text)> GeneratedAsync(string framework, string? output = null)
    {
        var project = await _workspace.FrameworkProjectAsync(App(framework, output), Ct);
        var document = Assert.Single(await project!.GetSourceGeneratedDocumentsAsync(Ct));
        return (WorkspaceManager.UriOf(document), (await document.GetTextAsync(Ct)).ToString());
    }

    private async Task<string?> TextAsync(string uri) =>
        await _workspace.FindAsync(_workspace.CurrentSolution, uri, Ct) is { } document ? (await document.GetTextAsync(Ct)).ToString() : null;

    private ProjectData App(string framework, string? output = null, bool generator = true)
    {
        var symbol = framework == "net11.0" ? "NET11_0" : "NET10_0";
        var assembly = Path.Combine(_root, "App", output ?? Path.Combine("bin", framework), "App.dll");
        return new ProjectData(Path.Combine(_root, "App", "App.csproj"), "App", "C#", framework,
        [
            "/target:library", $"/out:{Path.Combine("obj", framework, "App.dll")}", $"/define:{symbol}", $"/reference:{typeof(object).Assembly.Location}",
            .. generator ? [$"/analyzer:{GeneratorPath}"] : Array.Empty<string>(), "App.cs", .. framework == "net11.0" ? ["Only11.cs"] : Array.Empty<string>(),
        ], assembly, null);
    }

    /// <summary>A generator that writes the classes it sees and the framework's symbol.</summary>
    private void Build(string word)
    {
        var source =
            $$"""
            using System.Linq;
            using Microsoft.CodeAnalysis;

            [Generator]
            public sealed class ClassesGenerator : IIncrementalGenerator
            {
                public void Initialize(IncrementalGeneratorInitializationContext context) =>
                    context.RegisterSourceOutput(context.CompilationProvider.Combine(context.ParseOptionsProvider), static (output, input) =>
                        output.AddSource("Classes.g.cs", "// {{word}}: "
                            + string.Join(", ", input.Left.SyntaxTrees.SelectMany(t => t.GetRoot().DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.ClassDeclarationSyntax>()).Select(c => c.Identifier.Text))
                            + " (" + string.Join(" ", input.Right.PreprocessorSymbolNames.Where(n => n.StartsWith("NET1"))) + ")"));
            }
            """;
        var references = AppDomain.CurrentDomain.GetAssemblies().Where(a => !a.IsDynamic && a.Location.Length > 0).Select(a => MetadataReference.CreateFromFile(a.Location));
        var compilation = CSharpCompilation.Create("Generator", [CSharpSyntaxTree.ParseText(source, cancellationToken: Ct)], references, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var stream = new MemoryStream();
        var result = compilation.Emit(stream, cancellationToken: Ct);
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        File.WriteAllBytes(GeneratorPath, stream.ToArray());

        // Each build is later than the one before it, also where a file system's times are coarse.
        File.SetLastWriteTimeUtc(GeneratorPath, DateTime.UtcNow.AddSeconds(2 * ++_builds));
    }
}
