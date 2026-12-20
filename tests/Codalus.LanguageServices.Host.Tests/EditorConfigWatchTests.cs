using Codalus.LanguageServices.Protocol;

namespace Codalus.LanguageServices.Host.Tests;

/// <summary>
/// samples/Web's one project moved down to <c>src/WebApi</c>, with an <c>.editorconfig</c> next to the solution file:
/// two folders above the project's, which the host didn't watch for a solution of one project.
/// </summary>
public sealed class WebEditorConfigFixture : LanguageFixture
{
    protected override (string Sample, string Solution, int Projects) Sample => ("Web", "Web.slnx", 1);

    protected override void Prepare()
    {
        Directory.CreateDirectory(File("src"));
        Directory.Move(File("WebApi"), File("src", "WebApi"));
        System.IO.File.WriteAllText(File("Web.slnx"), "<Solution>\n  <Project Path=\"src/WebApi/WebApi.csproj\" />\n</Solution>\n");
        System.IO.File.WriteAllText(File(".editorconfig"), "root = true\n\n[*.cs]\nindent_style = space\n");
        System.IO.File.WriteAllText(File("src", "WebApi", "Checks.cs"), "namespace WebApi;\n\ninternal static class Checks\n{\n    public static void Run()\n    {\n        int unused = 1;\n    }\n}\n");
    }
}

/// <summary>
/// An <c>.editorconfig</c> changed, created or deleted on disk checks the open documents again, wherever it is above
/// them, without an edit.
/// </summary>
public sealed class EditorConfigWatchTests(WebEditorConfigFixture web) : IClassFixture<WebEditorConfigFixture>
{
    private string Checks => web.File("src", "WebApi", "Checks.cs");

    private string Describe() => string.Join(", ", web.Languages.Diagnostics.For(Checks).Select(d => $"{d.Code} {d.Severity}"));

    /// <summary>CS0219, a variable assigned and never used: a warning, or the severity an <c>.editorconfig</c> gives it.</summary>
    private Task WaitForUnusedAsync(int severity) =>
        LanguageFixture.WaitUntilAsync(() => web.Languages.Diagnostics.For(Checks).Any(d => d.Code == "CS0219" && d.Severity == severity), TimeSpan.FromSeconds(90), Describe);

    [Fact]
    public async Task An_editorconfig_above_the_only_projects_folder_is_watched()
    {
        var editorConfig = web.File(".editorconfig");
        var original = await File.ReadAllTextAsync(editorConfig, TestContext.Current.CancellationToken);
        await web.OpenAsync(Checks);
        try
        {
            await WaitForUnusedAsync(DiagnosticSeverity.Warning);

            await File.WriteAllTextAsync(editorConfig, original + "dotnet_diagnostic.CS0219.severity = error\n", TestContext.Current.CancellationToken);
            await WaitForUnusedAsync(DiagnosticSeverity.Error);
        }
        finally
        {
            await File.WriteAllTextAsync(editorConfig, original, CancellationToken.None);
            await web.Languages.CloseAsync(Checks);
        }
    }

    /// <summary>
    /// An <c>.editorconfig</c> created above the project's folder brings its rules, and deleted takes them away: the
    /// project is evaluated again, so the compiler's set of them changes, and the open documents follow. The language
    /// host knew nothing of one that wasn't there when the project loaded.
    /// </summary>
    [Fact]
    public async Task An_editorconfig_created_or_deleted_above_the_project_changes_its_diagnostics()
    {
        var editorConfig = web.File("src", ".editorconfig");
        await web.OpenAsync(Checks);
        try
        {
            await WaitForUnusedAsync(DiagnosticSeverity.Warning);

            await File.WriteAllTextAsync(editorConfig, "[*.cs]\ndotnet_diagnostic.CS0219.severity = error\n", TestContext.Current.CancellationToken);
            await WaitForUnusedAsync(DiagnosticSeverity.Error);

            File.Delete(editorConfig);
            await WaitForUnusedAsync(DiagnosticSeverity.Warning);
        }
        finally
        {
            File.Delete(editorConfig);
            await web.Languages.CloseAsync(Checks);
        }
    }
}
