using Codalus.LanguageServices.Protocol;

namespace Codalus.LanguageServices.Host.Tests;

/// <summary>
/// The sample with a library whose first framework (net11.0) is newer than the one the app that uses it is for (net10.0),
/// as a test project and its library often are (#943).
/// </summary>
public sealed class SharedLibraryFixture : LanguageFixture
{
    protected override void Prepare()
    {
        Replace(File("src", "Lib", "Lib.csproj"), "net10.0;netstandard2.0", "net11.0;net10.0");
        Replace(File("src", "App", "App.csproj"), "<TargetFramework>net11.0</TargetFramework>", "<TargetFrameworks>net10.0;net11.0</TargetFrameworks>");
    }

    private static void Replace(string path, string old, string text)
    {
        var content = System.IO.File.ReadAllText(path);
        Assert.Contains(old, content);
        System.IO.File.WriteAllText(path, content.Replace(old, text, StringComparison.Ordinal));
    }
}

public sealed class SharedLibraryFrameworkTests(SharedLibraryFixture fixture) : IClassFixture<SharedLibraryFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_project_has_no_errors_from_a_library_with_a_newer_framework_too()
    {
        var program = fixture.File("src", "App", "Program.cs");
        var app = fixture.File("src", "App", "App.csproj");
        var lib = fixture.File("src", "Lib", "Lib.csproj");
        await fixture.OpenAsync(program);

        // Open for its first framework, net11.0, the library had CS1705 here: it uses a higher version of System.Runtime.
        Assert.Equal(("net10.0", "net10.0"), (Framework(app), Framework(lib)));
        Assert.Empty(await ErrorsAsync(program, "Before"));

        await fixture.Solutions.SetActiveFrameworkAsync(app, "net11.0", Ct);
        await LanguageFixture.WaitUntilAsync(() => (Framework(app), Framework(lib)) == ("net11.0", "net11.0") && fixture.Languages.Status("csharp") is { State: WorkspaceStates.Ready });
        Assert.Empty(await ErrorsAsync(program, "After"));
    }

    private string Framework(string project) => fixture.Solutions.CompilerInputs[project].TargetFramework;

    /// <summary>
    /// The file's errors with one of its own put in, once that one is reported: a file without diagnostics isn't kept, so
    /// its absence says nothing about whether it was looked at yet.
    /// </summary>
    private async Task<string[]> ErrorsAsync(string path, string mistake)
    {
        await fixture.EditAsync(path, "var circle", mistake + "(); var circle");
        await LanguageFixture.WaitUntilAsync(() => Errors(path).Any(e => e.Contains($"'{mistake}'", StringComparison.Ordinal)), TimeSpan.FromSeconds(60), () => string.Join("; ", Errors(path)));
        await fixture.EditAsync(path, mistake + "(); ", string.Empty);
        await LanguageFixture.WaitUntilAsync(() => !Errors(path).Any(e => e.Contains($"'{mistake}'", StringComparison.Ordinal)), TimeSpan.FromSeconds(60), () => string.Join("; ", Errors(path)));
        return Errors(path);
    }

    private string[] Errors(string path) =>
        [.. (fixture.Languages.Diagnostics.Get(path, "csharp")?.Items ?? []).Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => $"{d.Code} {d.Message}")];
}
