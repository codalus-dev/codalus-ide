using Codalus.LanguageServices.Protocol;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Codalus.LanguageServices.Host.Tests;

/// <summary>
/// A source generator that the solution builds (#943): it isn't there when a fresh clone opens, and each build of it
/// writes another one, which the projects that use it take without their design-time builds running again. Generated
/// assemblies, in a temp folder.
/// </summary>
public sealed class GeneratorReloadTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "codalus-generatorreload-" + Guid.NewGuid().ToString("N"));
    private readonly WorkspaceManager _workspace = new();
    private int _builds;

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

    private string GeneratorPath => Path.Combine(_root, "Generator", "bin", "Generator.dll");

    private string TextPath => Path.Combine(_root, "Generator", "bin", "Texts.dll");

    [Fact]
    public async Task A_generator_built_after_the_projects_loaded_runs()
    {
        Load();
        Assert.Empty(await GeneratedAsync());
        Assert.False(_workspace.RefreshAnalyzers()); // nothing built yet

        Build("first");
        Assert.True(_workspace.RefreshAnalyzers());
        Assert.Equal(["// first"], await GeneratedAsync());
        Assert.False(_workspace.RefreshAnalyzers()); // unchanged: no project is analyzed again
    }

    [Fact]
    public async Task A_generator_built_again_replaces_the_one_that_ran()
    {
        Build("first");
        Load();
        Assert.Equal(["// first"], await GeneratedAsync());

        Build("second");
        Assert.True(_workspace.RefreshAnalyzers());
        Assert.Equal(["// second"], await GeneratedAsync());

        // The projects sent again (a solution opened again in the same host) take the current one too.
        Build("the third");
        Load();
        Assert.Equal(["// the third"], await GeneratedAsync());
    }

    [Fact]
    public async Task A_dependency_built_again_next_to_an_unchanged_generator_is_loaded_again()
    {
        BuildText("first");
        var texts = MetadataReference.CreateFromImage(await File.ReadAllBytesAsync(TextPath, Ct));
        Write(GeneratorPath, Generator("Texts.Text.Value()"), texts);
        Load();
        Assert.Equal(["// first"], await GeneratedAsync());

        BuildText("second");
        Assert.True(_workspace.RefreshAnalyzers());
        Assert.Equal(["// second"], await GeneratedAsync());
    }

    [Fact]
    public async Task A_dependency_that_was_missing_is_found_once_its_built()
    {
        BuildText("first");
        var texts = MetadataReference.CreateFromImage(await File.ReadAllBytesAsync(TextPath, Ct));
        File.Delete(TextPath);
        Write(GeneratorPath, Generator("Texts.Text.Value()"), texts);
        Load();
        Assert.Empty(await GeneratedAsync());

        BuildText("second");
        Assert.True(_workspace.RefreshAnalyzers());
        Assert.Equal(["// second"], await GeneratedAsync());
    }

    [Fact]
    public async Task A_generator_a_clean_deleted_keeps_running_until_the_next_build()
    {
        Build("first");
        Load();
        Assert.Equal(["// first"], await GeneratedAsync());

        File.Delete(GeneratorPath);
        Assert.False(_workspace.RefreshAnalyzers());
        Assert.Equal(["// first"], await GeneratedAsync());

        Build("second");
        Assert.True(_workspace.RefreshAnalyzers());
        Assert.Equal(["// second"], await GeneratedAsync());
    }

    [Fact]
    public async Task A_build_outside_the_ide_is_noticed()
    {
        Load();
        var reloaded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _workspace.AnalyzersReloaded += (_, _) => reloaded.TrySetResult();
        Build("first");
        await reloaded.Task.WaitAsync(TimeSpan.FromSeconds(60), Ct);
        Assert.Equal(["// first"], await GeneratedAsync());
    }

    /// <summary>What the generators wrote in the project that uses them.</summary>
    private async Task<string[]> GeneratedAsync()
    {
        var project = _workspace.CurrentSolution.Projects.Single(p => p.Name == "App");
        var texts = new List<string>();
        foreach (var document in await project.GetSourceGeneratedDocumentsAsync(Ct))
        {
            texts.Add((await document.GetTextAsync(Ct)).ToString());
        }

        return [.. texts];
    }

    private void Load()
    {
        var project = Path.Combine(_root, "App");
        Directory.CreateDirectory(project);
        Directory.CreateDirectory(Path.Combine(_root, "Generator", "bin"));
        File.WriteAllText(Path.Combine(_root, "Repo.slnx"), "<Solution />");
        File.WriteAllText(Path.Combine(project, "App.cs"), "class App { }");
        var output = Path.Combine(project, "obj", "App.dll");
        _workspace.UpdateProjects(
        [
            new ProjectData(Path.Combine(project, "App.csproj"), "App", "C#", "net10.0",
                ["/target:library", $"/out:{output}", $"/reference:{typeof(object).Assembly.Location}", $"/analyzer:{GeneratorPath}", "App.cs"], output, null),
            new ProjectData(Path.Combine(_root, "Generator", "Generator.csproj"), "Generator", "C#", "net10.0",
                ["/target:library", $"/out:{Path.Combine(_root, "Generator", "obj", "Generator.dll")}", $"/reference:{typeof(object).Assembly.Location}"], GeneratorPath, null),
        ]);
    }

    private void Build(string text) => Write(GeneratorPath, Generator($"\"{text}\""));

    private void BuildText(string text) =>
        Write(TextPath, $$"""namespace Texts { public static class Text { public static string Value() => "{{text}}"; } }""");

    private static string Generator(string text) =>
        $$"""
        using Microsoft.CodeAnalysis;

        [Generator]
        public sealed class TextGenerator : IIncrementalGenerator
        {
            public void Initialize(IncrementalGeneratorInitializationContext context) =>
                context.RegisterSourceOutput(context.CompilationProvider, static (output, _) => output.AddSource("Text.g.cs", "// " + {{text}}));
        }
        """;

    private void Write(string path, string source, params MetadataReference[] references)
    {
        var platform = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
            .Where(p => Path.GetFileName(p) is "System.Private.CoreLib.dll" or "System.Runtime.dll" or "netstandard.dll" or "System.Collections.Immutable.dll")
            .Append(typeof(ISourceGenerator).Assembly.Location)
            .Select(p => (MetadataReference)MetadataReference.CreateFromFile(p));
        var compilation = CSharpCompilation.Create(Path.GetFileNameWithoutExtension(path), [CSharpSyntaxTree.ParseText(source, cancellationToken: Ct)],
            [.. platform, .. references], new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var stream = new MemoryStream();
        var result = compilation.Emit(stream, cancellationToken: Ct);
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, stream.ToArray());

        // Each build is later than the one before it, also where a file system's times are coarse.
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddSeconds(2 * ++_builds));
    }
}
