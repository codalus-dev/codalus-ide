using System.Reflection;
using Codalus.LanguageServices.Protocol;
using Codalus.Rpc;
using Codalus.Workbench.Languages;
using Codalus.Workbench.Projects;

namespace Codalus.Workbench.Tests;

/// <summary>The GDScript language server (ADR 0121) through the workbench: a <c>.gd</c> file of a Godot project starts it.</summary>
public sealed class GDScriptHostTests : IAsyncLifetime
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "codalus-gdscript-" + Guid.NewGuid().ToString("N"));
    private readonly LanguageServiceRegistry _servers = new();
    private readonly SolutionService _solutions = new(() => null);
    private LanguageService _service = null!;

    private static string Metadata(string key) =>
        typeof(GDScriptHostTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().Single(a => a.Key == key).Value!;

    private static string HostPath => Path.Combine(Metadata("CodalusRepoRoot"), "src", "Codalus.GDScript.Host", "bin", Metadata("CodalusConfiguration"), Codalus.Tests.RepoBuild.TargetFramework, "codalus-gdscripthost.dll");

    private static CancellationToken Timeout() =>
        CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken, new CancellationTokenSource(TimeSpan.FromSeconds(60)).Token).Token;

    public ValueTask InitializeAsync()
    {
        Assert.True(File.Exists(HostPath), $"GDScript host not built: {HostPath}");
        Directory.CreateDirectory(_root);

        // The shell's registration, launched from the build output; no language definition: the service's extension decides.
        _servers.Register(GDScriptHostLaunch.Descriptor(() => System.Text.Json.JsonElement.Parse("""{ "messagesLanguage": "en" }"""), () => ProcessLaunchInfo.FromPath(HostPath)));
        _service = new LanguageService(_servers, _solutions);
        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        await _service.DisposeAsync();
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public async Task Opening_a_script_of_a_godot_project_starts_the_host_on_its_project()
    {
        var ct = Timeout();
        var game = Path.Combine(_root, "game");
        Directory.CreateDirectory(Path.Combine(game, "scripts"));
        await File.WriteAllTextAsync(Path.Combine(game, "project.godot"), "config_version=5\n\n[autoload]\n\nGame=\"*res://scripts/state.gd\"\n", ct);
        await File.WriteAllTextAsync(Path.Combine(game, "scripts", "state.gd"), "class_name GameState\nextends Node\n\nvar score := 0\n", ct);
        Assert.True(GDScriptHostLaunch.IsGodotWorkspace(_root)); // the project is a folder below
        Assert.False(GDScriptHostLaunch.IsGodotWorkspace(Path.Combine(game, "scripts")));

        var path = Path.Combine(game, "scripts", "player.gd");
        var text = "extends Node\n\nvar state: GameSt\n\nfunc f() -> void:\n\treturn\n\tprint(1)\n";
        await File.WriteAllTextAsync(path, text, ct);
        Assert.Equal(GDScriptHostLaunch.LanguageId, _service.LanguageIdOf(path));
        Assert.True(await _service.OpenAsync(new LanguageDocument(path, GDScriptHostLaunch.LanguageId, () => (text, 1))));

        // The host runs, checks the script, and knows the project's other scripts and autoloads.
        while (_service.Diagnostics.For(path).Count == 0)
        {
            await Task.Delay(20, ct);
        }

        // Godot's parser warns about the unreachable line, and its analyzer about the half-typed class name.
        var diagnostics = _service.Diagnostics.For(path);
        Assert.Equal(2, diagnostics.Count);
        Assert.Contains(diagnostics, d => d.Code == "UNREACHABLE_CODE");
        Assert.Contains(diagnostics, d => d.Message == "Could not find type \"GameSt\" in the current scope.");
        var client = (await _service.ClientAsync(GDScriptHostLaunch.LanguageId))!;
        Assert.True(client.IsRunning);
        var uri = DocumentUris.FromPath(path);
        var types = await client.CompletionAsync(uri, new Position(2, 17), null, ct);
        Assert.Contains(types.Items, i => i.Label == "GameState");
        var names = await client.CompletionAsync(uri, new Position(5, 1), null, ct);
        Assert.Contains(names.Items, i => i.Label == "Game");
    }

    [Fact]
    public async Task A_shader_of_a_godot_project_is_checked_by_the_same_host()
    {
        var ct = Timeout();
        var game = Path.Combine(_root, "game");
        Directory.CreateDirectory(Path.Combine(game, "shaders"));
        await File.WriteAllTextAsync(Path.Combine(game, "project.godot"), "config_version=5\n", ct);
        await File.WriteAllTextAsync(Path.Combine(game, "shaders", "noise.gdshaderinc"), "float noise(vec2 p) {\n\treturn fract(sin(dot(p, vec2(12.9898, 78.233))) * 43758.5453);\n}\n", ct);

        // A .gdshader, opened as the gdshader language (the shell's language registry has it), goes to the GDScript host.
        var path = Path.Combine(game, "shaders", "sky.gdshader");
        var text = "shader_type canvas_item;\n#include \"noise.gdshaderinc\"\n\nvoid fragment() {\n\tCOLOR = vec4(noise(UV), 0.0, 0.0, 1.0)\n}\n";
        await File.WriteAllTextAsync(path, text, ct);
        Assert.True(await _service.OpenAsync(new LanguageDocument(path, GDScriptHostLaunch.ShaderLanguageId, () => (text, 1))));

        // Godot's error for the missing semicolon, where Godot puts it; the relative include was read.
        while (_service.Diagnostics.For(path).Count == 0)
        {
            await Task.Delay(20, ct);
        }

        var error = Assert.Single(_service.Diagnostics.For(path));
        Assert.Equal(DiagnosticSeverity.Error, error.Severity);
        Assert.Equal("Expected a ';'.", error.Message); // on the next token, as Godot reports it
        Assert.Equal(5, error.Range.Start.Line);
    }
}
