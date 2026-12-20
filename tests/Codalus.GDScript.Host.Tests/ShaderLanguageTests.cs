using Codalus.LanguageServices.Protocol;
using static Codalus.GDScript.Host.Tests.HostSession;
using SymbolKind = Codalus.LanguageServices.Protocol.SymbolKind;

namespace Codalus.GDScript.Host.Tests;

/// <summary>
/// Godot's shaders over LSP (M77d): Godot's shader front end, ported, for <c>.gdshader</c> and <c>.gdshaderinc</c> files
/// in the GDScript host: errors as you type, includes read from the open documents, completion, call hints, hover, go to
/// definition, the outline and folding.
/// </summary>
public sealed class ShaderLanguageTests
{
    private const string Water = """
        shader_type spatial;
        render_mode unshaded;

        #include "res://shaders/common.gdshaderinc"

        uniform vec4 tint : source_color = vec4(1.0);
        varying vec3 world;

        void vertex() {
        	world = VERTEX;
        }

        void fragment() {
        	ALBEDO = tint.rgb * wave(world.x);
        }

        """;

    private const string Common = "float wave(float x) {\n\treturn sin(x * 2.0);\n}\n";

    private static Dictionary<string, string> Files() => new()
    {
        ["project.godot"] = "config_version=5\n\n[application]\n\nconfig/name=\"Contoso Shaders\"\n",
        ["shaders/water.gdshader"] = Water,
        ["shaders/common.gdshaderinc"] = Common,
    };

    [Fact]
    public async Task A_shader_shows_Godots_errors_as_you_type_and_none_when_it_is_right()
    {
        await using var session = await StartAsync(fixture: false, files: Files());
        var ct = Timeout();
        var uri = await session.OpenAsync("shaders/water.gdshader");
        Assert.Empty(await session.DiagnosticsAsync(uri, _ => true));

        // A typo: Godot's message, on the name, as Godot's shader editor shows it.
        var broken = Water.Replace("tint.rgb", "tnt.rgb", StringComparison.Ordinal);
        await session.Client.DidChangeAsync(uri, 2, [new TextDocumentContentChangeEvent(null, broken)], ct);
        var error = Assert.Single(await session.DiagnosticsAsync(uri, d => d.Length > 0));
        Assert.Equal(DiagnosticSeverity.Error, error.Severity);
        Assert.Equal("Godot Shader", error.Source);
        Assert.Equal("Unknown identifier in expression: 'tnt'.", error.Message);
        Assert.Equal(At(broken, "tnt.rgb"), error.Range.Start);
        Assert.Equal(At(broken, "tnt.rgb", 3), error.Range.End);

        // A built-in the fragment function can't write in the vertex function.
        var stage = Water.Replace("world = VERTEX;", "world = VERTEX;\n\tALBEDO = vec3(1.0);", StringComparison.Ordinal);
        await session.Client.DidChangeAsync(uri, 3, [new TextDocumentContentChangeEvent(null, stage)], ct);
        var unknown = Assert.Single(await session.DiagnosticsAsync(uri, d => d.Length > 0 && d[0].Range.Start.Line == 10));
        Assert.Contains("ALBEDO", unknown.Message, StringComparison.Ordinal);

        // A warning: Godot's name for it, faded.
        var unused = Water.Replace("varying vec3 world;", "varying vec3 world;\nuniform float spare;", StringComparison.Ordinal);
        await session.Client.DidChangeAsync(uri, 4, [new TextDocumentContentChangeEvent(null, unused)], ct);
        var warning = Assert.Single(await session.DiagnosticsAsync(uri, d => d.Any(x => x.Severity == DiagnosticSeverity.Warning)), d => d.Severity == DiagnosticSeverity.Warning);
        Assert.Equal("UNUSED_UNIFORM", warning.Code);
        Assert.Contains(DiagnosticTag.Unnecessary, warning.Tags ?? []);

        // Closing it clears them.
        await session.Client.DidCloseAsync(uri, ct);
        Assert.Empty(await session.DiagnosticsAsync(uri, d => d.Length == 0));
    }

    [Fact]
    public async Task An_open_include_is_read_as_typed_and_its_errors_show_on_the_include_line()
    {
        await using var session = await StartAsync(fixture: false, files: Files());
        var ct = Timeout();
        var water = await session.OpenAsync("shaders/water.gdshader");
        Assert.Empty(await session.DiagnosticsAsync(water, _ => true));

        // An error typed in the open include: the shader that includes it shows it, on its #include line, saying where.
        var include = await session.OpenAsync("shaders/common.gdshaderinc");
        await session.Client.DidChangeAsync(include, 9, [new TextDocumentContentChangeEvent(null, Common.Replace("sin(x", "sinn(x", StringComparison.Ordinal))], ct);
        var error = Assert.Single(await session.DiagnosticsAsync(water, d => d.Length > 0));
        Assert.Equal(3, error.Range.Start.Line);
        Assert.Contains("res://shaders/common.gdshaderinc", error.Message, StringComparison.Ordinal);
        Assert.Contains("line 2", error.Message, StringComparison.Ordinal);

        // Fixed again: so is the shader.
        await session.Client.DidChangeAsync(include, 10, [new TextDocumentContentChangeEvent(null, Common)], ct);
        Assert.Empty(await session.DiagnosticsAsync(water, d => d.Length == 0));

        // A shader that includes a file that isn't there says so.
        var missing = Water.Replace("common.gdshaderinc", "nothing.gdshaderinc", StringComparison.Ordinal);
        var other = await session.OpenAsync("shaders/other.gdshader", missing);
        Assert.Equal(3, Assert.Single(await session.DiagnosticsAsync(other, d => d.Length > 0)).Range.Start.Line);
    }

    [Fact]
    public async Task Inactive_preprocessor_lines_are_faded_and_kept_out_of_the_error_list()
    {
        await using var session = await StartAsync(fixture: false, files: Files());
        var text = "shader_type canvas_item;\n\n#ifdef FANCY\nuniform float glow;\n#endif\n\nvoid fragment() {\n\tCOLOR = vec4(1.0);\n}\n";
        var uri = await session.OpenAsync("shaders/plain.gdshader", text);
        var faded = Assert.Single(await session.DiagnosticsAsync(uri, d => d.Length > 0));
        Assert.Equal(DiagnosticSeverity.Hint, faded.Severity);
        Assert.Contains(DiagnosticTag.Unnecessary, faded.Tags ?? []);
        Assert.Equal(3, faded.Range.Start.Line);
    }

    [Fact]
    public async Task Completion_offers_what_Godots_shader_editor_offers_where_it_offers_it()
    {
        await using var session = await StartAsync(fixture: false, files: Files());
        var ct = Timeout();
        var text = Water.Replace("ALBEDO = tint.rgb * wave(world.x);", "ALB\n\tALBEDO = tint.rgb * wave(world.x);", StringComparison.Ordinal);
        var uri = await session.OpenAsync("shaders/water.gdshader", text);

        // In fragment(): its built-ins (members, as Godot has them), the shader's own names and the include's, replacing what's typed.
        var names = await session.Client.CompletionAsync(uri, After(text, "\tALB"), null, ct);
        Assert.Contains(names.Items, i => i.Label == "ALBEDO" && i.Kind == CompletionItemKind.Field);
        Assert.Equal(At(text, "ALB\n"), names.ItemDefaults!.EditRange!.Start);
        Assert.Contains(names.Items, i => i.Label == "tint");
        Assert.Contains(names.Items, i => i.Label == "wave" && i.Kind == CompletionItemKind.Function);
        Assert.Contains(names.Items, i => i.Label == "texture");

        // On an empty line, before anything is typed: the keywords and types, as Godot offers them.
        var empty = Water.Replace("wave(world.x);", "wave(world.x);\n\t", StringComparison.Ordinal);
        var emptyUri = await session.OpenAsync("shaders/empty.gdshader", empty);
        var keywords = await session.Client.CompletionAsync(emptyUri, After(empty, "wave(world.x);\n\t"), null, ct);
        Assert.Contains(keywords.Items, i => i.Label == "vec3" && i.Kind == CompletionItemKind.Keyword);

        // Render modes after render_mode; swizzles after a vector.
        var typing = text.Replace("render_mode unshaded;", "render_mode unshaded, ", StringComparison.Ordinal);
        var typed = await session.OpenAsync("shaders/typing.gdshader", typing);
        var modes = await session.Client.CompletionAsync(typed, After(typing, "unshaded, "), null, ct);
        Assert.Contains(modes.Items, i => i.Label == "cull_disabled");
        var member = Water.Replace("tint.rgb * wave(world.x);", "tint.", StringComparison.Ordinal);
        var members = await session.OpenAsync("shaders/member.gdshader", member);
        var swizzle = await session.Client.CompletionAsync(members, After(member, "tint."), null, ct);
        Assert.Contains(swizzle.Items, i => i.Label == "a"); // a vec4's components, as Godot offers them

        // An include's path: the project's include files.
        var include = await session.Client.CompletionAsync(uri, After(text, "#include \""), null, ct);
        Assert.Equal("res://shaders/common.gdshaderinc", Assert.Single(include.Items).Label);
        Assert.Equal(CompletionItemKind.File, include.Items[0].Kind);

        // Below a line with an error (Godot's parser stops there, and its editor offers nothing): the line is skipped.
        var below = Water.Replace("ALBEDO = tint.rgb * wave(world.x);", "ALBEDO = tnt.rgb;\n\tROUG", StringComparison.Ordinal);
        var belowUri = await session.OpenAsync("shaders/below.gdshader", below);
        Assert.Contains((await session.Client.CompletionAsync(belowUri, After(below, "ROUG"), null, ct)).Items, i => i.Label == "ROUGHNESS");

        // Nothing in a comment.
        var commented = text.Replace("render_mode unshaded;", "render_mode unshaded; // ALB", StringComparison.Ordinal);
        var other = await session.OpenAsync("shaders/commented.gdshader", commented);
        Assert.Empty((await session.Client.CompletionAsync(other, After(commented, "// ALB"), null, ct)).Items);
    }

    [Fact]
    public async Task Signature_help_hover_definition_outline_and_folding()
    {
        await using var session = await StartAsync(fixture: false, files: Files());
        var ct = Timeout();
        var text = Water.Replace("wave(world.x)", "mix(world, VERTEX, )", StringComparison.Ordinal).Replace("ALBEDO = tint.rgb * ", "ALBEDO = tint.rgb * VIEW * wave(1.0) * ", StringComparison.Ordinal);
        var uri = await session.OpenAsync("shaders/water.gdshader", text);

        // Godot's call hint: every overload, the argument the caret is on.
        var help = await session.Client.SignatureHelpAsync(uri, After(text, "VERTEX, "), null, ct);
        Assert.NotNull(help);
        Assert.Equal(2, help.ActiveParameter);
        Assert.Contains(help.Signatures, s => s.Label.StartsWith("vec3 mix(", StringComparison.Ordinal));
        Assert.DoesNotContain(help.Signatures, s => s.Label.Contains('\uFFFF', StringComparison.Ordinal));

        // Hover: a uniform's declaration, a built-in's type, a built-in function's overloads, a name from the include.
        Assert.Contains("uniform vec4 tint", (await session.Client.HoverAsync(uri, At(text, "tint.rgb"), ct))!.Contents.Value, StringComparison.Ordinal);
        Assert.Contains("vec3 VERTEX", (await session.Client.HoverAsync(uri, At(text, "VERTEX;"), ct))!.Contents.Value, StringComparison.Ordinal);
        Assert.Contains("in vec3 VIEW", (await session.Client.HoverAsync(uri, At(text, "VIEW *"), ct))!.Contents.Value, StringComparison.Ordinal);
        var wave = (await session.Client.HoverAsync(uri, At(text, "wave(1.0)"), ct))!.Contents.Value;
        Assert.Contains("float wave( float x )", wave, StringComparison.Ordinal);
        Assert.Contains("res://shaders/common.gdshaderinc:1", wave, StringComparison.Ordinal);

        // Go to definition: in the file, and into the include.
        var tint = Assert.Single(await session.Client.DefinitionAsync(uri, At(text, "tint.rgb"), ct));
        Assert.Equal((uri, 5), (tint.Uri, tint.Range.Start.Line));
        var intoInclude = Assert.Single(await session.Client.DefinitionAsync(uri, At(text, "wave(1.0)"), ct));
        Assert.Equal((session.UriOf("shaders/common.gdshaderinc"), 0), (intoInclude.Uri, intoInclude.Range.Start.Line));

        // The outline: the shader's own declarations, not the include's.
        var outline = await session.Client.DocumentSymbolsAsync(uri, ct);
        Assert.Equal(["tint", "world", "vertex", "fragment"], outline.Select(s => s.Name));
        Assert.Equal(SymbolKind.Function, outline[2].Kind);

        // Folding: the functions' bodies.
        var ranges = await session.Client.FoldingRangesAsync(uri, ct);
        Assert.Contains(ranges, r => r is { StartLine: 8, EndLine: 9 });
        Assert.Contains(ranges, r => r is { StartLine: 12, EndLine: 13 });
    }

    [Fact]
    public async Task Below_an_error_call_hints_hover_and_the_outline_still_work()
    {
        await using var session = await StartAsync(fixture: false, files: Files());
        var ct = Timeout();

        // Godot's parser stops at the first error; the lines above the caret that have one are skipped.
        var text = Water.Replace("world = VERTEX;", "world = VERTX;", StringComparison.Ordinal).Replace("wave(world.x)", "mix(world, VERTEX, )", StringComparison.Ordinal);
        var uri = await session.OpenAsync("shaders/water.gdshader", text);
        Assert.Contains("VERTX", Assert.Single(await session.DiagnosticsAsync(uri, d => d.Length > 0)).Message, StringComparison.Ordinal);

        var help = await session.Client.SignatureHelpAsync(uri, After(text, "VERTEX, "), null, ct);
        Assert.Equal(2, help!.ActiveParameter);
        Assert.Contains("uniform vec4 tint", (await session.Client.HoverAsync(uri, At(text, "tint.rgb"), ct))!.Contents.Value, StringComparison.Ordinal);
        Assert.Equal(5, Assert.Single(await session.Client.DefinitionAsync(uri, At(text, "tint.rgb"), ct)).Range.Start.Line);
        Assert.Equal(["tint", "world", "vertex", "fragment"], (await session.Client.DocumentSymbolsAsync(uri, ct)).Select(s => s.Name));
    }
}
